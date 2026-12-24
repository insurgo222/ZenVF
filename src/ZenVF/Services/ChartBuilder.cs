using System.Globalization;
using System.Text;
using OxyPlot;
using WpfColor = System.Windows.Media.Color;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Legends;
using OxyPlot.Series;
using ZenVF.Models;

namespace ZenVF.Services;

public static class ChartBuilder
{
    private static OxyColor Background = OxyColor.Parse("#0E1317");
    private static OxyColor PlotBackground = OxyColor.Parse("#0E1317");
    private static OxyColor Grid = OxyColor.Parse("#1E262C");
    private static OxyColor MinorGrid = OxyColor.Parse("#171E23");
    private static OxyColor AxisLine = OxyColor.Parse("#3A4650");
    private static OxyColor Text = OxyColor.Parse("#E6EDF2");
    private static OxyColor Muted = OxyColor.Parse("#9AA8B3");
    private static OxyColor Yellow = OxyColor.Parse("#C87533");
    private static OxyColor Blue = OxyColor.Parse("#5BC0BE");
    private static OxyColor BlueLight = OxyColor.Parse("#8AD8D6");
    private static OxyColor MarkerStrokeColor = OxyColor.Parse("#0E1317");
    private static OxyColor LegendBackground = OxyColor.FromAColor(220, Background);
    private static OxyColor LegendBorder = Grid;
    private static OxyColor LegendTextColor = Text;

    // Die-world series inks: copper, oxide, passivation, gold, violet and
    // steel. Adjacent entries alternate warm/cool so overlapping per-core
    // lines stay separable.
    private static OxyColor[] CorePalette =
    {
        OxyColor.Parse("#5BC0BE"),
        OxyColor.Parse("#C87533"),
        OxyColor.Parse("#7FBF9A"),
        OxyColor.Parse("#D8A84A"),
        OxyColor.Parse("#8E9BFF"),
        OxyColor.Parse("#E0715B"),
        OxyColor.Parse("#B48FD8"),
        OxyColor.Parse("#75A7D8"),
        OxyColor.Parse("#C7B45A"),
        OxyColor.Parse("#6FCFC9"),
        OxyColor.Parse("#D88FA8"),
        OxyColor.Parse("#9ACB8A"),
        OxyColor.Parse("#D0A46A"),
        OxyColor.Parse("#A8B3C4"),
        OxyColor.Parse("#8AD8FF"),
        OxyColor.Parse("#C9A227")
    };

    private static OxyColor[] CcdPalette =
    {
        Blue,
        OxyColor.Parse("#C87533"),
        OxyColor.Parse("#7FBF9A"),
        OxyColor.Parse("#D8A84A"),
        OxyColor.Parse("#B48FD8"),
        OxyColor.Parse("#75A7D8")
    };

    public static void ApplyTheme(bool dark, WpfColor accent)
    {
        OxyColor accentColor = OxyColor.FromRgb(accent.R, accent.G, accent.B);
        if (dark)
        {
            Background = OxyColor.Parse("#0E1317");
            PlotBackground = OxyColor.Parse("#0E1317");
            Grid = OxyColor.Parse("#1E262C");
            MinorGrid = OxyColor.Parse("#171E23");
            AxisLine = OxyColor.Parse("#3A4650");
            Text = OxyColor.Parse("#E6EDF2");
            Muted = OxyColor.Parse("#9AA8B3");
            Yellow = OxyColor.Parse("#C87533");
            MarkerStrokeColor = OxyColor.Parse("#0E1317");
            CorePalette = new[]
            {
                accentColor,
                OxyColor.Parse("#C87533"),
                OxyColor.Parse("#7FBF9A"),
                OxyColor.Parse("#D8A84A"),
                OxyColor.Parse("#8E9BFF"),
                OxyColor.Parse("#E0715B"),
                OxyColor.Parse("#B48FD8"),
                OxyColor.Parse("#75A7D8"),
                OxyColor.Parse("#C7B45A"),
                OxyColor.Parse("#6FCFC9"),
                OxyColor.Parse("#D88FA8"),
                OxyColor.Parse("#9ACB8A"),
                OxyColor.Parse("#D0A46A"),
                OxyColor.Parse("#A8B3C4"),
                OxyColor.Parse("#8AD8FF"),
                OxyColor.Parse("#C9A227")
            };
        }
        else
        {
            Background = OxyColor.Parse("#F7F8F8");
            PlotBackground = OxyColor.Parse("#FBFCFC");
            Grid = OxyColor.Parse("#DDE3E7");
            MinorGrid = OxyColor.Parse("#EDF0F2");
            AxisLine = OxyColor.Parse("#A9B4BC");
            Text = OxyColor.Parse("#10161B");
            Muted = OxyColor.Parse("#55636E");
            Yellow = OxyColor.Parse("#8A6100");
            MarkerStrokeColor = OxyColor.Parse("#FBFCFC");
            CorePalette = new[]
            {
                accentColor,
                OxyColor.Parse("#9A4E12"),
                OxyColor.Parse("#2F7A55"),
                OxyColor.Parse("#8A6100"),
                OxyColor.Parse("#4A5BB5"),
                OxyColor.Parse("#A63A2B"),
                OxyColor.Parse("#7A4D99"),
                OxyColor.Parse("#2D5F8A"),
                OxyColor.Parse("#6B6B00"),
                OxyColor.Parse("#0B7A74"),
                OxyColor.Parse("#A33A5E"),
                OxyColor.Parse("#3F7A3A"),
                OxyColor.Parse("#8A6420"),
                OxyColor.Parse("#5B6670"),
                OxyColor.Parse("#3A6FA0"),
                OxyColor.Parse("#8A6A10")
            };
        }

        Blue = accentColor;
        BlueLight = Blend(accentColor, OxyColors.White, dark ? 0.30 : 0.38);
        CcdPalette = new[]
        {
            Blue,
            dark ? OxyColor.Parse("#C87533") : OxyColor.Parse("#9A4E12"),
            dark ? OxyColor.Parse("#7FBF9A") : OxyColor.Parse("#2F7A55"),
            dark ? OxyColor.Parse("#D8A84A") : OxyColor.Parse("#8A6100"),
            dark ? OxyColor.Parse("#B48FD8") : OxyColor.Parse("#7A4D99"),
            dark ? OxyColor.Parse("#75A7D8") : OxyColor.Parse("#2D5F8A")
        };
        LegendBackground = OxyColor.FromAColor(dark ? (byte)220 : (byte)235, Background);
        LegendBorder = Grid;
        LegendTextColor = Text;
        PointLabelColor = Text;
    }

    private static OxyColor Blend(OxyColor from, OxyColor to, double amount)
    {
        return OxyColor.FromArgb(
            from.A,
            (byte)Math.Round(from.R + ((to.R - from.R) * amount)),
            (byte)Math.Round(from.G + ((to.G - from.G) * amount)),
            (byte)Math.Round(from.B + ((to.B - from.B) * amount)));
    }

    public sealed record ChartSeriesTag(
        string Label,
        string HoverTitle,
        OxyColor BaseColor,
        double StrokeThickness = 1.8,
        double MarkerSize = 3.4,
        IReadOnlyList<int>? PointCoreIds = null,
        int? CcdIndex = null,
        string? LegendText = null,
        IReadOnlyList<bool>? PointClockLimited = null,
        string XUnit = "MHz",
        IReadOnlyList<double>? PointClocksMHz = null);

    /// <summary>
    /// Hollow ring drawn over a max-core point whose step was clock limited
    /// (measured clock well below FMax: PPT, current or temperature bound).
    /// Kept as its own type so hover highlighting can dim it with its CCD.
    /// </summary>
    public sealed class ClockLimitRing : ScatterSeries
    {
        public int CcdIndex { get; init; }
        public OxyColor BaseColor { get; init; }
    }

    /// <summary>
    /// Per-core legend grouped by CCD, read back from the series so swatch
    /// colours always match the lines (including after a theme change).
    /// </summary>
    public static IReadOnlyList<CoreLegendGroup> BuildCoreLegend(PlotModel model)
    {
        return model.Series
            .OfType<LineSeries>()
            .Select(line => line.Tag as ChartSeriesTag)
            .Where(tag => tag is { CcdIndex: not null, LegendText: not null })
            .GroupBy(tag => tag!.CcdIndex!.Value)
            .OrderBy(group => group.Key)
            .Select(group => new CoreLegendGroup
            {
                Name = $"CCD{group.Key}",
                Items = group
                    .Select(tag => new CoreLegendItem
                    {
                        Label = tag!.LegendText!,
                        Swatch = ToFrozenBrush(tag.BaseColor)
                    })
                    .ToList()
            })
            .ToList();
    }

    private static System.Windows.Media.SolidColorBrush ToFrozenBrush(OxyColor color)
    {
        System.Windows.Media.SolidColorBrush brush = new(WpfColor.FromArgb(color.A, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    public static OxyColor PointLabelColor { get; private set; } = OxyColor.Parse("#E1E2E9");

    public static string CcdColorHex(int ccdIndex)
    {
        if (CcdPalette.Length == 0)
        {
            return "#5BC0BE";
        }

        OxyColor color = CcdPalette[Math.Abs(ccdIndex) % CcdPalette.Length];
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    /// <summary>
    /// OxyPlot's TextAnnotation draws a 1px black stroke box by default, which
    /// turned every point label into a boxed chip. Labels here are plain text.
    /// </summary>
    public class PlainTextAnnotation : TextAnnotation
    {
        public PlainTextAnnotation()
        {
            Stroke = OxyColors.Transparent;
            StrokeThickness = 0;
            Background = OxyColors.Undefined;
        }
    }

    /// <summary>Point label that can be dimmed together with its CCD line.</summary>
    public sealed class CcdTextAnnotation : PlainTextAnnotation
    {
        public int CcdIndex { get; init; }
    }

    public static PlotModel Build(SweepRunResult? result, bool isDemo)
    {
        PlotModel model = new()
        {
            Background = Background,
            PlotAreaBackground = PlotBackground,
            PlotAreaBorderColor = AxisLine,
            PlotAreaBorderThickness = new OxyThickness(1),
            TextColor = Text,
            TitleColor = Text,
            DefaultFontSize = 12,
            IsLegendVisible = true
        };

        model.Legends.Add(new Legend
        {
            LegendPosition = LegendPosition.TopLeft,
            LegendPlacement = LegendPlacement.Inside,
            LegendOrientation = LegendOrientation.Horizontal,
            LegendBackground = LegendBackground,
            LegendBorder = LegendBorder,
            LegendBorderThickness = 1,
            LegendFont = "Bahnschrift",
            LegendFontSize = 12,
            LegendTextColor = LegendTextColor,
            LegendMargin = 14
        });

        List<SweepPoint> allPoints = result?.Series
            .SelectMany(s => s.Points)
            .Where(p => SensorValueSanity.IsPlausibleVoltage(p.Voltage)
                        && SensorValueSanity.IsPlausibleClock(p.ClockMHz))
            .ToList() ?? new();
        List<CoreVoltageSample> allCorePoints = result?.CoreVoltages
            .SelectMany(f => f.Cores)
            .Where(c => SensorValueSanity.IsPlausibleVoltage(c.Voltage)
                        && SensorValueSanity.IsPlausibleClock(c.ClockMHz))
            .ToList() ?? new();

        // A V/F curve plots the clock the core actually achieved, not the FMax
        // setpoint that was written to the SMU. When per-core data is present,
        // use the entire core population for the axis ranges.
        double minFrequency = allCorePoints.Count > 0
            ? allCorePoints.Min(p => p.ClockMHz)
            : allPoints.Count > 0 ? allPoints.Min(p => p.ClockMHz) : 4400;
        double maxFrequency = allCorePoints.Count > 0
            ? allCorePoints.Max(p => p.ClockMHz)
            : allPoints.Count > 0 ? allPoints.Max(p => p.ClockMHz) : 5600;
        if (maxFrequency - minFrequency < 500)
        {
            double centre = (minFrequency + maxFrequency) / 2;
            minFrequency = centre - 400;
            maxFrequency = centre + 400;
        }

        double minVoltage = allCorePoints.Count > 0
            ? allCorePoints.Min(p => p.Voltage)
            : allPoints.Count > 0 ? allPoints.Min(p => p.Voltage) : 0.95;
        double maxVoltage = allCorePoints.Count > 0
            ? allCorePoints.Max(p => p.Voltage)
            : allPoints.Count > 0 ? allPoints.Max(p => p.Voltage) : 1.28;

        double xMin = Math.Floor((minFrequency - 70) / 50) * 50;
        double xMax = Math.Ceiling((maxFrequency + 70) / 50) * 50;
        double yMin = Math.Max(0.50, Math.Floor((minVoltage - 0.025) * 20) / 20);
        double yMax = Math.Min(2.00, Math.Ceiling((maxVoltage + 0.035) * 20) / 20);

        // Guard against a single bad sensor sample or a millivolt/volt mix
        // collapsing the axes. The chart must always receive min < max.
        if (xMax - xMin < 500)
        {
            double centre = (xMin + xMax) / 2;
            xMin = centre - 500;
            xMax = centre + 500;
        }

        if (yMax - yMin < 0.12)
        {
            double centre = (yMin + yMax) / 2;
            yMin = Math.Max(0.50, centre - 0.12);
            yMax = Math.Min(2.00, centre + 0.12);
        }

        if (yMax <= yMin + 0.02)
        {
            yMin = 0.90;
            yMax = 1.30;
        }

        LinearAxis xAxis = new()
        {
            Position = AxisPosition.Bottom,
            Title = "EFFECTIVE FREQUENCY (MHz)",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            TitlePosition = 0.5,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 12,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            AxislineStyle = LineStyle.Solid,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = Grid,
            MinorGridlineStyle = LineStyle.Solid,
            MinorGridlineColor = MinorGrid,
            MajorStep = 200,
            MinorStep = 100,
            Minimum = xMin,
            Maximum = xMax,
            IsZoomEnabled = true,
            IsPanEnabled = true
        };

        LinearAxis yAxis = new()
        {
            Position = AxisPosition.Left,
            Title = "VOLTAGE (V)",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 12,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            AxislineStyle = LineStyle.Solid,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = Grid,
            MinorGridlineStyle = LineStyle.Solid,
            MinorGridlineColor = MinorGrid,
            MajorStep = 0.05,
            MinorStep = 0.025,
            Minimum = yMin,
            Maximum = yMax,
            StringFormat = "0.00",
            IsZoomEnabled = true,
            IsPanEnabled = true
        };

        model.Axes.Add(xAxis);
        model.Axes.Add(yAxis);

        if (result is not null)
        {
            // The main chart now gets one max-voltage-core trajectory per CCD.
            // A single global worst core hides cross-CCD differences, especially
            // on dual-CCD parts where the voltage leader can change per step.
            SortedDictionary<int, List<(FrequencyCoreVoltages Frequency, CoreVoltageSample Core)>> ccdMaxCores = new();
            foreach (FrequencyCoreVoltages frequency in result.CoreVoltages)
            {
                foreach (IGrouping<int, CoreVoltageSample> ccdGroup in frequency.Cores
                             .Where(c => SensorValueSanity.IsPlausibleVoltage(c.Voltage)
                                         && SensorValueSanity.IsPlausibleClock(c.ClockMHz))
                             .GroupBy(c => c.CcdIndex)
                             .OrderBy(g => g.Key))
                {
                    CoreVoltageSample? core = ccdGroup
                        .OrderByDescending(c => c.Voltage)
                        .ThenBy(c => c.DisplayCoreId)
                        .FirstOrDefault();
                    if (core is null)
                    {
                        continue;
                    }

                    if (!ccdMaxCores.TryGetValue(ccdGroup.Key, out var points))
                    {
                        points = new List<(FrequencyCoreVoltages Frequency, CoreVoltageSample Core)>();
                        ccdMaxCores[ccdGroup.Key] = points;
                    }

                    points.Add((frequency, core));
                }
            }

            if (ccdMaxCores.Count > 0)
            {
                // Rank curves by mean voltage so the upper curve labels above its
                // points and the lower curve below. Choosing by CCD parity put
                // CCD0's labels on top of CCD1's line whenever CCD0 ran lower.
                bool anyClockLimited = false;
                Dictionary<int, int> rankByCcd = ccdMaxCores
                    .OrderByDescending(pair => pair.Value.Average(p => p.Core.Voltage))
                    .Select((pair, rank) => (pair.Key, rank))
                    .ToDictionary(item => item.Key, item => item.rank);

                foreach (KeyValuePair<int, List<(FrequencyCoreVoltages Frequency, CoreVoltageSample Core)>> ccd in ccdMaxCores)
                {
                    int ccdIndex = ccd.Key;
                    List<(FrequencyCoreVoltages Frequency, CoreVoltageSample Core)> maxCorePoints = ccd.Value
                        .OrderBy(pair => pair.Core.ClockMHz)
                        .ToList();
                    List<int> pointCoreIds = maxCorePoints
                        .Select(pair => pair.Core.DisplayCoreId)
                        .ToList();
                    List<bool> pointLimited = maxCorePoints
                        .Select(pair => pair.Frequency.IsClockLimited)
                        .ToList();
                    OxyColor color = CcdColor(ccdIndex);
                    string label = $"CCD{ccdIndex} MAX CORE";
                    LineSeries maxLine = new()
                    {
                        Title = label,
                        Color = color,
                        StrokeThickness = 2.4,
                        MarkerType = MarkerType.Circle,
                        MarkerSize = 5.2,
                        MarkerFill = color,
                        MarkerStroke = MarkerStrokeColor,
                        MarkerStrokeThickness = 1,
                        TrackerFormatString = $"{label}\n{{2:0}} MHz  ·  {{4:0.000}} V",
                        TrackerKey = $"maxcore{ccdIndex}",
                        CanTrackerInterpolatePoints = true,
                        Tag = new ChartSeriesTag(
                            label,
                            $"CCD{ccdIndex} · MAX CORE",
                            color,
                            2.4,
                            5.2,
                            pointCoreIds,
                            ccdIndex,
                            PointClockLimited: pointLimited)
                    };

                    foreach (var pair in maxCorePoints)
                    {
                        maxLine.Points.Add(new DataPoint(pair.Core.ClockMHz, pair.Core.Voltage));
                    }

                    model.Series.Add(maxLine);

                    // Clock-limited steps: a hollow ring over the point. Its
                    // fill is the plot background, so the filled marker below
                    // reads as an open circle.
                    List<ScatterPoint> limitedPoints = maxCorePoints
                        .Where(pair => pair.Frequency.IsClockLimited)
                        .Select(pair => new ScatterPoint(pair.Core.ClockMHz, pair.Core.Voltage))
                        .ToList();
                    if (limitedPoints.Count > 0)
                    {
                        ClockLimitRing ring = new()
                        {
                            CcdIndex = ccdIndex,
                            BaseColor = color,
                            MarkerType = MarkerType.Circle,
                            MarkerSize = 6.4,
                            MarkerFill = PlotBackground,
                            MarkerStroke = color,
                            MarkerStrokeThickness = 2.0,
                            RenderInLegend = false
                        };
                        ring.Points.AddRange(limitedPoints);
                        model.Series.Add(ring);
                        anyClockLimited = true;
                    }

                    if (maxCorePoints.Count <= 48)
                    {
                        // The legend identifies the CCD, so the point labels only
                        // need the short core number. The upper curve labels
                        // above, the lower curve below, so each label stays on
                        // the outside of its own line.
                        bool labelAbove = rankByCcd[ccdIndex] % 2 == 0;
                        foreach (var pair in maxCorePoints)
                        {
                            model.Annotations.Add(new CcdTextAnnotation
                            {
                                CcdIndex = ccdIndex,
                                Text = $"#{pair.Core.DisplayCoreId}",
                                // Anchor on the point and push the label a fixed
                                // number of screen pixels away; a data-space offset
                                // shrank to ~4px at normal zoom and hit the marker.
                                TextPosition = new DataPoint(pair.Core.ClockMHz, pair.Core.Voltage),
                                Offset = new ScreenVector(0, labelAbove ? -9 : 9),
                                TextColor = PointLabelColor,
                                Font = "Bahnschrift",
                                FontSize = 10,
                                TextHorizontalAlignment = HorizontalAlignment.Center,
                                TextVerticalAlignment = labelAbove
                                    ? VerticalAlignment.Bottom
                                    : VerticalAlignment.Top
                            });
                        }
                    }
                }

                if (anyClockLimited)
                {
                    // Legend-only entry explaining the hollow rings.
                    model.Series.Add(new ScatterSeries
                    {
                        Title = "CLOCK LIMITED (PPT / TEMP / CURRENT)",
                        MarkerType = MarkerType.Circle,
                        MarkerSize = 5.2,
                        MarkerFill = PlotBackground,
                        MarkerStroke = Muted,
                        MarkerStrokeThickness = 2.0
                    });
                }
            }
            else
            {
                foreach (SweepSeries series in result.Series.OrderBy(s => s.CcdIndex))
                {
                    OxyColor color = CcdColor(series.CcdIndex);
                    string label = series.Label;
                    LineSeries line = new()
                    {
                        Title = label,
                        Color = color,
                        StrokeThickness = 2.2,
                        MarkerType = MarkerType.Circle,
                        MarkerSize = 4.8,
                        MarkerFill = color,
                        MarkerStroke = MarkerStrokeColor,
                        MarkerStrokeThickness = 1,
                        TrackerFormatString = $"{label}\n{{2:0}} MHz  ·  {{4:0.000}} V",
                        TrackerKey = $"ccd{series.CcdIndex}",
                        CanTrackerInterpolatePoints = true,
                        Tag = new ChartSeriesTag(label, label, color, 2.2, 4.8, null, series.CcdIndex)
                    };

                    foreach (SweepPoint point in series.Points
                                 .Where(p => SensorValueSanity.IsPlausibleVoltage(p.Voltage)
                                             && SensorValueSanity.IsPlausibleClock(p.ClockMHz))
                                 .OrderBy(p => p.ClockMHz))
                    {
                        line.Points.Add(new DataPoint(point.ClockMHz, point.Voltage));
                    }

                    model.Series.Add(line);
                }
            }
        }

        if (allPoints.Count == 0 && allCorePoints.Count == 0)
        {
            ApplyEmptyState(model, xAxis, yAxis, xMin, xMax, yMin, yMax);
        }

        return model;
    }

    public static PlotModel BuildPerCore(SweepRunResult? result, bool isDemo, bool singleCoreLoad = false)
    {
        PlotModel model = new()
        {
            Background = Background,
            PlotAreaBackground = PlotBackground,
            PlotAreaBorderColor = AxisLine,
            PlotAreaBorderThickness = new OxyThickness(1),
            TextColor = Text,
            TitleColor = Text,
            DefaultFontSize = 12,
            // The per-core legend is drawn by MainWindow, one row per CCD
            // (see BuildCoreLegend); OxyPlot's legend only wraps by width.
            IsLegendVisible = false
        };

        List<CoreVoltageSample> allCorePoints = result?.CoreVoltages
            .SelectMany(f => f.Cores)
            .Where(c => SensorValueSanity.IsPlausibleVoltage(c.Voltage)
                        && SensorValueSanity.IsPlausibleClock(c.ClockMHz))
            .ToList() ?? new();

        double minFrequency = allCorePoints.Count > 0 ? allCorePoints.Min(p => p.ClockMHz) : 4400;
        double maxFrequency = allCorePoints.Count > 0 ? allCorePoints.Max(p => p.ClockMHz) : 5600;
        if (maxFrequency - minFrequency < 500)
        {
            double centre = (minFrequency + maxFrequency) / 2;
            minFrequency = centre - 400;
            maxFrequency = centre + 400;
        }

        double minVoltage = allCorePoints.Count > 0 ? allCorePoints.Min(p => p.Voltage) : 0.95;
        double maxVoltage = allCorePoints.Count > 0 ? allCorePoints.Max(p => p.Voltage) : 1.28;

        double xMin = Math.Floor((minFrequency - 70) / 50) * 50;
        double xMax = Math.Ceiling((maxFrequency + 70) / 50) * 50;
        double yMin = Math.Max(0.50, Math.Floor((minVoltage - 0.025) * 20) / 20);
        double yMax = Math.Min(2.00, Math.Ceiling((maxVoltage + 0.035) * 20) / 20);

        if (xMax - xMin < 500)
        {
            double centre = (xMin + xMax) / 2;
            xMin = centre - 500;
            xMax = centre + 500;
        }

        if (yMax - yMin < 0.12)
        {
            double centre = (yMin + yMax) / 2;
            yMin = Math.Max(0.50, centre - 0.12);
            yMax = Math.Min(2.00, centre + 0.12);
        }

        if (yMax <= yMin + 0.02)
        {
            yMin = 0.90;
            yMax = 1.30;
        }

        LinearAxis xAxis = new()
        {
            Position = AxisPosition.Bottom,
            Title = "EFFECTIVE FREQUENCY (MHz)",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            TitlePosition = 0.5,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 12,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            AxislineStyle = LineStyle.Solid,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = Grid,
            MinorGridlineStyle = LineStyle.Solid,
            MinorGridlineColor = MinorGrid,
            MajorStep = 200,
            MinorStep = 100,
            Minimum = xMin,
            Maximum = xMax,
            IsZoomEnabled = true,
            IsPanEnabled = true
        };

        LinearAxis yAxis = new()
        {
            Position = AxisPosition.Left,
            Title = "VOLTAGE (V)",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 12,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            AxislineStyle = LineStyle.Solid,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = Grid,
            MinorGridlineStyle = LineStyle.Solid,
            MinorGridlineColor = MinorGrid,
            MajorStep = 0.05,
            MinorStep = 0.025,
            Minimum = yMin,
            Maximum = yMax,
            StringFormat = "0.00",
            IsZoomEnabled = true,
            IsPanEnabled = true
        };

        model.Axes.Add(xAxis);
        model.Axes.Add(yAxis);

        if (result is not null)
        {
            int colorIndex = 0;
            foreach (IGrouping<(int CcdIndex, int CoreId), CoreVoltageSample> group in allCorePoints
                         .GroupBy(c => (c.CcdIndex, c.CoreId))
                         .OrderBy(g => g.Key.CcdIndex)
                         .ThenBy(g => g.Key.CoreId))
            {
                List<CoreVoltageSample> samples = group
                    .OrderBy(c => c.ClockMHz)
                    .ThenBy(c => c.Voltage)
                    .ToList();
                if (samples.Count == 0)
                {
                    continue;
                }

                CoreVoltageSample first = samples[0];
                OxyColor color = CorePalette[colorIndex++ % CorePalette.Length];
                string label = $"CCD{first.CcdIndex} Core{first.DisplayCoreId}";
                LineSeries line = new()
                {
                    Title = label,
                    Color = color,
                    StrokeThickness = 1.8,
                    MarkerType = MarkerType.Circle,
                    MarkerSize = 3.4,
                    MarkerFill = color,
                    MarkerStroke = OxyColors.Transparent,
                    MarkerStrokeThickness = 0,
                    TrackerFormatString = $"CCD{first.CcdIndex} · Core {first.DisplayCoreId}\n{{2:0}} MHz  ·  {{4:0.000}} V",
                    TrackerKey = $"core{first.CcdIndex}_{first.CoreId}",
                    CanTrackerInterpolatePoints = true,
                    Tag = new ChartSeriesTag(
                        label,
                        $"CCD{first.CcdIndex} · Core {first.DisplayCoreId}",
                        color,
                        CcdIndex: first.CcdIndex,
                        LegendText: $"Core {first.DisplayCoreId}")
                };

                foreach (CoreVoltageSample core in samples)
                {
                    line.Points.Add(new DataPoint(core.ClockMHz, core.Voltage));
                }

                model.Series.Add(line);
            }
        }

        if (model.Series.Count == 0)
        {
            ApplyEmptyState(model, xAxis, yAxis, xMin, xMax, yMin, yMax);
        }
        else if (singleCoreLoad)
        {
            model.Annotations.Add(new PlainTextAnnotation
            {
                Text = "SINGLE-CORE LOAD",
                TextPosition = new DataPoint(xMin + ((xMax - xMin) * 0.015), yMin + ((yMax - yMin) * 0.055)),
                TextColor = OxyColor.FromAColor(170, BlueLight),
                Font = "Bahnschrift",
                FontSize = 11,
                TextHorizontalAlignment = HorizontalAlignment.Left,
                TextVerticalAlignment = VerticalAlignment.Bottom
            });
        }

        return model;
    }

    public static PlotModel BuildCoreVoltages(SweepRunResult? result, int requestedFMax, bool isDemo)
    {
        PlotModel model = new()
        {
            Background = Background,
            PlotAreaBackground = PlotBackground,
            PlotAreaBorderColor = AxisLine,
            PlotAreaBorderThickness = new OxyThickness(1),
            TextColor = Text,
            TitleColor = Text,
            DefaultFontSize = 12,
            IsLegendVisible = false
        };

        FrequencyCoreVoltages? frequency = result?.CoreVoltages
            .OrderBy(f => Math.Abs(f.RequestedFMax - requestedFMax))
            .FirstOrDefault();
        if (frequency is null || frequency.Cores.Count == 0)
        {
            AddEmptyAxes(model, "无每核电压数据", isDemo
                ? "演示数据不包含每核电压"
                : "完成一次扫描后查看每核电压");
            return model;
        }

        int adjustedFMax = result?.ToEclkAdjustedFMax(frequency.RequestedFMax) ?? frequency.RequestedFMax;

        List<CoreVoltageSample> cores = frequency.Cores
            .Where(c => SensorValueSanity.IsPlausibleVoltage(c.Voltage))
            .OrderBy(c => c.CoreId)
            .ToList();
        if (cores.Count == 0)
        {
            AddEmptyAxes(model, "无每核电压数据", "核心 VID 传感器没有读数");
            return model;
        }

        CoreVoltageSample? maxCore = frequency.MaxVoltageCore;
        double baseline = Math.Max(0.50, Math.Floor((cores.Min(c => c.Voltage) - 0.04) * 20) / 20);
        double voltageMax = Math.Ceiling((cores.Max(c => c.Voltage) + 0.035) * 50) / 50;
        if (voltageMax <= baseline + 0.02)
        {
            voltageMax = baseline + 0.10;
        }

        LinearAxis xAxis = new()
        {
            Position = AxisPosition.Bottom,
            Title = "VOLTAGE (V)",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 11,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = Grid,
            MinorGridlineStyle = LineStyle.Solid,
            MinorGridlineColor = MinorGrid,
            MajorStep = 0.02,
            MinorStep = 0.01,
            Minimum = baseline,
            Maximum = voltageMax,
            StringFormat = "0.00",
            IsZoomEnabled = false,
            IsPanEnabled = false
        };

        CategoryAxis yAxis = new()
        {
            Position = AxisPosition.Left,
            Title = "CORE / CCD",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 10,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            IsZoomEnabled = false,
            IsPanEnabled = false
        };

        foreach (CoreVoltageSample core in cores)
        {
            yAxis.Labels.Add($"Core #{core.DisplayCoreId}  ·  CCD{core.CcdIndex}");
        }

        model.Axes.Add(xAxis);
        model.Axes.Add(yAxis);

        BarSeries bars = new()
        {
            Title = "CORE VID",
            FillColor = Blue,
            StrokeThickness = 0,
            BarWidth = 0.68,
            BaseValue = baseline,
            LabelFormatString = "{0:0.000} V",
            LabelPlacement = LabelPlacement.Outside,
            LabelColor = Text,
            LabelMargin = 3,
            Font = "Cascadia Mono",
            FontSize = 9.5,
            TrackerFormatString = $"{adjustedFMax} MHz\n{{1}}  ·  {{2:0.000}} V"
        };

        for (int i = 0; i < cores.Count; i++)
        {
            CoreVoltageSample core = cores[i];
            OxyColor color = maxCore is not null && core.CoreId == maxCore.CoreId
                ? Yellow
                : core.CcdIndex % 2 == 0 ? Blue : BlueLight;
            bars.Items.Add(new BarItem(core.Voltage, i) { Color = color });
        }

        model.Series.Add(bars);

        return model;
    }

    public static PlotModel BuildThermalExperiment(ThermalExperimentResult? result, bool isDemo)
    {
        PlotModel model = new()
        {
            Background = Background,
            PlotAreaBackground = PlotBackground,
            PlotAreaBorderColor = AxisLine,
            PlotAreaBorderThickness = new OxyThickness(1),
            TextColor = Text,
            TitleColor = Text,
            DefaultFontSize = 12,
            IsLegendVisible = true
        };

        model.Legends.Add(new Legend
        {
            LegendPosition = LegendPosition.TopLeft,
            LegendPlacement = LegendPlacement.Inside,
            LegendOrientation = LegendOrientation.Horizontal,
            LegendBackground = LegendBackground,
            LegendBorder = LegendBorder,
            LegendBorderThickness = 1,
            LegendFont = "Bahnschrift",
            LegendFontSize = 11.5,
            LegendTextColor = LegendTextColor,
            LegendMargin = 14
        });

        List<ThermalExperimentSample> rawValid = result?.Samples
            .Where(s => s.Tctl > 0
                        && double.IsFinite(s.Tctl)
                        && (SensorValueSanity.IsPlausibleVoltage(s.MeanCoreVoltage)
                            || SensorValueSanity.IsPlausibleVoltage(s.MaxCoreVoltage)))
            .ToList() ?? new();

        LoadProfile sampleProfile = result?.SampleProfile ?? LoadProfile.Sse2;
        List<ThermalExperimentSample> valid = (sampleProfile == LoadProfile.Sse2
                ? FilterStableClockSamples(rawValid)
                : rawValid)
            .OrderBy(s => s.Tctl)
            .ToList();

        List<ThermalExperimentSample> rawHeatValid = result?.HeatSamples
            .Where(s => s.Tctl > 0
                        && double.IsFinite(s.Tctl)
                        && SensorValueSanity.IsPlausibleVoltage(s.MeanCoreVoltage))
            .OrderBy(s => s.Tctl)
            .ToList() ?? new();

        List<ThermalExperimentSample> warmHeatValid = rawHeatValid
            .Where(s => s.ElapsedSeconds >= 1.0)
            .ToList();
        List<ThermalExperimentSample> heatValid = warmHeatValid.Count >= 2 ? warmHeatValid : rawHeatValid;

        if (valid.Count == 0 && heatValid.Count == 0)
        {
            AddEmptyAxes(model, "等待温度实验数据", "在上方选择指令集与参数后点击“开始温度实验”，悬停曲线点可查看实时测得频率");
            model.IsLegendVisible = false;
            return model;
        }

        List<ThermalExperimentSample> boundsSamples = valid.Concat(heatValid).ToList();
        double minTemp = boundsSamples.Min(s => s.Tctl);
        double maxTemp = boundsSamples.Max(s => s.Tctl);
        double xMin = Math.Floor(minTemp - 2.0);
        double xMax = Math.Ceiling(maxTemp + 2.0);
        if (xMax - xMin < 10.0)
        {
            double mid = (xMin + xMax) / 2.0;
            xMin = Math.Floor(mid - 5.0);
            xMax = Math.Ceiling(mid + 5.0);
        }

        List<ThermalExperimentSample> voltageBoundsSamples = valid.Count > 0 ? valid : heatValid;
        List<double> allVoltages = new();
        foreach (ThermalExperimentSample sample in voltageBoundsSamples)
        {
            if (SensorValueSanity.IsPlausibleVoltage(sample.MeanCoreVoltage))
            {
                allVoltages.Add(sample.MeanCoreVoltage);
            }

            if (SensorValueSanity.IsPlausibleVoltage(sample.MaxCoreVoltage))
            {
                allVoltages.Add(sample.MaxCoreVoltage);
            }

            if (SensorValueSanity.IsPlausibleVoltage(sample.VddcrVdd))
            {
                allVoltages.Add(sample.VddcrVdd);
            }
        }

        double minVoltage = allVoltages.Count > 0 ? allVoltages.Min() : 1.00;
        double maxVoltage = allVoltages.Count > 0 ? allVoltages.Max() : 1.35;
        double yMin = Math.Max(0.50, Math.Floor((minVoltage - 0.008) * 100.0) / 100.0);
        double yMax = Math.Min(2.00, Math.Ceiling((maxVoltage + 0.012) * 100.0) / 100.0);
        if (yMax - yMin < 0.04)
        {
            double mid = (yMin + yMax) / 2.0;
            yMin = Math.Max(0.50, Math.Floor((mid - 0.02) * 100.0) / 100.0);
            yMax = Math.Min(2.00, Math.Ceiling((mid + 0.02) * 100.0) / 100.0);
        }

        double vSpan = yMax - yMin;
        double majorY = vSpan <= 0.12 ? 0.01 : 0.02;

        LinearAxis xAxis = new()
        {
            Position = AxisPosition.Bottom,
            Title = "TEMPERATURE Tctl (°C)",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            TitlePosition = 0.5,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 12,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            AxislineStyle = LineStyle.Solid,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = Grid,
            MinorGridlineStyle = LineStyle.Solid,
            MinorGridlineColor = MinorGrid,
            MajorStep = (xMax - xMin) > 25 ? 5 : 2,
            MinorStep = 1,
            Minimum = xMin,
            Maximum = xMax,
            StringFormat = "0.0",
            IsZoomEnabled = true,
            IsPanEnabled = true
        };

        LinearAxis yAxis = new()
        {
            Position = AxisPosition.Left,
            Title = "VOLTAGE (V)",
            TitleFont = "Bahnschrift",
            TitleFontSize = 12,
            TitleColor = Muted,
            AxisTitleDistance = 10,
            Font = "Cascadia Mono",
            FontSize = 12,
            TextColor = Text,
            TicklineColor = AxisLine,
            AxislineColor = AxisLine,
            AxislineStyle = LineStyle.Solid,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = Grid,
            MinorGridlineStyle = LineStyle.Solid,
            MinorGridlineColor = MinorGrid,
            MajorStep = majorY,
            MinorStep = majorY / 2.0,
            Minimum = yMin,
            Maximum = yMax,
            StringFormat = "0.000",
            IsZoomEnabled = true,
            IsPanEnabled = true
        };

        model.Axes.Add(xAxis);
        model.Axes.Add(yAxis);

        List<ThermalExperimentSample> meanSamples = valid
            .Where(s => SensorValueSanity.IsPlausibleVoltage(s.MeanCoreVoltage))
            .ToList();
        if (meanSamples.Count > 0)
        {
            LineSeries meanSeries = new()
            {
                Title = "ALL-CORE MEAN VID",
                Color = Blue,
                StrokeThickness = 2.2,
                MarkerType = MarkerType.Circle,
                MarkerSize = 3.8,
                MarkerFill = Blue,
                MarkerStroke = MarkerStrokeColor,
                MarkerStrokeThickness = 0.8,
                TrackerFormatString = "ALL-CORE MEAN VID\n{2:0.0} °C  ·  {4:0.000} V",
                CanTrackerInterpolatePoints = true,
                Tag = new ChartSeriesTag(
                    "ALL-CORE MEAN VID",
                    "ALL-CORE MEAN VID",
                    Blue,
                    2.2,
                    3.8,
                    XUnit: "°C",
                    PointClocksMHz: meanSamples.Select(s => s.MeanEffectiveClockMHz).ToList())
            };
            foreach (ThermalExperimentSample s in meanSamples)
            {
                meanSeries.Points.Add(new DataPoint(s.Tctl, s.MeanCoreVoltage));
            }

            model.Series.Add(meanSeries);
        }

        List<ThermalExperimentSample> maxSamples = valid
            .Where(s => SensorValueSanity.IsPlausibleVoltage(s.MaxCoreVoltage))
            .ToList();
        if (maxSamples.Count > 0)
        {
            LineSeries maxSeries = new()
            {
                Title = "MAX CORE VID",
                Color = Yellow,
                StrokeThickness = 1.8,
                MarkerType = MarkerType.Circle,
                MarkerSize = 3.4,
                MarkerFill = Yellow,
                MarkerStroke = MarkerStrokeColor,
                MarkerStrokeThickness = 0.8,
                TrackerFormatString = "MAX CORE VID\n{2:0.0} °C  ·  {4:0.000} V",
                CanTrackerInterpolatePoints = true,
                Tag = new ChartSeriesTag(
                    "MAX CORE VID",
                    "MAX CORE VID",
                    Yellow,
                    1.8,
                    3.4,
                    XUnit: "°C",
                    PointClocksMHz: maxSamples.Select(s => s.MaxCoreClockMHz > 0 ? s.MaxCoreClockMHz : s.MeanEffectiveClockMHz).ToList())
            };
            foreach (ThermalExperimentSample s in maxSamples)
            {
                maxSeries.Points.Add(new DataPoint(s.Tctl, s.MaxCoreVoltage));
            }

            model.Series.Add(maxSeries);
        }

        List<ThermalExperimentSample> vddcrSamples = valid
            .Where(s => SensorValueSanity.IsPlausibleVoltage(s.VddcrVdd))
            .ToList();
        if (vddcrSamples.Count > 0)
        {
            LineSeries vddcrSeries = new()
            {
                Title = "CPU VDDCR_VDD",
                Color = Muted,
                StrokeThickness = 1.4,
                LineStyle = LineStyle.Dash,
                MarkerType = MarkerType.Circle,
                MarkerSize = 2.8,
                MarkerFill = Muted,
                MarkerStroke = OxyColors.Transparent,
                MarkerStrokeThickness = 0,
                TrackerFormatString = "CPU VDDCR_VDD\n{2:0.0} °C  ·  {4:0.000} V",
                CanTrackerInterpolatePoints = true,
                Tag = new ChartSeriesTag(
                    "CPU VDDCR_VDD",
                    "CPU VDDCR_VDD",
                    Muted,
                    1.4,
                    2.8,
                    XUnit: "°C",
                    PointClocksMHz: vddcrSamples.Select(s => s.MeanEffectiveClockMHz).ToList())
            };
            foreach (ThermalExperimentSample s in vddcrSamples)
            {
                vddcrSeries.Points.Add(new DataPoint(s.Tctl, s.VddcrVdd));
            }

            model.Series.Add(vddcrSeries);
        }

        if (heatValid.Count > 0)
        {
            OxyColor heatColor = OxyColor.FromAColor(160, CorePalette[5 % CorePalette.Length]);
            LineSeries heatSeries = new()
            {
                Title = "HEAT PHASE MEAN VID",
                Color = heatColor,
                StrokeThickness = 1.5,
                LineStyle = LineStyle.Dot,
                MarkerType = MarkerType.Circle,
                MarkerSize = 2.6,
                MarkerFill = heatColor,
                MarkerStroke = OxyColors.Transparent,
                MarkerStrokeThickness = 0,
                TrackerFormatString = "HEAT PHASE MEAN VID\n{2:0.0} °C  ·  {4:0.000} V",
                CanTrackerInterpolatePoints = true,
                Tag = new ChartSeriesTag(
                    "HEAT PHASE MEAN VID",
                    "HEAT PHASE MEAN VID",
                    heatColor,
                    1.5,
                    2.6,
                    XUnit: "°C",
                    PointClocksMHz: heatValid.Select(s => s.MeanEffectiveClockMHz).ToList())
            };
            foreach (ThermalExperimentSample s in heatValid)
            {
                heatSeries.Points.Add(new DataPoint(s.Tctl, s.MeanCoreVoltage));
            }

            model.Series.Add(heatSeries);
        }

        return model;
    }

    private static List<ThermalExperimentSample> FilterStableClockSamples(List<ThermalExperimentSample> samples)
    {
        double[] clocks = samples
            .Select(s => s.MeanEffectiveClockMHz)
            .Where(SensorValueSanity.IsPlausibleClock)
            .OrderBy(c => c)
            .ToArray();
        if (clocks.Length < 2)
        {
            return samples;
        }

        double medianClock = clocks.Length % 2 == 0
            ? (clocks[(clocks.Length / 2) - 1] + clocks[clocks.Length / 2]) / 2.0
            : clocks[clocks.Length / 2];

        List<ThermalExperimentSample> stable = samples
            .Where(s => SensorValueSanity.IsPlausibleClock(s.MeanEffectiveClockMHz)
                        && Math.Abs(s.MeanEffectiveClockMHz - medianClock) <= 10.0)
            .ToList();
        return stable.Count >= 2 ? stable : samples;
    }

    private static void AddEmptyAxes(PlotModel model, string title, string hint)
    {
        model.Axes.Add(new LinearAxis
        {
            Position = AxisPosition.Bottom,
            Minimum = 0,
            Maximum = 1,
            IsZoomEnabled = false,
            IsPanEnabled = false,
            TextColor = OxyColors.Transparent,
            TicklineColor = OxyColors.Transparent,
            AxislineColor = OxyColors.Transparent
        });
        model.Axes.Add(new LinearAxis
        {
            Position = AxisPosition.Left,
            Minimum = 0,
            Maximum = 1,
            IsZoomEnabled = false,
            IsPanEnabled = false,
            TextColor = OxyColors.Transparent,
            TicklineColor = OxyColors.Transparent,
            AxislineColor = OxyColors.Transparent
        });
        model.Annotations.Add(new PlainTextAnnotation
        {
            Text = title,
            TextPosition = new DataPoint(0.5, 0.54),
            TextColor = OxyColor.FromAColor(150, Muted),
            Font = "Microsoft YaHei UI",
            FontSize = 20,
            TextHorizontalAlignment = HorizontalAlignment.Center,
            TextVerticalAlignment = VerticalAlignment.Middle
        });
        model.Annotations.Add(new PlainTextAnnotation
        {
            Text = hint,
            TextPosition = new DataPoint(0.5, 0.46),
            TextColor = OxyColor.FromAColor(110, Muted),
            Font = "Microsoft YaHei UI",
            FontSize = 11,
            TextHorizontalAlignment = HorizontalAlignment.Center,
            TextVerticalAlignment = VerticalAlignment.Middle
        });
    }

    public static void ExportPng(PlotModel model, string path, int width = 1600, int height = 900)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        OxyPlot.Wpf.PngExporter.Export(model, path, width, height, 144);
    }

    public static void ExportCsv(
        SweepRunResult? result,
        string path,
        SweepRunResult? singleCore = null,
        ThermalExperimentResult? thermal = null)
    {
        StringBuilder builder = new();
        builder.AppendLine("# ZenVF data export");
        string cpuName = result?.CpuName ?? singleCore?.CpuName ?? thermal?.CpuName ?? "";
        int? stockFMax = result?.StockFMax ?? singleCore?.StockFMax;
        int? stockCeiling = result?.StockFMaxCeiling ?? singleCore?.StockFMaxCeiling;
        int ceilingOffset = result?.FMaxCeilingOffsetMHz ?? singleCore?.FMaxCeilingOffsetMHz ?? 0;
        builder.AppendLine($"# CPU,{Escape(cpuName)}");
        builder.AppendLine($"# StockActualFMaxMHz,{stockFMax?.ToString(CultureInfo.InvariantCulture) ?? ""}");
        builder.AppendLine($"# StockCeilingFMaxMHz,{stockCeiling?.ToString(CultureInfo.InvariantCulture) ?? ""}");
        builder.AppendLine($"# FMaxCeilingOffsetMHz,{ceilingOffset.ToString(CultureInfo.InvariantCulture)}");
        double? eclkRatio = result?.EclkRatio ?? singleCore?.EclkRatio;
        builder.AppendLine($"# EclkRatio,{(eclkRatio.HasValue ? eclkRatio.Value.ToString("0.00000", CultureInfo.InvariantCulture) : "")}");
        builder.AppendLine($"# EclkBclkMHz,{(eclkRatio.HasValue ? (eclkRatio.Value * 100).ToString("0.000", CultureInfo.InvariantCulture) : "")}");

        if (result is not null)
        {
            builder.AppendLine($"# Started,{result.Started:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"# Finished,{(result.Finished.HasValue ? result.Finished.Value.ToString("yyyy-MM-dd HH:mm:ss") : "")}");
            builder.AppendLine($"# LoadProfile,{Escape(result.LoadProfileName)}");
            builder.AppendLine("# ccd,core_id,requested_actual_fmax_mhz,effective_actual_fmax_mhz,requested_ceiling_fmax_mhz,effective_ceiling_fmax_mhz,effective_clock_mhz,voltage_v,temperature_c,package_power_w,samples,timestamp,eclk_actual_fmax_mhz,clock_limited");
            foreach (SweepSeries series in result.Series.OrderBy(s => s.CcdIndex))
            {
                foreach (SweepPoint point in series.Points.OrderByDescending(p => p.RequestedFMax))
                {
                    builder.AppendLine(string.Join(",",
                        point.CcdIndex.ToString(CultureInfo.InvariantCulture),
                        point.DisplayCoreId.ToString(CultureInfo.InvariantCulture),
                        point.RequestedFMax.ToString(CultureInfo.InvariantCulture),
                        point.EffectiveFMax.ToString(CultureInfo.InvariantCulture),
                        point.RequestedFMaxCeiling.ToString(CultureInfo.InvariantCulture),
                        point.EffectiveFMaxCeiling.ToString(CultureInfo.InvariantCulture),
                        point.ClockMHz.ToString("0.0", CultureInfo.InvariantCulture),
                        point.Voltage.ToString("0.0000", CultureInfo.InvariantCulture),
                        point.Temperature.ToString("0.0", CultureInfo.InvariantCulture),
                        point.PackagePower.ToString("0.0", CultureInfo.InvariantCulture),
                        point.SampleCount.ToString(CultureInfo.InvariantCulture),
                        point.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        result.ToEclkAdjustedFMax(point.RequestedFMax).ToString(CultureInfo.InvariantCulture),
                        point.IsClockLimited ? "1" : "0"));
                }
            }

            builder.AppendLine();
            builder.AppendLine("# per_core_voltages");
            builder.AppendLine("# requested_actual_fmax_mhz,effective_actual_fmax_mhz,requested_ceiling_fmax_mhz,effective_ceiling_fmax_mhz,ccd,core_id,effective_clock_mhz,voltage_v,temperature_c,package_power_w,tctl_c,eclk_actual_fmax_mhz,clock_limited,voltage_source");
            foreach (FrequencyCoreVoltages frequency in result.CoreVoltages.OrderByDescending(f => f.RequestedFMax))
            {
                foreach (CoreVoltageSample core in frequency.Cores
                             .OrderBy(c => c.CcdIndex)
                             .ThenBy(c => c.CoreId))
                {
                    builder.AppendLine(string.Join(",",
                        frequency.RequestedFMax.ToString(CultureInfo.InvariantCulture),
                        frequency.EffectiveFMax.ToString(CultureInfo.InvariantCulture),
                        frequency.RequestedFMaxCeiling.ToString(CultureInfo.InvariantCulture),
                        frequency.EffectiveFMaxCeiling.ToString(CultureInfo.InvariantCulture),
                        core.CcdIndex.ToString(CultureInfo.InvariantCulture),
                        core.DisplayCoreId.ToString(CultureInfo.InvariantCulture),
                        core.ClockMHz.ToString("0.0", CultureInfo.InvariantCulture),
                        core.Voltage.ToString("0.0000", CultureInfo.InvariantCulture),
                        core.Temperature.ToString("0.0", CultureInfo.InvariantCulture),
                        frequency.PackagePower.ToString("0.0", CultureInfo.InvariantCulture),
                        frequency.Tctl.ToString("0.0", CultureInfo.InvariantCulture),
                        result.ToEclkAdjustedFMax(frequency.RequestedFMax).ToString(CultureInfo.InvariantCulture),
                        frequency.IsClockLimited ? "1" : "0",
                        Escape(frequency.VoltageSource ?? string.Empty)));
                }
            }
        }

        if (singleCore is not null)
        {
            builder.AppendLine();
            builder.AppendLine("# single_core_per_core_voltages");
            builder.AppendLine($"# SingleCoreLoadProfile,{Escape(singleCore.LoadProfileName)}");
            builder.AppendLine("# requested_actual_fmax_mhz,effective_actual_fmax_mhz,requested_ceiling_fmax_mhz,effective_ceiling_fmax_mhz,ccd,core_id,logical_cpu,effective_clock_mhz,voltage_v,temperature_c,package_power_w,tctl_c,samples,eclk_actual_fmax_mhz,voltage_source");
            foreach (FrequencyCoreVoltages frequency in singleCore.CoreVoltages.OrderByDescending(f => f.RequestedFMax))
            {
                foreach (CoreVoltageSample core in frequency.Cores
                             .OrderBy(c => c.CcdIndex)
                             .ThenBy(c => c.CoreId))
                {
                    builder.AppendLine(string.Join(",",
                        frequency.RequestedFMax.ToString(CultureInfo.InvariantCulture),
                        frequency.EffectiveFMax.ToString(CultureInfo.InvariantCulture),
                        frequency.RequestedFMaxCeiling.ToString(CultureInfo.InvariantCulture),
                        frequency.EffectiveFMaxCeiling.ToString(CultureInfo.InvariantCulture),
                        core.CcdIndex.ToString(CultureInfo.InvariantCulture),
                        core.DisplayCoreId.ToString(CultureInfo.InvariantCulture),
                        core.LogicalProcessor.ToString(CultureInfo.InvariantCulture),
                        core.ClockMHz.ToString("0.0", CultureInfo.InvariantCulture),
                        core.Voltage.ToString("0.0000", CultureInfo.InvariantCulture),
                        core.Temperature.ToString("0.0", CultureInfo.InvariantCulture),
                        frequency.PackagePower.ToString("0.0", CultureInfo.InvariantCulture),
                        frequency.Tctl.ToString("0.0", CultureInfo.InvariantCulture),
                        core.SampleCount.ToString(CultureInfo.InvariantCulture),
                        singleCore.ToEclkAdjustedFMax(frequency.RequestedFMax).ToString(CultureInfo.InvariantCulture),
                        Escape(frequency.VoltageSource ?? string.Empty)));
                }
            }
        }

        if (thermal is { Samples.Count: > 0 } || thermal is { HeatSamples.Count: > 0 })
        {
            builder.AppendLine();
            builder.AppendLine("# thermal_vt_experiment");
            builder.AppendLine($"# TargetActualFMaxMHz,{thermal!.TargetFMax.ToString(CultureInfo.InvariantCulture)}");
            builder.AppendLine($"# SampleProfile,{Escape(thermal.SampleProfileName)}");
            builder.AppendLine($"# HeavyHeatProfile,{Escape(thermal.HeavyProfileName)}");
            builder.AppendLine($"# HeatPeakTctlC,{thermal.HeatPeakTctl.ToString("0.0", CultureInfo.InvariantCulture)}");
            builder.AppendLine($"# HeatPeakPowerW,{thermal.HeatPeakPower.ToString("0.0", CultureInfo.InvariantCulture)}");
            if (thermal.HeatSamples.Count > 0)
            {
                builder.AppendLine("# thermal_vt_heat_phase");
                AppendThermalSamplesCsv(builder, thermal.HeatSamples);
            }

            if (thermal.Samples.Count > 0)
            {
                builder.AppendLine("# thermal_experiment_samples");
                AppendThermalSamplesCsv(builder, thermal.Samples);
            }
        }

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
    }

    public static void ExportMarkdown(
        SweepRunResult? result,
        string path,
        SweepRunResult? singleCore = null,
        ThermalExperimentResult? thermal = null)
    {
        SweepRunResult? primary = result ?? singleCore;
        StringBuilder builder = new();
        builder.AppendLine("# ZenVF V/F 测试报告");
        builder.AppendLine();
        builder.AppendLine($"> 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}  ");
        builder.AppendLine($"> 数据来源：ZenVF {AppInfo.Version}");
        builder.AppendLine();

        builder.AppendLine("## 测试概要");
        builder.AppendLine();
        builder.AppendLine("| 项目 | 值 |");
        builder.AppendLine("| --- | --- |");
        if (primary is not null)
        {
            builder.AppendLine($"| CPU | {Md(primary.CpuName)} |");
            builder.AppendLine($"| 扫描范围 | {primary.Settings.StartFMax} → {primary.Settings.EndFMax} MHz |");
            builder.AppendLine($"| 步进 | {primary.Settings.StepMHz} MHz |");
            builder.AppendLine($"| 预热 / 采样 | {primary.Settings.WarmupSeconds} s / {primary.Settings.SampleSeconds} s |");
            builder.AppendLine($"| 负载算法 | {Md(primary.LoadProfileName)} |");
            builder.AppendLine($"| CCD | {FormatCcds(primary.Settings.SelectedCcds)} |");
            builder.AppendLine($"| 型号默认 SMU FMax 上限 | {primary.StockFMaxCeiling?.ToString(CultureInfo.InvariantCulture) ?? "—"} MHz |");
            builder.AppendLine($"| FMax 上限偏移 | {primary.FMaxCeilingOffsetMHz} MHz |");
            SweepRunResult? eclkSource = result?.IsEclkDetected == true
                ? result
                : singleCore?.IsEclkDetected == true ? singleCore : null;
            builder.AppendLine(eclkSource?.EclkRatio is double eclk
                ? $"| eCLK | {eclk * 100:0.###} MHz（×{eclk:0.00000}） |"
                : "| eCLK | 未检测 |");
        }
        else if (thermal is not null)
        {
            builder.AppendLine($"| CPU | {Md(thermal.CpuName)} |");
            builder.AppendLine($"| CCD | {FormatCcds(thermal.Settings.SelectedCcds)} |");
            builder.AppendLine(thermal.EclkRatio is double eclk
                ? $"| eCLK | {eclk * 100:0.###} MHz（×{eclk:0.00000}） |"
                : "| eCLK | 未检测 |");
        }
        else
        {
            builder.AppendLine("| CPU | — |");
        }

        builder.AppendLine($"| 全核测试 | {FormatRunSummary(result)} |");
        builder.AppendLine($"| 每核单独测试 | {FormatRunSummary(singleCore)} |");
        builder.AppendLine($"| 全核测试 FMax 恢复 | {RestoreText(result)} |");
        builder.AppendLine($"| 每核单独 FMax 恢复 | {RestoreText(singleCore)} |");
        if (thermal is not null)
        {
            string thermalEnd = thermal.Finished.HasValue
                ? thermal.Finished.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : "未完成";
            string profileName = string.IsNullOrWhiteSpace(thermal.SampleProfileName)
                ? LoadGenerator.DescribeProfile(thermal.SampleProfile)
                : thermal.SampleProfileName;
            builder.AppendLine($"| 温度实验 | {Md(profileName)} · {thermal.Samples.Count} 样本（蓄热 {thermal.HeatSamples.Count}） · {thermal.Started.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} → {thermalEnd} |");
            builder.AppendLine($"| 温度实验 FMax 恢复 | {(thermal.RestoreSucceeded switch { true => "成功", false => "失败", null => "未记录" })} |");
        }

        string? summaryNote = !string.IsNullOrWhiteSpace(primary?.Note) ? primary!.Note : thermal?.Note;
        if (!string.IsNullOrWhiteSpace(summaryNote))
        {
            builder.AppendLine($"| 备注 | {Md(summaryNote)} |");
        }

        builder.AppendLine();
        if (result is not null)
        {
            AppendAllCoreMarkdown(builder, result);
        }

        if (singleCore is not null)
        {
            AppendSingleCoreMarkdown(builder, singleCore);
        }

        if (thermal is { Samples.Count: > 0 } || thermal is { HeatSamples.Count: > 0 })
        {
            AppendThermalMarkdown(builder, thermal);
        }

        builder.AppendLine("## 说明");
        builder.AppendLine();
        builder.AppendLine("- 档位为界面中的实际最高加速频率；SMU 上限为写入/回读的原始 FMax 上限。");
        builder.AppendLine("- 检测到 eCLK 时，档位旁的“eCLK 实际”按 `设定频率 × eCLK 倍率` 计算；图表横轴仍使用实测有效频率。");
        builder.AppendLine("- 实测频率来自 LibreHardwareMonitor 的有效频率中位数，不是 FMax 设定值。");
        builder.AppendLine("- 电压取每档采样期间的**平均值**（不含预热，可与 HWiNFO 的“平均值”列对比）：全核测试为各核心的 SMU PM table 电压（= HWiNFO `Core N VID`），每核单独测试为 `CPU VDDCR_VDD` 封装遥测（= HWiNFO `CPU VDDCR_VDD Voltage (SVI3 TFN)`），同一档位内各核心共享该电压。频率与温度取中位数。");
        builder.AppendLine("- 完整逐点数据请使用“导出 CSV”。");
        builder.AppendLine();

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
    }

    private static void AppendAllCoreMarkdown(StringBuilder builder, SweepRunResult run)
    {
        builder.AppendLine("## 全核测试");
        builder.AppendLine();
        builder.AppendLine($"> 负载算法：`{Md(run.LoadProfileName)}`");
        builder.AppendLine();
        builder.AppendLine("### 每档最高电压核心");
        builder.AppendLine();

        List<SweepPoint> points = run.Series
            .SelectMany(series => series.Points)
            .OrderByDescending(point => point.RequestedFMax)
            .ThenBy(point => point.CcdIndex)
            .ToList();
        if (points.Count == 0)
        {
            builder.AppendLine("_无数据_");
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("| 档位 (MHz) | eCLK 实际 (MHz) | 回读 (MHz) | SMU 上限 (MHz) | CCD | 核心 | 实测频率 (MHz) | 电压 (V) | 温度 (°C) | 封装功耗 (W) | 样本 | 备注 |");
            builder.AppendLine("| ---: | ---: | ---: | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |");
            foreach (SweepPoint point in points)
            {
                builder.AppendLine($"| {point.RequestedFMax} | {run.ToEclkAdjustedFMax(point.RequestedFMax)} | {point.EffectiveFMax} | {point.EffectiveFMaxCeiling} | CCD{point.CcdIndex} | {point.DisplayCoreId} | {FormatClock(point.ClockMHz)} | {FormatVoltage(point.Voltage)} | {FormatTemperature(point.Temperature)} | {FormatPower(point.PackagePower)} | {point.SampleCount} | {(point.IsClockLimited ? "频率受限" : string.Empty)} |");
            }

            builder.AppendLine();
        }

        AppendStepNotes(builder, run);

        builder.AppendLine("### 每核 V/F 汇总");
        builder.AppendLine();
        AppendCoreSummary(builder, run, includeLogicalProcessor: false);
    }

    private static void AppendSingleCoreMarkdown(StringBuilder builder, SweepRunResult run)
    {
        builder.AppendLine("## 每核单独测试");
        builder.AppendLine();
        builder.AppendLine($"> 负载算法：`{Md(run.LoadProfileName)}`；同一档位内各核心共享封装电压 `CPU VDDCR_VDD`。");
        builder.AppendLine();
        AppendStepNotes(builder, run);
        builder.AppendLine("### 每档汇总");
        builder.AppendLine();

        List<FrequencyCoreVoltages> frequencies = run.CoreVoltages
            .OrderByDescending(frequency => frequency.RequestedFMax)
            .ToList();
        if (frequencies.Count == 0)
        {
            builder.AppendLine("_无数据_");
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("| 档位 (MHz) | eCLK 实际 (MHz) | 回读 (MHz) | SMU 上限 (MHz) | 核心数 | 封装功耗 (W) | Tctl (°C) |");
            builder.AppendLine("| ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (FrequencyCoreVoltages frequency in frequencies)
            {
                builder.AppendLine($"| {frequency.RequestedFMax} | {run.ToEclkAdjustedFMax(frequency.RequestedFMax)} | {frequency.EffectiveFMax} | {frequency.EffectiveFMaxCeiling} | {frequency.Cores.Count} | {FormatPower(frequency.PackagePower)} | {FormatTemperature(frequency.Tctl)} |");
            }

            builder.AppendLine();
        }

        builder.AppendLine("### 每核 V/F 汇总");
        builder.AppendLine();
        AppendCoreSummary(builder, run, includeLogicalProcessor: true);
    }

    /// <summary>
    /// Voltage sources actually used (one per step) and the clock-limited
    /// steps, so a report states where its voltages came from.
    /// </summary>
    private static void AppendStepNotes(StringBuilder builder, SweepRunResult run)
    {
        List<string> sources = run.CoreVoltages
            .Select(frequency => frequency.VoltageSource)
            .Where(source => !string.IsNullOrWhiteSpace(source))
            .GroupBy(source => source!)
            .OrderByDescending(group => group.Count())
            .Select(group => $"{Md(group.Key)}（{group.Count()} 档）")
            .ToList();
        builder.AppendLine(sources.Count > 0
            ? $"> 电压来源：{string.Join("；", sources)}"
            : "> 电压来源：未记录");

        List<int> limited = run.CoreVoltages
            .Where(frequency => frequency.IsClockLimited)
            .Select(frequency => frequency.RequestedFMax)
            .OrderByDescending(fmax => fmax)
            .ToList();
        if (limited.Count > 0)
        {
            builder.AppendLine(">");
            builder.AppendLine($"> 频率受限档位：{string.Join("、", limited)} MHz。这些档位的实测频率比档位低 100 MHz 以上，受 PPT 功耗、温度或电流限制，曲线这一段反映的是限制墙而不是 V/F 特性。");
        }

        builder.AppendLine();
    }

    private static void AppendThermalMarkdown(StringBuilder builder, ThermalExperimentResult thermal)
    {
        string profileName = string.IsNullOrWhiteSpace(thermal.SampleProfileName)
            ? LoadGenerator.DescribeProfile(thermal.SampleProfile)
            : thermal.SampleProfileName;
        ThermalExperimentSummary summary = thermal.BuildSummary();
        ThermalClockFit clockFit = thermal.ComputeClockFit();

        builder.AppendLine("## 实验 · 温度");
        builder.AppendLine();
        builder.AppendLine("| 项目 | 值 |");
        builder.AppendLine("| --- | --- |");
        builder.AppendLine($"| 采样指令集 | {Md(profileName)} |");
        builder.AppendLine($"| 锁定目标频率 | {thermal.TargetFMax} MHz（实测有效 {thermal.EffectiveFMax} MHz / SMU 上限 {thermal.EffectiveFMaxCeiling} MHz） |");
        builder.AppendLine($"| 目标控温 / 蓄热峰值 | {thermal.Settings.TargetHeatTempC} °C / {FormatTemperature(thermal.HeatPeakTctl)} °C（{FormatPower(thermal.HeatPeakPower)} W） |");
        if (summary.SampleCount > 0)
        {
            double deltaMv = (summary.HighTempMeanV - summary.LowTempMeanV) * 1000.0;
            builder.AppendLine($"| 采样温区 / 中位频率 | {summary.MinTempC:0.0}–{summary.MaxTempC:0.0} °C（Δ{summary.DeltaTempC:0.0} °C） / {summary.MedianClockMHz:0.0} MHz（{summary.MinClockMHz:0.0}–{summary.MaxClockMHz:0.0} MHz） |");
            builder.AppendLine($"| V-T 线性拟合 | {summary.MeanVoltageFit.SlopeMvPer10C:+0.0;-0.0;0.0} mV / 10°C（R²={summary.MeanVoltageFit.RSquared:0.000}，高温 {summary.HighTempMeanV:0.0000} V vs 低温 {summary.LowTempMeanV:0.0000} V，差值 {deltaMv:+0.0;-0.0;0.0} mV） |");
        }

        if (clockFit.PointCount >= 2)
        {
            double clockDelta = clockFit.HighTempMeanClockMHz - clockFit.LowTempMeanClockMHz;
            builder.AppendLine($"| F-T 线性拟合 | {clockFit.SlopeMHzPer10C:+0.0;-0.0;0.0} MHz / 10°C（R²={clockFit.RSquared:0.000}，高温 {clockFit.HighTempMeanClockMHz:0.0} MHz vs 低温 {clockFit.LowTempMeanClockMHz:0.0} MHz，差值 {clockDelta:+0.0;-0.0;0.0} MHz） |");
        }

        builder.AppendLine();

        IReadOnlyList<ThermalTempBucket> buckets = thermal.BuildTemperatureBuckets(5.0);
        if (buckets.Count > 0)
        {
            builder.AppendLine("### 分温区实测 (5 °C)");
            builder.AppendLine();
            builder.AppendLine("| 温区 (°C) | 样本数 | 均值频率 (MHz) | 均值电压 (V) | 均值功耗 (W) |");
            builder.AppendLine("| --- | ---: | ---: | ---: | ---: |");
            foreach (ThermalTempBucket b in buckets)
            {
                builder.AppendLine($"| {b.StartTempC:0}–{b.EndTempC:0} | {b.Count} | {b.MeanClockMHz:0.0} | {b.MeanVoltageV:0.0000} | {b.MeanPowerW:0.0} |");
            }

            builder.AppendLine();
        }
    }

    private static void AppendCoreSummary(
        StringBuilder builder,
        SweepRunResult run,
        bool includeLogicalProcessor)
    {
        List<IGrouping<(int CcdIndex, int CoreId), (FrequencyCoreVoltages Frequency, CoreVoltageSample Core)>> groups =
            run.CoreVoltages
                .SelectMany(frequency => frequency.Cores.Select(core => (Frequency: frequency, Core: core)))
                .GroupBy(item => (item.Core.CcdIndex, item.Core.CoreId))
                .OrderBy(group => group.Key.CcdIndex)
                .ThenBy(group => group.Key.CoreId)
                .ToList();

        if (groups.Count == 0)
        {
            builder.AppendLine("_无数据_");
            builder.AppendLine();
            return;
        }

        if (includeLogicalProcessor)
        {
            builder.AppendLine("| CCD | 核心 | 逻辑处理器 | 档位 | 实测频率范围 (MHz) | 电压范围 (V) | 温度范围 (°C) |");
            builder.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
        }
        else
        {
            builder.AppendLine("| CCD | 核心 | 档位 | 实测频率范围 (MHz) | 电压范围 (V) | 温度范围 (°C) |");
            builder.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        }

        foreach (IGrouping<(int CcdIndex, int CoreId), (FrequencyCoreVoltages Frequency, CoreVoltageSample Core)> group in groups)
        {
            List<double> clocks = group
                .Select(item => item.Core.ClockMHz)
                .Where(SensorValueSanity.IsPlausibleClock)
                .ToList();
            List<double> voltages = group
                .Select(item => item.Core.Voltage)
                .Where(SensorValueSanity.IsPlausibleVoltage)
                .ToList();
            List<double> temperatures = group
                .Select(item => item.Core.Temperature)
                .Where(value => value > 0)
                .ToList();
            int logicalProcessor = group
                .Select(item => item.Core.LogicalProcessor)
                .Where(value => value >= 0)
                .DefaultIfEmpty(-1)
                .First();
            int steps = group
                .Select(item => item.Frequency.RequestedFMax)
                .Distinct()
                .Count();

            if (includeLogicalProcessor)
            {
                builder.AppendLine($"| CCD{group.Key.CcdIndex} | {group.First().Core.DisplayCoreId} | {(logicalProcessor >= 0 ? logicalProcessor.ToString(CultureInfo.InvariantCulture) : "—")} | {steps} | {Range(clocks, "0")} | {Range(voltages, "0.000")} | {Range(temperatures, "0.0")} |");
            }
            else
            {
                builder.AppendLine($"| CCD{group.Key.CcdIndex} | {group.First().Core.DisplayCoreId} | {steps} | {Range(clocks, "0")} | {Range(voltages, "0.000")} | {Range(temperatures, "0.0")} |");
            }
        }

        builder.AppendLine();
    }

    private static string FormatRunSummary(SweepRunResult? run)
    {
        if (run is null)
        {
            return "未运行";
        }

        int steps = run.CoreVoltages.Count;
        int samples = run.CoreVoltages.Sum(frequency => frequency.Cores.Count);
        string end = run.Finished.HasValue
            ? run.Finished.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : "未完成";
        return $"{steps} 档 / {samples} 个核心样本 · {run.Started.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} → {end}";
    }

    private static string RestoreText(SweepRunResult? run)
    {
        if (run is null)
        {
            return "未运行";
        }

        return run.RestoreSucceeded switch
        {
            true => "成功",
            false => "失败",
            null => "未记录"
        };
    }

    private static string FormatCcds(IReadOnlyCollection<int> ccds)
    {
        return ccds.Count == 0
            ? "—"
            : string.Join("、", ccds.OrderBy(ccd => ccd).Select(ccd => $"CCD{ccd}"));
    }

    private static string Range(IReadOnlyCollection<double> values, string format)
    {
        if (values.Count == 0)
        {
            return "—";
        }

        double minimum = values.Min();
        double maximum = values.Max();
        if (minimum.Equals(maximum))
        {
            return minimum.ToString(format, CultureInfo.InvariantCulture);
        }

        return $"{minimum.ToString(format, CultureInfo.InvariantCulture)}–{maximum.ToString(format, CultureInfo.InvariantCulture)}";
    }

    private static string FormatClock(double value) =>
        SensorValueSanity.IsPlausibleClock(value)
            ? value.ToString("0", CultureInfo.InvariantCulture)
            : "—";

    private static string FormatVoltage(double value) =>
        SensorValueSanity.IsPlausibleVoltage(value)
            ? value.ToString("0.000", CultureInfo.InvariantCulture)
            : "—";

    private static string FormatTemperature(double value) =>
        value > 0 ? value.ToString("0.0", CultureInfo.InvariantCulture) : "—";

    private static string FormatPower(double value) =>
        value > 0 ? value.ToString("0.0", CultureInfo.InvariantCulture) : "—";

    private static string Md(string? text) =>
        (text ?? string.Empty).Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim();

    private static void ApplyEmptyState(
        PlotModel model,
        LinearAxis xAxis,
        LinearAxis yAxis,
        double xMin,
        double xMax,
        double yMin,
        double yMax)
    {
        model.IsLegendVisible = false;
        xAxis.Title = null;
        xAxis.TextColor = OxyColors.Transparent;
        yAxis.Title = null;
        yAxis.TextColor = OxyColors.Transparent;

        model.Annotations.Add(new PlainTextAnnotation
        {
            Text = "等待测试数据",
            TextPosition = new DataPoint((xMin + xMax) / 2, (yMin + yMax) / 2),
            TextColor = Muted,
            Font = "Microsoft YaHei UI",
            FontSize = 18,
            TextHorizontalAlignment = HorizontalAlignment.Center,
            TextVerticalAlignment = VerticalAlignment.Middle
        });
    }

    private static OxyColor CcdColor(int ccdIndex)
    {
        return CcdPalette[Math.Abs(ccdIndex) % CcdPalette.Length];
    }

    private static void AppendThermalSamplesCsv(StringBuilder builder, IEnumerable<ThermalExperimentSample> samples)
    {
        builder.AppendLine("# elapsed_s,tctl_c,mean_effective_clock_mhz,max_core_clock_mhz,mean_core_vid_v,max_core_vid_v,max_core_id,vddcr_vdd_v,package_power_w,voltage_source");
        foreach (ThermalExperimentSample sample in samples)
        {
            builder.AppendLine(string.Join(",",
                sample.ElapsedSeconds.ToString("0.00", CultureInfo.InvariantCulture),
                sample.Tctl.ToString("0.0", CultureInfo.InvariantCulture),
                sample.MeanEffectiveClockMHz.ToString("0.0", CultureInfo.InvariantCulture),
                sample.MaxCoreClockMHz.ToString("0.0", CultureInfo.InvariantCulture),
                sample.MeanCoreVoltage.ToString("0.0000", CultureInfo.InvariantCulture),
                sample.MaxCoreVoltage.ToString("0.0000", CultureInfo.InvariantCulture),
                sample.MaxCoreDisplayId.ToString(CultureInfo.InvariantCulture),
                sample.VddcrVdd.ToString("0.0000", CultureInfo.InvariantCulture),
                sample.PackagePower.ToString("0.0", CultureInfo.InvariantCulture),
                Escape(sample.VoltageSource)));
        }
    }

    private static string Escape(string text) => text.Replace(",", ";").Replace("\r", " ").Replace("\n", " ");
}
