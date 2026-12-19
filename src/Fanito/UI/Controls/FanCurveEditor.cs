using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Fanito.Core;

namespace Fanito.UI.Controls;

/// <summary>Draggable temperature → fan percent curve. Drag a handle, click empty space to add, right-click a handle to remove.</summary>
public sealed class FanCurveEditor : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<FanCurvePoint>), typeof(FanCurveEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(FanCurveEditor),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Pad = 26;
    private const double HandleRadius = 5.5;
    private const double HitRadius = 14;
    private FanCurvePoint? _drag;

    public event EventHandler? PointsChanged;

    public IReadOnlyList<FanCurvePoint>? Points { get => (IReadOnlyList<FanCurvePoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    public double TempMin { get; set; } = 30;

    public double TempMax { get; set; } = 100;

    public FanCurveEditor()
    {
        SnapsToDevicePixels = true;
        Focusable = true;
        Cursor = Cursors.Cross;
    }

    private double X(double temp) => Pad + (temp - TempMin) / Math.Max(1, TempMax - TempMin) * Math.Max(1, ActualWidth - 2 * Pad);

    private double Y(double percent) => ActualHeight - Pad - percent / 100.0 * Math.Max(1, ActualHeight - 2 * Pad);

    private double TempAt(double x) => TempMin + (x - Pad) / Math.Max(1, ActualWidth - 2 * Pad) * (TempMax - TempMin);

    private double PercentAt(double y) => (ActualHeight - Pad - y) / Math.Max(1, ActualHeight - 2 * Pad) * 100;

    private static double Distance(Point a, FanCurvePoint b, Func<double, double> x, Func<double, double> y)
        => (a - new Point(x(b.Temp), y(b.Percent))).Length;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        dc.DrawRoundedRectangle(ThemeManager.Get<Brush>("CardBg"), new Pen(ThemeManager.Get<Brush>("CardBorder"), 1), new Rect(0.5, 0.5, w - 1, h - 1), 8, 8);

        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var secondary = ThemeManager.Get<Brush>("TextSecondary");
        var gridPen = new Pen(ThemeManager.Get<Brush>("GridLine"), 1);
        gridPen.Freeze();
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double lastLabelRight = double.NegativeInfinity;
        for (int temp = (int)TempMin; temp <= TempMax; temp += 10)
        {
            double x = Math.Round(X(temp)) + 0.5;
            dc.DrawLine(gridPen, new Point(x, 4), new Point(x, h - Pad + 4));
            // Label the same places the grid is drawn; only an actual collision is skipped, so 50/70/90 are
            // not silently missing while their gridlines are there.
            var label = new FormattedText(temp.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, secondary, ppd);
            double labelX = Math.Clamp(x - label.Width / 2, 0, Math.Max(0, w - label.Width));
            bool endpoint = temp == (int)TempMin || temp == (int)TempMax;
            if (endpoint || labelX > lastLabelRight + 6)
            {
                dc.DrawText(label, new Point(labelX, h - label.Height - 2));
                lastLabelRight = labelX + label.Width;
            }
        }

        for (int percent = 0; percent <= 100; percent += 25)
        {
            double y = Math.Round(Y(percent)) + 0.5;
            dc.DrawLine(gridPen, new Point(Pad - 4, y), new Point(w - 4, y));
            var label = new FormattedText(percent + "%", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, secondary, ppd);
            dc.DrawText(label, new Point(2, Math.Clamp(y - label.Height / 2, 0, h - label.Height)));
        }

        var points = Points;
        if (points is null || points.Count == 0)
            return;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(X(points[0].Temp), Y(points[0].Percent)), false, false);
            for (int i = 1; i < points.Count; i++)
                ctx.LineTo(new Point(X(points[i].Temp), Y(points[i].Percent)), true, false);
        }

        geometry.Freeze();
        var pen = new Pen(AccentBrush, 2) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geometry);

        var handlePen = new Pen(AccentBrush, 2);
        handlePen.Freeze();
        var handleFill = ThemeManager.Get<Brush>("CardBg");
        foreach (var p in points)
            dc.DrawEllipse(handleFill, handlePen, new Point(X(p.Temp), Y(p.Percent)), HandleRadius, HandleRadius);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pos = e.GetPosition(this);
        var points = Points;
        if (points is null)
            return;

        FanCurvePoint? hit = null;
        double best = HitRadius;
        foreach (var p in points)
        {
            double d = Distance(pos, p, X, Y);
            if (d <= best)
            {
                best = d;
                hit = p;
            }
        }

        if (hit is null)
        {
            double temp = Math.Round(Math.Clamp(TempAt(pos.X), TempMin, TempMax));
            if (points.Any(p => Math.Abs(p.Temp - temp) < 1))
                return;
            var added = new FanCurvePoint((float)temp, (float)Math.Round(Math.Clamp(PercentAt(pos.Y), 0, 100)));
            var list = points.ToList();
            list.Add(added);
            list.Sort((a, b) => a.Temp.CompareTo(b.Temp));
            Points = list;
            hit = added;
            PointsChanged?.Invoke(this, EventArgs.Empty);
        }

        _drag = hit;
        CaptureMouse();
        Focus();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        var points = Points;

        if (_drag is null || points is null)
        {
            Cursor = points is not null && points.Any(p => Distance(pos, p, X, Y) <= HitRadius) ? Cursors.Hand : Cursors.Cross;
            return;
        }

        int index = 0;
        while (index < points.Count && !ReferenceEquals(points[index], _drag))
            index++;
        double low = index > 0 ? points[index - 1].Temp + 1 : TempMin;
        double high = index < points.Count - 1 ? points[index + 1].Temp - 1 : TempMax;
        double temp = Math.Round(Math.Clamp(TempAt(pos.X), low, high));
        double percent = Math.Round(Math.Clamp(PercentAt(pos.Y), 0, 100));
        if (temp != _drag.Temp || percent != _drag.Percent)
        {
            _drag.Temp = (float)temp;
            _drag.Percent = (float)percent;
            InvalidateVisual();
            PointsChanged?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _drag = null;
        ReleaseMouseCapture();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var pos = e.GetPosition(this);
        var points = Points;
        if (points is null || points.Count <= 2)
            return;

        FanCurvePoint? hit = null;
        double best = HitRadius;
        foreach (var p in points)
        {
            double d = Distance(pos, p, X, Y);
            if (d <= best)
            {
                best = d;
                hit = p;
            }
        }

        if (hit is null)
            return;

        Points = points.Where(p => !ReferenceEquals(p, hit)).ToList();
        InvalidateVisual();
        PointsChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = null;
    }
}
