using Avalonia;

namespace Fanito.UI.Chrome;

/// <summary>Window limits in DIPs, independent of a monitor's physical origin or scale.</summary>
internal readonly record struct PanelSizeLimits(double Width, double Height)
{
    internal static PanelSizeLimits FromWorkArea(PixelRect area, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale));
        if (area.Width <= 0 || area.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(area));
        return new(Math.Max(1, area.Width / scale - 24), Math.Max(1, area.Height / scale - 24));
    }

    internal double FitWidth(double requested) => Math.Clamp(requested, 1, Width);
    internal double FitHeight(double requested) => Math.Clamp(requested, 1, Height);
}
