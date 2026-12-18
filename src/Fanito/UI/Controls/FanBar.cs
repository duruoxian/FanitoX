using System.Windows;
using System.Windows.Media;
using Fanito.Core;

namespace Fanito.UI.Controls;

/// <summary>Track showing measured fan speed plus a marker for the target percent.</summary>
public sealed class FanBar : FrameworkElement
{
    private float? _rpm, _percent, _target;
    private float _scaleMax = 3000f;

    public float? Rpm { get => _rpm; set { _rpm = value; InvalidateVisual(); } }

    public float? Percent { get => _percent; set { _percent = value; InvalidateVisual(); } }

    public float? TargetPercent { get => _target; set { _target = value; InvalidateVisual(); } }

    public float ScaleMax { get => _scaleMax; set { _scaleMax = Math.Max(1, value); InvalidateVisual(); } }

    public FanBar() => SnapsToDevicePixels = true;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        double radius = h / 2;
        dc.DrawRoundedRectangle(ThemeManager.Get<Brush>("TrackBg"), null, new Rect(0, 0, w, h), radius, radius);

        double ratio = Rpm is float rpm ? Math.Clamp(rpm / ScaleMax, 0, 1) : Percent is float percent ? Math.Clamp(percent / 100, 0, 1) : 0;
        double fillWidth = Math.Round(w * ratio);
        if (fillWidth >= h)
            dc.DrawRoundedRectangle(ThemeManager.Get<Brush>("SeriesFan"), null, new Rect(0, 0, fillWidth, h), radius, radius);

        if (TargetPercent is float target)
        {
            double x = Math.Clamp(Math.Round(w * target / 100), 1, w - 1.5);
            dc.DrawRectangle(ThemeManager.Get<Brush>("TextPrimary"), null, new Rect(x - 0.75, -3, 1.5, h + 6));
        }
    }
}
