using OxyPlot;
using OxyPlot.Annotations;
using ZenVF.Models;
using ZenVF.Services;

namespace ZenVF.Tests;

public class ChartBuilderTests
{
    private static SweepRunResult CreateResultWithStockFMax(int stock = 5225, int ceiling = 5250)
    {
        SweepSettings settings = new()
        {
            StartFMax = stock,
            EndFMax = stock - 200,
            StepMHz = 100,
            WarmupSeconds = 1,
            SampleSeconds = 1,
            SelectedCcds = [0]
        };

        SweepSeries series = new()
        {
            CcdIndex = 0,
            Label = "CCD0 | MAX CORE"
        };
        series.Add(new SweepPoint
        {
            CcdIndex = 0,
            CoreId = 1,
            RequestedFMax = stock,
            EffectiveFMax = stock,
            RequestedFMaxCeiling = ceiling,
            EffectiveFMaxCeiling = ceiling,
            ClockMHz = stock,
            Voltage = 1.24,
            Temperature = 65.0,
            PackagePower = 90.0,
            SampleCount = 5
        });

        SweepRunResult result = new()
        {
            CpuName = "AMD Ryzen 7 9800X3D",
            StockFMax = stock,
            StockFMaxCeiling = ceiling,
            FMaxCeilingOffsetMHz = ceiling - stock,
            Settings = settings,
            Series = [series]
        };

        result.CoreVoltages.Add(new FrequencyCoreVoltages
        {
            RequestedFMax = stock,
            EffectiveFMax = stock,
            RequestedFMaxCeiling = ceiling,
            EffectiveFMaxCeiling = ceiling,
            Cores =
            [
                new CoreVoltageSample
                {
                    CoreId = 1,
                    CcdIndex = 0,
                    ClockMHz = stock,
                    Voltage = 1.24,
                    Temperature = 65.0,
                    SampleCount = 5
                }
            ]
        });

        return result;
    }

    private static bool HasStockAnnotation(PlotModel model) =>
        model.Annotations
            .OfType<TextAnnotation>()
            .Any(a => a.Text is not null &&
                      (a.Text.Contains("STOCK", StringComparison.OrdinalIgnoreCase) ||
                       a.Text.Contains("SMU CEILING", StringComparison.OrdinalIgnoreCase)));

    [Fact]
    public void BuildDoesNotIncludeStockOrSmuCeilingAnnotations()
    {
        PlotModel model = ChartBuilder.Build(CreateResultWithStockFMax(), isDemo: false);

        Assert.NotEmpty(model.Series);
        Assert.False(HasStockAnnotation(model));
    }

    [Fact]
    public void BuildPerCoreDoesNotIncludeStockOrSmuCeilingAnnotations()
    {
        SweepRunResult result = CreateResultWithStockFMax();

        PlotModel perCore = ChartBuilder.BuildPerCore(result, isDemo: false, singleCoreLoad: false);
        Assert.NotEmpty(perCore.Series);
        Assert.False(HasStockAnnotation(perCore));

        PlotModel singleCore = ChartBuilder.BuildPerCore(result, isDemo: false, singleCoreLoad: true);
        Assert.NotEmpty(singleCore.Series);
        Assert.False(HasStockAnnotation(singleCore));
        Assert.Contains(singleCore.Annotations.OfType<TextAnnotation>(), a => a.Text == "SINGLE-CORE LOAD");
    }
}
