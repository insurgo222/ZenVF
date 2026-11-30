using ZenVF.Services;

namespace ZenVF.Models;

public sealed class ThermalExperimentSettings
{
    public int TargetFMax { get; set; } = 5225;
    public int TargetHeatTempC { get; set; } = 90;
    public int HeatSeconds { get; set; } = 20;
    public int CooldownSeconds { get; set; } = 25;
    public int SettleMilliseconds { get; set; } = 200;
    public int SampleIntervalMilliseconds { get; set; } = 150;
    public LoadProfile SampleProfile { get; set; } = LoadProfile.Sse2;
    public HashSet<int> SelectedCcds { get; set; } = new() { 0 };

    public int ApproximateDurationSeconds => SampleProfile switch
    {
        LoadProfile.Avx2Heavy or LoadProfile.Avx512Heavy => Math.Max(15, HeatSeconds) + 2,
        LoadProfile.Avx2Game => 6 + Math.Max(1, HeatSeconds) + Math.Max(1, CooldownSeconds) + 2,
        _ => Math.Max(1, HeatSeconds) + Math.Max(1, CooldownSeconds) + 2
    };

    public string? Validate(int? stockFMax, int? baseClockMHz = null, int? currentFMax = null)
    {
        if (TargetFMax < 2000)
        {
            return "温度实验目标频率不能低于 2000 MHz。";
        }

        if (TargetHeatTempC is < 50 or > 92)
        {
            return "恒温蓄热目标温度应在 50–92 °C 之间。";
        }

        if (HeatSeconds is < 5 or > 120)
        {
            return "蓄热时间应在 5–120 秒之间。";
        }

        if (CooldownSeconds is < 5 or > 120)
        {
            return "降温采样时间应在 5–120 秒之间。";
        }

        if (SettleMilliseconds is < 0 or > 5000)
        {
            return "切回稳态等待应在 0–5000 毫秒之间。";
        }

        if (SelectedCcds.Count == 0)
        {
            return "至少选择一个 CCD。";
        }

        if (stockFMax is int stock)
        {
            if (TargetFMax > stock + 200)
            {
                return $"温度实验目标频率超出建议上限（默认最高 +200 MHz = {stock + 200} MHz）。";
            }

            int minFreq = baseClockMHz ?? (stock - 1000);
            if (TargetFMax < minFreq)
            {
                return $"温度实验目标频率不能低于 {minFreq} MHz。";
            }
        }
        else if (currentFMax is int current)
        {
            if (TargetFMax > current)
            {
                return $"未识别的 CPU 型号：目标频率不能高于当前最高频率 {current} MHz。";
            }
        }
        else
        {
            return "未识别的 CPU 型号，且无法读取当前最高频率，不能确定安全上限。";
        }

        return null;
    }
}

public sealed class ThermalExperimentSample
{
    public double ElapsedSeconds { get; init; }
    public double Tctl { get; init; }
    public double PackagePower { get; init; }
    public double VddcrVdd { get; init; }
    public double MaxCoreVoltage { get; init; }
    public double MeanCoreVoltage { get; init; }
    public int MaxCoreDisplayId { get; init; }
    public int MaxCoreCcdIndex { get; init; }
    public double MeanEffectiveClockMHz { get; init; }
    public double MaxCoreClockMHz { get; init; }
    public string VoltageSource { get; init; } = "未知";
    public DateTime Timestamp { get; init; } = DateTime.Now;
}

public readonly record struct ThermalLinearFit(
    double SlopeMvPer10C,
    double InterceptV,
    double RSquared,
    int PointCount);

public readonly record struct ThermalClockFit(
    double SlopeMHzPer10C,
    double RSquared,
    double HighTempMeanClockMHz,
    double LowTempMeanClockMHz,
    int PointCount);

public readonly record struct ThermalTempBucket(
    double StartTempC,
    double EndTempC,
    int Count,
    double MeanClockMHz,
    double MeanVoltageV,
    double MeanPowerW);

public sealed record ThermalExperimentSummary(
    int SampleCount,
    int StableClockSampleCount,
    double MedianClockMHz,
    double MinClockMHz,
    double MaxClockMHz,
    double MinTempC,
    double MaxTempC,
    double DeltaTempC,
    ThermalLinearFit MeanVoltageFit,
    ThermalLinearFit MaxCoreVoltageFit,
    double HighTempMeanV,
    double LowTempMeanV);

public sealed class ThermalExperimentResult
{
    public required string CpuName { get; init; }
    public int TargetFMax { get; init; }
    public int TargetFMaxCeiling { get; init; }
    public int EffectiveFMax { get; init; }
    public int EffectiveFMaxCeiling { get; init; }
    public string HeavyProfileName { get; init; } = string.Empty;
    public LoadProfile SampleProfile { get; init; } = LoadProfile.Sse2;
    public string SampleProfileName { get; init; } = "128-bit SSE2";
    public required ThermalExperimentSettings Settings { get; init; }
    public DateTime Started { get; init; } = DateTime.Now;
    public DateTime? Finished { get; set; }
    public bool? RestoreSucceeded { get; set; }
    public double? EclkRatio { get; set; }
    public string? VoltageSource { get; set; }
    public double HeatPeakTctl { get; set; }
    public double HeatPeakPower { get; set; }
    public double HoldTargetTempC { get; set; }
    public int HoldSampleCount { get; set; }
    public double HoldMeanTempC { get; set; }
    public double HoldMeanClockMHz { get; set; }
    public double HoldMeanVoltageV { get; set; }
    public double HoldMeanPowerW { get; set; }
    public bool HeatEndedEarlyByThermalHeadroom { get; set; }
    public string? Note { get; set; }
    public List<ThermalExperimentSample> HeatSamples { get; } = new();
    public List<ThermalExperimentSample> Samples { get; } = new();

    private static (double SlopePerX, double Intercept, double RSquared) ComputeOls(IReadOnlyList<(double X, double Y)> valid)
    {
        double meanX = valid.Average(p => p.X);
        double meanY = valid.Average(p => p.Y);
        double sxx = 0;
        double sxy = 0;
        double syy = 0;
        foreach ((double x, double y) in valid)
        {
            double dx = x - meanX;
            double dy = y - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
        }

        if (sxx <= 1e-9)
        {
            return (0, meanY, 0);
        }

        double slopePerX = sxy / sxx;
        double intercept = meanY - (slopePerX * meanX);
        double rSquared = syy > 1e-12
            ? Math.Clamp((sxy * sxy) / (sxx * syy), 0, 1)
            : 0;
        return (slopePerX, intercept, rSquared);
    }

    public static ThermalLinearFit ComputeLinearFit(IEnumerable<(double TempC, double VoltageV)> points)
    {
        List<(double TempC, double VoltageV)> valid = points
            .Where(p => p.TempC > 0
                        && double.IsFinite(p.TempC)
                        && SensorValueSanity.IsPlausibleVoltage(p.VoltageV))
            .ToList();
        if (valid.Count < 2)
        {
            return new ThermalLinearFit(0, 0, 0, valid.Count);
        }

        (double slopePerC, double intercept, double rSquared) = ComputeOls(valid);
        return new ThermalLinearFit(slopePerC * 1000.0 * 10.0, intercept, rSquared, valid.Count);
    }

    public ThermalClockFit ComputeClockFit()
    {
        List<ThermalExperimentSample> valid = Samples
            .Where(s => s.Tctl > 0
                        && double.IsFinite(s.Tctl)
                        && SensorValueSanity.IsPlausibleClock(s.MeanEffectiveClockMHz))
            .OrderBy(s => s.Tctl)
            .ToList();
        if (valid.Count < 2)
        {
            double fallbackClock = valid.Count == 1 ? valid[0].MeanEffectiveClockMHz : 0;
            return new ThermalClockFit(0, 0, fallbackClock, fallbackClock, valid.Count);
        }

        List<(double Tctl, double Clock)> points = valid
            .Select(s => (s.Tctl, s.MeanEffectiveClockMHz))
            .ToList();
        (double slopePerC, _, double rSquared) = ComputeOls(points);

        int tailCount = Math.Max(1, (int)Math.Ceiling(valid.Count * 0.15));
        double lowTempMeanClock = valid.Take(tailCount).Average(s => s.MeanEffectiveClockMHz);
        double highTempMeanClock = valid.Skip(Math.Max(0, valid.Count - tailCount)).Average(s => s.MeanEffectiveClockMHz);
        return new ThermalClockFit(slopePerC * 10.0, rSquared, highTempMeanClock, lowTempMeanClock, valid.Count);
    }

    public IReadOnlyList<ThermalTempBucket> BuildTemperatureBuckets(double bucketSizeC = 5.0)
    {
        double step = bucketSizeC > 0 ? bucketSizeC : 5.0;
        return Samples
            .Where(s => s.Tctl > 0
                        && double.IsFinite(s.Tctl)
                        && SensorValueSanity.IsPlausibleClock(s.MeanEffectiveClockMHz)
                        && SensorValueSanity.IsPlausibleVoltage(s.MeanCoreVoltage))
            .GroupBy(s => Math.Floor(s.Tctl / step) * step)
            .OrderBy(g => g.Key)
            .Select(g => new ThermalTempBucket(
                g.Key,
                g.Key + step,
                g.Count(),
                g.Average(s => s.MeanEffectiveClockMHz),
                g.Average(s => s.MeanCoreVoltage),
                g.Average(s => Math.Max(0, s.PackagePower))))
            .ToList();
    }

    public ThermalExperimentSummary BuildSummary()
    {
        List<ThermalExperimentSample> valid = Samples
            .Where(s => s.Tctl > 0
                        && SensorValueSanity.IsPlausibleClock(s.MeanEffectiveClockMHz)
                        && SensorValueSanity.IsPlausibleVoltage(s.MeanCoreVoltage))
            .ToList();
        if (valid.Count == 0)
        {
            return new ThermalExperimentSummary(
                0, 0, 0, 0, 0, 0, 0, 0,
                default, default, 0, 0);
        }

        double[] clocks = valid.Select(s => s.MeanEffectiveClockMHz).OrderBy(c => c).ToArray();
        double medianClock = clocks.Length % 2 == 0
            ? (clocks[(clocks.Length / 2) - 1] + clocks[clocks.Length / 2]) / 2.0
            : clocks[clocks.Length / 2];

        List<ThermalExperimentSample> stable = valid
            .Where(s => Math.Abs(s.MeanEffectiveClockMHz - medianClock) <= 10.0)
            .ToList();
        List<ThermalExperimentSample> fitSamples = SampleProfile == LoadProfile.Sse2 && stable.Count >= 2
            ? stable
            : valid;

        double minTemp = fitSamples.Min(s => s.Tctl);
        double maxTemp = fitSamples.Max(s => s.Tctl);
        ThermalLinearFit meanFit = ComputeLinearFit(fitSamples.Select(s => (s.Tctl, s.MeanCoreVoltage)));
        ThermalLinearFit maxCoreFit = ComputeLinearFit(fitSamples
            .Where(s => SensorValueSanity.IsPlausibleVoltage(s.MaxCoreVoltage))
            .Select(s => (s.Tctl, s.MaxCoreVoltage)));

        int tailCount = Math.Max(1, (int)Math.Ceiling(fitSamples.Count * 0.15));
        List<ThermalExperimentSample> byTemp = fitSamples.OrderBy(s => s.Tctl).ToList();
        double lowTempMeanV = byTemp.Take(tailCount).Average(s => s.MeanCoreVoltage);
        double highTempMeanV = byTemp.Skip(Math.Max(0, byTemp.Count - tailCount)).Average(s => s.MeanCoreVoltage);

        return new ThermalExperimentSummary(
            valid.Count,
            stable.Count,
            medianClock,
            clocks[0],
            clocks[^1],
            minTemp,
            maxTemp,
            maxTemp - minTemp,
            meanFit,
            maxCoreFit,
            highTempMeanV,
            lowTempMeanV);
    }
}
