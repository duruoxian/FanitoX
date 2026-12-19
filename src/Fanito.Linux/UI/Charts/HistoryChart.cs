using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Fanito.UI.Charts;

/// <summary>
/// 历史曲线：温度画折线（同色渐变填充到基线），风扇转速画柱。
///
/// 表现与 Windows 版 HistoryChart 一致：右侧 36 DIP 留给刻度文字，网格 4 等分，
/// 高度不足 90 DIP（风扇条）时只画上下两条网格和两条标签——上标签抬到线上方、
/// 下标签压到线下方，两个 10 px 的标签才挤得下且不重叠。
///
/// 颜色全部来自 DynamicResource 绑定的画笔属性：绘制时再从 LineBrush / FanBrush 派生
/// 需要的那几条曲线颜色，所以换主题时曲线立刻跟着变。
/// </summary>
public sealed class HistoryChart : Control
{
    private const double RightGutter = 36;
    private const double TopPad = 6;

    public static readonly StyledProperty<IReadOnlyList<ChartSeries>?> SeriesProperty =
        AvaloniaProperty.Register<HistoryChart, IReadOnlyList<ChartSeries>?>(nameof(Series));

    public static readonly StyledProperty<int> HoverIndexProperty =
        AvaloniaProperty.Register<HistoryChart, int>(nameof(HoverIndex), -1);

    public static readonly StyledProperty<double> MinYProperty =
        AvaloniaProperty.Register<HistoryChart, double>(nameof(MinY));

    public static readonly StyledProperty<double> MaxYProperty =
        AvaloniaProperty.Register<HistoryChart, double>(nameof(MaxY), 100);

    public static readonly StyledProperty<bool> BarsModeProperty =
        AvaloniaProperty.Register<HistoryChart, bool>(nameof(BarsMode));

    public static readonly StyledProperty<string> YFormatProperty =
        AvaloniaProperty.Register<HistoryChart, string>(nameof(YFormat), "0");

    public static readonly StyledProperty<IBrush?> LineBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(LineBrush));

    public static readonly StyledProperty<IBrush?> FanBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(FanBrush));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(GridBrush));

    public static readonly StyledProperty<IBrush?> LabelBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(LabelBrush));

    public static readonly StyledProperty<IBrush?> RingBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(RingBrush));

    public static readonly StyledProperty<IBrush?> HoverBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(HoverBrush));

    static HistoryChart()
    {
        AffectsRender<HistoryChart>(
            SeriesProperty, HoverIndexProperty, MinYProperty, MaxYProperty, BarsModeProperty, YFormatProperty,
            LineBrushProperty, FanBrushProperty, GridBrushProperty, LabelBrushProperty, RingBrushProperty, HoverBrushProperty);
    }

    public IReadOnlyList<ChartSeries>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public int HoverIndex
    {
        get => GetValue(HoverIndexProperty);
        set => SetValue(HoverIndexProperty, value);
    }

    public double MinY
    {
        get => GetValue(MinYProperty);
        set => SetValue(MinYProperty, value);
    }

    public double MaxY
    {
        get => GetValue(MaxYProperty);
        set => SetValue(MaxYProperty, value);
    }

    public bool BarsMode
    {
        get => GetValue(BarsModeProperty);
        set => SetValue(BarsModeProperty, value);
    }

    public string YFormat
    {
        get => GetValue(YFormatProperty);
        set => SetValue(YFormatProperty, value);
    }

    public IBrush? LineBrush
    {
        get => GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public IBrush? FanBrush
    {
        get => GetValue(FanBrushProperty);
        set => SetValue(FanBrushProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public IBrush? LabelBrush
    {
        get => GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public IBrush? RingBrush
    {
        get => GetValue(RingBrushProperty);
        set => SetValue(RingBrushProperty, value);
    }

    public IBrush? HoverBrush
    {
        get => GetValue(HoverBrushProperty);
        set => SetValue(HoverBrushProperty, value);
    }

    /// <summary>最长一条曲线的点数。</summary>
    public int Count
    {
        get
        {
            int n = 0;
            if (Series is { } series)
            {
                foreach (var s in series)
                    n = Math.Max(n, s.Values.Count);
            }

            return n;
        }
    }

    /// <summary>横坐标 <paramref name="x"/>（相对本控件）落在第几个采样上，出界给 -1。</summary>
    public int IndexAt(double x)
    {
        int n = Count;
        if (n == 0)
            return -1;

        double plotW = Math.Max(1, Bounds.Width - RightGutter);
        if (x < -4 || x > plotW + 4)
            return -1;

        return Math.Clamp((int)Math.Round(x / plotW * (n - 1)), 0, n - 1);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;

        var labelBrush = LabelBrush ?? Brushes.Gray;
        var typeface = new Typeface(TextElement.GetFontFamily(this));

        if (Series is not { Count: > 0 } series || Count == 0)
        {
            var empty = new FormattedText("等待数据…", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, labelBrush);
            context.DrawText(empty, new Point((w - empty.Width) / 2, (h - empty.Height) / 2));
            return;
        }

        int n = Count;
        double plotW = Math.Max(1, w - RightGutter), plotH = Math.Max(1, h - TopPad);

        // 刻度按整步长取（Windows 版同一套 NiceStep）：30–100 得到 20/40/60/80/100，
        // 而不是把量程四等分成 30/47.5/65/82.5/100 这种难读的数字。
        var axis = ComputeAxis(MinY, MaxY, h);
        double min = axis.Min, max = axis.Max, gridStep = axis.Step;
        int divisions = axis.Divisions;

        // 短图（风扇条）只放得下上下两条线：中间再塞刻度会和曲线糊在一起。
        bool shortChart = h < 90;

        var gridPen = new Pen(GridBrush ?? Brushes.LightGray, 1);
        for (int k = 0; k <= divisions; k++)
        {
            double value = divisions > 1 ? min + gridStep * k : min + (max - min) * k / divisions;
            double y = Math.Round(plotH * (1 - (double)k / divisions)) + 0.5;
            context.DrawLine(gridPen, new Point(0, y), new Point(plotW, y));

            var label = new FormattedText(Format(value), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, labelBrush);
            // 长图把标签垂直居中在网格线上；短图空间不够：上标签抬到线上面，下标签压到线下面。
            double labelY = Math.Clamp(y - label.Height / 2, 0, h - label.Height);
            if (shortChart && k == 0)
                labelY = y - label.Height;
            context.DrawText(label, new Point(plotW + 6, labelY));
        }

        using (context.PushClip(new Rect(-2, -4, plotW + 4, plotH + 8)))
        {
            if (BarsMode)
                DrawBars(context, series, n, plotW, plotH, min, max);
            else
                DrawLines(context, series, n, plotW, plotH, min, max);
        }

        DrawHover(context, n, plotW, plotH, min, max, typeface);
    }

    private void DrawBars(DrawingContext context, IReadOnlyList<ChartSeries> series, int n, double plotW, double plotH, double min, double max)
    {
        var fan = (FanBrush as ISolidColorBrush)?.Color ?? Colors.MediumPurple;
        var fill = new SolidColorBrush(SeriesPalette.WithAlpha(fan, 0.75));
        double step = n > 1 ? plotW / (n - 1) : plotW;
        double barWidth = Math.Clamp(step * 0.7, 1, 7);

        foreach (var s in series)
        {
            int m = s.Values.Count;
            for (int i = 0; i < m; i++)
            {
                if (s.Values[i] is not double v)
                    continue;

                double y = Math.Clamp(plotH * (1 - (v - min) / (max - min)), 0, plotH);
                double x0 = Math.Clamp(i * step - barWidth / 2, 0, plotW), x1 = Math.Clamp(i * step + barWidth / 2, 0, plotW);
                if (x1 - x0 >= 0.5 && plotH - y >= 0.5)
                    context.DrawRectangle(fill, null, new Rect(x0, y, x1 - x0, plotH - y));
            }
        }
    }

    private void DrawLines(DrawingContext context, IReadOnlyList<ChartSeries> series, int n, double plotW, double plotH, double min, double max)
    {
        var baseColor = (LineBrush as ISolidColorBrush)?.Color ?? Colors.OrangeRed;

        double X(int i) => n > 1 ? plotW * i / (n - 1) : plotW / 2;
        double Y(double v) => Math.Clamp(plotH * (1 - (v - min) / (max - min)), -2, plotH + 2);

        foreach (var s in series)
        {
            var color = SeriesPalette.For(baseColor, s.Slot);
            int m = s.Values.Count;
            int runStart = -1;
            for (int i = 0; i <= m; i++)
            {
                bool ok = i < m && s.Values[i] is double;
                if (ok)
                {
                    if (runStart < 0)
                        runStart = i;
                }
                else if (runStart >= 0)
                {
                    DrawRun(context, s, color, runStart, i - 1, X, Y, plotW, plotH);
                    runStart = -1;
                }
            }
        }
    }

    private static void DrawRun(
        DrawingContext context,
        ChartSeries series,
        Color color,
        int from,
        int to,
        Func<int, double> x,
        Func<double, double> y,
        double plotW,
        double plotH)
    {
        if (to < from)
            return;

        if (to == from)
        {
            // 单点也要看得见：点一个 1.6 px 的小圆。
            var dot = new SolidColorBrush(color);
            context.DrawEllipse(dot, null, new Point(x(from), y(series.Values[from]!.Value)), 1.2, 1.2);
            return;
        }

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(x(from), y(series.Values[from]!.Value)), false);
            for (int i = from + 1; i <= to; i++)
                ctx.LineTo(new Point(x(i), y(series.Values[i]!.Value)));
            ctx.EndFigure(false);
        }

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(x(from), plotH), true);
            for (int i = from; i <= to; i++)
                ctx.LineTo(new Point(x(i), y(series.Values[i]!.Value)));
            ctx.LineTo(new Point(x(to), plotH));
            ctx.EndFigure(true);
        }

        // 渐变填充：贴线处最浓，到底线完全透明；两条线重叠时也不会糊成一块。
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(SeriesPalette.WithAlpha(color, 0.20), 0),
                new GradientStop(SeriesPalette.WithAlpha(color, 0.0), 1),
            },
        };

        var pen = new Pen(new SolidColorBrush(color), 1.6)
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };

        context.DrawGeometry(fill, null, area);
        context.DrawGeometry(null, pen, line);
    }

    private void DrawHover(DrawingContext context, int n, double plotW, double plotH, double min, double max, Typeface typeface)
    {
        int hover = HoverIndex;
        if (hover < 0 || hover >= n || Series is not { } series)
            return;

        double hx = n > 1 ? plotW * hover / (n - 1) : plotW / 2;
        var hoverPen = new Pen(HoverBrush ?? Brushes.Gray, 1);
        context.DrawLine(hoverPen, new Point(hx, 0), new Point(hx, plotH));

        if (BarsMode)
            return;

        var baseColor = (LineBrush as ISolidColorBrush)?.Color ?? Colors.OrangeRed;
        var ringPen = new Pen(RingBrush ?? Brushes.White, 1.5);
        foreach (var s in series)
        {
            if (hover >= s.Values.Count || s.Values[hover] is not double v)
                continue;

            double y = Math.Clamp(plotH * (1 - (v - min) / (max - min)), 0, plotH);
            var dot = new SolidColorBrush(SeriesPalette.For(baseColor, s.Slot));
            context.DrawEllipse(dot, ringPen, new Point(hx, y), 3.5, 3.5);
        }
    }

    private string Format(double value) => value.ToString(YFormat, CultureInfo.CurrentCulture);

    /// <summary>把原始步长向上取整到 1 / 2 / 2.5 / 4 / 5 / 10 × 10^n，刻度读数才整齐。</summary>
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

    /// <summary>下一个整档步长：1→2→2.5→4→5→10。</summary>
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

    /// <summary>
    /// 把 [min, max] 扩成整步长区间。温度 30–100 得到 20/40/60/80/100；短图不分段（只有上下两条线）。
    /// 与 Windows 版 HistoryChart 的算法一致，两平台同一量程下的刻度相同。
    /// </summary>
    internal static (double Min, double Max, double Step, int Divisions) ComputeAxis(double minY, double maxY, double height)
    {
        // 单值曲线（例如温度恒定后把上下限收成同一个值）会让 (max-min) 变 0，
        // 映射结果是 NaN/Infinity，Math.Clamp 拦不住 NaN。先把量程撑开成至少 1。
        double min = minY, max = maxY;
        if (!double.IsFinite(min))
            min = 0;
        if (!double.IsFinite(max))
            max = min + 1;
        if (max <= min)
            max = min + 1;

        bool shortChart = height < 90;
        int divisions = shortChart ? 1 : 4;
        if (divisions == 1)
            return (min, max, 0, divisions);

        double dataMin = min, dataMax = max;
        double step = NiceStep((max - min) / divisions);

        // 下限按步长向下取整后，4 段可能盖不住 dataMax（例如 30–110、step 20 只到 100）。
        // 这时把步长升到下一个整档再重算，始终保持 max = min + divisions*step、
        // 网格线和标签都按同一个 step 画，最上面的刻度就是轴顶。
        for (int guard = 0; guard < 8; guard++)
        {
            min = Math.Floor(dataMin / step) * step;
            max = min + divisions * step;
            if (max >= dataMax - step * 0.001)
                break;

            step = NextNiceStep(step);
        }

        if (max <= min)
            max = min + step;

        return (min, max, step, divisions);
    }
}