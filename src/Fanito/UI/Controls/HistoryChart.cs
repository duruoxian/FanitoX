using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Fanito.Core;

namespace Fanito.UI.Controls;

public sealed record ChartSeries(string Name, Brush Brush, IReadOnlyList<double?> Values);

/// <summary>Temperature lines or fan-speed bars over the selected window, with a hover crosshair.</summary>
public sealed class HistoryChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(IReadOnlyList<ChartSeries>), typeof(HistoryChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HoverIndexProperty = DependencyProperty.Register(
        nameof(HoverIndex), typeof(int), typeof(HistoryChart),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinYProperty = DependencyProperty.Register(
        nameof(MinY), typeof(double), typeof(HistoryChart),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxYProperty = DependencyProperty.Register(
        nameof(MaxY), typeof(double), typeof(HistoryChart),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BarsModeProperty = DependencyProperty.Register(
        nameof(BarsMode), typeof(bool), typeof(HistoryChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty YFormatProperty = DependencyProperty.Register(
        nameof(YFormat), typeof(string), typeof(HistoryChart),
        new FrameworkPropertyMetadata("0", FrameworkPropertyMetadataOptions.AffectsRender));

    private const double RightGutter = 36;
    private const double TopPad = 6;

    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }

    public int HoverIndex { get => (int)GetValue(HoverIndexProperty); set => SetValue(HoverIndexProperty, value); }

    public double MinY { get => (double)GetValue(MinYProperty); set => SetValue(MinYProperty, value); }

    public double MaxY { get => (double)GetValue(MaxYProperty); set => SetValue(MaxYProperty, value); }

    public bool BarsMode { get => (bool)GetValue(BarsModeProperty); set => SetValue(BarsModeProperty, value); }

    public string YFormat { get => (string)GetValue(YFormatProperty); set => SetValue(YFormatProperty, value); }

    public int Count
    {
        get
        {
            int n = 0;
            if (Series is { } series)
                foreach (var s in series)
                    n = Math.Max(n, s.Values.Count);
            return n;
        }
    }

    public HistoryChart() => SnapsToDevicePixels = true;

    /// <summary>Rounds a raw grid interval up to 1, 2, 2.5, 4, 5 or 10 × 10^n so the labels stay readable.</summary>
    private static double NiceStep(double raw)
    {
        if (!(raw > 0))
            return 1;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double normalized = raw / magnitude;
        double nice = normalized <= 1 ? 1
            : normalized <= 2 ? 2
            : normalized <= 2.5 ? 2.5
            : normalized <= 4 ? 4
            : normalized <= 5 ? 5
            : 10;
        return nice * magnitude;
    }

    /// <summary>Next nice step: 1→2→2.5→4→5→10.</summary>
    private static double NextNiceStep(double step)
    {
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(step)));
        double normalized = step / magnitude;
        double next = normalized < 1.5 ? 2
            : normalized < 2.25 ? 2.5
            : normalized < 3 ? 4
            : normalized < 4.5 ? 5
            : normalized < 6 ? 10
            : 20;
        return next * magnitude;
    }

    /// <summary>Sample index under a point (x relative to this element), or -1 when outside the plot.</summary>
    public int IndexAt(double x)
    {
        int n = Count;
        if (n == 0)
            return -1;
        double plotW = Math.Max(1, ActualWidth - RightGutter);
        if (x < -4 || x > plotW + 4)
            return -1;
        return Math.Clamp((int)Math.Round(x / plotW * (n - 1)), 0, n - 1);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        var series = Series;
        int n = Count;
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var secondary = ThemeManager.Get<Brush>("TextSecondary");
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (series is null || n == 0)
        {
            var empty = new FormattedText("等待数据…", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, secondary, ppd);
            dc.DrawText(empty, new Point((w - empty.Width) / 2, (h - empty.Height) / 2));
            return;
        }

        double plotW = Math.Max(1, w - RightGutter), plotH = Math.Max(1, h - TopPad);
        double dataMin = MinY, dataMax = MaxY <= MinY ? MinY + 1 : MaxY;
        double min = dataMin, max = dataMax;

        var gridPen = new Pen(ThemeManager.Get<Brush>("GridLine"), 1);
        gridPen.Freeze();
        // Short charts (the fan strip) only get room for the top and bottom gridline and label.
        bool shortChart = ActualHeight < 90;
        int divisions = shortChart ? 1 : 4;

        // The grid step is a round number, so the labels are evenly spaced instead of 30/48/65/83/100.
        double gridStep = 0;
        if (divisions > 1)
        {
            gridStep = NiceStep((dataMax - dataMin) / divisions);
            // Flooring the minimum can leave the top out of range (30–110 with step 20 only reaches 100).
            // Raise the step to the next nice value instead of shifting the window: max stays equal to
            // min + divisions*step, so the grid lines, labels and plotted curves share one scale.
            for (int guard = 0; guard < 8; guard++)
            {
                min = Math.Floor(dataMin / gridStep) * gridStep;
                max = min + divisions * gridStep;
                if (max >= dataMax - gridStep * 0.001)
                    break;

                gridStep = NextNiceStep(gridStep);
            }

            if (max <= min)
                max = min + gridStep;
        }

        for (int k = 0; k <= divisions; k++)
        {
            double value = divisions > 1 ? min + gridStep * k : min + (max - min) * k / divisions;
            double y = Math.Round(plotH * (1 - (double)k / divisions)) + 0.5;
            dc.DrawLine(gridPen, new Point(0, y), new Point(plotW, y));
            var label = new FormattedText(value.ToString(YFormat, CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, secondary, ppd);
            // Tall charts centre each label on its gridline. The short chart is too tight for that: its top label
            // is clamped to just below the top gridline, and its bottom label is lifted to just above the bottom one.
            double labelY = Math.Clamp(y - label.Height / 2, 0, h - label.Height);
            if (shortChart && k == 0)
                labelY = y - label.Height;
            dc.DrawText(label, new Point(plotW + 6, labelY));
        }

        foreach (var s in series)
        {
            int m = s.Values.Count;
            if (m == 0)
                continue;

            if (BarsMode)
            {
                var fill = s.Brush.Clone();
                fill.Opacity = 0.5;
                fill.Freeze();
                double step = n > 1 ? plotW / (n - 1) : plotW;
                double barWidth = Math.Clamp(step * 0.7, 1, 7);
                for (int i = 0; i < m; i++)
                {
                    if (s.Values[i] is not double v)
                        continue;
                    double y = Math.Clamp(plotH * (1 - (v - min) / (max - min)), 0, plotH);
                    double x0 = Math.Clamp(i * step - barWidth / 2, 0, plotW), x1 = Math.Clamp(i * step + barWidth / 2, 0, plotW);
                    if (x1 - x0 >= 0.5 && plotH - y >= 0.5)
                        dc.DrawRectangle(fill, null, new Rect(x0, y, x1 - x0, plotH - y));
                }

                continue;
            }

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool started = false;
                for (int i = 0; i < m; i++)
                {
                    if (s.Values[i] is not double v)
                    {
                        started = false;
                        continue;
                    }

                    double x = n > 1 ? plotW * i / (n - 1) : plotW / 2;
                    double y = Math.Clamp(plotH * (1 - (v - min) / (max - min)), -2, plotH + 2);
                    var point = new Point(x, y);
                    if (started)
                        ctx.LineTo(point, true, false);
                    else
                        ctx.BeginFigure(point, false, false);
                    started = true;
                }
            }

            geometry.Freeze();
            var pen = new Pen(s.Brush, 1.6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        int hover = HoverIndex;
        if (hover >= 0 && hover < n)
        {
            double hx = n > 1 ? plotW * hover / (n - 1) : plotW / 2;
            var hoverPen = new Pen(secondary, 1);
            hoverPen.Freeze();
            dc.DrawLine(hoverPen, new Point(hx, 0), new Point(hx, plotH));
            if (!BarsMode)
            {
                var ringPen = new Pen(ThemeManager.Get<Brush>("PanelBg"), 1.5);
                ringPen.Freeze();
                foreach (var s in series)
                {
                    if (hover < s.Values.Count && s.Values[hover] is double v)
                        dc.DrawEllipse(s.Brush, ringPen, new Point(hx, Math.Clamp(plotH * (1 - (v - min) / (max - min)), 0, plotH)), 3.5, 3.5);
                }
            }
        }
    }
}
