using ZenVF.Services;

namespace ZenVF.Tests;

public class EclkDetectorTests
{
    [Fact]
    public void Detects10369FromRealWorldBusSpeedSamples()
    {
        double[] samples =
        [
            103.688, 103.688, 103.689, 103.687, 103.688,
            100.000, // single outlier should not defeat median
            103.688, 103.688, 103.689, 105.200
        ];

        var estimate = EclkDetector.DetectBusSpeed(samples);

        Assert.True(estimate.Detected);
        Assert.Equal(103.69, estimate.BclkMHz, 2);
        Assert.Equal(1.0369, estimate.Ratio, 5);
        Assert.Equal(samples.Length, estimate.SampleCount);
    }

    [Theory]
    [InlineData(100.0)]
    [InlineData(100.25)]
    [InlineData(99.75)]
    public void IgnoresStock100MHzAndMinorSpreadSpectrum(double busMHz)
    {
        var estimate = EclkDetector.DetectBusSpeed(new[] { busMHz, busMHz + 0.01, busMHz - 0.01 });

        Assert.False(estimate.Detected);
        Assert.Equal(1.0, estimate.Ratio);
    }

    [Fact]
    public void DetectsUnderclockedBusSpeed()
    {
        var estimate = EclkDetector.DetectBusSpeed(new[] { 98.501, 98.499, 98.500 });

        Assert.True(estimate.Detected);
        Assert.Equal(98.50, estimate.BclkMHz, 2);
        Assert.Equal(0.985, estimate.Ratio, 5);
    }

    [Fact]
    public void RejectsWildlyUnstableReadings()
    {
        double[] samples = [100.0, 106.0, 100.0, 106.0, 100.0, 106.0];

        var estimate = EclkDetector.DetectBusSpeed(samples);

        Assert.False(estimate.Detected);
        Assert.True(estimate.SpreadMHz > EclkDetector.MaxSpreadMHz);
    }

    [Fact]
    public void IgnoresEmptyAndOutOfRangeSamples()
    {
        Assert.False(EclkDetector.DetectBusSpeed(Array.Empty<double>()).Detected);
        Assert.False(EclkDetector.DetectBusSpeed(new[] { 0.0, 50.0, 200.0, double.NaN }).Detected);
    }

    [Fact]
    public void MadFilterRejectsOneSidedPreemptionSpikesUnderLoad()
    {
        double[] samples =
        [
            103.688, 103.688, 103.689, 103.687,
            103.688, 103.688, 103.689, 103.688,
            103.100, 103.200, 103.050 // preemption spikes dragging naive averages down
        ];

        var estimate = EclkDetector.DetectBusSpeed(samples);

        Assert.True(estimate.Detected);
        Assert.Equal(103.69, estimate.BclkMHz, 2);
        Assert.Equal(8, estimate.InlierCount);
        Assert.Equal(11, estimate.SampleCount);
    }

    [Fact]
    public void HasStartupConvergedRequiresMinimumSamplesAndTightSpread()
    {
        Assert.False(EclkDetector.HasStartupConverged(new[] { 103.688, 103.688, 103.688, 103.688 }));
        Assert.False(EclkDetector.HasStartupConverged(new[] { 103.50, 103.60, 103.70, 103.80, 103.90 }));
        Assert.True(EclkDetector.HasStartupConverged(new[] { 103.688, 103.689, 103.687, 103.688, 103.688 }));
    }
}
