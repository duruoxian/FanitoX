using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fanito.UI.Charts;

/// <summary>
/// 图例上的小圆点。颜色由 <see cref="SeriesPalette"/> 从 DynamicResource 绑进来的基色派生，
/// 所以图例和曲线永远是同一个颜色，换主题也不用重建图例。
/// </summary>
public sealed class LegendDot : Control
{
    public static readonly StyledProperty<IBrush?> BaseBrushProperty =
        AvaloniaProperty.Register<LegendDot, IBrush?>(nameof(BaseBrush));

    public static readonly StyledProperty<int> SlotProperty =
        AvaloniaProperty.Register<LegendDot, int>(nameof(Slot));

    static LegendDot()
    {
        AffectsRender<LegendDot>(BaseBrushProperty, SlotProperty);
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
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;

        var color = SeriesPalette.For((BaseBrush as ISolidColorBrush)?.Color ?? Colors.OrangeRed, Slot);
        context.DrawEllipse(new SolidColorBrush(color), null, new Point(w / 2, h / 2), w / 2, h / 2);
    }
}