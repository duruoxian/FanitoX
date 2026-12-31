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
/// 命令行格式：`show [--tab=VALUE] [--mode=VALUE]`、`settings [...]`、`exit`。
/// --tab 表示这次启动要设置页（设置页目前是单页，任何 tab 值都打开它）；
/// --mode 接受 Auto/Quiet/Balanced/Strong/Manual，也接受 performance（映射到 Strong），
/// 先在首个实例上应用档位再显示面板。未知命令/参数直接忽略。
///
/// Handle 可以在任意线程调用：内部统一 Post 到 UI 线程再碰窗口。
/// </summary>
public sealed class SingleInstanceRouter
{
    private readonly SettingsContext _context;
    private readonly Func<Window?> _panel;
    private readonly Action _exit;
    private readonly Action<FanMode>? _modeApplied;
    private Window? _settingsWindow;

    public SingleInstanceRouter(
        SettingsContext context,
        Func<Window?>? panel = null,
        Action? exit = null,
        Action<FanMode>? modeApplied = null)
    {
        _context = context;
        _panel = panel ?? (static () => null);
        _exit = exit ?? ShutdownApplication;
        _modeApplied = modeApplied;
    }

    /// <summary>最近一次 --mode 应用失败的原因；成功时为 null。</summary>
    public string? LastModeError { get; private set; }

    public void Handle(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return;

        Dispatcher.UIThread.Post(() => Dispatch(command.Trim()));
    }

    private async void Dispatch(string command)
    {
        var tokens = command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return;

        string verb = tokens[0];
        string? tab = null;
        string? mode = null;

        for (int i = 1; i < tokens.Length; i++)
        {
            if (TryValue(tokens, ref i, "--tab", out string tabValue))
                tab = tabValue;
            else if (TryValue(tokens, ref i, "--mode", out string modeValue))
                mode = modeValue;
        }

        switch (verb)
        {
            case SingleInstanceCommands.Exit:
                _exit();
                return;

            case "settings":
            case SingleInstanceCommands.Show:
                break;

            default:
                return;
        }

        if (!string.IsNullOrWhiteSpace(mode))
        {
            // 只在硬件真正切档成功后同步面板，失败时让模式条保持与 pwm 一致。
            var applied = await ApplyModeAsync(mode).ConfigureAwait(true);
            if (applied is FanMode appliedMode)
                _modeApplied?.Invoke(appliedMode);
            else if (_panel() is Fanito.UI.Chrome.PanelWindow panel)
                panel.ShowControlError(LastModeError ?? "无法识别风扇档位");
        }

        // --tab（或 settings 命令）一律打开设置页；面板与设置不叠在一起。
        if (!string.IsNullOrWhiteSpace(tab) || verb == "settings")
        {
            OpenSettings();
            return;
        }

        ShowPanel();
    }

    internal async Task<FanMode?> ApplyModeAsync(string raw)
    {
        if (!TryParseMode(raw, out var mode))
            return null;

        try
        {
            var result = await _context.Fans.ApplyModeAsync(mode).ConfigureAwait(true);
            LastModeError = result.Error;
            return result.Success ? result.ConfirmedMode : null;
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or InvalidOperationException
                                      or NotSupportedException
                                      or ArgumentException
                                      or ObjectDisposedException)
        {
            LastModeError = e.Message;
            return null;
        }
    }

    private static bool TryParseMode(string raw, out FanMode mode)
    {
        var text = raw.Trim();

        // 用户/启动器脚本常用 performance；Core 的枚举里叫 Strong。
        if (text.Equals("performance", StringComparison.OrdinalIgnoreCase))
        {
            mode = FanMode.Strong;
            return true;
        }

        if (text.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            mode = FanMode.Auto;
            return true;
        }

        return Enum.TryParse(text, ignoreCase: true, out mode) && Enum.IsDefined(mode);
    }

    private static bool TryValue(string[] tokens, ref int index, string name, out string value)
    {
        value = "";
        var token = tokens[index];

        if (token.Equals(name, StringComparison.Ordinal))
        {
            if (index + 1 < tokens.Length && !tokens[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = tokens[++index];
                return true;
            }

            return false;
        }

        if (token.StartsWith(name + "=", StringComparison.Ordinal))
        {
            value = token[(name.Length + 1)..];
            return true;
        }

        return false;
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