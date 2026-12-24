using System.Diagnostics;
using ZenVF.Interop;
using ZenVF.Models;

namespace ZenVF.Services;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
    Debug
}

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; }
    public required string Message { get; init; }
    public string TimeText => Time.ToString("HH:mm:ss");
    public string LevelText => Level switch
    {
        LogLevel.Info => "INFO",
        LogLevel.Success => " OK ",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "FAIL",
        LogLevel.Debug => "DBG ",
        _ => "INFO"
    };
}

public sealed class SweepProgress
{
    public int StepIndex { get; init; }
    public int StepCount { get; init; }
    /// <summary>Actual maximum boost target for this step, in MHz.</summary>
    public int Frequency { get; init; }
    /// <summary>Raw SMU FMax ceiling written for this step, in MHz.</summary>
    public int FrequencyCeiling { get; init; }
    public required string Stage { get; init; }
    public double Fraction { get; init; }
    public TimeSpan Elapsed { get; init; }

    public int Percent => StepCount <= 0 ? 0 : (int)Math.Round(Math.Clamp(Fraction, 0, 1) * 100);
}

public sealed class SweepEngine
{
    // A small positive clock overshoot is normal boost behaviour and should
    // not interrupt a run with a warning. Keep the warning for real SMU/PBO
    // failures, where the measured clock is far above the requested ceiling.
    private const int ClockOvershootToleranceMHz = 250;
    private const int FMaxReadbackToleranceMHz = 50;
    // Under all-core load an unconstrained core runs within a few tens of MHz
    // of FMax. A larger gap means PPT/TDC/EDC or temperature set the clock.
    private const int ClockShortfallToleranceMHz = 100;

    public async Task<SweepRunResult> RunAsync(
        ISmuController smu,
        ISensorService sensors,
        CpuTopology topology,
        CpuDescriptor cpu,
        SweepSettings settings,
        Action<LogEntry> log,
        Action<SweepProgress> progress,
        Action<FrequencyCoreVoltages> coreVoltagesReady,
        Action<SweepPoint> pointReady,
        CancellationToken cancellationToken,
        double eclkRatio = 1.0)
    {
        DateTime started = DateTime.Now;
        Stopwatch stopwatch = Stopwatch.StartNew();
        const string label = "全核";
        string prefix = label + " ";
        ThermalGuard thermal = new(cpu.AbortTemperatureC, "全核测试");
        List<SweepSeries> series = SweepRunResult.MaxCoreSeries(settings);

        SweepRunResult result = SweepRunResult.Create(cpu, settings, series, started);

        List<int> frequencies = settings.BuildFrequencies().ToList();
        using LoadGenerator load = new();
        bool perCoreVoltageWarningShown = false;
        bool voltageSourceLogged = false;
        string? previousVoltageSource = null;

        try
        {
            if (frequencies.Count == 0)
            {
                throw new InvalidOperationException("没有可测试的频率档位。");
            }

            LogThermalPlan(log, cpu, prefix);
            string ceilingNote = CeilingNote(cpu);
            string profileName = LoadGenerator.DescribeProfile(LoadProfile.IntSerial);
            log(new LogEntry { Level = LogLevel.Info, Message = $"{prefix}扫描计划：{frequencies.Count} 个实际最高加速点（{frequencies[0]} → {frequencies[^1]} MHz{ceilingNote}），{settings.WarmupSeconds}s 预热 / {settings.SampleSeconds}s 采样。" });
            log(new LogEntry { Level = LogLevel.Info, Message = $"{prefix}负载模式：{FormatSweepLoadDetail(LoadProfile.IntSerial)}" });
            foreach (string warning in load.Start(topology, settings.SelectedCcds, LoadProfile.IntSerial))
            {
                log(new LogEntry { Level = LogLevel.Warning, Message = warning });
            }

            await Task.Delay(350, cancellationToken).ConfigureAwait(false);
            if (load.ActiveThreads <= 0)
            {
                throw new InvalidOperationException($"全核 {profileName} 负载线程未能启动，已中止测试。");
            }

            log(new LogEntry { Level = LogLevel.Info, Message = $"已启动 {load.ActiveThreads} 个{label} {profileName} 负载线程（每个逻辑处理器一个）。" });
            if (load.LastError is string loadError)
            {
                log(new LogEntry { Level = LogLevel.Warning, Message = $"部分负载线程异常：{loadError}" });
            }

            await Task.Delay(550, cancellationToken).ConfigureAwait(false);

            for (int step = 0; step < frequencies.Count; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int requestedActual = frequencies[step];
                uint requestedCeiling = cpu.ToCeilingFMax(requestedActual);
                progress(new SweepProgress
                {
                    StepIndex = step + 1,
                    StepCount = frequencies.Count,
                    Frequency = requestedActual,
                    FrequencyCeiling = (int)requestedCeiling,
                    Stage = "设置频率",
                    Fraction = (step / (double)frequencies.Count) + (0.05 / frequencies.Count),
                    Elapsed = stopwatch.Elapsed
                });

                (uint effectiveCeiling, int effectiveActual) = ApplyFMaxStep(smu, cpu, requestedActual, requestedCeiling, log);


                int warmStep = step;
                await WarmupAsync(
                        settings.WarmupSeconds,
                        $"预热 · {label}",
                        w => (warmStep + 0.05 + (0.1 * w)) / frequencies.Count,
                        step,
                        frequencies.Count,
                        requestedActual,
                        (int)requestedCeiling,
                        sensors,
                        thermal,
                        stopwatch,
                        progress,
                        cancellationToken)
                    .ConfigureAwait(false);

                // LhmSensorService may switch between the PM table and LHM VID
                // from one snapshot to the next. Keep samples per source and
                // use exactly one source for the whole step.
                Dictionary<string, Dictionary<int, List<SensorCoreSample>>> samplesBySource = new();
                Dictionary<string, int> snapshotsBySource = new();
                List<double> packagePowers = new();
                List<double> tctlValues = new();
                List<double> pptLimits = new();
                List<double> busSpeeds = new();
                Stopwatch sampleWatch = Stopwatch.StartNew();

                while (sampleWatch.Elapsed.TotalSeconds < settings.SampleSeconds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SensorSnapshot snapshot = sensors.Sample();
                    if (snapshot.HasData)
                    {
                        if (!voltageSourceLogged && !string.IsNullOrWhiteSpace(snapshot.VoltageSource))
                        {
                            voltageSourceLogged = true;
                            double[] validCoreVoltages = snapshot.Cores
                                .Select(c => c.Vid)
                                .Where(SensorValueSanity.IsPlausibleVoltage)
                                .ToArray();
                            string range = validCoreVoltages.Length > 0
                                ? $" 首轮范围 {validCoreVoltages.Min():0.000}–{validCoreVoltages.Max():0.000} V（{validCoreVoltages.Length} 核）"
                                : string.Empty;
                            log(new LogEntry
                            {
                                Level = LogLevel.Info,
                                Message = $"每核电压源：{snapshot.VoltageSource}。{range}"
                            });
                        }

                        if (!snapshot.HasPerCoreVoltage && !perCoreVoltageWarningShown)
                        {
                            perCoreVoltageWarningShown = true;
                            log(new LogEntry
                            {
                                Level = LogLevel.Warning,
                                Message = "传感器未提供完整的每核电压；最高电压核心可能退化为按封装电压/核心序号选择，请用 HWiNFO 对照。"
                            });
                        }

                        string source = snapshot.VoltageSource;
                        if (!samplesBySource.TryGetValue(source, out Dictionary<int, List<SensorCoreSample>>? bySource))
                        {
                            bySource = new Dictionary<int, List<SensorCoreSample>>();
                            samplesBySource[source] = bySource;
                        }

                        bool addedAny = false;
                        foreach (SensorCoreSample coreSample in snapshot.Cores)
                        {
                            if (coreSample.EffectiveClock <= 0 && coreSample.Vid <= 0.15)
                            {
                                continue;
                            }

                            if (!bySource.TryGetValue(coreSample.CoreId, out List<SensorCoreSample>? list))
                            {
                                list = new List<SensorCoreSample>();
                                bySource[coreSample.CoreId] = list;
                            }

                            list.Add(coreSample);
                            addedAny = true;
                        }

                        if (addedAny)
                        {
                            snapshotsBySource[source] = snapshotsBySource.GetValueOrDefault(source) + 1;
                        }

                        if (snapshot.PackagePower > 0)
                        {
                            packagePowers.Add(snapshot.PackagePower);
                        }

                        if (snapshot.PptLimit > 0)
                        {
                            pptLimits.Add(snapshot.PptLimit);
                        }

                        if (snapshot.Tctl > 0)
                        {
                            tctlValues.Add(snapshot.Tctl);
                        }

                        if (SensorValueSanity.IsPlausibleClock(snapshot.BusSpeedMHz))
                        {
                            busSpeeds.Add(snapshot.BusSpeedMHz);
                            result.BusSpeedSamples.Add(snapshot.BusSpeedMHz);
                        }

                        thermal.Check(snapshot.Tctl);
                    }

                    double sampleFraction = sampleWatch.Elapsed.TotalSeconds / Math.Max(1, settings.SampleSeconds);
                    progress(new SweepProgress
                    {
                        StepIndex = step + 1,
                        StepCount = frequencies.Count,
                        Frequency = requestedActual,
                        FrequencyCeiling = (int)requestedCeiling,
                        Stage = snapshot.Tctl > 0 ? $"采样 · {label} · {snapshot.Tctl:0} °C" : $"采样 · {label}",
                        Fraction = ((step + 0.15 + (0.8 * Math.Clamp(sampleFraction, 0, 1))) / frequencies.Count),
                        Elapsed = stopwatch.Elapsed
                    });

                    int remaining = (int)((settings.SampleSeconds - sampleWatch.Elapsed.TotalSeconds) * 1000);
                    if (remaining <= 0)
                    {
                        break;
                    }

                    await Task.Delay(Math.Clamp(remaining, 50, 250), cancellationToken).ConfigureAwait(false);
                }

                double power = packagePowers.Count > 0 ? packagePowers.Average() : 0;
                double tctl = tctlValues.Count > 0 ? tctlValues.Max() : 0;
                double pptLimit = pptLimits.Count > 0 ? Median(pptLimits) : 0;
                bool anyPoint = false;

                string? stepVoltageSource = ChooseVoltageSource(snapshotsBySource);
                Dictionary<int, List<SensorCoreSample>> coreSamples = stepVoltageSource is not null
                    ? samplesBySource[stepVoltageSource]
                    : new Dictionary<int, List<SensorCoreSample>>();
                if (snapshotsBySource.Count > 1 && stepVoltageSource is not null)
                {
                    log(new LogEntry
                    {
                        Level = LogLevel.Warning,
                        Message = $"FMax 实际 {requestedActual} MHz：采样期间电压源发生切换（{FormatSourceCounts(snapshotsBySource)}），本档只使用“{stepVoltageSource}”的样本。"
                    });
                }

                if (stepVoltageSource is not null
                    && previousVoltageSource is not null
                    && stepVoltageSource != previousVoltageSource)
                {
                    log(new LogEntry
                    {
                        Level = LogLevel.Warning,
                        Message = $"电压源与上一档不同（上一档“{previousVoltageSource}”，本档“{stepVoltageSource}”）；两档电压不能直接比较。"
                    });
                }

                previousVoltageSource = stepVoltageSource ?? previousVoltageSource;

                // Reduce every core independently, then keep the full set so the
                // secondary chart can show per-core voltages at this FMax step.
                List<CoreVoltageSample> coreSummaries = new();
                foreach ((int coreId, List<SensorCoreSample> list) in coreSamples.OrderBy(pair => pair.Key))
                {
                    if (list.Count == 0 || !settings.SelectedCcds.Contains(list[0].CcdIndex))
                    {
                        continue;
                    }

                    List<double> clockValues = list
                        .Select(s => s.EffectiveClock)
                        .Where(SensorValueSanity.IsPlausibleClock)
                        .ToList();
                    List<double> voltageValues = list
                        .Select(s => SensorValueSanity.NormalizeVoltage(s.Vid))
                        .Where(SensorValueSanity.IsPlausibleVoltage)
                        .ToList();
                    if (clockValues.Count == 0 || voltageValues.Count == 0)
                    {
                        continue;
                    }

                    double clock = Median(clockValues);
                    // Mean voltage over the sampling window, comparable with
                    // HWiNFO's "Average" column. The peak was tried and
                    // dropped: PM table values average over the time since the
                    // previous table refresh, so the peak depends on who
                    // refreshes and when (another monitor such as HWiNFO
                    // shortens the windows), not only on the CPU. Measured on
                    // a 9800X3D, 2026-11-03. Clock and temperature stay medians.
                    double voltage = voltageValues.Average();
                    double temperature = Median(list.Where(s => s.Temperature > 0).Select(s => s.Temperature));
                    if (!SensorValueSanity.IsPlausibleClock(clock)
                        || !SensorValueSanity.IsPlausibleVoltage(voltage))
                    {
                        continue;
                    }

                    coreSummaries.Add(new CoreVoltageSample
                    {
                        CoreId = coreId,
                        CcdIndex = list[0].CcdIndex,
                        ClockMHz = Math.Round(clock, 1),
                        Voltage = Math.Round(voltage, 4),
                        Temperature = Math.Round(temperature, 1),
                        SampleCount = Math.Min(clockValues.Count, voltageValues.Count)
                    });
                }

                if (coreSummaries.Count > 0)
                {
                    double stepClock = Median(coreSummaries.Select(c => c.ClockMHz));
                    double normalizedRatio = NormalizeEclkRatio(eclkRatio);
                    double expectedClock = ExpectedClockMHz(effectiveActual, normalizedRatio);
                    bool stepLimited = IsStepClockLimited(stepClock, effectiveActual, normalizedRatio);
                    FrequencyCoreVoltages frequencyCores = new()
                    {
                        RequestedFMax = requestedActual,
                        EffectiveFMax = effectiveActual,
                        RequestedFMaxCeiling = (int)requestedCeiling,
                        EffectiveFMaxCeiling = (int)effectiveCeiling,
                        PackagePower = Math.Round(power, 1),
                        Tctl = Math.Round(tctl, 1),
                        BusSpeedMHz = busSpeeds.Count > 0 ? Math.Round(Median(busSpeeds), 3) : 0,
                        VoltageSource = stepVoltageSource,
                        IsClockLimited = stepLimited,
                        Cores = coreSummaries
                    };

                    if (stepLimited)
                    {
                        string expectedLabel = Math.Abs(normalizedRatio - 1.0) >= 0.002
                            ? $"预期 {expectedClock:0} MHz（档位 {effectiveActual} MHz × {normalizedRatio:0.00000}）"
                            : $"档位 {effectiveActual} MHz";
                        log(new LogEntry
                        {
                            Level = LogLevel.Warning,
                            Message = $"FMax 实际 {effectiveActual} MHz：全核实测中位频率 {stepClock:0} MHz，低于{expectedLabel} {expectedClock - stepClock:0} MHz。"
                                + $"该档受{DescribeLimiter(power, pptLimit, tctl, cpu.TjMaxC)}限制，而不是 FMax；曲线这一段反映的是限制墙，不是 V/F 特性。"
                        });
                    }
                    result.CoreVoltages.Add(frequencyCores);
                    coreVoltagesReady(frequencyCores);

                    foreach (SweepSeries ccdSeries in series)
                    {
                        CoreVoltageSample? worstCore = coreSummaries
                            .Where(c => c.CcdIndex == ccdSeries.CcdIndex)
                            .OrderByDescending(c => c.Voltage)
                            .ThenBy(c => c.CoreId)
                            .FirstOrDefault();
                        if (worstCore is null)
                        {
                            continue;
                        }

                        SweepPoint point = new()
                        {
                            CcdIndex = ccdSeries.CcdIndex,
                            CoreId = worstCore.CoreId,
                            RequestedFMax = requestedActual,
                            EffectiveFMax = effectiveActual,
                            RequestedFMaxCeiling = (int)requestedCeiling,
                            EffectiveFMaxCeiling = (int)effectiveCeiling,
                            ClockMHz = worstCore.ClockMHz,
                            Voltage = worstCore.Voltage,
                            Temperature = worstCore.Temperature,
                            PackagePower = frequencyCores.PackagePower,
                            SampleCount = coreSamples[worstCore.CoreId].Count,
                            Timestamp = DateTime.Now,
                            IsClockLimited = IsStepClockLimited(worstCore.ClockMHz, effectiveActual, normalizedRatio)
                        };
                        ccdSeries.Add(point);
                        pointReady(point);
                        anyPoint = true;

                        log(new LogEntry
                        {
                            Level = LogLevel.Success,
                            Message = $"CCD{ccdSeries.CcdIndex} · Core #{worstCore.DisplayCoreId}  FMax 实际 {requestedActual} MHz（SMU 上限 {requestedCeiling} MHz） → {point.ClockMHz:0} MHz @ {point.Voltage:0.000} V  ({point.Temperature:0.0} °C, {point.PackagePower:0.0} W)"
                        });
                    }

                    CoreVoltageSample? maxCore = frequencyCores.MaxVoltageCore;
                    if (maxCore is not null)
                    {
                        log(new LogEntry
                        {
                            Level = LogLevel.Info,
                            Message = $"{prefix}最高电压核心：Core #{maxCore.DisplayCoreId} · CCD{maxCore.CcdIndex} · {maxCore.Voltage:0.000} V @ {maxCore.ClockMHz:0} MHz。"
                        });
                    }
                }

                if (coreSummaries.Count == 0)
                {
                    log(new LogEntry { Level = LogLevel.Warning, Message = $"FMax 实际 {requestedActual} MHz（SMU 上限 {requestedCeiling} MHz）：没有拿到有效的核心频率/电压样本。" });
                }
                else if (!anyPoint)
                {
                    log(new LogEntry { Level = LogLevel.Warning, Message = $"FMax 实际 {requestedActual} MHz（SMU 上限 {requestedCeiling} MHz）：核心数据存在，但无法映射到所选 CCD。" });
                }

                if (tctl > 0)
                {
                    log(new LogEntry { Level = LogLevel.Debug, Message = $"封装温度峰值 {tctl:0.0} °C。" });
                }

                progress(new SweepProgress
                {
                    StepIndex = step + 1,
                    StepCount = frequencies.Count,
                    Frequency = requestedActual,
                    FrequencyCeiling = (int)requestedCeiling,
                    Stage = "已完成",
                    Fraction = (step + 1) / (double)frequencies.Count,
                    Elapsed = stopwatch.Elapsed
                });
            }

            result.Finished = DateTime.Now;
            log(new LogEntry { Level = LogLevel.Success, Message = $"{prefix}测试完成，用时 {(DateTime.Now - started).TotalSeconds:0} 秒。" });
            return result;
        }
        finally
        {
            load.Stop();
            result.RestoreSucceeded = RestoreAfterRun(smu, cpu, log);
        }
    }

    /// <summary>
    /// Restores the FMax recorded by <see cref="ISmuController"/> before the
    /// first write of this run. Never throws: it runs inside finally blocks.
    /// </summary>
    private static bool RestoreAfterRun(ISmuController smu, CpuDescriptor cpu, Action<LogEntry> log)
    {
        try
        {
            uint? target = smu.RestoreTarget;
            if (target is null)
            {
                log(new LogEntry { Level = LogLevel.Info, Message = "本次测试未改变 FMax，无需恢复。" });
                return true;
            }

            SmuWriteResult restore = smu.RestoreFMax();
            int originalActual = cpu.ToActualFMax(target.Value);
            log(new LogEntry
            {
                Level = restore.Success ? LogLevel.Success : LogLevel.Error,
                Message = restore.Success
                    ? $"已恢复原始 FMax：SMU 上限 {target} MHz（实际最高 {originalActual} MHz）。"
                    : $"恢复原始 FMax 失败：{restore.Message} 请立即重启系统。"
            });
            return restore.Success;
        }
        catch (Exception ex)
        {
            log(new LogEntry { Level = LogLevel.Error, Message = $"恢复原始 FMax 时发生异常：{ex.Message} 请立即重启系统。" });
            return false;
        }
    }

    /// <summary>
    /// Aborts a sweep when Tctl stays at or above the CPU's throttle limit for
    /// several consecutive readings. A single reading at the limit is normal
    /// sensor jitter; a sustained one means the CPU is thermally throttling
    /// and the V/F point is no longer meaningful.
    /// </summary>
    internal sealed class ThermalGuard(double limitC, string context)
    {
        public const int RequiredConsecutive = 3;
        private int _hits;

        public void Check(double tctl)
        {
            if (tctl <= 0)
            {
                return;
            }

            if (tctl < limitC)
            {
                _hits = 0;
                return;
            }

            if (++_hits >= RequiredConsecutive)
            {
                throw new InvalidOperationException(
                    $"Tctl 连续 {RequiredConsecutive} 次 ≥ {limitC:0} °C（当前 {tctl:0.0} °C），已中止{context}并准备恢复 FMax。");
            }
        }
    }

    /// <summary>
    /// Runs the same FMax sweep as the all-core test, but stresses exactly one
    /// physical core at a time. At every frequency step each selected core is
    /// loaded, warmed up and sampled separately, so the resulting per-core V/F
    /// points reflect single-core load rather than all-core load.
    /// </summary>
    public async Task<SweepRunResult> RunSingleCoreSweepAsync(
        ISmuController smu,
        ISensorService sensors,
        CpuTopology topology,
        CpuDescriptor cpu,
        SweepSettings settings,
        Action<LogEntry> log,
        Action<SweepProgress> progress,
        Action<FrequencyCoreVoltages> coreVoltagesReady,
        CancellationToken cancellationToken,
        double eclkRatio = 1.0)
    {
        DateTime started = DateTime.Now;
        Stopwatch stopwatch = Stopwatch.StartNew();
        ThermalGuard thermal = new(cpu.AbortTemperatureC, "单核测试");
        List<int> frequencies = settings.BuildFrequencies().ToList();
        List<PhysicalCoreRef> cores = topology.GetPhysicalCores(settings.SelectedCcds).ToList();
        SweepRunResult result = SweepRunResult.Create(cpu, settings, new List<SweepSeries>(), started);

        using LoadGenerator load = new();
        bool vddcrSourceLogged = false;
        bool vddcrFallbackWarned = false;

        try
        {
            if (frequencies.Count == 0)
            {
                throw new InvalidOperationException("没有可测试的频率档位。");
            }

            if (cores.Count == 0)
            {
                throw new InvalidOperationException("所选 CCD 没有可测试的物理核心。");
            }

            LogThermalPlan(log, cpu, string.Empty);
            int estimatedSeconds = settings.ApproximateSingleCoreDurationSeconds(cores.Count);
            string ceilingNote = CeilingNote(cpu);
            string profileName = LoadGenerator.DescribeProfile(LoadProfile.IntSerial);
            log(new LogEntry
            {
                Level = LogLevel.Info,
                Message = $"每核单独测试计划：{frequencies.Count} 个频率档位（{settings.StartFMax}→{settings.EndFMax} MHz），每个档位依次测试 {cores.Count} 个物理核心，每核 {settings.WarmupSeconds}s 预热 / {settings.SampleSeconds}s 采样{ceilingNote}；预计约 {FormatDuration(estimatedSeconds)}。"
            });
            log(new LogEntry
            {
                Level = LogLevel.Info,
                Message = $"负载模式：每次只对一个物理核心施加 {profileName} 负载（该核心的全部 SMT 线程，通常为 2 个），让物理核心完整满载；同一档位内所有核心使用同一个 SMU FMax 上限，档位间按扫描范围逐级改变。"
            });

            for (int step = 0; step < frequencies.Count; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int requestedActual = frequencies[step];
                uint requestedCeiling = cpu.ToCeilingFMax(requestedActual);
                double stepBase = step / (double)frequencies.Count;

                progress(new SweepProgress
                {
                    StepIndex = step + 1,
                    StepCount = frequencies.Count,
                    Frequency = requestedActual,
                    FrequencyCeiling = (int)requestedCeiling,
                    Stage = "设置频率",
                    Fraction = stepBase,
                    Elapsed = stopwatch.Elapsed
                });

                log(new LogEntry
                {
                    Level = LogLevel.Info,
                    Message = $"单核档位 {step + 1}/{frequencies.Count}：实际最高 {requestedActual} MHz（SMU 上限 {requestedCeiling} MHz），开始逐核测试。"
                });

                (uint effectiveCeiling, int effectiveActual) = ApplyFMaxStep(smu, cpu, requestedActual, requestedCeiling, log);


                List<CoreVoltageSample> stepCores = new();
                Dictionary<string, int> stepSources = new();
                List<double> stepPowers = new();
                List<double> stepTctls = new();
                List<double> stepBusSpeeds = new();

                for (int coreIndex = 0; coreIndex < cores.Count; coreIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    PhysicalCoreRef core = cores[coreIndex];
                    string coreName = $"CCD{core.CcdIndex} Core #{core.DisplayCoreId}";
                    List<int> coreCpus = (core.LogicalProcessors ?? Array.Empty<int>())
                        .Where(cpu => cpu >= 0)
                        .Distinct()
                        .OrderBy(cpu => cpu)
                        .ToList();
                    if (coreCpus.Count == 0 && core.LogicalProcessor >= 0)
                    {
                        coreCpus.Add(core.LogicalProcessor);
                    }

                    string cpuText = coreCpus.Count > 0
                        ? string.Join(" + ", coreCpus.Select(cpu => $"CPU{cpu}"))
                        : "无可用逻辑处理器";
                    double coreBase = (step + (coreIndex / (double)cores.Count)) / frequencies.Count;

                    progress(new SweepProgress
                    {
                        StepIndex = step + 1,
                        StepCount = frequencies.Count,
                        Frequency = requestedActual,
                        FrequencyCeiling = (int)requestedCeiling,
                        Stage = $"准备 {coreName}",
                        Fraction = coreBase,
                        Elapsed = stopwatch.Elapsed
                    });

                    log(new LogEntry
                    {
                        Level = LogLevel.Info,
                        Message = $"逐核单核：档位 {requestedActual} MHz → {coreName}（{cpuText}，{coreCpus.Count} 个 SMT 线程）。"
                    });

                    try
                    {
                        foreach (string warning in load.StartSingleCore(core, LoadProfile.IntSerial))
                        {
                            log(new LogEntry { Level = LogLevel.Warning, Message = warning });
                        }

                        await Task.Delay(350, cancellationToken).ConfigureAwait(false);
                        int expectedThreads = Math.Max(1, coreCpus.Count);
                        if (load.ActiveThreads < expectedThreads)
                        {
                            throw new InvalidOperationException(
                                $"{coreName} 的单核 {profileName} 负载线程未能全部启动（{load.ActiveThreads}/{expectedThreads}）。");
                        }

                        if (!string.IsNullOrWhiteSpace(load.LastError))
                        {
                            log(new LogEntry { Level = LogLevel.Warning, Message = load.LastError });
                        }

                        string observedText = load.ObservedProcessors.Count > 0
                            ? string.Join(" + ", load.ObservedProcessors.Select(cpu => $"CPU{cpu}"))
                            : "未知";
                        log(new LogEntry
                        {
                            Level = LogLevel.Info,
                            Message = $"{coreName} 单核 {profileName} 负载已启动（{load.ActiveThreads} 个线程，实际运行于 {observedText}）；开始预热。"
                        });

                        int warmStep = step;
                        int warmCore = coreIndex;
                        await WarmupAsync(
                                settings.WarmupSeconds,
                                $"预热 · 单核 · CCD{core.CcdIndex} Core #{core.DisplayCoreId}",
                                w => (warmStep + ((warmCore + 0.05 + (0.10 * w)) / cores.Count)) / frequencies.Count,
                                step,
                                frequencies.Count,
                                requestedActual,
                                (int)requestedCeiling,
                                sensors,
                                thermal,
                                stopwatch,
                                progress,
                                cancellationToken)
                            .ConfigureAwait(false);

                        List<double> clockValues = new();
                        // Prefer CPU VDDCR_VDD whenever the current core got valid
                        // PM-table samples, falling back to Core VID only for this
                        // core so a temporary PCI lock miss never sticks for the
                        // rest of the sweep.
                        Dictionary<string, List<double>> vddcrBySource = new();
                        Dictionary<string, List<double>> vidBySource = new();
                        List<double> temperatureValues = new();
                        List<double> packagePowers = new();
                        List<double> tctlValues = new();
                        SensorSnapshot? lastSnapshot = null;
                        Stopwatch sampleWatch = Stopwatch.StartNew();

                        while (sampleWatch.Elapsed.TotalSeconds < settings.SampleSeconds)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            SensorSnapshot snapshot = sensors.Sample();
                            lastSnapshot = snapshot;
                            if (snapshot.HasData)
                            {
                                SensorCoreSample? target = FindTargetCore(snapshot, core);
                                if (target is not null)
                                {
                                    if (SensorValueSanity.IsPlausibleClock(target.EffectiveClock))
                                    {
                                        clockValues.Add(target.EffectiveClock);
                                    }

                                    double vddcr = SensorValueSanity.NormalizeVoltage(snapshot.VddcrVdd);
                                    if (SensorValueSanity.IsPlausibleVoltage(vddcr))
                                    {
                                        if (!vddcrBySource.TryGetValue(snapshot.VddcrVddSource, out List<double>? vddcrValues))
                                        {
                                            vddcrValues = new List<double>();
                                            vddcrBySource[snapshot.VddcrVddSource] = vddcrValues;
                                        }

                                        vddcrValues.Add(vddcr);
                                    }

                                    double vid = SensorValueSanity.NormalizeVoltage(target.Vid);
                                    if (SensorValueSanity.IsPlausibleVoltage(vid))
                                    {
                                        if (!vidBySource.TryGetValue(snapshot.VoltageSource, out List<double>? vidValues))
                                        {
                                            vidValues = new List<double>();
                                            vidBySource[snapshot.VoltageSource] = vidValues;
                                        }

                                        vidValues.Add(vid);
                                    }

                                    if (target.Temperature > 0)
                                    {
                                        temperatureValues.Add(target.Temperature);
                                    }
                                }

                                if (snapshot.PackagePower > 0)
                                {
                                    packagePowers.Add(snapshot.PackagePower);
                                }

                                if (snapshot.Tctl > 0)
                                {
                                    tctlValues.Add(snapshot.Tctl);
                                }

                                if (SensorValueSanity.IsPlausibleClock(snapshot.BusSpeedMHz))
                                {
                                    stepBusSpeeds.Add(snapshot.BusSpeedMHz);
                                    result.BusSpeedSamples.Add(snapshot.BusSpeedMHz);
                                }

                                thermal.Check(snapshot.Tctl);
                            }

                            double sampleFraction = sampleWatch.Elapsed.TotalSeconds
                                / Math.Max(1, settings.SampleSeconds);
                            string stage = snapshot.Tctl > 0
                                ? $"采样 · 单核 · {coreName} · {snapshot.Tctl:0} °C"
                                : $"采样 · 单核 · {coreName}";
                            progress(new SweepProgress
                            {
                                StepIndex = step + 1,
                                StepCount = frequencies.Count,
                                Frequency = requestedActual,
                                FrequencyCeiling = (int)requestedCeiling,
                                Stage = stage,
                                Fraction = (step + ((coreIndex + 0.15 + (0.80 * Math.Clamp(sampleFraction, 0, 1))) / cores.Count))
                                    / frequencies.Count,
                                Elapsed = stopwatch.Elapsed
                            });

                            int remaining = (int)((settings.SampleSeconds - sampleWatch.Elapsed.TotalSeconds) * 1000);
                            if (remaining <= 0)
                            {
                                break;
                            }

                            await Task.Delay(Math.Clamp(remaining, 50, 250), cancellationToken).ConfigureAwait(false);
                        }

                        bool usedVddcr = vddcrBySource.Count > 0;
                        if (usedVddcr && !vddcrSourceLogged)
                        {
                            vddcrSourceLogged = true;
                            log(new LogEntry
                            {
                                Level = LogLevel.Info,
                                Message = "每核单独测试电压源：CPU VDDCR_VDD（SMU PM table SVI3 遥测）。"
                            });
                        }
                        else if (!usedVddcr && vidBySource.Count > 0 && !vddcrFallbackWarned)
                        {
                            vddcrFallbackWarned = true;
                            log(new LogEntry
                            {
                                Level = LogLevel.Warning,
                                Message = "每核单独测试未读到 CPU VDDCR_VDD，当前核心回退到 Core VID；读数可能偏低，请用 HWiNFO 对照。"
                            });
                        }

                        Dictionary<string, List<double>> voltagesBySource = usedVddcr ? vddcrBySource : vidBySource;

                        Dictionary<string, int> sourceCounts = voltagesBySource
                            .ToDictionary(pair => pair.Key, pair => pair.Value.Count);
                        string? coreVoltageSource = ChooseVoltageSource(sourceCounts);
                        List<double> voltageValues = coreVoltageSource is not null
                            ? voltagesBySource[coreVoltageSource]
                            : new List<double>();
                        if (sourceCounts.Count > 1 && coreVoltageSource is not null)
                        {
                            log(new LogEntry
                            {
                                Level = LogLevel.Warning,
                                Message = $"{coreName}：采样期间电压源发生切换（{FormatSourceCounts(sourceCounts)}），只使用“{coreVoltageSource}”的样本。"
                            });
                        }

                        if (clockValues.Count == 0 || voltageValues.Count == 0)
                        {
                            log(new LogEntry
                            {
                                Level = LogLevel.Warning,
                                Message = $"{coreName}：没有拿到有效的单核频率/电压样本，已跳过该核心。"
                            });
                        }
                        else
                        {
                            double clock = Median(clockValues);
                            // Mean VDDCR_VDD over the window, matching the all-core path.
                            double voltage = voltageValues.Average();
                            double temperature = Median(temperatureValues);
                            if (!SensorValueSanity.IsPlausibleClock(clock)
                                || !SensorValueSanity.IsPlausibleVoltage(voltage))
                            {
                                log(new LogEntry
                                {
                                    Level = LogLevel.Warning,
                                    Message = $"{coreName}：样本通过合理性检查失败，已跳过该核心。"
                                });
                            }
                            else
                            {
                                CoreVoltageSample sample = new()
                                {
                                    CoreId = core.DisplayCoreId + 1,
                                    CcdIndex = core.CcdIndex,
                                    LogicalProcessor = core.LogicalProcessor,
                                    ClockMHz = Math.Round(clock, 1),
                                    Voltage = Math.Round(voltage, 4),
                                    Temperature = Math.Round(temperature, 1),
                                    SampleCount = Math.Min(clockValues.Count, voltageValues.Count)
                                };
                                stepCores.Add(sample);
                                stepSources[coreVoltageSource!] = stepSources.GetValueOrDefault(coreVoltageSource!) + 1;
                                stepPowers.AddRange(packagePowers);
                                stepTctls.AddRange(tctlValues);

                                log(new LogEntry
                                {
                                    Level = LogLevel.Success,
                                    Message = $"档位 {requestedActual} MHz · {coreName} 单核 → {sample.ClockMHz:0} MHz @ {sample.Voltage:0.000} V  ({sample.Temperature:0.0} °C)"
                                });

                                int referenceFMax = effectiveActual > 0 ? effectiveActual : requestedActual;
                                double normalizedRatio = NormalizeEclkRatio(eclkRatio);
                                double expectedClock = ExpectedClockMHz(referenceFMax, normalizedRatio);
                                string targetLabel = Math.Abs(normalizedRatio - 1.0) >= 0.002
                                    ? $"预期 {expectedClock:0} MHz（档位 {requestedActual} MHz × {normalizedRatio:0.00000}）"
                                    : $"档位 {requestedActual} MHz";
                                if (IsSingleCoreUnderclock(sample.ClockMHz, referenceFMax, normalizedRatio))
                                {
                                    SensorCoreSample? top = lastSnapshot?.Cores
                                        .Where(c => SensorValueSanity.IsPlausibleClock(c.EffectiveClock))
                                        .OrderByDescending(c => c.EffectiveClock)
                                        .FirstOrDefault();
                                    string topText = top is null
                                        ? string.Empty
                                        : $" 当前有效频率最高的是 CCD{top.CcdIndex} Core #{top.DisplayCoreId}（{top.EffectiveClock:0} MHz）。";
                                    log(new LogEntry
                                    {
                                        Level = LogLevel.Warning,
                                        Message = $"{coreName} 实测有效频率 {sample.ClockMHz:0} MHz 明显低于{targetLabel}。{topText}若确认该核心已满载，请检查核心到 LHM 传感器的映射或负载线程绑定。"
                                    });
                                }
                                else if (IsSingleCoreOvershoot(sample.ClockMHz, referenceFMax, normalizedRatio))
                                {
                                    log(new LogEntry
                                    {
                                        Level = LogLevel.Warning,
                                        Message = $"{coreName} 实测有效频率 {sample.ClockMHz:0} MHz 明显高于{targetLabel}，SMU FMax 可能未生效；请检查回读值和 BIOS 的 PBO/FMax 设置。"
                                    });
                                }
                            }
                        }
                    }
                    finally
                    {
                        load.Stop();
                    }

                    progress(new SweepProgress
                    {
                        StepIndex = step + 1,
                        StepCount = frequencies.Count,
                        Frequency = requestedActual,
                        FrequencyCeiling = (int)requestedCeiling,
                        Stage = $"已完成 {coreName}",
                        Fraction = (step + ((coreIndex + 1) / (double)cores.Count)) / frequencies.Count,
                        Elapsed = stopwatch.Elapsed
                    });

                    if (coreIndex < cores.Count - 1)
                    {
                        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (stepCores.Count > 0)
                {
                    FrequencyCoreVoltages row = new()
                    {
                        RequestedFMax = requestedActual,
                        EffectiveFMax = effectiveActual,
                        RequestedFMaxCeiling = (int)requestedCeiling,
                        EffectiveFMaxCeiling = (int)effectiveCeiling,
                        PackagePower = stepPowers.Count > 0 ? Math.Round(stepPowers.Average(), 1) : 0,
                        Tctl = stepTctls.Count > 0 ? Math.Round(stepTctls.Max(), 1) : 0,
                        BusSpeedMHz = stepBusSpeeds.Count > 0 ? Math.Round(Median(stepBusSpeeds), 3) : 0,
                        VoltageSource = ChooseVoltageSource(stepSources),
                        Cores = stepCores
                    };
                    if (stepSources.Count > 1)
                    {
                        log(new LogEntry
                        {
                            Level = LogLevel.Warning,
                            Message = $"档位 {requestedActual} MHz：各核心使用的电压源不一致（{FormatSourceCounts(stepSources)}），核心之间的电压不能直接比较。"
                        });
                    }
                    result.CoreVoltages.Add(row);
                    coreVoltagesReady(row);

                    CoreVoltageSample? maxCore = row.MaxVoltageCore;
                    log(new LogEntry
                    {
                        Level = LogLevel.Success,
                        Message = maxCore is not null
                            ? $"档位 {requestedActual} MHz 单核完成：{stepCores.Count}/{cores.Count} 个核心有数据，最高 CCD{maxCore.CcdIndex} Core #{maxCore.DisplayCoreId} {maxCore.Voltage:0.000} V。"
                            : $"档位 {requestedActual} MHz 单核完成：{stepCores.Count}/{cores.Count} 个核心有数据。"
                    });
                }
                else
                {
                    log(new LogEntry
                    {
                        Level = LogLevel.Warning,
                        Message = $"档位 {requestedActual} MHz：所有核心都没有有效数据，已跳过该档位。"
                    });
                }

                progress(new SweepProgress
                {
                    StepIndex = step + 1,
                    StepCount = frequencies.Count,
                    Frequency = requestedActual,
                    FrequencyCeiling = (int)requestedCeiling,
                    Stage = "档位完成",
                    Fraction = (step + 1) / (double)frequencies.Count,
                    Elapsed = stopwatch.Elapsed
                });
            }

            result.Finished = DateTime.Now;
            log(new LogEntry
            {
                Level = LogLevel.Success,
                Message = $"每核单独测试完成：{result.CoreVoltages.Count}/{frequencies.Count} 个档位、{result.CoreVoltages.Sum(f => f.Cores.Count)} 个核心样本，用时 {FormatDuration((int)(DateTime.Now - started).TotalSeconds)}。"
            });
            return result;
        }
        finally
        {
            load.Stop();
            result.RestoreSucceeded = RestoreAfterRun(smu, cpu, log);
        }
    }

    /// <summary>
    /// Scheme A constant-frequency V-T experiment:
    /// locks a single FMax setpoint, heats the die and cooler with heavy
    /// vector load (AVX-512 / AVX2 FMA), switches live back to pure 128-bit
    /// SSE2 without releasing C0, waits briefly for current/Vdroop settle,
    /// then records the cooldown voltage trajectory at constant SSE2 clock.
    /// </summary>
    public async Task<ThermalExperimentResult> RunThermalExperimentAsync(
        ISmuController smu,
        ISensorService sensors,
        CpuTopology topology,
        CpuDescriptor cpu,
        ThermalExperimentSettings settings,
        Action<LogEntry> log,
        Action<SweepProgress> progress,
        Action<ThermalExperimentSample> sampleReady,
        CancellationToken cancellationToken,
        double eclkRatio = 1.0,
        Action<ThermalExperimentSample>? heatSampleReady = null)
    {
        DateTime started = DateTime.Now;
        Stopwatch stopwatch = Stopwatch.StartNew();
        const string prefix = "温度实验 ";
        ThermalGuard thermal = new(cpu.AbortTemperatureC, "温度 V-T 实验");
        uint requestedCeiling = cpu.ToCeilingFMax(settings.TargetFMax);
        string heavyName = LoadGenerator.HeavyProfileName;

        using LoadGenerator load = new();
        uint effectiveCeiling = requestedCeiling;
        int effectiveActual = settings.TargetFMax;
        ThermalExperimentResult? result = null;

        try
        {
            double effectiveTargetTemp = Math.Min(settings.TargetHeatTempC, cpu.TjMaxC - 3.0);
            LoadProfile sampleProfile = settings.SampleProfile;
            string sampleName = LoadGenerator.DescribeProfile(sampleProfile);
            bool isHeavyDirect = sampleProfile is LoadProfile.Avx2Heavy or LoadProfile.Avx512Heavy;
            bool isGameColdRamp = sampleProfile == LoadProfile.Avx2Game;
            int intervalMs = Math.Clamp(settings.SampleIntervalMilliseconds, 100, 1000);

            LogThermalPlan(log, cpu, prefix);
            if (isHeavyDirect)
            {
                int rampSeconds = Math.Max(15, settings.HeatSeconds);
                log(new LogEntry
                {
                    Level = LogLevel.Info,
                    Message = $"{prefix}定频目标：实际 {settings.TargetFMax} MHz{CeilingNote(cpu)}；直跑 {sampleName} 连续升温并全程记录频率/电压（最长 {rampSeconds} s，上限 {effectiveTargetTemp:0.0} °C）。"
                });
            }
            else if (isGameColdRamp)
            {
                log(new LogEntry
                {
                    Level = LogLevel.Info,
                    Message = $"{prefix}定频目标：实际 {settings.TargetFMax} MHz{CeilingNote(cpu)}；{sampleName} 低温摸底 6 s → {heavyName} PI 恒温蓄热 {settings.HeatSeconds} s（目标 {effectiveTargetTemp:0.0} °C）→ 切回 {sampleName} 降温采样 {settings.CooldownSeconds} s。"
                });
            }
            else
            {
                log(new LogEntry
                {
                    Level = LogLevel.Info,
                    Message = $"{prefix}定频目标：实际 {settings.TargetFMax} MHz{CeilingNote(cpu)}；恒温蓄热 {settings.HeatSeconds} s（目标 {effectiveTargetTemp:0.0} °C · {heavyName} PI 占空比）→ 切回纯 128-bit SSE2 稳态等待 ≥{settings.SettleMilliseconds} ms（含锁频门控）→ 降温采样 {settings.CooldownSeconds} s。"
                });
            }

            progress(new SweepProgress
            {
                StepIndex = 1,
                StepCount = isHeavyDirect ? 1 : 2,
                Frequency = settings.TargetFMax,
                FrequencyCeiling = (int)requestedCeiling,
                Stage = "锁定目标 FMax",
                Fraction = 0.02,
                Elapsed = stopwatch.Elapsed
            });

            (effectiveCeiling, effectiveActual) = ApplyFMaxStep(smu, cpu, settings.TargetFMax, requestedCeiling, log);

            result = new ThermalExperimentResult
            {
                CpuName = cpu.Name,
                TargetFMax = settings.TargetFMax,
                TargetFMaxCeiling = (int)requestedCeiling,
                EffectiveFMax = effectiveActual,
                EffectiveFMaxCeiling = (int)effectiveCeiling,
                HeavyProfileName = heavyName,
                SampleProfile = sampleProfile,
                SampleProfileName = sampleName,
                Settings = settings,
                Started = started,
                HoldTargetTempC = effectiveTargetTemp,
                EclkRatio = Math.Abs(NormalizeEclkRatio(eclkRatio) - 1.0) >= 0.002
                    ? NormalizeEclkRatio(eclkRatio)
                    : null
            };

            LoadProfile initialProfile = isHeavyDirect ? sampleProfile
                : isGameColdRamp ? LoadProfile.Avx2Game
                : LoadProfile.HeavyHeat;
            foreach (string warning in load.Start(topology, settings.SelectedCcds, initialProfile))
            {
                log(new LogEntry { Level = LogLevel.Warning, Message = warning });
            }

            await Task.Delay(350, cancellationToken).ConfigureAwait(false);
            if (load.ActiveThreads <= 0)
            {
                throw new InvalidOperationException("温度实验负载线程未能启动，已中止。");
            }

            // Flush LibreHardwareMonitor's APERF/MPERF delta window so the first recorded
            // sample reflects the loaded instruction set instead of an idle ghost frame.
            thermal.Check(sensors.Sample().Tctl);
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);

            Dictionary<string, int> sourceCounts = new(StringComparer.Ordinal);
            void RecordSample(ThermalExperimentSample sample)
            {
                sourceCounts[sample.VoltageSource] = sourceCounts.GetValueOrDefault(sample.VoltageSource) + 1;
                result.Samples.Add(sample);
                sampleReady(sample);
            }

            if (isHeavyDirect)
            {
                int rampSeconds = Math.Max(15, settings.HeatSeconds);
                double rampStopTemp = Math.Min(effectiveTargetTemp + 2.0, cpu.TjMaxC - 1.5);
                log(new LogEntry
                {
                    Level = LogLevel.Info,
                    Message = $"重负载温度扫频开始：已启动 {load.ActiveThreads} 个 {sampleName} 线程（CCD {string.Join(", ", settings.SelectedCcds.OrderBy(i => i))}，升温上限 {rampStopTemp:0.0} °C）。"
                });

                Stopwatch rampWatch = Stopwatch.StartNew();
                while (rampWatch.Elapsed.TotalSeconds < rampSeconds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SensorSnapshot snapshot = sensors.Sample();
                    if (snapshot.Tctl > 0)
                    {
                        result.HeatPeakTctl = Math.Max(result.HeatPeakTctl, snapshot.Tctl);
                    }

                    if (snapshot.PackagePower > 0)
                    {
                        result.HeatPeakPower = Math.Max(result.HeatPeakPower, snapshot.PackagePower);
                    }

                    thermal.Check(snapshot.Tctl);

                    double nowSeconds = rampWatch.Elapsed.TotalSeconds;
                    if (TryBuildThermalSample(snapshot, settings, nowSeconds) is ThermalExperimentSample sample)
                    {
                        RecordSample(sample);
                    }

                    double rampFraction = Math.Clamp(nowSeconds / Math.Max(1, rampSeconds), 0, 1);
                    ThermalExperimentSample? latest = result.Samples.Count > 0 ? result.Samples[^1] : null;
                    progress(new SweepProgress
                    {
                        StepIndex = 1,
                        StepCount = 1,
                        Frequency = settings.TargetFMax,
                        FrequencyCeiling = (int)requestedCeiling,
                        Stage = latest is not null
                            ? $"{sampleName} · {latest.Tctl:0.0} °C · {latest.MeanEffectiveClockMHz:0} MHz · {latest.MeanCoreVoltage:0.000} V"
                            : $"{sampleName} · {snapshot.Tctl:0.0} °C",
                        Fraction = 0.04 + (0.96 * rampFraction),
                        Elapsed = stopwatch.Elapsed
                    });

                    if (nowSeconds >= 3.0 && snapshot.Tctl >= rampStopTemp)
                    {
                        result.HeatEndedEarlyByThermalHeadroom = snapshot.Tctl >= cpu.TjMaxC - 2.0;
                        log(new LogEntry
                        {
                            Level = LogLevel.Info,
                            Message = $"已达到设定温度上限（{snapshot.Tctl:0.0} °C / {rampStopTemp:0.0} °C），结束 {sampleName} 升温采集。"
                        });
                        break;
                    }

                    int remainingMs = (int)((rampSeconds - rampWatch.Elapsed.TotalSeconds) * 1000);
                    if (remainingMs <= 0)
                    {
                        break;
                    }

                    await Task.Delay(Math.Clamp(remainingMs, 50, intervalMs), cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                if (isGameColdRamp)
                {
                    const int ColdRampSeconds = 6;
                    log(new LogEntry
                    {
                        Level = LogLevel.Info,
                        Message = $"低温摸底开始：已启动 {load.ActiveThreads} 个 {sampleName} 线程（CCD {string.Join(", ", settings.SelectedCcds.OrderBy(i => i))}，采集 {ColdRampSeconds} s 低温基线）。"
                    });
                    Stopwatch coldWatch = Stopwatch.StartNew();
                    while (coldWatch.Elapsed.TotalSeconds < ColdRampSeconds)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        SensorSnapshot snapshot = sensors.Sample();
                        thermal.Check(snapshot.Tctl);
                        double nowSeconds = coldWatch.Elapsed.TotalSeconds;
                        if (TryBuildThermalSample(snapshot, settings, nowSeconds) is ThermalExperimentSample coldSample)
                        {
                            RecordSample(coldSample);
                        }

                        double coldFraction = Math.Clamp(nowSeconds / ColdRampSeconds, 0, 1);
                        ThermalExperimentSample? latest = result.Samples.Count > 0 ? result.Samples[^1] : null;
                        progress(new SweepProgress
                        {
                            StepIndex = 1,
                            StepCount = 2,
                            Frequency = settings.TargetFMax,
                            FrequencyCeiling = (int)requestedCeiling,
                            Stage = latest is not null
                                ? $"低温摸底 ({sampleName}) · {latest.Tctl:0.0} °C · {latest.MeanEffectiveClockMHz:0} MHz"
                                : $"低温摸底 ({sampleName})",
                            Fraction = 0.04 + (0.12 * coldFraction),
                            Elapsed = stopwatch.Elapsed
                        });

                        int remainColdMs = (int)((ColdRampSeconds - coldWatch.Elapsed.TotalSeconds) * 1000);
                        if (remainColdMs <= 0)
                        {
                            break;
                        }

                        await Task.Delay(Math.Clamp(remainColdMs, 50, intervalMs), cancellationToken).ConfigureAwait(false);
                    }

                    load.SetProfile(LoadProfile.HeavyHeat);
                }

                log(new LogEntry
                {
                    Level = LogLevel.Info,
                    Message = $"恒温蓄热开始：{(isGameColdRamp ? "已切至" : "已启动")} {load.ActiveThreads} 个 {heavyName} 线程（CCD {string.Join(", ", settings.SelectedCcds.OrderBy(i => i))}，目标 {effectiveTargetTemp:0.0} °C）。"
                });

                double heatDuty = 1.0;
                double integralError = 0.0;
                double lastControlSeconds = 0.0;
                double heatProgressBase = isGameColdRamp ? 0.16 : 0.04;
                double heatProgressSpan = isGameColdRamp ? 0.30 : 0.41;
                Stopwatch heatWatch = Stopwatch.StartNew();
                while (heatWatch.Elapsed.TotalSeconds < settings.HeatSeconds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SensorSnapshot snapshot = sensors.Sample();
                    if (snapshot.Tctl > 0)
                    {
                        result.HeatPeakTctl = Math.Max(result.HeatPeakTctl, snapshot.Tctl);
                    }

                    if (snapshot.PackagePower > 0)
                    {
                        result.HeatPeakPower = Math.Max(result.HeatPeakPower, snapshot.PackagePower);
                    }

                    thermal.Check(snapshot.Tctl);

                    double nowSeconds = heatWatch.Elapsed.TotalSeconds;
                    double dtSeconds = Math.Max(0.05, nowSeconds - lastControlSeconds);
                    lastControlSeconds = nowSeconds;
                    heatDuty = ComputeHeatDutyStep(snapshot.Tctl, effectiveTargetTemp, heatDuty, ref integralError, dtSeconds);
                    load.SetHeatDuty(heatDuty);

                    if (TryBuildThermalSample(snapshot, settings, nowSeconds) is ThermalExperimentSample heatSample)
                    {
                        result.HeatSamples.Add(heatSample);
                        heatSampleReady?.Invoke(heatSample);
                    }

                    double heatFraction = Math.Clamp(nowSeconds / Math.Max(1, settings.HeatSeconds), 0, 1);
                    progress(new SweepProgress
                    {
                        StepIndex = 1,
                        StepCount = 2,
                        Frequency = settings.TargetFMax,
                        FrequencyCeiling = (int)requestedCeiling,
                        Stage = snapshot.Tctl > 0
                            ? $"恒温蓄热 ({heavyName} {heatDuty * 100:0}% · 目标 {effectiveTargetTemp:0.0}°C) · {snapshot.Tctl:0.0} °C · {snapshot.PackagePower:0} W"
                            : $"恒温蓄热 ({heavyName} {heatDuty * 100:0}%)",
                        Fraction = heatProgressBase + (heatProgressSpan * heatFraction),
                        Elapsed = stopwatch.Elapsed
                    });

                    if (nowSeconds >= 3.0 && snapshot.Tctl >= cpu.TjMaxC - 1.5)
                    {
                        result.HeatEndedEarlyByThermalHeadroom = true;
                        log(new LogEntry
                        {
                            Level = LogLevel.Info,
                            Message = $"蓄热已接近 Tjmax（{snapshot.Tctl:0.0} °C / {cpu.TjMaxC:0} °C），提前进入 {sampleName} 降温采样阶段。"
                        });
                        break;
                    }

                    int remainingMs = (int)((settings.HeatSeconds - heatWatch.Elapsed.TotalSeconds) * 1000);
                    if (remainingMs <= 0)
                    {
                        break;
                    }

                    await Task.Delay(Math.Clamp(remainingMs, 50, 200), cancellationToken).ConfigureAwait(false);
                }

                List<ThermalExperimentSample> holdSamples = result.HeatSamples
                    .Where(s => s.ElapsedSeconds >= 1.5
                                && Math.Abs(s.Tctl - effectiveTargetTemp) <= 2.5
                                && SensorValueSanity.IsPlausibleVoltage(s.MeanCoreVoltage))
                    .ToList();
                if (holdSamples.Count > 0)
                {
                    result.HoldSampleCount = holdSamples.Count;
                    result.HoldMeanTempC = holdSamples.Average(s => s.Tctl);
                    result.HoldMeanClockMHz = holdSamples.Average(s => s.MeanEffectiveClockMHz);
                    result.HoldMeanVoltageV = holdSamples.Average(s => s.MeanCoreVoltage);
                    result.HoldMeanPowerW = holdSamples.Average(s => s.PackagePower);
                }

                if (result.HeatSamples.Count >= 2)
                {
                    double heatMinT = result.HeatSamples.Min(s => s.Tctl);
                    double heatMaxT = result.HeatSamples.Max(s => s.Tctl);
                    double heatMedianClock = Median(result.HeatSamples.Select(s => s.MeanEffectiveClockMHz));
                    ThermalLinearFit heatFit = ThermalExperimentResult.ComputeLinearFit(
                        result.HeatSamples.Select(s => (s.Tctl, s.MeanCoreVoltage)));
                    string slopeNote = heatMaxT - heatMinT >= 3.0 && heatFit.PointCount >= 2
                        ? $"，蓄热 V-T 斜率 {heatFit.SlopeMvPer10C:+0.0;-0.0;0.0} mV / 10°C"
                        : string.Empty;
                    string holdNote = result.HoldSampleCount > 0
                        ? $"，恒温段（{result.HoldSampleCount} 样本）均值 {result.HoldMeanTempC:0.0} °C / {result.HoldMeanClockMHz:0.0} MHz / {result.HoldMeanVoltageV:0.0000} V / {result.HoldMeanPowerW:0.0} W"
                        : string.Empty;
                    log(new LogEntry
                    {
                        Level = LogLevel.Info,
                        Message = $"蓄热完成：峰值温度 {result.HeatPeakTctl:0.0} °C，峰值封装功耗 {result.HeatPeakPower:0.0} W（重负载频率中位 {heatMedianClock:0} MHz，Tctl {heatMinT:0.0}–{heatMaxT:0.0} °C{slopeNote}{holdNote}）。正在无缝切换回 {sampleName}…"
                    });
                }
                else
                {
                    log(new LogEntry
                    {
                        Level = LogLevel.Info,
                        Message = $"蓄热完成：峰值温度 {result.HeatPeakTctl:0.0} °C，峰值封装功耗 {result.HeatPeakPower:0.0} W。正在无缝切换回 {sampleName}…"
                    });
                }

                if (sampleProfile == LoadProfile.Sse2)
                {
                    load.SetHeatDuty(0.0);
                    double expectedClock = ExpectedClockMHz(settings.TargetFMax, eclkRatio);
                    double lockFloorMHz = expectedClock - 15.0;
                    int minSettleMs = Math.Max(0, settings.SettleMilliseconds);
                    int maxGateMs = Math.Max(minSettleMs, 1200);
                    progress(new SweepProgress
                    {
                        StepIndex = 2,
                        StepCount = 2,
                        Frequency = settings.TargetFMax,
                        FrequencyCeiling = (int)requestedCeiling,
                        Stage = $"切换纯 SSE2 · 锁频门控 (≥{lockFloorMHz:0} MHz)",
                        Fraction = 0.47,
                        Elapsed = stopwatch.Elapsed
                    });
                    Stopwatch settleWatch = Stopwatch.StartNew();
                    if (minSettleMs > 0)
                    {
                        await Task.Delay(Math.Min(minSettleMs, 150), cancellationToken).ConfigureAwait(false);
                    }

                    double gateClockMHz = 0;
                    bool gateLocked = false;
                    ThermalExperimentSample? acceptedGateSample = null;
                    while (settleWatch.ElapsedMilliseconds < maxGateMs)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        SensorSnapshot gateSnap = sensors.Sample();
                        thermal.Check(gateSnap.Tctl);
                        if (TryBuildThermalSample(gateSnap, settings, 0.0) is ThermalExperimentSample gateSample)
                        {
                            gateClockMHz = gateSample.MeanEffectiveClockMHz;
                            if (settleWatch.ElapsedMilliseconds >= minSettleMs && gateClockMHz >= lockFloorMHz)
                            {
                                acceptedGateSample = gateSample;
                                gateLocked = true;
                                break;
                            }
                        }

                        int gateDelayMs = settleWatch.ElapsedMilliseconds < minSettleMs
                            ? Math.Clamp((int)(minSettleMs - settleWatch.ElapsedMilliseconds), 20, 80)
                            : 20;
                        await Task.Delay(gateDelayMs, cancellationToken).ConfigureAwait(false);
                    }

                    log(new LogEntry
                    {
                        Level = gateLocked ? LogLevel.Info : LogLevel.Warning,
                        Message = gateLocked
                            ? $"SSE2 锁频门控通过：有效频率 {gateClockMHz:0.0} MHz（目标 {expectedClock:0.0} MHz，门限 ≥{lockFloorMHz:0.0} MHz，等待 {settleWatch.ElapsedMilliseconds} ms）。"
                            : $"SSE2 锁频门控超时（{maxGateMs} ms）：当前有效频率 {gateClockMHz:0.0} MHz < {lockFloorMHz:0.0} MHz，继续采样并由 ±10 MHz 过滤剔除掉频段。"
                    });

                    if (acceptedGateSample is not null)
                    {
                        RecordSample(acceptedGateSample);
                    }
                }
                else
                {
                    load.SetProfile(sampleProfile);
                    int settleMs = Math.Max(0, settings.SettleMilliseconds);
                    if (settleMs > 0)
                    {
                        progress(new SweepProgress
                        {
                            StepIndex = 2,
                            StepCount = 2,
                            Frequency = settings.TargetFMax,
                            FrequencyCeiling = (int)requestedCeiling,
                            Stage = $"切回 {sampleName} · 短暂稳态",
                            Fraction = 0.47,
                            Elapsed = stopwatch.Elapsed
                        });
                        Stopwatch settleWatch = Stopwatch.StartNew();
                        while (settleWatch.ElapsedMilliseconds < settleMs)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            thermal.Check(sensors.Sample().Tctl);
                            int remain = Math.Clamp((int)(settleMs - settleWatch.ElapsedMilliseconds), 50, 150);
                            await Task.Delay(remain, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }

                Stopwatch cooldownWatch = Stopwatch.StartNew();
                while (cooldownWatch.Elapsed.TotalSeconds < settings.CooldownSeconds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SensorSnapshot snapshot = sensors.Sample();
                    thermal.Check(snapshot.Tctl);

                    if (TryBuildThermalSample(snapshot, settings, cooldownWatch.Elapsed.TotalSeconds) is ThermalExperimentSample sample)
                    {
                        RecordSample(sample);
                    }

                    double coolFraction = Math.Clamp(cooldownWatch.Elapsed.TotalSeconds / Math.Max(1, settings.CooldownSeconds), 0, 1);
                    ThermalExperimentSample? latest = result.Samples.Count > 0 ? result.Samples[^1] : null;
                    progress(new SweepProgress
                    {
                        StepIndex = 2,
                        StepCount = 2,
                        Frequency = settings.TargetFMax,
                        FrequencyCeiling = (int)requestedCeiling,
                        Stage = latest is not null
                            ? $"{sampleName} 降温采样 · {latest.Tctl:0.0} °C · {latest.MeanEffectiveClockMHz:0} MHz · {latest.MeanCoreVoltage:0.000} V"
                            : $"{sampleName} 降温采样 · {snapshot.Tctl:0.0} °C",
                        Fraction = 0.50 + (0.50 * coolFraction),
                        Elapsed = stopwatch.Elapsed
                    });

                    int remainingMs = (int)((settings.CooldownSeconds - cooldownWatch.Elapsed.TotalSeconds) * 1000);
                    if (remainingMs <= 0)
                    {
                        break;
                    }

                    await Task.Delay(Math.Clamp(remainingMs, 50, intervalMs), cancellationToken).ConfigureAwait(false);
                }
            }

            result.VoltageSource = ChooseVoltageSource(sourceCounts);
            result.Finished = DateTime.Now;

            ThermalExperimentSummary summary = result.BuildSummary();
            if (summary.SampleCount > 0)
            {
                double deltaMv = (summary.HighTempMeanV - summary.LowTempMeanV) * 1000.0;
                log(new LogEntry
                {
                    Level = LogLevel.Success,
                    Message = $"温度实验完成（{sampleName}，{summary.SampleCount} 样本，稳定 {summary.StableClockSampleCount} 个）：有效频率中位 {summary.MedianClockMHz:0.0} MHz（范围 {summary.MinClockMHz:0.0}–{summary.MaxClockMHz:0.0} MHz），Tctl {summary.MinTempC:0.0}–{summary.MaxTempC:0.0} °C（Δ{summary.DeltaTempC:0.0} °C）。"
                });
                log(new LogEntry
                {
                    Level = LogLevel.Success,
                    Message = $"[V-T 线性拟合] 均值电压斜率 {summary.MeanVoltageFit.SlopeMvPer10C:+0.0;-0.0;0.0} mV / 10°C（R²={summary.MeanVoltageFit.RSquared:0.000}），最高核斜率 {summary.MaxCoreVoltageFit.SlopeMvPer10C:+0.0;-0.0;0.0} mV / 10°C；高温端均值 {summary.HighTempMeanV:0.0000} V vs 低温端均值 {summary.LowTempMeanV:0.0000} V（差值 {deltaMv:+0.0;-0.0;0.0} mV）。"
                });

                ThermalClockFit clockFit = result.ComputeClockFit();
                if (clockFit.PointCount >= 2)
                {
                    double clockDelta = clockFit.HighTempMeanClockMHz - clockFit.LowTempMeanClockMHz;
                    log(new LogEntry
                    {
                        Level = LogLevel.Success,
                        Message = $"[F-T 频率随温度] 斜率 {clockFit.SlopeMHzPer10C:+0.0;-0.0;0.0} MHz / 10°C（R²={clockFit.RSquared:0.000}），高温端均值 {clockFit.HighTempMeanClockMHz:0.0} MHz vs 低温端均值 {clockFit.LowTempMeanClockMHz:0.0} MHz（差值 {clockDelta:+0.0;-0.0;0.0} MHz）。"
                    });
                }

                IReadOnlyList<ThermalTempBucket> buckets = result.BuildTemperatureBuckets(5.0);
                if (buckets.Count > 0)
                {
                    string bucketText = string.Join(" ｜ ", buckets.Select(
                        b => $"{b.StartTempC:0}–{b.EndTempC:0}°C: {b.MeanClockMHz:0} MHz / {b.MeanVoltageV:0.000} V / {b.MeanPowerW:0} W"));
                    log(new LogEntry
                    {
                        Level = LogLevel.Info,
                        Message = $"[分温区实测] {bucketText}"
                    });
                }
            }
            else
            {
                log(new LogEntry
                {
                    Level = LogLevel.Warning,
                    Message = $"温度实验完成，但未能采集到有效 {sampleName} 样本。"
                });
            }

            return result;
        }
        finally
        {
            load.Stop();
            bool restored = RestoreAfterRun(smu, cpu, log);
            if (result is not null)
            {
                result.RestoreSucceeded = restored;
                result.Finished ??= DateTime.Now;
            }
        }
    }

    internal static double ComputeHeatDutyStep(
        double currentTempC,
        double targetTempC,
        double currentDuty,
        ref double integralError,
        double dtSeconds)
    {
        if (!double.IsFinite(currentTempC) || currentTempC <= 0)
        {
            return Math.Clamp(currentDuty, 0.25, 1.0);
        }

        double error = targetTempC - currentTempC;
        if (error >= 8.0)
        {
            integralError = 0.0;
            return 1.0;
        }

        double dt = Math.Clamp(dtSeconds, 0.05, 1.0);
        const double FeedforwardDuty = 0.45;
        const double Kp = 0.085;
        const double Ki = 0.025;

        double rawBeforeI = FeedforwardDuty + (Kp * error);
        double candidateIntegral = Math.Clamp(integralError + (error * dt), -20.0, 20.0);
        double candidateDuty = rawBeforeI + (Ki * candidateIntegral);
        if ((candidateDuty >= 1.0 && error > 0) || (candidateDuty <= 0.0 && error < 0))
        {
            candidateIntegral = integralError;
            candidateDuty = rawBeforeI + (Ki * integralError);
        }

        integralError = candidateIntegral;
        return Math.Clamp(candidateDuty, 0.0, 1.0);
    }

    private static ThermalExperimentSample? TryBuildThermalSample(
        SensorSnapshot snapshot,
        ThermalExperimentSettings settings,
        double elapsedSeconds)
    {
        if (!snapshot.HasData || snapshot.Tctl <= 0)
        {
            return null;
        }

        double minActiveClockMHz = Math.Max(2000.0, settings.TargetFMax * 0.60);
        List<SensorCoreSample> selectedCores = snapshot.Cores
            .Where(c => settings.SelectedCcds.Contains(c.CcdIndex)
                        && SensorValueSanity.IsPlausibleClock(c.EffectiveClock)
                        && c.EffectiveClock >= minActiveClockMHz
                        && SensorValueSanity.IsPlausibleVoltage(c.Vid))
            .ToList();
        if (selectedCores.Count == 0)
        {
            return null;
        }

        SensorCoreSample maxCore = selectedCores
            .OrderByDescending(c => c.Vid)
            .ThenBy(c => c.CoreId)
            .First();

        return new ThermalExperimentSample
        {
            ElapsedSeconds = Math.Round(elapsedSeconds, 2),
            Tctl = snapshot.Tctl,
            PackagePower = snapshot.PackagePower,
            VddcrVdd = SensorValueSanity.IsPlausibleVoltage(snapshot.VddcrVdd) ? snapshot.VddcrVdd : 0,
            MaxCoreVoltage = maxCore.Vid,
            MeanCoreVoltage = selectedCores.Average(c => c.Vid),
            MaxCoreDisplayId = maxCore.DisplayCoreId,
            MaxCoreCcdIndex = maxCore.CcdIndex,
            MeanEffectiveClockMHz = selectedCores.Average(c => c.EffectiveClock),
            MaxCoreClockMHz = maxCore.EffectiveClock,
            VoltageSource = snapshot.VoltageSource,
            Timestamp = DateTime.Now
        };
    }

    private static string FormatDuration(int seconds)
    {
        if (seconds < 60)
        {
            return $"{Math.Max(0, seconds)} 秒";
        }

        int minutes = seconds / 60;
        int remainder = seconds % 60;
        return remainder == 0 ? $"{minutes} 分" : $"{minutes} 分 {remainder} 秒";
    }

    private static SensorCoreSample? FindTargetCore(SensorSnapshot snapshot, PhysicalCoreRef core)
    {
        return snapshot.Cores.FirstOrDefault(c =>
                   c.DisplayCoreId == core.DisplayCoreId && c.CcdIndex == core.CcdIndex)
               ?? snapshot.Cores.FirstOrDefault(c => c.DisplayCoreId == core.DisplayCoreId);
    }

    /// <summary>
    /// Warmup shared by both sweeps: keeps the thermal guard running and maps
    /// warmup progress (0..1) onto the run's overall progress.
    /// </summary>
    private static async Task WarmupAsync(
        int seconds,
        string stage,
        Func<double, double> overallFraction,
        int step,
        int stepCount,
        int frequencyActual,
        int frequencyCeiling,
        ISensorService sensors,
        ThermalGuard thermal,
        Stopwatch stopwatch,
        Action<SweepProgress> progress,
        CancellationToken cancellationToken)
    {
        if (seconds <= 0)
        {
            return;
        }

        Stopwatch warm = Stopwatch.StartNew();
        while (warm.Elapsed.TotalSeconds < seconds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            thermal.Check(sensors.Sample().Tctl);
            progress(new SweepProgress
            {
                StepIndex = step + 1,
                StepCount = stepCount,
                Frequency = frequencyActual,
                FrequencyCeiling = frequencyCeiling,
                Stage = stage,
                Fraction = overallFraction(Math.Clamp(warm.Elapsed.TotalSeconds / seconds, 0, 1)),
                Elapsed = stopwatch.Elapsed
            });
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes one FMax step and logs the read-back. Throws when the write
    /// fails; when only the read-back fails the step continues with the
    /// requested value.
    /// </summary>
    private static (uint EffectiveCeiling, int EffectiveActual) ApplyFMaxStep(
        ISmuController smu,
        CpuDescriptor cpu,
        int requestedActual,
        uint requestedCeiling,
        Action<LogEntry> log)
    {
        SmuWriteResult write = smu.SetFMaxCeiling(requestedCeiling);
        if (!write.Success)
        {
            throw new InvalidOperationException(write.Message);
        }

        bool readBackSucceeded = write.ReadBackFMax > 0;
        uint effectiveCeiling = readBackSucceeded ? write.ReadBackFMax : requestedCeiling;
        int effectiveActual = cpu.ToActualFMax(effectiveCeiling);
        if (!readBackSucceeded)
        {
            log(new LogEntry
            {
                Level = LogLevel.Warning,
                Message = $"FMax 写入成功但回读失败；本档按请求值继续：实际最高 {requestedActual} MHz（SMU 上限 {requestedCeiling} MHz）。"
            });
        }
        else if (Math.Abs(effectiveActual - requestedActual) > FMaxReadbackToleranceMHz)
        {
            log(new LogEntry
            {
                Level = LogLevel.Warning,
                Message = $"FMax 回读偏差：请求实际最高 {requestedActual} MHz（SMU 上限 {requestedCeiling} MHz），回读实际最高 {effectiveActual} MHz（SMU 上限 {effectiveCeiling} MHz）。"
            });
        }
        else
        {
            log(new LogEntry
            {
                Level = LogLevel.Info,
                Message = $"FMax 回读：实际最高 {effectiveActual} MHz（SMU 上限 {effectiveCeiling} MHz）。"
            });
        }

        return (effectiveCeiling, effectiveActual);
    }

    private static void LogThermalPlan(Action<LogEntry> log, CpuDescriptor cpu, string prefix) =>
        log(new LogEntry
        {
            Level = LogLevel.Info,
            Message = $"{prefix}温度保护：Tctl 连续 {ThermalGuard.RequiredConsecutive} 次 ≥ {cpu.AbortTemperatureC:0} °C 时中止（含预热阶段）；Tjmax {cpu.TjMaxC:0} °C 时 CPU 会自行降频。"
        });

    private static string CeilingNote(CpuDescriptor cpu) =>
        cpu.FMaxCeilingOffsetMHz > 0 ? $"，SMU 上限自动加 {cpu.FMaxCeilingOffsetMHz} MHz" : string.Empty;

    private static string FormatSweepLoadDetail(LoadProfile profile) => profile switch
    {
        LoadProfile.IntSerial => "标量整数（单链极轻 ALU，零大内存占用、不受 L3 容量影响、不触碰 FP/SIMD 单元）。",
        _ => LoadGenerator.DescribeProfile(profile)
    };

    /// <summary>
    /// Picks the voltage source that supplied the most snapshots in a step.
    /// Ties go to the SMU PM table, which is the preferred source.
    /// </summary>
    internal static string? ChooseVoltageSource(Dictionary<string, int> snapshotsBySource)
    {
        return snapshotsBySource
            .OrderByDescending(pair => pair.Value)
            .ThenByDescending(pair => pair.Key.Contains("PM table", StringComparison.OrdinalIgnoreCase)
                && !pair.Key.Contains("失败", StringComparison.Ordinal))
            .Select(pair => pair.Key)
            .FirstOrDefault();
    }

    private static string FormatSourceCounts(Dictionary<string, int> snapshotsBySource) =>
        string.Join("，", snapshotsBySource
            .OrderByDescending(pair => pair.Value)
            .Select(pair => $"{pair.Key} {pair.Value} 次"));

    /// <summary>Best guess at what held the clock below FMax, from step averages.</summary>
    internal static string DescribeLimiter(double power, double pptLimit, double tctl, double thermalLimit)
    {
        List<string> causes = new();
        if (pptLimit > 0 && power >= pptLimit * 0.95)
        {
            causes.Add($"PPT 功耗墙（{power:0} / {pptLimit:0} W）");
        }

        if (tctl > 0 && tctl >= thermalLimit - 2)
        {
            causes.Add($"温度（峰值 {tctl:0.0} °C）");
        }

        return causes.Count > 0
            ? string.Join(" 和 ", causes)
            : "TDC/EDC 电流墙或其他限制";
    }

    internal static double NormalizeEclkRatio(double eclkRatio) =>
        eclkRatio is >= 0.90 and <= 1.35 ? eclkRatio : 1.0;

    internal static double ExpectedClockMHz(int nominalFMax, double eclkRatio) =>
        nominalFMax * NormalizeEclkRatio(eclkRatio);

    internal static bool IsStepClockLimited(double measuredClockMHz, int nominalFMax, double eclkRatio) =>
        measuredClockMHz < ExpectedClockMHz(nominalFMax, eclkRatio) - ClockShortfallToleranceMHz;

    internal static bool IsSingleCoreUnderclock(double measuredClockMHz, int nominalFMax, double eclkRatio) =>
        measuredClockMHz < ExpectedClockMHz(nominalFMax, eclkRatio) * 0.70;

    internal static bool IsSingleCoreOvershoot(double measuredClockMHz, int nominalFMax, double eclkRatio) =>
        measuredClockMHz > ExpectedClockMHz(nominalFMax, eclkRatio) + ClockOvershootToleranceMHz;

    private static double Median(IEnumerable<double> values)
    {
        double[] array = values.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).OrderBy(v => v).ToArray();
        if (array.Length == 0)
        {
            return 0;
        }

        int middle = array.Length / 2;
        return array.Length % 2 == 0 ? (array[middle - 1] + array[middle]) / 2 : array[middle];
    }
}
