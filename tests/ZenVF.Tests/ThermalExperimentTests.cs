using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using ZenVF.Interop;
using ZenVF.Models;
using ZenVF.Services;

namespace ZenVF.Tests;

public class ThermalExperimentTests
{
    [Fact]
    public void ReadPmTableCoreTemperaturesExtractsValidEntriesAndFiltersOutliers()
    {
        float[] table = new float[340];
        table[333] = 58.25f;
        table[334] = 61.50f;
        table[335] = 0f;
        table[336] = 150.0f;
        table[337] = float.NaN;

        double[] temps = SmuController.ReadPmTableCoreTemperatures(table, baseIndex: 333, coreCount: 6);

        Assert.Equal(6, temps.Length);
        Assert.Equal(58.25, temps[0], 3);
        Assert.Equal(61.50, temps[1], 3);
        Assert.Equal(0, temps[2]);
        Assert.Equal(0, temps[3]);
        Assert.Equal(0, temps[4]);
        Assert.Equal(0, temps[5]); // out of bounds safely ignored
    }

    [Fact]
    public void LoadGeneratorSupportsLiveProfileSwitchFromHeavyHeatToSse2()
    {
        CpuTopology topology = CreateSingleCoreTopology();
        using LoadGenerator load = new();

        IReadOnlyList<string> warnings = load.Start(topology, new[] { 0 }, LoadProfile.HeavyHeat);
        Assert.Empty(warnings);
        Assert.False(string.IsNullOrWhiteSpace(LoadGenerator.HeavyProfileName));
        Assert.Equal(LoadProfile.HeavyHeat, load.CurrentProfile);

        Thread.Sleep(300);
        int activeBefore = load.ActiveThreads;
        Assert.True(activeBefore > 0);

        load.SetProfile(LoadProfile.Sse2);
        Assert.Equal(LoadProfile.Sse2, load.CurrentProfile);

        Thread.Sleep(200);
        Assert.Equal(activeBefore, load.ActiveThreads);
        Assert.Null(load.LastError);

        load.Stop();
        Assert.Equal(0, load.ActiveThreads);
    }

    [Fact]
    public void ComputeLinearFitAndSummaryCaptureTemperatureVoltageSlope()
    {
        ThermalExperimentResult result = new()
        {
            CpuName = "AMD Ryzen 7 9800X3D",
            TargetFMax = 5225,
            Settings = new ThermalExperimentSettings { TargetFMax = 5225 }
        };

        // Perfect +10 mV / 10 C slope (0.001 V/C) at constant 5420 MHz.
        for (int i = 0; i < 6; i++)
        {
            double temp = 60.0 + (i * 4.0);
            double meanV = 1.200 + (0.001 * (temp - 60.0));
            result.Samples.Add(new ThermalExperimentSample
            {
                ElapsedSeconds = i,
                Tctl = temp,
                MeanEffectiveClockMHz = 5420.0,
                MaxCoreClockMHz = 5420.0,
                MeanCoreVoltage = meanV,
                MaxCoreVoltage = meanV + 0.005,
                VddcrVdd = meanV - 0.003
            });
        }

        ThermalExperimentSummary summary = result.BuildSummary();
        Assert.Equal(6, summary.SampleCount);
        Assert.Equal(6, summary.StableClockSampleCount);
        Assert.Equal(5420.0, summary.MedianClockMHz, 2);
        Assert.Equal(10.0, summary.MeanVoltageFit.SlopeMvPer10C, 3);
        Assert.Equal(1.0, summary.MeanVoltageFit.RSquared, 4);
        Assert.Equal(10.0, summary.MaxCoreVoltageFit.SlopeMvPer10C, 3);
        Assert.Equal(20.0, summary.DeltaTempC, 2);
    }

    [Fact]
    public async Task RunThermalExperimentHeatsSwitchesToSse2RecordsCooldownAndRestoresFMax()
    {
        FakeSmuController smu = new(initialCeiling: 5450);
        double simTctl = 60.0;
        bool cooling = false;
        int tick = 0;

        FakeSensorService sensors = new(() =>
        {
            tick++;
            if (!cooling)
            {
                simTctl = Math.Min(82.0, simTctl + 1.2);
                if (tick > 22)
                {
                    cooling = true;
                }
            }
            else
            {
                simTctl = Math.Max(58.0, simTctl - 0.8);
            }

            double vid = 1.200 + ((simTctl - 58.0) * 0.001);
            return new SensorSnapshot
            {
                Timestamp = DateTime.Now,
                Tctl = simTctl,
                PackagePower = cooling ? 98.0 : 155.0,
                VddcrVdd = vid - 0.004,
                HasPerCoreVoltage = true,
                VoltageSource = "SMU PM table",
                Cores = new List<SensorCoreSample>
                {
                    new()
                    {
                        CoreId = 1,
                        CcdIndex = 0,
                        EffectiveClock = 5422.0,
                        Vid = vid,
                        Temperature = simTctl - 2.0
                    }
                }
            };
        });

        ThermalExperimentSettings settings = new()
        {
            TargetFMax = 5225,
            HeatSeconds = 5,
            CooldownSeconds = 5,
            SettleMilliseconds = 200,
            SampleIntervalMilliseconds = 150,
            SelectedCcds = new HashSet<int> { 0 }
        };

        List<ThermalExperimentSample> streamed = new();
        List<ThermalExperimentSample> heatStreamed = new();
        SweepEngine engine = new();
        ThermalExperimentResult result = await engine.RunThermalExperimentAsync(
            smu,
            sensors,
            CreateSingleCoreTopology(),
            Create9800X3D(),
            settings,
            _ => { },
            _ => { },
            streamed.Add,
            CancellationToken.None,
            eclkRatio: 1.0369,
            heatSampleReady: heatStreamed.Add);

        Assert.Equal(new uint[] { 5250, 5450 }, smu.WrittenCeilings);
        Assert.Equal(1, smu.RestoreCalls);
        Assert.Null(smu.RestoreTarget);
        Assert.True(result.RestoreSucceeded);
        Assert.NotEmpty(result.HeatSamples);
        Assert.Equal(result.HeatSamples.Count, heatStreamed.Count);
        Assert.NotEmpty(result.Samples);
        Assert.Equal(result.Samples.Count, streamed.Count);

        ThermalExperimentSummary summary = result.BuildSummary();
        Assert.True(summary.DeltaTempC > 2.0);
        Assert.True(summary.MeanVoltageFit.SlopeMvPer10C > 5.0);
    }

    [Fact]
    public void BuildThermalExperimentProducesEmptyAndPopulatedModels()
    {
        PlotModel empty = ChartBuilder.BuildThermalExperiment(null, isDemo: false);
        Assert.False(empty.IsLegendVisible);
        Assert.Empty(empty.Series);

        ThermalExperimentResult demo = DemoData.CreateThermalExperimentResult(new ThermalExperimentSettings
        {
            TargetFMax = 5225,
            HeatSeconds = 10,
            CooldownSeconds = 10
        });
        PlotModel populated = ChartBuilder.BuildThermalExperiment(demo, isDemo: true);
        Assert.True(populated.IsLegendVisible);
        Assert.Equal(4, populated.Series.OfType<LineSeries>().Count());
        Assert.DoesNotContain(populated.Axes.OfType<LinearAxis>(), a => a.Position == AxisPosition.Right);
    }

    [Fact]
    public void ComputeHeatDutyStepRampsUpBelowTargetAndThrottlesNearTarget()
    {
        double integral = 0.0;

        double farBelowDuty = SweepEngine.ComputeHeatDutyStep(62.0, 85.0, 0.5, ref integral, 0.15);
        Assert.Equal(1.0, farBelowDuty, 3);

        double approachDuty = SweepEngine.ComputeHeatDutyStep(82.0, 85.0, farBelowDuty, ref integral, 0.15);
        Assert.InRange(approachDuty, 0.5, 0.95);

        double overshootDuty = SweepEngine.ComputeHeatDutyStep(88.5, 85.0, approachDuty, ref integral, 0.15);
        Assert.True(overshootDuty < approachDuty);
        Assert.InRange(overshootDuty, 0.0, 0.35);
    }

    [Fact]
    public async Task LoadGeneratorSetHeatDutyKeepsThreadsActiveAcrossDutyTransitions()
    {
        using LoadGenerator generator = new();
        IReadOnlyList<string> warnings = generator.Start(
            CreateSingleCoreTopology(),
            new[] { 0 },
            LoadProfile.HeavyHeat);
        Assert.Empty(warnings);

        await Task.Delay(120);
        Assert.True(generator.ActiveThreads > 0);
        Assert.Equal(1.0, generator.CurrentHeatDuty, 3);

        generator.SetHeatDuty(0.5);
        Assert.Equal(LoadProfile.HeavyHeat, generator.CurrentProfile);
        Assert.Equal(0.5, generator.CurrentHeatDuty, 3);
        await Task.Delay(120);
        Assert.True(generator.ActiveThreads > 0);

        generator.SetHeatDuty(0.0);
        Assert.Equal(LoadProfile.Sse2, generator.CurrentProfile);
        Assert.Equal(0.0, generator.CurrentHeatDuty, 3);
        await Task.Delay(100);
        Assert.True(generator.ActiveThreads > 0);
    }

    [Fact]
    public void BuildThermalExperimentExcludesColdHeatStartupFromYAxisBounds()
    {
        ThermalExperimentResult result = new()
        {
            CpuName = "Test CPU",
            TargetFMax = 5225,
            TargetFMaxCeiling = 5250,
            EffectiveFMax = 5225,
            EffectiveFMaxCeiling = 5250,
            HeavyProfileName = "AVX-512 FP64 FMA + L1D",
            Settings = new ThermalExperimentSettings()
        };

        result.HeatSamples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 0.05,
            Tctl = 60.0,
            MeanCoreVoltage = 0.990,
            MaxCoreVoltage = 0.995,
            VddcrVdd = 1.000,
            MeanEffectiveClockMHz = 5100
        });
        result.HeatSamples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 2.0,
            Tctl = 82.0,
            MeanCoreVoltage = 1.150,
            MaxCoreVoltage = 1.155,
            VddcrVdd = 1.160,
            MeanEffectiveClockMHz = 5180
        });
        result.HeatSamples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 4.0,
            Tctl = 85.0,
            MeanCoreVoltage = 1.160,
            MaxCoreVoltage = 1.165,
            VddcrVdd = 1.170,
            MeanEffectiveClockMHz = 5190
        });

        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 1.0,
            Tctl = 84.0,
            MeanCoreVoltage = 1.330,
            MaxCoreVoltage = 1.335,
            VddcrVdd = 1.340,
            MeanEffectiveClockMHz = 5620
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 10.0,
            Tctl = 72.0,
            MeanCoreVoltage = 1.326,
            MaxCoreVoltage = 1.331,
            VddcrVdd = 1.336,
            MeanEffectiveClockMHz = 5620
        });

        PlotModel model = ChartBuilder.BuildThermalExperiment(result, isDemo: false);
        LinearAxis yAxis = model.Axes.OfType<LinearAxis>().First(a => a.Position == AxisPosition.Left);
        Assert.True(yAxis.Minimum >= 1.30, $"Expected Y-axis Minimum >= 1.30V, got {yAxis.Minimum:0.000}V");

        LineSeries heatSeries = model.Series.OfType<LineSeries>().First(s => s.Title == "HEAT PHASE MEAN VID");
        Assert.Equal(2, heatSeries.Points.Count);
        Assert.All(heatSeries.Points, p => Assert.True(p.Y >= 1.14));
    }

    [Fact]
    public void BuildThermalExperimentFiltersOffClockVoltageSpikeFromChart()
    {
        ThermalExperimentSettings defaults = new();
        Assert.Equal(90, defaults.TargetHeatTempC);

        ThermalExperimentResult result = new()
        {
            CpuName = "Test CPU",
            TargetFMax = 5425,
            TargetFMaxCeiling = 5450,
            EffectiveFMax = 5425,
            EffectiveFMaxCeiling = 5450,
            HeavyProfileName = "AVX-512 FP64 FMA + L1D",
            Settings = defaults
        };

        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 0.0,
            Tctl = 84.5,
            MeanCoreVoltage = 1.339,
            MaxCoreVoltage = 1.342,
            VddcrVdd = 1.345,
            MeanEffectiveClockMHz = 5618.5
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 1.2,
            Tctl = 78.0,
            MeanCoreVoltage = 1.270,
            MaxCoreVoltage = 1.275,
            VddcrVdd = 1.280,
            MeanEffectiveClockMHz = 5548.4
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 6.0,
            Tctl = 71.0,
            MeanCoreVoltage = 1.338,
            MaxCoreVoltage = 1.341,
            VddcrVdd = 1.344,
            MeanEffectiveClockMHz = 5618.1
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 15.0,
            Tctl = 63.0,
            MeanCoreVoltage = 1.337,
            MaxCoreVoltage = 1.340,
            VddcrVdd = 1.343,
            MeanEffectiveClockMHz = 5617.9
        });

        PlotModel model = ChartBuilder.BuildThermalExperiment(result, isDemo: false);
        LinearAxis yAxis = model.Axes.OfType<LinearAxis>().First(a => a.Position == AxisPosition.Left);
        Assert.True(yAxis.Minimum >= 1.31, $"Expected Y-axis Minimum >= 1.31V, got {yAxis.Minimum:0.000}V");

        LineSeries meanSeries = model.Series.OfType<LineSeries>().First(s => s.Title == "ALL-CORE MEAN VID");
        Assert.Equal(3, meanSeries.Points.Count);
        Assert.All(meanSeries.Points, p => Assert.True(p.Y >= 1.33));
    }

    [Fact]
    public async Task LoadGeneratorSupportsAvx2GameAndHeavyProfiles()
    {
        using LoadGenerator generator = new();
        IReadOnlyList<string> warnings = generator.Start(
            CreateSingleCoreTopology(),
            new[] { 0 },
            LoadProfile.Avx2Game);
        Assert.Empty(warnings);

        await Task.Delay(120);
        Assert.True(generator.ActiveThreads > 0);
        Assert.Equal(LoadProfile.Avx2Game, generator.CurrentProfile);

        generator.SetProfile(LoadProfile.Avx2Heavy);
        await Task.Delay(100);
        Assert.True(generator.ActiveThreads > 0);
        Assert.Equal(LoadProfile.Avx2Heavy, generator.CurrentProfile);

        generator.SetProfile(LoadProfile.Avx512Heavy);
        await Task.Delay(100);
        Assert.True(generator.ActiveThreads > 0);
        Assert.Equal(LoadProfile.Avx512Heavy, generator.CurrentProfile);

        generator.SetProfile(LoadProfile.Sse2);
        await Task.Delay(80);
        Assert.True(generator.ActiveThreads > 0);
        Assert.Equal(LoadProfile.Sse2, generator.CurrentProfile);
    }

    [Fact]
    public void BuildThermalExperimentPreservesThermalDroopForAvx2Profile()
    {
        ThermalExperimentResult result = new()
        {
            CpuName = "Test CPU",
            TargetFMax = 5425,
            TargetFMaxCeiling = 5450,
            EffectiveFMax = 5425,
            EffectiveFMaxCeiling = 5450,
            SampleProfile = LoadProfile.Avx2Game,
            SampleProfileName = "AVX2 游戏混合 (FP32+INT+L2)",
            HeavyProfileName = "AVX-512 FP64 FMA + L1D",
            Settings = new ThermalExperimentSettings { SampleProfile = LoadProfile.Avx2Game }
        };

        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 1.0,
            Tctl = 56.0,
            PackagePower = 92.0,
            MeanCoreVoltage = 1.310,
            MaxCoreVoltage = 1.315,
            VddcrVdd = 1.320,
            MeanEffectiveClockMHz = 5618.0
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 2.0,
            Tctl = 67.0,
            PackagePower = 104.0,
            MeanCoreVoltage = 1.298,
            MaxCoreVoltage = 1.304,
            VddcrVdd = 1.308,
            MeanEffectiveClockMHz = 5560.0
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 3.0,
            Tctl = 78.0,
            PackagePower = 114.0,
            MeanCoreVoltage = 1.280,
            MaxCoreVoltage = 1.286,
            VddcrVdd = 1.292,
            MeanEffectiveClockMHz = 5490.0
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 4.0,
            Tctl = 84.0,
            PackagePower = 122.0,
            MeanCoreVoltage = 1.268,
            MaxCoreVoltage = 1.275,
            VddcrVdd = 1.281,
            MeanEffectiveClockMHz = 5440.0
        });

        PlotModel model = ChartBuilder.BuildThermalExperiment(result, isDemo: false);
        Assert.DoesNotContain(model.Series.OfType<LineSeries>(), s => s.Title == "EFFECTIVE CLOCK");
        LineSeries meanSeries = model.Series.OfType<LineSeries>().First(s => s.Title == "ALL-CORE MEAN VID");
        Assert.Equal(4, meanSeries.Points.Count);
        ChartBuilder.ChartSeriesTag tag = Assert.IsType<ChartBuilder.ChartSeriesTag>(meanSeries.Tag);
        Assert.Equal(new[] { 5618.0, 5560.0, 5490.0, 5440.0 }, tag.PointClocksMHz);

        ThermalClockFit clockFit = result.ComputeClockFit();
        Assert.Equal(4, clockFit.PointCount);
        Assert.True(clockFit.SlopeMHzPer10C < -50.0, $"Expected negative F-T slope, got {clockFit.SlopeMHzPer10C:0.0}");

        IReadOnlyList<ThermalTempBucket> buckets = result.BuildTemperatureBuckets(5.0);
        Assert.Equal(4, buckets.Count);
        Assert.Equal(55.0, buckets[0].StartTempC);
        Assert.Equal(80.0, buckets[^1].StartTempC);
    }

    [Fact]
    public void ExportMarkdownAndCsvSupportThermalOnlyRun()
    {
        ThermalExperimentResult result = new()
        {
            CpuName = "AMD Ryzen 7 9800X3D 8-Core Processor",
            TargetFMax = 5425,
            TargetFMaxCeiling = 5450,
            EffectiveFMax = 5425,
            EffectiveFMaxCeiling = 5450,
            SampleProfile = LoadProfile.Avx2Game,
            SampleProfileName = "AVX2 游戏混合 (FP32+INT+L2)",
            HeavyProfileName = "AVX-512 FP64 FMA + L1D",
            Settings = new ThermalExperimentSettings
            {
                TargetFMax = 5425,
                TargetHeatTempC = 90,
                SampleProfile = LoadProfile.Avx2Game,
                SelectedCcds = new HashSet<int> { 0 }
            },
            Finished = DateTime.Now,
            RestoreSucceeded = true,
            HeatPeakTctl = 88.5,
            HeatPeakPower = 152.0
        };

        result.HeatSamples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 2.0,
            Tctl = 82.0,
            PackagePower = 148.0,
            MeanCoreVoltage = 1.240,
            MaxCoreVoltage = 1.245,
            VddcrVdd = 1.236,
            MeanEffectiveClockMHz = 5350.0,
            VoltageSource = "SMU PM table"
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 1.0,
            Tctl = 56.0,
            PackagePower = 94.0,
            MeanCoreVoltage = 1.318,
            MaxCoreVoltage = 1.322,
            VddcrVdd = 1.314,
            MeanEffectiveClockMHz = 5618.0,
            VoltageSource = "SMU PM table"
        });
        result.Samples.Add(new ThermalExperimentSample
        {
            ElapsedSeconds = 12.0,
            Tctl = 77.0,
            PackagePower = 112.0,
            MeanCoreVoltage = 1.298,
            MaxCoreVoltage = 1.303,
            VddcrVdd = 1.294,
            MeanEffectiveClockMHz = 5510.0,
            VoltageSource = "SMU PM table"
        });

        string tempDir = Path.Combine(Path.GetTempPath(), $"ZenVF-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string mdPath = Path.Combine(tempDir, "thermal.md");
            string csvPath = Path.Combine(tempDir, "thermal.csv");

            ChartBuilder.ExportMarkdown(null, mdPath, null, result);
            ChartBuilder.ExportCsv(null, csvPath, null, result);

            string md = File.ReadAllText(mdPath);
            Assert.Contains("AMD Ryzen 7 9800X3D 8-Core Processor", md);
            Assert.Contains("## 实验 · 温度", md);
            Assert.Contains("AVX2 游戏混合", md);
            Assert.Contains("F-T 线性拟合", md);
            Assert.Contains("55–60", md);
            Assert.Contains("75–80", md);

            string csv = File.ReadAllText(csvPath);
            Assert.Contains("# SampleProfile,AVX2 游戏混合 (FP32+INT+L2)", csv);
            Assert.Contains("# thermal_experiment_samples", csv);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RunThermalExperimentAvx2GameCapturesColdHeatAndCooldown()
    {
        FakeSmuController smu = new(5450);
        int tick = 0;
        FakeSensorService sensors = new(() =>
        {
            tick++;
            double tctl = tick <= 15 ? 52.0 + (tick * 0.4)
                : tick <= 40 ? 60.0 + ((tick - 15) * 1.1)
                : Math.Max(58.0, 86.0 - ((tick - 40) * 0.7));
            double vid = 1.290 + ((tctl - 52.0) * 0.0005);
            double clock = tctl > 75.0 ? 5540.0 : 5618.0;
            return new SensorSnapshot
            {
                Timestamp = DateTime.Now,
                Tctl = tctl,
                PackagePower = tick is > 15 and <= 40 ? 142.0 : 95.0,
                VddcrVdd = vid - 0.004,
                HasPerCoreVoltage = true,
                VoltageSource = "SMU PM table",
                Cores = new List<SensorCoreSample>
                {
                    new()
                    {
                        CoreId = 1,
                        CcdIndex = 0,
                        EffectiveClock = clock,
                        Vid = vid,
                        Temperature = tctl - 2.0
                    }
                }
            };
        });

        ThermalExperimentSettings settings = new()
        {
            TargetFMax = 5225,
            TargetHeatTempC = 85,
            HeatSeconds = 5,
            CooldownSeconds = 5,
            SettleMilliseconds = 150,
            SampleIntervalMilliseconds = 150,
            SampleProfile = LoadProfile.Avx2Game,
            SelectedCcds = new HashSet<int> { 0 }
        };

        List<LogEntry> logs = new();
        SweepEngine engine = new();
        ThermalExperimentResult result = await engine.RunThermalExperimentAsync(
            smu,
            sensors,
            CreateSingleCoreTopology(),
            Create9800X3D(),
            settings,
            logs.Add,
            _ => { },
            _ => { },
            CancellationToken.None,
            eclkRatio: 1.0369);

        Assert.True(result.RestoreSucceeded);
        Assert.Equal(LoadProfile.Avx2Game, result.SampleProfile);
        Assert.NotEmpty(result.HeatSamples);
        Assert.NotEmpty(result.Samples);
        Assert.Contains(logs, l => l.Message.Contains("[F-T 频率随温度]", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Message.Contains("[分温区实测]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunThermalExperimentAvx512HeavyIgnoresIdleGhostFrameAndTracksDroop()
    {
        FakeSmuController smu = new(5450);
        int tick = 0;
        FakeSensorService sensors = new(() =>
        {
            tick++;
            if (tick <= 2)
            {
                return new SensorSnapshot
                {
                    Timestamp = DateTime.Now,
                    Tctl = 57.0,
                    PackagePower = 31.0,
                    VddcrVdd = 0.820,
                    HasPerCoreVoltage = true,
                    VoltageSource = "SMU PM table",
                    Cores = new List<SensorCoreSample>
                    {
                        new()
                        {
                            CoreId = 1,
                            CcdIndex = 0,
                            EffectiveClock = 218.0,
                            Vid = 0.824,
                            Temperature = 55.0
                        }
                    }
                };
            }

            double tctl = Math.Min(85.0, 64.0 + ((tick - 2) * 0.9));
            double clock = 5200.0 - ((tctl - 64.0) * 1.8);
            double vid = 1.142 - ((tctl - 64.0) * 0.0002);
            return new SensorSnapshot
            {
                Timestamp = DateTime.Now,
                Tctl = tctl,
                PackagePower = 155.0,
                VddcrVdd = vid - 0.004,
                HasPerCoreVoltage = true,
                VoltageSource = "SMU PM table",
                Cores = new List<SensorCoreSample>
                {
                    new()
                    {
                        CoreId = 1,
                        CcdIndex = 0,
                        EffectiveClock = clock,
                        Vid = vid,
                        Temperature = tctl - 2.0
                    }
                }
            };
        });

        ThermalExperimentSettings settings = new()
        {
            TargetFMax = 5425,
            TargetHeatTempC = 80,
            HeatSeconds = 15,
            CooldownSeconds = 5,
            SampleIntervalMilliseconds = 150,
            SampleProfile = LoadProfile.Avx512Heavy,
            SelectedCcds = new HashSet<int> { 0 }
        };

        SweepEngine engine = new();
        ThermalExperimentResult result = await engine.RunThermalExperimentAsync(
            smu,
            sensors,
            CreateSingleCoreTopology(),
            Create9800X3D(),
            settings,
            _ => { },
            _ => { },
            _ => { },
            CancellationToken.None,
            eclkRatio: 1.0369);

        Assert.True(result.RestoreSucceeded);
        Assert.NotEmpty(result.Samples);

        ThermalExperimentSummary summary = result.BuildSummary();
        Assert.True(summary.MinClockMHz >= 5000.0, $"Expected MinClockMHz >= 5000 after ghost filter, got {summary.MinClockMHz:0.0}");

        ThermalClockFit clockFit = result.ComputeClockFit();
        Assert.True(clockFit.SlopeMHzPer10C < 0.0, $"Expected negative F-T slope, got {clockFit.SlopeMHzPer10C:0.0}");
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

    private sealed class FakeSensorService(Func<SensorSnapshot> producer) : ISensorService
    {
        public bool IsAvailable => true;
        public string? Error => null;
        public void Start() { }
        public SensorSnapshot Sample() => producer();
        public void Dispose() { }
    }
}
