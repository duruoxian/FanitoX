using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Fanito.Core;
using Fanito.UI.Settings.Tray;

namespace Fanito.UI.Settings;

/// <summary>
/// 单实例命令路由：第二个进程把 show 转给第一个实例，第一个实例把面板显示在光标附近。
///
/// 与 Core 的约定对齐（SingleInstanceCommands.Show / Exit），另外接受 "settings"，
/// 让「点启动器 → 打开设置」这种用法不必再改 Core 的命令表。未知命令直接忽略。
///
/// Handle 可以在任意线程调用：内部统一 Post 到 UI 线程再碰窗口。
/// </summary>
public sealed class SingleInstanceRouter
{
    private readonly SettingsContext _context;
    private readonly Func<Window?> _panel;
    private readonly Action _exit;
    private Window? _settingsWindow;

    public SingleInstanceRouter(SettingsContext context, Func<Window?>? panel = null, Action? exit = null)
    {
        _context = context;
        _panel = panel ?? (static () => null);
        _exit = exit ?? ShutdownApplication;
    }

    public void Handle(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return;

        Dispatcher.UIThread.Post(() => Dispatch(command.Trim()));
    }

    private void Dispatch(string command)
    {
        // 命令最多一行，参数（--tab=settings 之类）跟在后面；这里只看第一个词。
        int split = command.IndexOfAny(new[] { ' ', '\t' });
        if (split > 0)
            command = command[..split];

        switch (command)
        {
            case SingleInstanceCommands.Show:
                ShowPanel();
                break;

            case SingleInstanceCommands.Exit:
                _exit();
                break;

            case "settings":
                OpenSettings();
                break;
        }
    }

    private void ShowPanel()
    {
        if (_panel() is { } window)
            WindowPlacement.ShowNearCursor(window);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is { } existing)
        {
            WindowPlacement.ShowNearCursor(existing);
            return;
        }

        var window = new SettingsWindow(_context);
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        WindowPlacement.ShowNearCursor(window);
    }

    private static void ShutdownApplication()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }
}