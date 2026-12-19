using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Fanito.UI.Settings.Tray;

/// <summary>
/// 托盘图标：运行时画一个 32×32 的风扇叶片图形，不引入图片资源，也不依赖渲染后端。
///
/// 颜色取主题键 Accent（深色/浅色各自不同）；键缺失时退回中性灰，
/// 避免为了一个图标在 UI 层再定义一套颜色。
/// </summary>
public static class TrayGlyph
{
    public static WindowIcon Create(Application application, int size = 32)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(size, size),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using (var buffer = bitmap.Lock())
            Draw(buffer, size, AccentColor(application));

        return new WindowIcon(bitmap);
    }

    private static Color AccentColor(Application application)
    {
        if (application.TryGetResource("Accent", application.ActualThemeVariant, out var found)
            && found is ISolidColorBrush brush)
            return brush.Color;

        return Colors.Gray;
    }

    /// <summary>
    /// 4×4 超采样画圆环 + 四个叶片 + 轮毂。覆盖率累加后按预乘 alpha 写 BGRA。
    /// </summary>
    private static void Draw(ILockedFramebuffer buffer, int size, Color color)
    {
        const int samples = 4;
        double center = (size - 1) / 2.0;
        double outer = size / 2.0 - 1.5;
        double hub = Math.Max(1.6, size * 0.09);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int hits = 0;
                for (int sy = 0; sy < samples; sy++)
                {
                    for (int sx = 0; sx < samples; sx++)
                    {
                        double px = x + (sx + 0.5) / samples - 0.5;
                        double py = y + (sy + 0.5) / samples - 0.5;
                        if (Ink(px - center, py - center, outer, hub))
                            hits++;
                    }
                }

                if (hits == 0)
                    continue;

                double coverage = hits / (double)(samples * samples);
                int offset = y * buffer.RowBytes + x * 4;
                byte alpha = (byte)Math.Round(coverage * 255);
                byte red = (byte)Math.Round(color.R * coverage);
                byte green = (byte)Math.Round(color.G * coverage);
                byte blue = (byte)Math.Round(color.B * coverage);
                int value = (alpha << 24) | (red << 16) | (green << 8) | blue;
                Marshal.WriteInt32(IntPtr.Add(buffer.Address, offset), value);
            }
        }
    }

    private static bool Ink(double dx, double dy, double outer, double hub)
    {
        double radius = Math.Sqrt(dx * dx + dy * dy);
        if (radius > outer)
            return false;
        if (radius >= outer - 1.1)
            return true;
        if (radius <= hub)
            return true;
        if (radius <= hub + 0.8)
            return false;

        // 四个叶片：每 90° 一片，占该扇区的 1/3，外缘渐窄。
        double angle = Math.Atan2(dy, dx) + Math.PI;
        double sector = angle / (Math.PI / 2);
        double within = sector - Math.Floor(sector);
        double taper = 0.34 - 0.12 * (radius / outer);
        return within < taper;
    }
}