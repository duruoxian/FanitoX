using System.Windows;
using System.Windows.Media;

namespace Fanito.UI.Controls;

/// <summary>Five-blade fan mark; blades use the same Bézier outline as the app icon.</summary>
public sealed class FanGlyph : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(FanGlyph),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    private const string BladeData = "M0.167,-0.199 C0.20,-0.45 0.30,-0.70 0.50,-0.866 C0.704,-0.748 0.860,-0.563 0.94,-0.342 C0.60,-0.20 0.42,-0.10 0.26,0 Z";

    private readonly Geometry _blade = Geometry.Parse(BladeData);

    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public FanGlyph()
    {
        IsHitTestVisible = false;
        _blade.Freeze();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
            return;

        double scale = size / 2 * 0.94;
        dc.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        for (int i = 0; i < 5; i++)
        {
            dc.PushTransform(new RotateTransform(72 * i));
            dc.DrawGeometry(Fill, null, _blade);
            dc.Pop();
        }

        dc.DrawEllipse(Fill, null, new Point(0, 0), 0.26, 0.26);
        dc.Pop();
        dc.Pop();
    }
}
