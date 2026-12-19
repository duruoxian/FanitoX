using Fanito.Core;
using Fanito.UI.Settings.Notifications;

namespace Fanito.UI.Settings;

/// <summary>
/// 设置页与托盘需要的最小依赖集合：只装 Core 的接口和路径记录。
/// 这样 UI/Settings 不引用 Platform 下的具体实现（LinuxSettingsStore / LinuxAutoStart 等），
/// 演示模式和真实运行都能直接构造同一份上下文。
/// </summary>
public sealed class SettingsContext
{
    private IAlertNotifier? _notifier;

    public required ISettingsStore Settings { get; init; }

    public required IAutoStart AutoStart { get; init; }

    public required IFanController Fans { get; init; }

    public required ISingleInstance SingleInstance { get; init; }

    public required ISensorSource Sensors { get; init; }

    /// <summary>历史窗口与落盘；面板的曲线从这里取 30/10/60 分钟数据。</summary>
    public required IHistoryStore History { get; init; }

    /// <summary>设置、日志、socket 的落盘位置；只读，界面不自己拼路径。</summary>
    public required AppPaths Paths { get; init; }

    public bool IsDemo { get; init; }

    /// <summary>外部注入的通知器（组合根可以把托盘提示接进去）；缺省时按 notify-send → 日志降级。</summary>
    public IAlertNotifier? Notifier
    {
        get => _notifier;
        init => _notifier = value;
    }

    public IAlertNotifier NotifierOrFallback => _notifier ??= new AlertNotifier(Paths);
}