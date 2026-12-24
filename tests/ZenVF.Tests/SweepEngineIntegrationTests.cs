using ZenVF.Interop;
using ZenVF.Models;
using ZenVF.Services;

namespace ZenVF.Tests;

public class SweepEngineIntegrationTests
{
    [Fact]
    public async Task AllCoreSweepWritesCeilingsRecordsSampleCountsAndRestoresOriginalFMax()
    {
        FakeSmuController smu = new(initialCeiling: 5450);
        FakeSensorService sensors = new(_ => CreateSnapshot(clock: 5000, pmVoltage: 1.15, tctl: 65, busSpeed: 103.688));
        CpuDescriptor cpu = Create9800X3D();
        CpuTopology topology = CreateSingleCoreTopology();
        SweepSettings settings = new()
        {
            StartFMax = 5000,
            EndFMax = 4900,
            StepMHz = 100,
            WarmupSeconds = 0,
            SampleSeconds = 1,
            SelectedCcds = new HashSet<int> { 0 }
        };

        List<LogEntry> logs = new();
        List<FrequencyCoreVoltages> coreRows = new();
        List<SweepPoint> points = new();

        SweepEngine engine = new();
        SweepRunResult result = await engine.RunAsync(
            smu, sensors, topology, cpu, settings,
            logs.Add, _ => { }, coreRows.Add, points.Add,
            CancellationToken.None);

        Assert.Equal(new uint[] { 5025, 4925, 5450 }, smu.WrittenCeilings);
        Assert.Equal(1, smu.RestoreCalls);
        Assert.Null(smu.RestoreTarget);
        Assert.True(result.RestoreSucceeded);
        Assert.Equal(2, result.CoreVoltages.Count);
        Assert.Equal(2, coreRows.Count);
        Assert.Equal(2, points.Count);
        Assert.All(result.CoreVoltages.SelectMany(r => r.Cores), c => Assert.True(c.SampleCount > 0));
        Assert.NotEmpty(result.BusSpeedSamples);
    }

    [Fact]
    public async Task AllCoreSweepRestoresOriginalFMaxWhenCancelled()
    {
        FakeSmuController smu = new(initialCeiling: 5450);
        using CancellationTokenSource cts = new();
        int sampleCount = 0;
        FakeSensorService sensors = new(_ =>
        {
            if (++sampleCount >= 2)
            {
                cts.Cancel();
            }

            return CreateSnapshot(clock: 5000, pmVoltage: 1.15, tctl: 65, busSpeed: 100.0);
        });

        SweepEngine engine = new();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RunAsync(
            smu, sensors, CreateSingleCoreTopology(), Create9800X3D(),
            new SweepSettings
            {
                StartFMax = 5000,
                EndFMax = 4900,
                StepMHz = 100,
                WarmupSeconds = 0,
                SampleSeconds = 5,
                SelectedCcds = new HashSet<int> { 0 }
            },
            _ => { }, _ => { }, _ => { }, _ => { },
            cts.Token));

        Assert.Equal(1, smu.RestoreCalls);
        Assert.Null(smu.RestoreTarget);
        Assert.Equal(5450u, smu.CurrentCeiling);
    }

    [Fact]
    public async Task AllCoreSweepAbortsOnSustainedHighTemperatureAndRestoresFMax()
    {
        FakeSmuController smu = new(initialCeiling: 5450);
        FakeSensorService sensors = new(_ => CreateSnapshot(clock: 5000, pmVoltage: 1.25, tctl: 106.0, busSpeed: 100.0));

        SweepEngine engine = new();
        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunAsync(
            smu, sensors, CreateSingleCoreTopology(), Create9800X3D(),
            new SweepSettings
            {
                StartFMax = 5000,
                EndFMax = 5000,
                StepMHz = 100,
                WarmupSeconds = 0,
                SampleSeconds = 5,
                SelectedCcds = new HashSet<int> { 0 }
            },
            _ => { }, _ => { }, _ => { }, _ => { },
            CancellationToken.None));

        Assert.Contains("105", ex.Message);
        Assert.Equal(1, smu.RestoreCalls);
        Assert.Null(smu.RestoreTarget);
    }

    [Fact]
    public async Task AllCoreSweepLocksSingleVoltageSourcePerStep()
    {
        FakeSmuController smu = new(initialCeiling: 5450);
        int call = 0;
        // 3 PM-table snapshots at 1.200 V vs 1 LHM fallback snapshot at 1.350 V.
        FakeSensorService sensors = new(_ =>
        {
            call++;
            bool isFallback = call == 2;
            return CreateSnapshot(
                clock: 5000,
                pmVoltage: isFallback ? 1.350 : 1.200,
                tctl: 65,
                busSpeed: 100.0,
                voltageSource: isFallback ? "LHM Core VID（PM table 读取失败）" : "SMU PM table");
        });

        List<LogEntry> logs = new();
        SweepEngine engine = new();
        SweepRunResult result = await engine.RunAsync(
            smu, sensors, CreateSingleCoreTopology(), Create9800X3D(),
            new SweepSettings
            {
                StartFMax = 5000,
                EndFMax = 5000,
                StepMHz = 100,
                WarmupSeconds = 0,
                SampleSeconds = 1,
                SelectedCcds = new HashSet<int> { 0 }
            },
            logs.Add, _ => { }, _ => { }, _ => { },
            CancellationToken.None);

        FrequencyCoreVoltages row = Assert.Single(result.CoreVoltages);
        Assert.Equal("SMU PM table", row.VoltageSource);
        Assert.Equal(1.200, Assert.Single(row.Cores).Voltage, 3);
        Assert.Contains(logs, l => l.Level == LogLevel.Warning && l.Message.Contains("电压源发生切换"));
    }

    [Fact]
    public async Task SingleCoreSweepRecoversVddcrVddOnSubsequentCoreAfterInitialFallback()
    {
        FakeSmuController smu = new(initialCeiling: 5450);
        // Two logical/physical cores if available, or reuse CPU 0 on both virtual cores for test isolation.
        CpuTopology topology = new()
        {
            Ccds = new[]
            {
                new CcdInfo
                {
                    Index = 0,
                    Name = "CCD0",
                    ProcessorMask = 0x1UL,
                    PhysicalCoreCount = 2,
                    LogicalProcessors = new[] { 0 },
                    CoreLogicalProcessors = new IReadOnlyList<int>[] { new[] { 0 }, new[] { 0 } }
                }
            }
        };

        DateTime firstCoreEnd = DateTime.MinValue;
        FakeSensorService sensors = new(now =>
        {
            if (firstCoreEnd == DateTime.MinValue)
            {
                firstCoreEnd = now.AddMilliseconds(900);
            }

            bool onFirstCore = now <= firstCoreEnd;
            return new SensorSnapshot
            {
                Timestamp = now,
                Tctl = 60,
                PackagePower = 45,
                BusSpeedMHz = 100.0,
                HasPerCoreVoltage = true,
                VoltageSource = "LHM Core VID（PM table 读取失败）",
                VddcrVdd = onFirstCore ? 0 : 1.280,
                VddcrVddSource = onFirstCore ? "CPU VDDCR_VDD（PM table 读取失败）" : "CPU VDDCR_VDD（SMU PM table SVI3 遥测）",
                Cores = new List<SensorCoreSample>
                {
                    new() { CoreId = 1, CcdIndex = 0, EffectiveClock = 5000, Vid = 1.110, Temperature = 55 },
                    new() { CoreId = 2, CcdIndex = 0, EffectiveClock = 5000, Vid = 1.110, Temperature = 55 }
                }
            };
        });

        SweepEngine engine = new();
        SweepRunResult result = await engine.RunSingleCoreSweepAsync(
            smu, sensors, topology, Create9800X3D(),
            new SweepSettings
            {
                StartFMax = 5000,
                EndFMax = 5000,
                StepMHz = 100,
                WarmupSeconds = 0,
                SampleSeconds = 1,
                SelectedCcds = new HashSet<int> { 0 }
            },
            _ => { }, _ => { }, _ => { },
            CancellationToken.None);

        FrequencyCoreVoltages row = Assert.Single(result.CoreVoltages);
        Assert.Equal(2, row.Cores.Count);
        Assert.Equal(1.110, row.Cores[0].Voltage, 3);
        Assert.Equal(1.280, row.Cores[1].Voltage, 3);
    }

    [Fact]
    public async Task SingleCoreSweepDoesNotFalseOvershootUnderEclk()
    {
        FakeSmuController smu = new(initialCeiling: 5450);
        FakeSensorService sensors = new(_ => new SensorSnapshot
        {
            Timestamp = DateTime.Now,
            Tctl = 62,
            PackagePower = 48,
            BusSpeedMHz = 106.0,
            HasPerCoreVoltage = true,
            VoltageSource = "SMU PM table",
            VddcrVdd = 1.310,
            VddcrVddSource = "CPU VDDCR_VDD（SMU PM table SVI3 遥测）",
            Cores = new List<SensorCoreSample>
            {
                new() { CoreId = 1, CcdIndex = 0, EffectiveClock = 5750, Vid = 1.310, Temperature = 60 }
            }
        });

        List<LogEntry> logs = new();
        SweepEngine engine = new();
        await engine.RunSingleCoreSweepAsync(
            smu, sensors, CreateSingleCoreTopology(), Create9800X3D(),
            new SweepSettings
            {
                StartFMax = 5425,
                EndFMax = 5425,
                StepMHz = 100,
                WarmupSeconds = 0,
                SampleSeconds = 1,
                SelectedCcds = new HashSet<int> { 0 }
            },
            logs.Add, _ => { }, _ => { },
            CancellationToken.None,
            eclkRatio: 1.06);

        Assert.DoesNotContain(logs, l => l.Message.Contains("SMU FMax 可能未生效"));
    }

    [Fact]
    public async Task AllCoreAndSingleCoreSweepsUseScalarIntLoadProfile()
    {
        const LoadProfile profile = LoadProfile.IntSerial;
        string expectedName = LoadGenerator.DescribeProfile(profile);
        SweepEngine engine = new();

        FakeSmuController allCoreSmu = new(initialCeiling: 5450);
        FakeSensorService sensors = new(_ => CreateSnapshot(clock: 5000, pmVoltage: 1.18, tctl: 60, busSpeed: 100.0));
        List<LogEntry> allCoreLogs = new();
        SweepRunResult allCoreResult = await engine.RunAsync(
            allCoreSmu, sensors, CreateSingleCoreTopology(), Create9800X3D(),
            new SweepSettings
            {
                StartFMax = 5000,
                EndFMax = 5000,
                StepMHz = 100,
                WarmupSeconds = 0,
                SampleSeconds = 1,
                SelectedCcds = new HashSet<int> { 0 }
            },
            allCoreLogs.Add, _ => { }, _ => { }, _ => { },
            CancellationToken.None);

        Assert.Equal(profile, allCoreResult.Settings.LoadProfile);
        Assert.Equal(expectedName, allCoreResult.LoadProfileName);
        Assert.Contains(allCoreLogs, l => l.Message.Contains(expectedName));
        Assert.True(allCoreResult.RestoreSucceeded);

        FakeSmuController singleCoreSmu = new(initialCeiling: 5450);
        List<LogEntry> singleCoreLogs = new();
        SweepRunResult singleCoreResult = await engine.RunSingleCoreSweepAsync(
            singleCoreSmu, sensors, CreateSingleCoreTopology(), Create9800X3D(),
            new SweepSettings
            {
                StartFMax = 5000,
                EndFMax = 5000,
                StepMHz = 100,
                WarmupSeconds = 0,
                SampleSeconds = 1,
                SelectedCcds = new HashSet<int> { 0 }
            },
            singleCoreLogs.Add, _ => { }, _ => { },
            CancellationToken.None);

        Assert.Equal(profile, singleCoreResult.Settings.LoadProfile);
        Assert.Equal(expectedName, singleCoreResult.LoadProfileName);
        Assert.Contains(singleCoreLogs, l => l.Message.Contains(expectedName));
        Assert.True(singleCoreResult.RestoreSucceeded);
    }

    private static CpuDescriptor Create9800X3D() => new()
    {
        Name = "AMD Ryzen 7 9800X3D 8-Core Processor",
        Vendor = "AuthenticAMD",
        Family = 0x1A,
        Model = 0x44,
        IsAmd = true,
        IsZen5 = true,
        PhysicalCores = 1,
        LogicalCores = 1,
        StockFMaxMHz = 5225,
        BaseClockMHz = 4700,
        FMaxCeilingOffsetMHz = 25
    };

    private static CpuTopology CreateSingleCoreTopology() => new()
    {
        Ccds = new[]
        {
            new CcdInfo
            {
                Index = 0,
                Name = "CCD0",
                ProcessorMask = 0x1UL,
                PhysicalCoreCount = 1,
                LogicalProcessors = new[] { 0 },
                CoreLogicalProcessors = new IReadOnlyList<int>[] { new[] { 0 } },
                Is3DCache = true
            }
        }
    };

    private static SensorSnapshot CreateSnapshot(
        double clock,
        double pmVoltage,
        double tctl,
        double busSpeed,
        string voltageSource = "SMU PM table") => new()
    {
        Timestamp = DateTime.Now,
        Tctl = tctl,
        PackagePower = 85.0,
        PptLimit = 162.0,
        BusSpeedMHz = busSpeed,
        HasPerCoreVoltage = true,
        VoltageSource = voltageSource,
        VddcrVdd = pmVoltage,
        VddcrVddSource = "CPU VDDCR_VDD（SMU PM table SVI3 遥测）",
        Cores = new List<SensorCoreSample>
        {
            new() { CoreId = 1, CcdIndex = 0, EffectiveClock = clock, Vid = pmVoltage, Temperature = tctl - 2 }
        }
    };

    private sealed class FakeSmuController(uint initialCeiling) : ISmuController
    {
        private readonly FMaxRestoreTracker _tracker = new();

        public uint CurrentCeiling { get; private set; } = initialCeiling;
        public List<uint> WrittenCeilings { get; } = new();
        public int RestoreCalls { get; private set; }
        public uint? RestoreTarget => _tracker.Target;

        public SmuWriteResult SetFMaxCeiling(uint ceilingFMax)
        {
            if (!_tracker.EnsureCaptured(() => CurrentCeiling))
            {
                return new SmuWriteResult(false, 0, "capture failed");
            }

            CurrentCeiling = ceilingFMax;
            WrittenCeilings.Add(ceilingFMax);
            _tracker.RecordWrite(ceilingFMax, true, ceilingFMax);
            return new SmuWriteResult(true, ceilingFMax, "ok");
        }

        public SmuWriteResult RestoreFMax()
        {
            RestoreCalls++;
            if (_tracker.Target is not uint target)
            {
                return new SmuWriteResult(true, CurrentCeiling, "nothing to restore");
            }

            return SetFMaxCeiling(target);
        }
    }

    private sealed class FakeSensorService(Func<DateTime, SensorSnapshot> producer) : ISensorService
    {
        public bool IsAvailable => true;
        public string? Error => null;
        public void Start() { }
        public SensorSnapshot Sample() => producer(DateTime.Now);
        public void Dispose() { }
    }
}
