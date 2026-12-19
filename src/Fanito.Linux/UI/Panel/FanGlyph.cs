using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fanito.UI.Panel;

/// <summary>
/// 标题栏左侧的五叶风扇标，叶片轮廓与 Windows 版 FanGlyph / 应用图标同一条贝塞尔。
///
/// 这里不用 DrawingContext.PushTransform：那个变换会替换掉控件自身的坐标系，
/// 画出来会跑到面板左上角。改成先把控制点乘上矩阵、再拼成路径，位置只由控件决定。
/// </summary>
public sealed class FanGlyph : Control
{
    /// <summary>叶片路径：起点 + 三段三次贝塞尔（与 Windows 版同一条曲线）。</summary>
    private static readonly Point Start = new(0.167, -0.199);

    private static readonly Point[,] Curves =
    {
        { new Point(0.20, -0.45), new Point(0.30, -0.70), new Point(0.50, -0.866) },
        { new Point(0.704, -0.748), new Point(0.860, -0.563), new Point(0.94, -0.342) },
        { new Point(0.60, -0.20), new Point(0.42, -0.10), new Point(0.26, 0) },
    };

    public static readonly StyledProperty<IBrush?> BrushProperty =
        AvaloniaProperty.Register<FanGlyph, IBrush?>(nameof(Brush));

    static FanGlyph()
    {
        AffectsRender<FanGlyph>(BrushProperty);
    }

    public IBrush? Brush
    {
        get => GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0)
            return;

        var brush = Brush ?? Brushes.Black;
        double scale = size / 2 * 0.94;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);

        for (int blade = 0; blade < 5; blade++)
        {
            // Avalonia 的矩阵按行向量、从左往右依次作用：先转、再缩放、最后平移到控件中心。
            var matrix = Matrix.CreateRotation(72 * blade * Math.PI / 180)
                         * Matrix.CreateScale(scale, scale)
                         * Matrix.CreateTranslation(center.X, center.Y);

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(matrix.Transform(Start), true);
                for (int c = 0; c < Curves.GetLength(0); c++)
                {
                    ctx.CubicBezierTo(
                        matrix.Transform(Curves[c, 0]),
                        matrix.Transform(Curves[c, 1]),
                        matrix.Transform(Curves[c, 2]));
                }

                ctx.EndFigure(true);
            }

            context.DrawGeometry(brush, null, geometry);
        }

        context.DrawEllipse(brush, null, center, 0.26 * scale, 0.26 * scale);
    }
}