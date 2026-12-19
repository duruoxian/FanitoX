namespace Fanito.UI.Settings.Tray;

/// <summary>
/// Avalonia 的 Linux 托盘（StatusNotifier / AppIndicator）能不能用，先按会话环境判断：
/// 没有图形会话、没有会话总线、或者跑在 Wayland 下，都不尝试注册图标，
/// 直接走「单实例 + .desktop 启动器」的退化路径，避免留下一个永远点不开的图标。
///
/// 这里只读环境变量，不探测窗口系统、不连 D-Bus。
/// </summary>
public static class TrayEnvironment
{
    /// <summary>返回退化的原因；null 表示可以尝试注册托盘图标。</summary>
    public static string? UnsupportedReason()
    {
        if (!OperatingSystem.IsLinux())
            return null;

        if (IsTruthy(Environment.GetEnvironmentVariable("FANITO_NO_TRAY")))
            return "已通过 FANITO_NO_TRAY 关闭托盘图标";

        var sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        var wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var display = Environment.GetEnvironmentVariable("DISPLAY");

        if (!string.IsNullOrEmpty(wayland) || string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase))
            return "Wayland 会话下 Avalonia 托盘依赖 StatusNotifier，实测不可靠";

        if (string.IsNullOrEmpty(display))
            return "没有图形会话（DISPLAY 为空）";

        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")))
            return "没有会话总线（DBUS_SESSION_BUS_ADDRESS 为空），托盘图标无法注册";

        return null;
    }

    private static bool IsTruthy(string? value)
        => value is not null
           && (value.Equals("1", StringComparison.OrdinalIgnoreCase)
               || value.Equals("true", StringComparison.OrdinalIgnoreCase)
               || value.Equals("yes", StringComparison.OrdinalIgnoreCase));
}