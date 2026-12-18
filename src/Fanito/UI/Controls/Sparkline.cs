using System.Windows;
using System.Windows.Media;

namespace Fanito.UI.Controls;

/// <summary>Compact filled line used inside the system cards.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double?>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SeriesBrushProperty = DependencyProperty.Register(
        nameof(SeriesBrush), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double?>? Values { get => (IReadOnlyList<double?>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }

    public Brush SeriesBrush { get => (Brush)GetValue(SeriesBrushProperty); set => SetValue(SeriesBrushProperty, value); }

    public Sparkline() => SnapsToDevicePixels = true;

    protected override void OnRender(DrawingContext dc)
    {
        var values = Values;
        double w = ActualWidth, h = ActualHeight;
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

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        Point? first = null, last = null;
        using (var lctx = line.Open())
        {
            bool started = false;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i] is not double v || !double.IsFinite(v))
                {
                    started = false;
                    continue;
                }

                var point = new Point(w * i / (values.Count - 1), Math.Clamp(h - v / max * (h - 2), 0, h));
                first ??= point;
                last = point;
                if (started)
                    lctx.LineTo(point, true, false);
                else
                    lctx.BeginFigure(point, false, false);
                started = true;
            }
        }

        if (first is null || last is null)
            return;

        using (var actx = area.Open())
        {
            actx.BeginFigure(first.Value, true, true);
            actx.LineTo(last.Value, true, false);
            actx.LineTo(new Point(last.Value.X, h), true, false);
            actx.LineTo(new Point(first.Value.X, h), true, false);
        }

        line.Freeze();
        area.Freeze();
        var fill = SeriesBrush.Clone();
        fill.Opacity = 0.16;
        fill.Freeze();
        dc.DrawGeometry(fill, null, area);
        var pen = new Pen(SeriesBrush, 1.4) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);
    }
}
