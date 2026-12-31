using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Fanito.Core;

namespace Fanito.UI.Settings.Tray;

/// <summary>
/// 把窗口摆到光标附近（右下 24px），并夹在该屏工作区内。
///
/// 光标位置只能问 X11：XQueryPointer 拿根窗口坐标，XWayland 下也返回全局指针。
/// Wayland 原生会话没有全局指针 API，这一步返回 null，位置退回主屏右下角；
/// 而 Wayland 下窗口位置本身也由合成器决定，设置 Position 可能被忽略——两种情况都不抛异常。
/// </summary>
public static class WindowPlacement
{
    private const int CursorOffset = 24;
    private const int EdgeMargin = 8;

    /// <summary>Coordinates persisted in physical pixels; unavailable screens fall back to the primary.</summary>
    public static void Place(Window window, AppSettings settings)
    {
        if (settings.PanelPlacement == PanelPlacement.Tray)
        {
            if (TargetPosition(window) is { } target) TrySetPosition(window, target);
            return;
        }
        try
        {
            PixelPoint? remembered = settings.PanelX is double x && settings.PanelY is double y
                ? new PixelPoint((int)x, (int)y) : null;
            Screen? screen = PanelScreen(window, settings);
            if (screen is null) return;
            var area = screen.WorkingArea;
            int width = (int)Math.Ceiling(window.Width * screen.Scaling);
            int height = (int)Math.Ceiling(window.Height * screen.Scaling);
            bool left = settings.PanelPlacement is PanelPlacement.TopLeft or PanelPlacement.BottomLeft;
            bool top = settings.PanelPlacement is PanelPlacement.TopLeft or PanelPlacement.TopRight;
            var point = settings.PanelPlacement == PanelPlacement.Remember && remembered is { } p
                ? p : new PixelPoint(left ? area.X + EdgeMargin : area.Right - width - EdgeMargin,
                    top ? area.Y + EdgeMargin : area.Bottom - height - EdgeMargin);
            TrySetPosition(window, ConstrainPoint(point, area, width, height));
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException) { }
    }

    internal static Screen? PanelScreen(Window window, AppSettings settings)
    {
        Screen? screen = settings.PanelPlacement == PanelPlacement.Remember
            && settings.PanelX is double x && settings.PanelY is double y
            ? window.Screens.ScreenFromPoint(new PixelPoint((int)x, (int)y)) : null;
        screen ??= CursorPosition() is { } cursor ? window.Screens.ScreenFromPoint(cursor) : null;
        return screen ?? window.Screens.Primary;
    }

    public static PixelPoint ConstrainPoint(PixelPoint point, PixelRect area, int width, int height)
        => new(Math.Clamp(point.X, area.X + EdgeMargin, Math.Max(area.X + EdgeMargin, area.Right - width - EdgeMargin)),
            Math.Clamp(point.Y, area.Y + EdgeMargin, Math.Max(area.Y + EdgeMargin, area.Bottom - height - EdgeMargin)));

    public static void ShowNearCursor(Window window)
    {
        var target = TargetPosition(window);
        if (target is { } position)
            TrySetPosition(window, position);

        window.Show();
        window.Activate();
    }

    /// <summary>当前全局光标位置；拿不到时 null。</summary>
    public static PixelPoint? CursorPosition()
    {
        if (!OperatingSystem.IsLinux())
            return null;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return null;

        IntPtr display = IntPtr.Zero;
        try
        {
            display = XOpenDisplay(null);
            if (display == IntPtr.Zero)
                return null;

            var root = XDefaultRootWindow(display);
            if (root == IntPtr.Zero)
                return null;

            if (XQueryPointer(display, root, out _, out _, out int rootX, out int rootY, out _, out _, out _) == 0)
                return null;

            return new PixelPoint(rootX, rootY);
        }
        catch (Exception e) when (e is DllNotFoundException
                                      or EntryPointNotFoundException
                                      or BadImageFormatException
                                      or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (display != IntPtr.Zero)
                XCloseDisplay(display);
        }
    }

    private static PixelPoint? TargetPosition(Window window)
    {
        Screen? screen = null;
        var cursor = CursorPosition();
        try
        {
            if (cursor is { } point)
                screen = window.Screens.ScreenFromPoint(point);
            screen ??= window.Screens.Primary;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }

        if (screen is null)
            return null;

        var area = screen.WorkingArea;
        var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        int width = (int)Math.Round(EffectiveSize(window.Width, 396) * scale);
        int height = (int)Math.Round(EffectiveSize(window.Height, 220) * scale);

        int x, y;
        if (cursor is { } cursorPoint)
        {
            x = cursorPoint.X - width / 2;
            y = cursorPoint.Y + CursorOffset;
        }
        else
        {
            x = area.Right - width - CursorOffset;
            y = area.Bottom - height - CursorOffset;
        }

        x = Math.Clamp(x, area.X + EdgeMargin, Math.Max(area.X + EdgeMargin, area.Right - width - EdgeMargin));
        y = Math.Clamp(y, area.Y + EdgeMargin, Math.Max(area.Y + EdgeMargin, area.Bottom - height - EdgeMargin));
        return new PixelPoint(x, y);
    }

    internal static void Constrain(Window window, Screen screen)
    {
        var area = screen.WorkingArea;
        int w = (int)Math.Ceiling(window.Width * screen.Scaling);
        int h = (int)Math.Ceiling(window.Height * screen.Scaling);
        var pos = window.Position;
        var target = new PixelPoint(
            Math.Clamp(pos.X, area.X, Math.Max(area.X, area.Right - w)),
            Math.Clamp(pos.Y, area.Y, Math.Max(area.Y, area.Bottom - h)));
        if (pos != target)
            TrySetPosition(window, target);
    }

    private static double EffectiveSize(double value, double fallback)
        => double.IsNaN(value) || double.IsInfinity(value) || value <= 0 ? fallback : value;

    private static void TrySetPosition(Window window, PixelPoint position)
    {
        try
        {
            window.Position = position;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or PlatformNotSupportedException)
        {
            // Wayland 合成器不允许客户端摆窗口，保持默认位置即可。
        }
    }

    [DllImport("libX11.so.6", EntryPoint = "XOpenDisplay")]
    private static extern IntPtr XOpenDisplay(string? displayName);

    [DllImport("libX11.so.6", EntryPoint = "XCloseDisplay")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6", EntryPoint = "XDefaultRootWindow")]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport("libX11.so.6", EntryPoint = "XQueryPointer")]
    private static extern int XQueryPointer(
        IntPtr display,
        IntPtr window,
        out IntPtr rootReturn,
        out IntPtr childReturn,
        out int rootX,
        out int rootY,
        out int winX,
        out int winY,
        out uint maskReturn);
}
