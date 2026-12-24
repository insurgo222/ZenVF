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

/// <summary>Chart and legend rebuilding, chart subtitle, eCLK display.</summary>
public sealed partial class MainViewModel
{
    public void RefreshChartsForTheme()
    {
        RebuildCharts(_currentRun, IsDemo);
        RebuildSingleCoreChart(IsDemo);
        RebuildThermalChart(IsDemo);
    }

    private void RebuildCharts(SweepRunResult? result, bool isDemo)
    {
        PlotModel = ChartBuilder.Build(result, isDemo);
        PerCorePlotModel = ChartBuilder.BuildPerCore(result, isDemo);
        PerCoreLegend = ChartBuilder.BuildCoreLegend(PerCorePlotModel);
    }

    private void RebuildSingleCoreChart(bool isDemo)
    {
        SingleCorePlotModel = ChartBuilder.BuildPerCore(_singleCoreRun, isDemo, true);
        SingleCoreLegend = ChartBuilder.BuildCoreLegend(SingleCorePlotModel);
    }

    private void RebuildThermalChart(bool isDemo)
    {
        ThermalPlotModel = ChartBuilder.BuildThermalExperiment(_thermalRun, isDemo);
    }

    private void RefreshHasResult()
    {
        HasResult = (_currentRun?.CoreVoltages.Count > 0)
            || (_singleCoreRun?.CoreVoltages.Count > 0)
            || (_thermalRun?.Samples.Count > 0)
            || (_thermalRun?.HeatSamples.Count > 0);
        OnPropertyChanged(nameof(CanShowCoreVoltages));
    }

    private void UpdateThermalSummary(ThermalExperimentResult? run)
    {
        if (run is null || (run.Samples.Count == 0 && run.HeatSamples.Count == 0))
        {
            ThermalSummaryText = "选择采样指令集与目标温度，观测频率/电压随温度的实际变化。";
            return;
        }

        string profileLabel = string.IsNullOrWhiteSpace(run.SampleProfileName)
            ? LoadGenerator.DescribeProfile(run.SampleProfile)
            : run.SampleProfileName;

        if (run.Samples.Count == 0 && run.HeatSamples.Count > 0)
        {
            ThermalExperimentSample latest = run.HeatSamples[^1];
            ThermalSummaryText =
                $"蓄热中 ({run.HeavyProfileName}) · 峰值 {Math.Max(run.HeatPeakTctl, latest.Tctl):0.0} °C · {Math.Max(run.HeatPeakPower, latest.PackagePower):0} W（已记录 {run.HeatSamples.Count} 样本）";
            return;
        }

        ThermalExperimentSummary summary = run.BuildSummary();
        if (summary.SampleCount == 0)
        {
            ThermalSummaryText = $"目标 {run.TargetFMax} MHz · {profileLabel} · 暂无有效样本";
            return;
        }

        ThermalClockFit clockFit = run.ComputeClockFit();
        string clockText = clockFit.PointCount >= 2
            ? $" · 温差频差 {clockFit.HighTempMeanClockMHz - clockFit.LowTempMeanClockMHz:+0;-0;0} MHz"
            : string.Empty;
        string fitText = summary.MeanVoltageFit.PointCount >= 2
            ? $" · V-T {summary.MeanVoltageFit.SlopeMvPer10C:+0.0;-0.0;0.0} mV/10°C（R²={summary.MeanVoltageFit.RSquared:0.00}）"
            : string.Empty;
        ThermalSummaryText =
            $"{profileLabel} · {summary.MedianClockMHz:0} MHz（{summary.MinClockMHz:0}–{summary.MaxClockMHz:0}）· Tctl {summary.MinTempC:0.0}–{summary.MaxTempC:0.0} °C{clockText}{fitText}";
    }

    private void RefineEclkFromSweep(SweepRunResult run)
    {
        List<double> sweepSamples = run.BusSpeedSamples.Count > 0
            ? run.BusSpeedSamples
            : run.CoreVoltages.Select(f => f.BusSpeedMHz).Where(SensorValueSanity.IsPlausibleClock).ToList();

        if (sweepSamples.Count < 5)
        {
            ApplySessionEclk(run);
            return;
        }

        EclkDetector.Estimate refined = EclkDetector.DetectBusSpeed(sweepSamples);
        double? previousRatio = _startupEclkRatio;

        if (refined.Detected)
        {
            run.EclkRatio = refined.Ratio;
            run.EclkSampleCount = refined.SampleCount;
            _startupEclkRatio = refined.Ratio;
            _startupEclkSamples = refined.SampleCount;
            _startupEclkBusMHz = refined.RawBclkMHz;
            _startupEclkSpreadMHz = refined.SpreadMHz;
            _startupEclkInliers = refined.InlierCount;

            if (previousRatio is null || Math.Abs(previousRatio.Value - refined.Ratio) >= 0.00005)
            {
                string prevText = previousRatio is double prev ? $"{prev * 100:0.00} MHz" : "未检测";
                Log(LogLevel.Success,
                    $"eCLK 扫描复核修正：{prevText} → {refined.BclkMHz:0.00} MHz（核心均值 {refined.RawBclkMHz:0.000} MHz，IQR {refined.SpreadMHz:0.000} MHz，保留 {refined.InlierCount}/{refined.SampleCount} 样本）。");
            }
            else
            {
                Log(LogLevel.Info,
                    $"eCLK 扫描复核确认：{refined.BclkMHz:0.00} MHz（核心均值 {refined.RawBclkMHz:0.000} MHz，IQR {refined.SpreadMHz:0.000} MHz，保留 {refined.InlierCount}/{refined.SampleCount} 样本）。");
            }
        }
        else if (refined.SpreadMHz <= EclkDetector.MaxSpreadMHz)
        {
            run.EclkRatio = null;
            run.EclkSampleCount = null;
            _startupEclkRatio = null;
            _startupEclkSamples = 0;
            _startupEclkBusMHz = refined.RawBclkMHz;
            _startupEclkSpreadMHz = refined.SpreadMHz;
            _startupEclkInliers = refined.InlierCount;

            if (previousRatio is double prev)
            {
                Log(LogLevel.Info,
                    $"eCLK 扫描复核修正：启动初值 {prev * 100:0.00} MHz 更正为未检测到 eCLK（整场核心均值 {refined.RawBclkMHz:0.000} MHz，IQR {refined.SpreadMHz:0.000} MHz，保留 {refined.InlierCount}/{refined.SampleCount} 样本）。");
            }
        }
        else
        {
            ApplySessionEclk(run);
        }
    }

    private void ApplySessionEclk(SweepRunResult result)
    {
        if (result.EclkRatio is null && _startupEclkRatio is double ratio)
        {
            result.EclkRatio = ratio;
            result.EclkSampleCount = _startupEclkSamples;
        }
    }

    private void ApplyEclk(SweepRunResult? result)
    {
        double? ratio = result?.EclkRatio ?? _startupEclkRatio;
        int sampleCount = result?.EclkSampleCount ?? _startupEclkSamples;
        if (ratio is double detectedRatio && Math.Abs(detectedRatio - 1.0) >= 0.002)
        {
            IsEclkDetected = true;
            EclkText = $"eCLK {FormatEclkBclk(detectedRatio)} MHz";
            string sampleText = _startupEclkInliers > 0
                ? $"保留 {_startupEclkInliers}/{sampleCount} 样本"
                : $"{sampleCount} 个样本";
            string detailLine = _startupEclkBusMHz > 0
                ? $"LHM Bus Speed 核心均值 {_startupEclkBusMHz:0.000} MHz → BCLK2 {FormatEclkBclk(detectedRatio)} MHz（×{detectedRatio:0.00000}，IQR {_startupEclkSpreadMHz:0.000} MHz，{sampleText}）。"
                : $"BCLK2 {FormatEclkBclk(detectedRatio)} MHz（eCLK 倍率 {detectedRatio:0.00000}，{sampleText}）。";

            EclkTooltip =
                $"已检测到外部时钟发生器（eCLK，MAD 离群剔除后的 Bus Speed 核心均值）。\n" +
                $"{detailLine}\n" +
                "图表横轴使用实测有效频率；扫描受限判断、每核电压窗口的档位/标题与导出标签按“设定频率 × eCLK 倍率”换算实际频率。";
            return;
        }

        IsEclkDetected = false;
        EclkText = "eCLK —";
        EclkTooltip = "未检测到 eCLK（Bus Speed 接近 100.0 MHz 或不可用）。频率标签按设定频率显示。";
    }

    private void UpdateChartSubtitle(SweepRunResult? result)
    {
        result ??= _currentRun;
        int allSteps = result?.CoreVoltages.Count ?? 0;
        int allCores = CountDistinctCores(result);
        int singleSteps = _singleCoreRun?.CoreVoltages.Count ?? 0;
        int singleCores = CountDistinctCores(_singleCoreRun);
        int? stockActual = result?.StockFMax ?? _singleCoreRun?.StockFMax;
        string stock = stockActual is int stockValue
            ? $" · 基准 {stockValue} MHz"
            : string.Empty;

        string cpuName = result?.CpuName ?? _singleCoreRun?.CpuName ?? CpuName;
        string subtitle;
        if (allSteps > 0)
        {
            subtitle = $"{cpuName} · 全核 {allSteps} 档 · {allCores} 核 · {result!.LoadProfileName}{stock}";
        }
        else if (singleSteps > 0)
        {
            subtitle = $"{cpuName} · 单核 {singleSteps} 档 · {singleCores} 核 · {_singleCoreRun!.LoadProfileName}{stock}";
        }
        else
        {
            subtitle = $"{cpuName} · 等待扫描数据{stock}";
        }

        if (allSteps > 0 && singleSteps > 0)
        {
            subtitle += $" · 单核 {singleSteps} 档";
        }

        ChartSubtitle = subtitle;
    }

    private static int CountDistinctCores(SweepRunResult? result)
    {
        return result?.CoreVoltages
            .SelectMany(f => f.Cores)
            .Select(c => (c.CcdIndex, c.CoreId))
            .Distinct()
            .Count() ?? 0;
    }

    private static string FormatEclkBclk(double ratio)
    {
        return (ratio * 100.0).ToString("0.###", CultureInfo.InvariantCulture);
    }
}
