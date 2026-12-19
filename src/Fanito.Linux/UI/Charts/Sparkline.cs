using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fanito.UI.Charts;

/// <summary>
/// 统计卡底部的迷你火花线：一条细线 + 同色渐变填充，纵轴按窗口内的最大值归一。
/// 与 <see cref="HistoryChart"/> 共用同一套槽位取色，卡片和温度图上的同一条指标是同一个颜色。
/// </summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double?>?> ValuesProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double?>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> BaseBrushProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(BaseBrush));

    public static readonly StyledProperty<int> SlotProperty =
        AvaloniaProperty.Register<Sparkline, int>(nameof(Slot));

    static Sparkline()
    {
        AffectsRender<Sparkline>(ValuesProperty, BaseBrushProperty, SlotProperty);
    }

    public IReadOnlyList<double?>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? BaseBrush
    {
        get => GetValue(BaseBrushProperty);
        set => SetValue(BaseBrushProperty, value);
    }

    public int Slot
    {
        get => GetValue(SlotProperty);
        set => SetValue(SlotProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var values = Values;
        double w = Bounds.Width, h = Bounds.Height;
        if (values is null || values.Count < 2 || w <= 0 || h <= 0)
            return;

        double max = 0;
        foreach (var v in values)
        {
            if (v is double d && double.IsFinite(d) && d > max)
                max = d;
        }

        if (max <= 0)
            max = 1;

        double X(int i) => w * i / (values.Count - 1);
        double Y(double v) => Math.Clamp(h - v / max * (h - 2), 0, h);

        var color = SeriesPalette.For((BaseBrush as ISolidColorBrush)?.Color ?? Colors.DodgerBlue, Slot);

        int runStart = -1;
        for (int i = 0; i <= values.Count; i++)
        {
            bool ok = i < values.Count && values[i] is double d && double.IsFinite(d);
            if (ok)
            {
                if (runStart < 0)
                    runStart = i;
            }
            else if (runStart >= 0)
            {
                DrawRun(context, values, color, runStart, i - 1, X, Y, w, h);
                runStart = -1;
            }
        }
    }

    private static void DrawRun(
        DrawingContext context,
        IReadOnlyList<double?> values,
        Color color,
        int from,
        int to,
        Func<int, double> x,
        Func<double, double> y,
        double w,
        double h)
    {
        if (to < from)
            return;

        if (to == from)
        {
            context.DrawEllipse(new SolidColorBrush(color), null, new Point(x(from), y(values[from]!.Value)), 1.1, 1.1);
            return;
        }

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(x(from), y(values[from]!.Value)), false);
            for (int i = from + 1; i <= to; i++)
                ctx.LineTo(new Point(x(i), y(values[i]!.Value)));
            ctx.EndFigure(false);
        }

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(x(from), h), true);
            for (int i = from; i <= to; i++)
                ctx.LineTo(new Point(x(i), y(values[i]!.Value)));
            ctx.LineTo(new Point(x(to), h));
            ctx.EndFigure(true);
        }

        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(SeriesPalette.WithAlpha(color, 0.18), 0),
                new GradientStop(SeriesPalette.WithAlpha(color, 0.0), 1),
            },
        };

        var pen = new Pen(new SolidColorBrush(color), 1.4)
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };

        context.DrawGeometry(fill, null, area);
        context.DrawGeometry(null, pen, line);
    }
}