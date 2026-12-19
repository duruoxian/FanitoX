namespace Fanito.UI.Settings.Notifications;

/// <summary>
/// 一次通知的实际结果。Channel 是真正走通的那一级：
/// notify-send / tray（托盘提示）/ log（写日志），用于设置页的「测试通知」和诊断。
/// </summary>
public sealed record NotificationResult(bool Delivered, string Channel, string? Error = null);

/// <summary>
/// 超限提醒的发出口。Linux 上没有 native 依赖：优先外部命令 notify-send，
/// 失败再退回托盘提示，最后退回 <see cref="Core.AppPaths.LogFile"/>。
/// </summary>
public interface IAlertNotifier
{
    Task<NotificationResult> NotifyAsync(
        string title,
        string body,
        bool urgent = false,
        CancellationToken cancellationToken = default);
}