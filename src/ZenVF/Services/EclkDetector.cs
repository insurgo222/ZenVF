namespace ZenVF.Services;

/// <summary>
/// Estimates the external clock (eCLK / BCLK2) ratio at startup from passive
/// LibreHardwareMonitor <c>Bus Speed</c> readings without running any CPU load.
/// Uses the sample median, MAD (median absolute deviation) outlier rejection,
/// and core-cluster trimmed mean so preemption spikes under heavy background
/// load or minor spread-spectrum jitter near 100.0 MHz never distort the
/// reading, while genuine async eCLK rounds cleanly to two decimal places.
/// </summary>
public static class EclkDetector
{
    public const double MinimumDeviationMHz = 0.50;
    public const double MinimumBusMHz = 90.0;
    public const double MaximumBusMHz = 135.0;
    public const double MaxSpreadMHz = 2.0;
    public const double MinInlierBandMHz = 0.15;

    public readonly record struct Estimate(
        bool Detected,
        double Ratio,
        double BclkMHz,
        double RawBclkMHz,
        double SpreadMHz,
        int SampleCount,
        int InlierCount);

    public static Estimate DetectBusSpeed(IEnumerable<double> busSpeedSamples)
    {
        List<double> valid = busSpeedSamples
            .Where(v => !double.IsNaN(v) && !double.IsInfinity(v) && v is >= MinimumBusMHz and <= MaximumBusMHz)
            .OrderBy(v => v)
            .ToList();

        if (valid.Count == 0)
        {
            return new Estimate(false, 1.0, 100.0, 0, 0, 0, 0);
        }

        double median = Percentile(valid, 0.50);
        double spread = Percentile(valid, 0.75) - Percentile(valid, 0.25);

        List<double> deviations = valid
            .Select(v => Math.Abs(v - median))
            .OrderBy(d => d)
            .ToList();
        double mad = Percentile(deviations, 0.50);
        double band = Math.Max(MinInlierBandMHz, 2.5 * mad);
        List<double> inliers = valid
            .Where(v => Math.Abs(v - median) <= band)
            .ToList();
        double rawBclk = inliers.Count > 0 ? inliers.Average() : median;

        if (spread > MaxSpreadMHz || Math.Abs(rawBclk - 100.0) < MinimumDeviationMHz)
        {
            return new Estimate(false, 1.0, 100.0, rawBclk, spread, valid.Count, inliers.Count);
        }

        double bclkMHz = Math.Round(rawBclk, 2, MidpointRounding.AwayFromZero);
        double ratio = Math.Round(bclkMHz / 100.0, 5);
        return new Estimate(true, ratio, bclkMHz, rawBclk, spread, valid.Count, inliers.Count);
    }

    public static bool HasStartupConverged(
        IEnumerable<double> busSpeedSamples,
        int minSamples = 5,
        double maxStableSpreadMHz = 0.05)
    {
        Estimate estimate = DetectBusSpeed(busSpeedSamples);
        return estimate.SampleCount >= minSamples && estimate.SpreadMHz <= maxStableSpreadMHz;
    }

    private static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0)
        {
            return 0;
        }

        if (sorted.Count == 1)
        {
            return sorted[0];
        }

        double index = Math.Clamp(p, 0.0, 1.0) * (sorted.Count - 1);
        int lower = (int)Math.Floor(index);
        int upper = (int)Math.Ceiling(index);
        if (lower == upper)
        {
            return sorted[lower];
        }

        double weight = index - lower;
        return sorted[lower] + ((sorted[upper] - sorted[lower]) * weight);
    }
}
