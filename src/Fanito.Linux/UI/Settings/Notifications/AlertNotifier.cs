using System.Diagnostics;
using System.Text;
using Fanito.Core;

namespace Fanito.UI.Settings.Notifications;

/// <summary>
/// 通知的三级降级：notify-send（外部命令，无 native 依赖）→ 托盘提示 → 日志。
///
/// 之所以用 Process 调 notify-send 而不是接 libnotify：
/// 1. Avalonia 的 Linux 目标不提供通知 API，接 native 依赖会把发布包和 AOT 都拖复杂；
/// 2. notify-send 是 libnotify 的官方命令行入口，桌面会话里几乎必然存在；
/// 3. 找不到命令、没有会话总线、D-Bus 超时都只是「这一次没发出去」，不会影响监控本身。
/// 日志始终记录一次，便于排查「为什么没弹通知」。
/// </summary>
public sealed class AlertNotifier : IAlertNotifier
{
    private static readonly TimeSpan NotifySendTimeout = TimeSpan.FromSeconds(4);
    private readonly AppPaths _paths;

    public AlertNotifier(AppPaths paths) => _paths = paths;

    /// <summary>托盘提示的挂点。由 TrayHost 注入；没有托盘时保持 null，链路直接落到日志。</summary>
    public Func<string, string, bool>? TrayHint { get; set; }

    public async Task<NotificationResult> NotifyAsync(
        string title,
        string body,
        bool urgent = false,
        CancellationToken cancellationToken = default)
    {
        var send = await NotifySendAsync(title, body, urgent, cancellationToken).ConfigureAwait(false);
        if (send.Delivered)
        {
            AppendLog(title, body, "notify-send");
            return send;
        }

        // notify-send 不可用：先记一条失败原因，再尝试托盘提示。
        AppendLog(title, body, $"notify-send 失败：{send.Error ?? "未知原因"}");

        if (TrayHint?.Invoke(title, body) == true)
            return new NotificationResult(true, "tray", send.Error);

        AppendLog(title, body, "log（通知没有送达桌面）");
        return new NotificationResult(false, "log", send.Error);
    }

    /// <summary>
    /// 调 notify-send。参数用 ArgumentList 逐个传，标题里的空格、引号、中文都不需要自己转义。
    /// 超时后杀掉进程：桌面会话没起 D-Bus 时 notify-send 会卡住不返回。
    /// </summary>
    private static async Task<NotificationResult> NotifySendAsync(
        string title,
        string body,
        bool urgent,
        CancellationToken cancellationToken)
    {
        var executable = NotifySendLocator.Find();
        if (executable is null)
            return new NotificationResult(false, "notify-send", "PATH 里找不到 notify-send");

        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--app-name=Fanito");
        startInfo.ArgumentList.Add(urgent ? "--urgency=critical" : "--urgency=normal");
        startInfo.ArgumentList.Add("--expire-time=10000");
        startInfo.ArgumentList.Add(title);
        startInfo.ArgumentList.Add(body);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
                return new NotificationResult(false, "notify-send", "进程没有启动");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(NotifySendTimeout);

            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKill(process);
                return new NotificationResult(false, "notify-send", "notify-send 超时（桌面会话可能没有通知服务）");
            }

            var error = await ReadErrorAsync(stderr).ConfigureAwait(false);
            return process.ExitCode == 0
                ? new NotificationResult(true, "notify-send")
                : new NotificationResult(false, "notify-send", $"退出码 {process.ExitCode}：{Trim(error)}");
        }
        catch (OperationCanceledException)
        {
            return new NotificationResult(false, "notify-send", "已取消");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception
                                      or InvalidOperationException
                                      or PlatformNotSupportedException
                                      or IOException)
        {
            return new NotificationResult(false, "notify-send", e.Message);
        }
    }

    private static async Task<string> ReadErrorAsync(Task<string> stderr)
    {
        try
        {
            return await stderr.ConfigureAwait(false);
        }
        catch
        {
            return "";
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }

    private static string Trim(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= 200 ? trimmed : trimmed[..200];
    }

    /// <summary>追加一行日志。日志写不进去也不抛：提醒本身的送达状态已经在返回值里。</summary>
    private void AppendLog(string title, string body, string channel)
    {
        try
        {
            Directory.CreateDirectory(_paths.StateDir);
            var line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)} [提醒/{channel}] {title} — {body}{Environment.NewLine}";
            File.AppendAllText(_paths.LogFile, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
        }
    }
}

/// <summary>
/// 在 PATH 里找 notify-send。不调用 shell、不依赖 which，
/// 避免把用户配置的别名或 shell 函数当成可执行文件。
/// </summary>
internal static class NotifySendLocator
{
    private const string CommandName = "notify-send";

    public static string? Find()
    {
        var overridePath = Environment.GetEnvironmentVariable("FANITO_NOTIFY_SEND");
        if (!string.IsNullOrWhiteSpace(overridePath)
            && Path.IsPathRooted(overridePath)
            && IsExecutable(overridePath))
            return overridePath;

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var trimmed = directory.Trim();

                // 相对条目（"." 之类）会让「PATH 指向谁的目录」由当前工作目录决定，直接跳过。
                if (!Path.IsPathRooted(trimmed))
                    continue;

                var candidate = Path.Combine(trimmed, CommandName);
                if (IsExecutable(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // PATH 里有非法字符的条目，跳过即可。
            }
        }

        return null;
    }

    /// <summary>PATH 里同名普通文件不可执行：只看存在性会让 Process.Start 抛 Win32Exception。</summary>
    private static bool IsExecutable(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            if (OperatingSystem.IsWindows())
                return true;

            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}