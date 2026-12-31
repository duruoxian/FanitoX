using System;
using System.Drawing;
using Fanito.Core;

namespace Fanito.UI;

/// <summary>
/// A monitor work area converted from physical pixels to that monitor's DIPs. Keeping its
/// origin in the conversion is important for monitors left of or above the primary screen.
/// </summary>
internal readonly record struct PanelWorkArea(double Left, double Top, double Right, double Bottom, double Scale)
{
    private double HorizontalInset => Math.Min(8, Math.Max(0, (Right - Left - 1) / 2));
    private double VerticalInset => Math.Min(8, Math.Max(0, (Bottom - Top - 1) / 2));

    internal double MaximumWidth => Math.Max(1, Right - Left - HorizontalInset * 2);
    internal double MaximumHeight => Math.Max(1, Bottom - Top - VerticalInset * 2);

    internal static PanelWorkArea FromPixels(Rectangle workArea, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale));
        if (workArea.Width <= 0 || workArea.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(workArea));
        return new(workArea.Left / scale, workArea.Top / scale,
            workArea.Right / scale, workArea.Bottom / scale, scale);
    }

    internal double FitWidth(double requestedWidth) => Math.Clamp(requestedWidth, 1, MaximumWidth);
    internal double FitHeight(double requestedHeight) => Math.Clamp(requestedHeight, 1, MaximumHeight);

    internal PanelPlacementBounds Place(Point anchor, PanelPlacement placement, bool useAnchorOrigin,
        double requestedWidth, double requestedHeight)
    {
        double width = FitWidth(requestedWidth), height = FitHeight(requestedHeight);
        double minX = Left + HorizontalInset, minY = Top + VerticalInset;
        double maxX = Right - HorizontalInset - width, maxY = Bottom - VerticalInset - height;
        double x = anchor.X / Scale - width + 24, y = maxY;
        if (useAnchorOrigin)
        {
            x = anchor.X / Scale;
            y = anchor.Y / Scale;
        }
        else
        {
            if (placement is PanelPlacement.TopLeft or PanelPlacement.BottomLeft) x = minX;
            if (placement is PanelPlacement.TopRight or PanelPlacement.BottomRight) x = maxX;
            if (placement is PanelPlacement.TopLeft or PanelPlacement.TopRight) y = minY;
        }
        return new(Math.Clamp(x, minX, Math.Max(minX, maxX)),
            Math.Clamp(y, minY, Math.Max(minY, maxY)), width, height, Scale);
    }
}

internal readonly record struct PanelPlacementBounds(double Left, double Top, double Width, double Height, double Scale)
{
    internal int PixelLeft => (int)Math.Round(Left * Scale);
    internal int PixelTop => (int)Math.Round(Top * Scale);
    internal int PixelWidth => (int)Math.Ceiling(Width * Scale);
    internal int PixelHeight => (int)Math.Ceiling(Height * Scale);
}
