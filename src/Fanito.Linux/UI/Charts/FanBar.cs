using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fanito.UI.Charts;

/// <summary>
/// 风扇卡片里的那一根条：圆角轨道 + 当前转速占的实心段 + 手动档的目标百分比标记。
/// 有转速就按转速画（ScaleMax 是满量程），没有转速就退回百分比。
/// </summary>
public sealed class FanBar : Control
{
    public static readonly StyledProperty<double?> RpmProperty =
        AvaloniaProperty.Register<FanBar, double?>(nameof(Rpm));

    public static readonly StyledProperty<double?> PercentProperty =
        AvaloniaProperty.Register<FanBar, double?>(nameof(Percent));

    public static readonly StyledProperty<double?> TargetPercentProperty =
        AvaloniaProperty.Register<FanBar, double?>(nameof(TargetPercent));

    public static readonly StyledProperty<double> ScaleMaxProperty =
        AvaloniaProperty.Register<FanBar, double>(nameof(ScaleMax), 100);

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<FanBar, IBrush?>(nameof(TrackBrush));

    public static readonly StyledProperty<IBrush?> FillBrushProperty =
        AvaloniaProperty.Register<FanBar, IBrush?>(nameof(FillBrush));

    public static readonly StyledProperty<IBrush?> MarkerBrushProperty =
        AvaloniaProperty.Register<FanBar, IBrush?>(nameof(MarkerBrush));

    static FanBar()
    {
        AffectsRender<FanBar>(
            RpmProperty, PercentProperty, TargetPercentProperty, ScaleMaxProperty,
            TrackBrushProperty, FillBrushProperty, MarkerBrushProperty);
    }

    public double? Rpm
    {
        get => GetValue(RpmProperty);
        set => SetValue(RpmProperty, value);
    }

    public double? Percent
    {
        get => GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    public double? TargetPercent
    {
        get => GetValue(TargetPercentProperty);
        set => SetValue(TargetPercentProperty, value);
    }

    public double ScaleMax
    {
        get => GetValue(ScaleMaxProperty);
        set => SetValue(ScaleMaxProperty, value);
    }

    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public IBrush? FillBrush
    {
        get => GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public IBrush? MarkerBrush
    {
        get => GetValue(MarkerBrushProperty);
        set => SetValue(MarkerBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;

        double radius = h / 2;
        context.DrawRectangle(TrackBrush ?? Brushes.LightGray, null, new Rect(0, 0, w, h), radius, radius);

        double ratio = Rpm is double rpm
            ? Math.Clamp(rpm / Math.Max(1, ScaleMax), 0, 1)
            : Percent is double percent ? Math.Clamp(percent / 100, 0, 1) : 0;

        double fillWidth = Math.Round(w * ratio);
        if (fillWidth >= h)
            context.DrawRectangle(FillBrush ?? Brushes.SteelBlue, null, new Rect(0, 0, fillWidth, h), radius, radius);

        if (TargetPercent is double target)
        {
            double x = Math.Clamp(Math.Round(w * target / 100), 1, Math.Max(1, w - 1.5));
            context.DrawRectangle(MarkerBrush ?? Brushes.Black, null, new Rect(x - 0.75, -3, 1.5, h + 6));
        }
    }
}