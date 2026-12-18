using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Fanito.Core;

namespace Fanito.UI;

/// <summary>
/// Renders a laid-out element to a PNG without anything from the desktop behind it. Used for the
/// README screenshots; the element does not need to be inside a shown window.
/// </summary>
internal static class UiCapture
{
    public static void Save(FrameworkElement element, string path, double cornerRadius = 0)
    {
        var dpi = VisualTreeHelper.GetDpi(element);
        var margin = element.Margin;
        double width = element.ActualWidth + margin.Left + margin.Right;
        double height = element.ActualHeight + margin.Top + margin.Bottom;
        var bounds = new Rect(0, 0, width, height);

        var target = new RenderTargetBitmap(
            (int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY),
            dpi.PixelsPerDip * 96, dpi.PixelsPerDip * 96, PixelFormats.Pbgra32);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(ThemeManager.Get<Brush>("PanelBg"), null, bounds, cornerRadius, cornerRadius);
            if (cornerRadius > 0)
                dc.PushClip(new RectangleGeometry(bounds, cornerRadius, cornerRadius));
            // The brush paints the element including its layout offset (margin) inside the parent, which
            // is exactly the margin we want around the image, so the viewbox is just the image bounds.
            var brush = new VisualBrush(element)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = bounds,
                Stretch = Stretch.None,
            };
            dc.DrawRectangle(brush, null, bounds);
            if (cornerRadius > 0)
                dc.Pop();
        }

        target.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var stream = File.Create(full);
        encoder.Save(stream);
    }
}
