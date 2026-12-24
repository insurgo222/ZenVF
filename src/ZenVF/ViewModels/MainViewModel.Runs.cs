using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using OxyPlot;
using ZenVF.Interop;
using ZenVF.Models;
using ZenVF.Services;

namespace ZenVF.ViewModels;

/// <summary>Sweep parameters, starting / stopping hardware runs, end-of-run restore check, progress and live data.</summary>
public sealed partial class MainViewModel
{
    private void ValidateInputs()
    {
        if (_suppressValidation)
        {
            return;
        }

        ThermalExperimentSettings? thermalSettings = BuildThermalSettings();
        string? thermalError = thermalSettings is null || _topology is null
            ? "请输入有效的温度实验整数参数。"
            : ValidateThermalSettings(thermalSettings);
        IsThermalInputValid = thermalError is null;

        SweepSettings? settings = BuildSettings();
        if (settings is null || _topology is null)
        {
            IsInputValid = false;
            ValidationMessage = thermalError ?? "请输入有效的整数参数。";
            StepCountText = "—";
            PlanSummaryText = "检查输入参数";
            SingleCorePlanText = "检查每核单独测试参数";
            if (!IsRunning)
            {
                ProgressTimeText = "预计时间 —";
            }

            return;
        }

        string? error = ValidateSettings(settings);
        ValidationMessage = error ?? thermalError ?? string.Empty;
        IsInputValid = error is null;
        _lastSettings = settings;
        StepCountText = error is null ? settings.StepCount.ToString() : "—";
        PlanSummaryText = error is null
            ? $"{settings.StepCount} 档 · {settings.SelectedCcds.Count} 个 CCD · 预估约 {FormatDuration(settings.ApproximateDurationSeconds)}"
            : "检查输入参数";

        if (error is not null)
        {
            SingleCorePlanText = "检查每核单独测试参数";
            if (!IsRunning)
            {
                ProgressTimeText = "请检查输入参数";
            }

            return;
        }

        int coreCount = CountSelectedCores(settings.SelectedCcds);
        SingleCorePlanText =
            $"{settings.StepCount} 档 × {coreCount} 核 · 预估约 {FormatDuration(settings.ApproximateSingleCoreDurationSeconds(coreCount))}";

        if (!IsRunning)
        {
            // The old estimate used to sit under the buttons. It now lives
            // under the progress bar and becomes a live ETA once a run starts.
            ProgressTimeText = PlanSummaryText;
        }
    }

    private string? ValidateSettings(SweepSettings settings)
    {
        // For an unrecognised model the only safe ceiling is what the CPU was
        // already running before ZenVF touched it.
        uint referenceCeiling = _smu?.RestoreTarget ?? _originalFMaxCeiling;
        int? currentActual = referenceCeiling > 0 ? ActualFromCeiling(referenceCeiling) : null;
        return settings.Validate(_cpu?.StockFMaxMHz, _cpu?.BaseClockMHz, currentActual);
    }

    private string? ValidateThermalSettings(ThermalExperimentSettings settings)
    {
        uint referenceCeiling = _smu?.RestoreTarget ?? _originalFMaxCeiling;
        int? currentActual = referenceCeiling > 0 ? ActualFromCeiling(referenceCeiling) : null;
        return settings.Validate(_cpu?.StockFMaxMHz, _cpu?.BaseClockMHz, currentActual);
    }

    private ThermalExperimentSettings? BuildThermalSettings()
    {
        if (!TryParse(StartFMaxText, out int target) ||
            !TryParse(ThermalTargetTempText, out int targetTemp) ||
            !TryParse(ThermalHeatSecondsText, out int heat) ||
            !TryParse(ThermalCooldownSecondsText, out int cooldown))
        {
            return null;
        }

        return new ThermalExperimentSettings
        {
            TargetFMax = target,
            TargetHeatTempC = targetTemp,
            HeatSeconds = heat,
            CooldownSeconds = cooldown,
            SampleProfile = _thermalSampleProfile,
            SelectedCcds = CcdOptions.Where(c => c.IsSelected).Select(c => c.Index).ToHashSet()
        };
    }

    private SweepSettings? BuildSettings()
    {
        if (!TryParse(StartFMaxText, out int start) ||
            !TryParse(EndFMaxText, out int end) ||
            !TryParse(StepText, out int step) ||
            !TryParse(WarmupText, out int warmup) ||
            !TryParse(SampleText, out int sample))
        {
            return null;
        }

        return new SweepSettings
        {
            StartFMax = start,
            EndFMax = end,
            StepMHz = step,
            WarmupSeconds = warmup,
            SampleSeconds = sample,
            LoadProfile = LoadProfile.IntSerial,
            SelectedCcds = CcdOptions.Where(c => c.IsSelected).Select(c => c.Index).ToHashSet()
        };
    }

    private int CountSelectedCores(IEnumerable<int> selectedCcds)
    {
        if (_topology is null)
        {
            return 0;
        }

        HashSet<int> selected = selectedCcds.ToHashSet();
        return _topology.Ccds
            .Where(ccd => selected.Contains(ccd.Index))
            .Sum(ccd => ccd.PhysicalCoreCount);
    }

    private async Task StartAsync()
    {
        if (!ValidateStart(out SweepSettings? settings))
        {
            return;
        }

        if (IsDemo)
        {
            await RunDemoSweepAsync(settings!);
            return;
        }

        if (!await TryPrepareHardwareRunAsync("无法读取当前 FMax，已取消全核测试。"))
        {
            return;
        }

        if (_smu is null || _topology is null || _cpu is null || _sensors is null)
        {
            return;
        }

        _runPlannedSeconds = settings!.ApproximateDurationSeconds;
        IsRunning = true;
        ProgressPercent = 0;
        ProgressTimeText = $"预计剩余 {FormatClock(TimeSpan.FromSeconds(_runPlannedSeconds))} · 已用 00:00";
        HasResult = _singleCoreRun?.CoreVoltages.Count > 0;
        _cts = new CancellationTokenSource();
        _currentRun = SweepRunResult.Create(_cpu, settings!, SweepRunResult.MaxCoreSeries(settings!), DateTime.Now);
        ApplySessionEclk(_currentRun);
        ApplyEclk(_currentRun);
        RebuildCharts(_currentRun, false);
        ChartSubtitle = "全核测试中…";
        StatusText = "全核测试 · 正在设置频率";
        StageText = "准备全核负载";
        Log(LogLevel.Info,
            $"开始全核测试：{settings!.StepCount} 个频率档位（{settings.StartFMax}→{settings.EndFMax} MHz，写入上限 {CeilingFromActual(settings.StartFMax)}→{CeilingFromActual(settings.EndFMax)} MHz），CCD {string.Join(", ", settings.SelectedCcds.OrderBy(i => i))}，负载：{LoadGenerator.DescribeProfile(settings.LoadProfile)}。");

        RunOutcome outcome = RunOutcome.Failed;
        string completedStage = string.Empty;
        try
        {
            SmuController smu = _smu;
            ISensorService sensors = _sensors;
            CpuTopology topology = _topology;
            CpuDescriptor cpu = _cpu;
            CancellationToken token = _cts.Token;
            double eclkRatio = _startupEclkRatio ?? 1.0;

            Task<SweepRunResult> runTask = Task.Run(() => _engine.RunAsync(
                smu,
                sensors,
                topology,
                cpu,
                settings,
                entry => Dispatch(() => AddLog(entry)),
                progress => Dispatch(() => ApplyProgress(progress)),
                cores => Dispatch(() => AddCoreVoltages(cores)),
                point => Dispatch(() => AddLivePoint(point)),
                token,
                eclkRatio));
            _runTask = runTask;

            SweepRunResult result = await runTask;
            RefineEclkFromSweep(result);
            _currentRun = result;
            ApplyEclk(result.IsEclkDetected ? result : _singleCoreRun);
            RefreshHasResult();
            RebuildCharts(result, false);
            UpdateChartSubtitle(result);
            outcome = RunOutcome.Completed;
            completedStage = $"完成 · {result.CoreVoltages.Count} 个频率档位";
            StatusText = "已完成 · 正在确认原始频率";
            StageText = completedStage;
            ProgressPercent = 100;
            ProgressTimeText = $"总用时 {FormatClock((result.Finished ?? DateTime.Now) - result.Started)}";
            Log(LogLevel.Success, "全核测试结束。可查看图表、每核电压或导出 CSV。");
        }
        catch (OperationCanceledException)
        {
            outcome = RunOutcome.Stopped;
            if (_currentRun is { CoreVoltages.Count: > 0 } partial)
            {
                RefineEclkFromSweep(partial);
            }

            ApplyEclk(_currentRun is { IsEclkDetected: true } ? _currentRun : _singleCoreRun);
            StatusText = "已停止 · 正在恢复原始频率";
            StageText = "用户中止";
            ProgressPercent = 0;
            ProgressTimeText = "已停止";
            Log(LogLevel.Warning, "全核测试已由用户停止。");
        }
        catch (Exception ex)
        {
            StatusText = "全核测试失败 · 正在恢复原始频率";
            StageText = "发生错误";
            ProgressTimeText = "已中止";
            Log(LogLevel.Error, ex.Message);
        }
        finally
        {
            await FinishRunAsync(outcome, "已完成", "全核测试失败", completedStage);
        }
    }

    private async Task StartSingleCoreSweepAsync()
    {
        if (!ValidateStart(out SweepSettings? settings))
        {
            return;
        }

        if (IsDemo)
        {
            await RunDemoSingleCoreSweepAsync(settings!);
            return;
        }

        if (!await TryPrepareHardwareRunAsync("无法读取当前最高频率，已取消单核测试。"))
        {
            return;
        }

        if (_smu is null || _topology is null || _cpu is null || _sensors is null)
        {
            return;
        }

        IsRunning = true;
        ProgressPercent = 0;
        ProgressTimeText = "预计剩余 --:--";
        HasResult = _currentRun?.CoreVoltages.Count > 0;
        _cts = new CancellationTokenSource();
        _singleCoreRun = SweepRunResult.Create(_cpu, settings!, new List<SweepSeries>(), DateTime.Now);
        ApplySessionEclk(_singleCoreRun);
        ApplyEclk(_singleCoreRun);
        RebuildSingleCoreChart(false);
        ChartSubtitle = "单核测试中…";
        StatusText = "单核测试 · 正在设置频率";
        StageText = "准备单核负载";
        int coreCount = CountSelectedCores(settings!.SelectedCcds);
        _runPlannedSeconds = settings.ApproximateSingleCoreDurationSeconds(coreCount);
        ProgressTimeText = $"预计剩余 {FormatClock(TimeSpan.FromSeconds(_runPlannedSeconds))} · 已用 00:00";
        Log(LogLevel.Info,
            $"开始每核单独测试：{settings.StepCount} 个频率档位（{settings.StartFMax}→{settings.EndFMax} MHz），每档依次测试 {coreCount} 个物理核心，每核 {settings.WarmupSeconds} 秒预热 / {settings.SampleSeconds} 秒采样，负载：{LoadGenerator.DescribeProfile(settings.LoadProfile)}。");
        SingleCoreSweepStarted?.Invoke(this, EventArgs.Empty);

        RunOutcome outcome = RunOutcome.Failed;
        string completedStage = string.Empty;
        try
        {
            SmuController smu = _smu;
            ISensorService sensors = _sensors;
            CpuTopology topology = _topology;
            CpuDescriptor cpu = _cpu;
            CancellationToken token = _cts.Token;
            double eclkRatio = _startupEclkRatio ?? 1.0;

            Task<SweepRunResult> runTask = Task.Run(() => _engine.RunSingleCoreSweepAsync(
                smu,
                sensors,
                topology,
                cpu,
                settings,
                entry => Dispatch(() => AddLog(entry)),
                progress => Dispatch(() => ApplySingleCoreProgress(progress)),
                frequency => Dispatch(() => AddSingleCoreSweep(frequency)),
                token,
                eclkRatio));
            _runTask = runTask;

            SweepRunResult result = await runTask;
            RefineEclkFromSweep(result);
            _singleCoreRun = result;
            ApplyEclk(result.IsEclkDetected ? result : _currentRun);
            RefreshHasResult();
            RebuildSingleCoreChart(false);
            UpdateChartSubtitle(_currentRun);
            outcome = RunOutcome.Completed;
            completedStage = $"完成 · {result.CoreVoltages.Count} 个频率档位 · {result.CoreVoltages.Sum(f => f.Cores.Count)} 个核心样本";
            StatusText = "单核完成 · 正在确认原始频率";
            StageText = completedStage;
            ProgressPercent = 100;
            ProgressTimeText = $"总用时 {FormatClock((result.Finished ?? DateTime.Now) - result.Started)}";
            Log(LogLevel.Success, "单核测试结束。可查看“单核 V/F”图，或导出 CSV。");
        }
        catch (OperationCanceledException)
        {
            outcome = RunOutcome.Stopped;
            if (_singleCoreRun is { CoreVoltages.Count: > 0 } partialSingle)
            {
                RefineEclkFromSweep(partialSingle);
            }

            ApplyEclk(_singleCoreRun is { IsEclkDetected: true } ? _singleCoreRun : _currentRun);
            StatusText = "已停止 · 正在恢复原始频率";
            StageText = "用户中止单核测试";
            ProgressPercent = 0;
            ProgressTimeText = "已停止";
            Log(LogLevel.Warning, "单核测试已由用户停止。");
        }
        catch (Exception ex)
        {
            StatusText = "单核测试失败 · 正在恢复原始频率";
            StageText = "发生错误";
            ProgressTimeText = "已中止";
            Log(LogLevel.Error, ex.Message);
        }
        finally
        {
            await FinishRunAsync(outcome, "单核完成", "单核测试失败", completedStage);
        }
    }

    private async Task StartThermalExperimentAsync()
    {
        ThermalExperimentSettings? settings = BuildThermalSettings();
        if (settings is null)
        {
            ValidationMessage = "请输入有效的温度实验整数参数。";
            return;
        }

        string? error = ValidateThermalSettings(settings);
        if (error is not null)
        {
            ValidationMessage = error;
            StatusText = "无法开始 · 参数无效";
            Log(LogLevel.Warning, error);
            return;
        }

        if (!IsPboArmed)
        {
            StatusText = "无法开始 · 请先打开最高频率接管";
            Log(LogLevel.Warning, "请先打开“最高频率接管”开关。");
            return;
        }

        if (!IsHardwareReady)
        {
            StatusText = "无法开始 · 驱动或 SMU 不可用";
            return;
        }

        ValidationMessage = string.Empty;

        if (IsDemo)
        {
            await RunDemoThermalExperimentAsync(settings);
            return;
        }

        if (!await TryPrepareHardwareRunAsync("无法读取当前最高频率，已取消温度实验。"))
        {
            return;
        }

        if (_smu is null || _topology is null || _cpu is null || _sensors is null)
        {
            return;
        }

        _runPlannedSeconds = settings.ApproximateDurationSeconds;
        IsRunning = true;
        ProgressPercent = 0;
        ProgressTimeText = $"预计剩余 {FormatClock(TimeSpan.FromSeconds(_runPlannedSeconds))} · 已用 00:00";
        _cts = new CancellationTokenSource();
        _thermalRun = new ThermalExperimentResult
        {
            CpuName = _cpu.Name,
            TargetFMax = settings.TargetFMax,
            TargetFMaxCeiling = (int)_cpu.ToCeilingFMax(settings.TargetFMax),
            HeavyProfileName = LoadGenerator.HeavyProfileName,
            SampleProfile = settings.SampleProfile,
            SampleProfileName = LoadGenerator.DescribeProfile(settings.SampleProfile),
            Settings = settings,
            Started = DateTime.Now,
            EclkRatio = _startupEclkRatio
        };
        RefreshHasResult();
        RebuildThermalChart(false);
        UpdateThermalSummary(_thermalRun);
        StatusText = $"温度实验 · {settings.TargetFMax} MHz · {LoadGenerator.DescribeProfile(settings.SampleProfile)}";
        StageText = $"准备 {LoadGenerator.DescribeProfile(settings.SampleProfile)} 温度测试";
        ThermalExperimentStarted?.Invoke(this, EventArgs.Empty);

        RunOutcome outcome = RunOutcome.Failed;
        string completedStage = string.Empty;
        try
        {
            SmuController smu = _smu;
            ISensorService sensors = _sensors;
            CpuTopology topology = _topology;
            CpuDescriptor cpu = _cpu;
            CancellationToken token = _cts.Token;
            double eclkRatio = _startupEclkRatio ?? 1.0;

            Task<ThermalExperimentResult> runTask = Task.Run(() => _engine.RunThermalExperimentAsync(
                smu,
                sensors,
                topology,
                cpu,
                settings,
                entry => Dispatch(() => AddLog(entry)),
                progress => Dispatch(() => ApplyThermalProgress(progress)),
                sample => Dispatch(() => AddThermalSample(sample)),
                token,
                eclkRatio,
                heatSample => Dispatch(() => AddThermalHeatSample(heatSample))));
            _runTask = runTask;

            ThermalExperimentResult result = await runTask;
            _thermalRun = result;
            RefreshHasResult();
            RebuildThermalChart(false);
            UpdateThermalSummary(result);
            outcome = RunOutcome.Completed;
            completedStage = $"完成 · {result.Samples.Count} 个降温样本";
            StatusText = "温度实验完成 · 正在确认原始频率";
            StageText = completedStage;
            ProgressPercent = 100;
            ProgressTimeText = $"总用时 {FormatClock((result.Finished ?? DateTime.Now) - result.Started)}";
        }
        catch (OperationCanceledException)
        {
            outcome = RunOutcome.Stopped;
            StatusText = "已停止 · 正在恢复原始频率";
            StageText = "用户中止温度实验";
            ProgressPercent = 0;
            ProgressTimeText = "已停止";
            Log(LogLevel.Warning, "温度实验已由用户停止。");
        }
        catch (Exception ex)
        {
            StatusText = "温度实验失败 · 正在恢复原始频率";
            StageText = "发生错误";
            ProgressTimeText = "已中止";
            Log(LogLevel.Error, ex.Message);
        }
        finally
        {
            await FinishRunAsync(outcome, "温度实验完成", "温度实验失败", completedStage);
        }
    }

    /// <summary>
    /// Checks shared by both hardware runs: hardware is ready and the current
    /// FMax can be read off the UI thread; records it as the original if none
    /// is known yet.
    /// </summary>
    private async Task<bool> TryPrepareHardwareRunAsync(string readFailedMessage)
    {
        if (_smu is null || _topology is null || _cpu is null || _sensors is null)
        {
            Log(LogLevel.Error, "硬件未就绪。");
            return false;
        }

        SmuController smu = _smu;
        uint? read = await Task.Run(() => smu.TryGetFMaxCeiling(out uint c) ? (uint?)c : null);
        if (read is not uint currentCeiling)
        {
            Log(LogLevel.Error, readFailedMessage);
            return false;
        }

        if (_originalFMaxCeiling == 0)
        {
            _originalFMaxCeiling = currentCeiling;
            OriginalFMaxText = $"{ActualFromCeiling(currentCeiling)} MHz";
            OnPropertyChanged(nameof(PboToggleHint));
            OnPropertyChanged(nameof(ShowTakeoverPrompt));
        }

        return true;
    }

    /// <summary>How a hardware run ended; decides the restore check and the final status.</summary>
    private enum RunOutcome
    {
        Completed,
        Stopped,
        Failed
    }

    /// <summary>
    /// Common end of a hardware run. Every outcome goes through
    /// EnsureRestoredAfterRunAsync, which retries a
    /// pending restore and is a no-op when nothing is pending. The outcome
    /// comes from the run itself, not from parsing the status text (the old
    /// prefix checks skipped the retry when a completed all-core run had
    /// already failed to restore).
    /// </summary>
    private async Task FinishRunAsync(
        RunOutcome outcome,
        string completedLabel,
        string failedLabel,
        string completedStage)
    {
        try
        {
            // Keep IsRunning true until the post-run restore and SMU refresh
            // complete so the user cannot start/reconnect or toggle PBO mid-restore.
            UpdateChartSubtitle(_currentRun);

            bool restored = await EnsureRestoredAfterRunAsync();
            await RefreshSmuStateAsync();
            string label = outcome switch
            {
                RunOutcome.Completed => completedLabel,
                RunOutcome.Stopped => "已停止",
                _ => failedLabel
            };
            StatusText = restored
                ? $"{label} · 已恢复原始频率"
                : $"{label} · 恢复原始频率失败，请重启系统";
            StageText = restored
                ? (outcome == RunOutcome.Completed ? completedStage : "已恢复原始频率")
                : "恢复失败 · 请立即重启系统";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _runTask = null;
            IsRunning = false;
        }
    }

    private bool ValidateStart(out SweepSettings? settings)
    {
        settings = BuildSettings();
        if (settings is null)
        {
            ValidationMessage = "请输入有效的整数参数。";
            return false;
        }

        string? error = ValidateSettings(settings);
        if (error is not null)
        {
            ValidationMessage = error;
            StatusText = "无法开始 · 参数无效";
            Log(LogLevel.Warning, error);
            return false;
        }

        if (!IsPboArmed)
        {
            StatusText = "无法开始 · 请先打开最高频率接管";
            Log(LogLevel.Warning, "请先打开“最高频率接管”开关。");
            return false;
        }

        if (!IsHardwareReady)
        {
            StatusText = "无法开始 · 驱动或 SMU 不可用";
            return false;
        }

        ValidationMessage = string.Empty;
        return true;
    }

    public void Stop()
    {
        if (!IsRunning)
        {
            return;
        }

        StatusText = "正在停止…";
        StageText = "等待当前采样结束，恢复原始频率";
        ProgressTimeText = "正在停止…";
        Log(LogLevel.Warning, "正在停止测试…");
        _cts?.Cancel();
    }

    private void ApplyProgress(SweepProgress progress)
    {
        UpdateProgressDisplay(progress, "全核测试", null, null);
    }

    private void ApplySingleCoreProgress(SweepProgress progress)
    {
        UpdateProgressDisplay(progress, "单核测试", null, null);
    }

    private void ApplyThermalProgress(SweepProgress progress)
    {
        if (!IsRunning || _cts?.IsCancellationRequested == true)
        {
            return;
        }

        double fraction = Math.Clamp(progress.Fraction, 0, 1);
        ProgressPercent = (int)Math.Round(fraction * 100);
        StatusText = $"温度实验 · {progress.Frequency} MHz";
        StageText = progress.Stage;
        ProgressTimeText = FormatProgressTime(fraction, progress.Elapsed, _runPlannedSeconds);
    }

    private void AddThermalHeatSample(ThermalExperimentSample sample)
    {
        if (_thermalRun is null)
        {
            return;
        }

        if (!_thermalRun.HeatSamples.Contains(sample))
        {
            _thermalRun.HeatSamples.Add(sample);
        }

        _thermalRun.HeatPeakTctl = Math.Max(_thermalRun.HeatPeakTctl, sample.Tctl);
        _thermalRun.HeatPeakPower = Math.Max(_thermalRun.HeatPeakPower, sample.PackagePower);
        RefreshHasResult();
        RebuildThermalChart(false);
        UpdateThermalSummary(_thermalRun);
    }

    private void AddThermalSample(ThermalExperimentSample sample)
    {
        if (_thermalRun is null)
        {
            return;
        }

        if (!_thermalRun.Samples.Contains(sample))
        {
            _thermalRun.Samples.Add(sample);
        }

        RefreshHasResult();
        RebuildThermalChart(false);
        UpdateThermalSummary(_thermalRun);
    }

    private void UpdateProgressDisplay(
        SweepProgress progress,
        string modeLabel,
        double? fractionOverride,
        TimeSpan? elapsedOverride)
    {
        // Progress callbacks are queued on the dispatcher; once Stop was
        // pressed (or the run ended) they must not overwrite "正在停止…".
        if (!IsRunning || _cts?.IsCancellationRequested == true)
        {
            return;
        }

        double fraction = Math.Clamp(fractionOverride ?? progress.Fraction, 0, 1);
        TimeSpan elapsed = elapsedOverride ?? progress.Elapsed;
        ProgressPercent = (int)Math.Round(fraction * 100);
        StatusText = $"{modeLabel} · {progress.Frequency} MHz";
        StageText = $"{progress.Stage} · 第 {progress.StepIndex}/{progress.StepCount} 档";
        ProgressTimeText = FormatProgressTime(fraction, elapsed, _runPlannedSeconds);
    }

    private static string FormatProgressTime(double fraction, TimeSpan elapsed, double plannedSeconds)
    {
        if (elapsed <= TimeSpan.Zero || fraction <= 0.0001)
        {
            if (plannedSeconds > 0)
            {
                double initialRemaining = Math.Max(0, plannedSeconds - elapsed.TotalSeconds);
                return $"预计剩余 {FormatClock(TimeSpan.FromSeconds(initialRemaining))} · 已用 {FormatClock(elapsed)}";
            }

            return "预计剩余 --:--";
        }

        if (fraction >= 0.999)
        {
            return $"已用 {FormatClock(elapsed)}";
        }

        double measuredTotal = elapsed.TotalSeconds / fraction;
        double predictedTotal = measuredTotal;
        if (plannedSeconds > 0)
        {
            // Early in a run the partial fraction is dominated by warmup and
            // produces huge, unstable ETAs. Start from the planned duration,
            // then blend in the observed rate as enough progress accumulates.
            double weight = Math.Clamp((fraction - 0.05) / 0.45, 0, 0.85);
            predictedTotal = (plannedSeconds * (1 - weight)) + (measuredTotal * weight);
        }

        double remainingSeconds = Math.Max(0, predictedTotal - elapsed.TotalSeconds);
        return $"预计剩余 {FormatClock(TimeSpan.FromSeconds(remainingSeconds))} · 已用 {FormatClock(elapsed)}";
    }

    private void AddSingleCoreSweep(FrequencyCoreVoltages frequency)
    {
        if (_singleCoreRun is null)
        {
            return;
        }

        if (!_singleCoreRun.CoreVoltages.Contains(frequency))
        {
            _singleCoreRun.CoreVoltages.Add(frequency);
        }

        RefreshHasResult();
        RebuildSingleCoreChart(false);
        UpdateChartSubtitle(_currentRun);
    }

    private void AddCoreVoltages(FrequencyCoreVoltages frequency)
    {
        if (_currentRun is null)
        {
            return;
        }

        // SweepEngine already stores the same instance in the run result. The
        // check also keeps demo/live callbacks safe if their ordering changes.
        if (!_currentRun.CoreVoltages.Contains(frequency))
        {
            _currentRun.CoreVoltages.Add(frequency);
        }

        HasResult = true;
        OnPropertyChanged(nameof(CanShowCoreVoltages));
        RebuildCharts(_currentRun, false);
        UpdateChartSubtitle(_currentRun);
    }

    private void AddLivePoint(SweepPoint point)
    {
        if (_currentRun is null)
        {
            return;
        }

        SweepSeries? series = _currentRun.Series.FirstOrDefault(s => s.CcdIndex == point.CcdIndex);
        if (series is null)
        {
            return;
        }

        if (!series.Points.Contains(point))
        {
            series.Add(point);
        }

        HasResult = true;
        OnPropertyChanged(nameof(CanShowCoreVoltages));
        RebuildCharts(_currentRun, false);
        UpdateChartSubtitle(_currentRun);
    }
}
