using Avalonia.Media;

namespace Fanito.UI.Charts;

/// <summary>
/// 温度图要画四条线（CPU / GPU / SSD / 电池），主题里只有两个系列色。
/// 第 0 槽用资源色本身，其余三槽按固定色相偏移派生，饱和度和亮度各自微调，
/// 让浅色下是「红 / 橙 / 绿 / 紫」、深色下是同族的浅色调，而不是随机配色。
/// </summary>
public static class SeriesPalette
{
    /// <summary>第 <paramref name="slot"/> 条曲线的颜色（0..3，循环）。</summary>
    public static Color For(Color baseColor, int slot) => (slot % 4) switch
    {
        0 => baseColor,
        1 => Shift(baseColor, +34, +0.03, -0.055),
        2 => Shift(baseColor, +140, -0.02, -0.15),
        _ => Shift(baseColor, +276, -0.06, -0.10),
    };

    /// <summary>同一个颜色换透明度，用于渐变填充与柱子。</summary>
    public static Color WithAlpha(Color color, double alpha)
        => Color.FromArgb((byte)Math.Clamp(Math.Round(alpha * 255), 0, 255), color.R, color.G, color.B);

    private static Color Shift(Color color, double hueDelta, double satDelta, double lightDelta)
    {
        ToHsl(color, out double h, out double s, out double l);
        h = (h + hueDelta) % 360;
        if (h < 0)
            h += 360;
        s = Math.Clamp(s + satDelta, 0, 1);
        l = Math.Clamp(l + lightDelta, 0.16, 0.86);
        return FromHsl(h, s, l, color.A);
    }

    private static void ToHsl(Color color, out double h, out double s, out double l)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2;
        double d = max - min;
        if (d <= 0.0001)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        if (max == r)
            h = (g - b) / d + (g < b ? 6 : 0);
        else if (max == g)
            h = (b - r) / d + 2;
        else
            h = (r - g) / d + 4;
        h *= 60;
    }

    private static Color FromHsl(double h, double s, double l, byte alpha)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double hp = h / 60;
        double x = c * (1 - Math.Abs(hp % 2 - 1));
        (double r, double g, double b) = hp switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        double m = l - c / 2;
        return Color.FromArgb(
            alpha,
            (byte)Math.Clamp(Math.Round((r + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255), 0, 255));
    }
}