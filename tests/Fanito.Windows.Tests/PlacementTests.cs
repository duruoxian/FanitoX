using System.Drawing;
using Fanito.Core;
using Fanito.UI;

internal static class PlacementTests
{
    public static void Run()
    {
        NegativeMonitorUsesPhysicalOrigin();
        RemovedMonitorCoordinatesRemainReachable();
        StyleChangesFitHighDpiWorkArea();
        TrayAnchorAndMarginsStayOnChosenMonitor();
    }

    private static void NegativeMonitorUsesPhysicalOrigin()
    {
        var area = PanelWorkArea.FromPixels(new Rectangle(-2560, -1440, 2560, 1400), 1.25);
        var topLeft = area.Place(new Point(-1500, -1000), PanelPlacement.TopLeft, false, 320, 300);
        Require(topLeft.PixelLeft == -2550 && topLeft.PixelTop == -1430,
            "A negative-origin monitor must retain its physical origin and an 8 DIP inset.");
        var bottomRight = area.Place(new Point(-1500, -1000), PanelPlacement.BottomRight, false, 320, 300);
        Require(bottomRight.PixelLeft + bottomRight.PixelWidth == -10
            && bottomRight.PixelTop + bottomRight.PixelHeight == -50,
            "Scaled placement must respect the actual work-area bottom, including taskbar exclusion.");

        var remembered = area.Place(new Point(-2100, -1100), PanelPlacement.Remember, true, 320, 300);
        Require(remembered.PixelLeft == -2100 && remembered.PixelTop == -1100,
            "A remembered physical origin must not drift when the target monitor uses 125% scaling.");
    }

    private static void RemovedMonitorCoordinatesRemainReachable()
    {
        var area = PanelWorkArea.FromPixels(new Rectangle(0, 0, 1920, 1040), 1.5);
        foreach (var saved in new[] { new Point(-3500, -1200), new Point(5000, 3000) })
        {
            var bounds = area.Place(saved, PanelPlacement.Remember, true, 440, 180);
            RequireInside(bounds, new Rectangle(0, 0, 1920, 1040),
                "A saved position on a removed display must be clamped to the surviving screen.");
        }
    }

    private static void StyleChangesFitHighDpiWorkArea()
    {
        var physical = new Rectangle(1920, 0, 800, 560);
        var area = PanelWorkArea.FromPixels(physical, 2);
        Require(area.FitWidth(440) == 384 && area.FitHeight(600) == 264,
            "The wide strip and detailed panel must fit a small work area at 200% scaling.");
        foreach (var size in new[] { (320.0, 310.0), (440.0, 62.0), (660.0, 750.0) })
        {
            var bounds = area.Place(new Point(2450, 420), PanelPlacement.Remember, true, size.Item1, size.Item2);
            RequireInside(bounds, physical,
                "Changing panel style must keep the entire resized window on the current work area.");
        }
    }

    private static void TrayAnchorAndMarginsStayOnChosenMonitor()
    {
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
        {
            var physical = new Rectangle(-1537, 101, 1537, 859);
            var area = PanelWorkArea.FromPixels(physical, scale);
            foreach (PanelPlacement placement in Enum.GetValues<PanelPlacement>())
            {
                foreach (Point anchor in new[] { new Point(-1537, 101), new Point(-2, 959) })
                    RequireInside(area.Place(anchor, placement, placement == PanelPlacement.Remember, 440, 450),
                        physical, "Every placement must stay inside irregular, scaled work-area bounds.");
            }
        }
    }

    private static void RequireInside(PanelPlacementBounds bounds, Rectangle area, string message)
    {
        Require(bounds.PixelLeft >= area.Left && bounds.PixelTop >= area.Top
            && bounds.PixelLeft + bounds.PixelWidth <= area.Right
            && bounds.PixelTop + bounds.PixelHeight <= area.Bottom
            && bounds.PixelWidth > 0 && bounds.PixelHeight > 0, message);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
