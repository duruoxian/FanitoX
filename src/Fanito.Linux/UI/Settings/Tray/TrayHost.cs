using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Fanito.UI.Settings.Tray;

public enum TrayMode
{
    /// <summary>托盘图标注册成功：左键开面板，右键出菜单。</summary>
    Icon,

    /// <summary>托盘不可用：改写 .desktop 启动器，靠单实例转发打开面板。</summary>
    Launcher,
}

/// <summary>
/// 托盘宿主。优先 Avalonia TrayIcon（StatusNotifier / AppIndicator）：
/// 左键点图标直接把面板显示在光标附近，右键菜单「显示面板 / 设置 / 退出」。
///
/// Linux 上托盘并不可靠（Wayland、精简桌面、没有会话总线都会让图标注册不上），
/// 这时退化为「单实例 + .desktop 启动器」：写一个 fanito.desktop 到应用菜单，
/// 点它等于再启动一次程序，由单实例通道把 show 转给已经运行的实例。
/// 退化原因保存在 <see cref="FallbackReason"/>，设置页直接显示。
/// </summary>
public sealed class TrayHost : IDisposable
{
    private const string BaseTip = "Fanito";
    private static readonly TimeSpan HintDuration = TimeSpan.FromSeconds(15);

    private readonly SettingsContext _context;
    private readonly Func<Window?> _panel;
    private readonly Action _exit;
    private readonly Func<Window?>? _openSettings;
    private TrayIcon? _icon;
    private WindowIcon? _glyph;
    private DispatcherTimer? _hintTimer;
    private Window? _settingsWindow;
    private bool _disposed;

    private TrayHost(
        SettingsContext context,
        Func<Window?> panel,
        Action exit,
        Func<Window?>? openSettings)
    {
        _context = context;
        _panel = panel;
        _exit = exit;
        _openSettings = openSettings;
    }

    public TrayMode Mode { get; private set; } = TrayMode.Launcher;

    /// <summary>退化为启动器时的原因；托盘正常时为 null。</summary>
    public string? FallbackReason { get; private set; }

    /// <summary>启动器路径（退化时才有意义）。</summary>
    public string LauncherPath { get; private set; } = DesktopLauncher.DefaultPath;

    /// <summary>写启动器失败时的错误。</summary>
    public string? LauncherError { get; private set; }

    public static TrayHost Start(
        SettingsContext context,
        Func<Window?>? panel = null,
        Action? exit = null,
        Func<Window?>? openSettings = null)
    {
        var host = new TrayHost(
            context,
            panel ?? (static () => null),
            exit ?? ShutdownApplication,
            openSettings);
        host.Initialize();
        return host;
    }

    /// <summary>面板显示到光标附近；托盘左键走这里。</summary>
    public void ShowPanel()
    {
        var window = _panel();
        if (window is null)
        {
            SetHint("Fanito", "面板不可用（主窗口还没创建）");
            return;
        }

        WindowPlacement.ShowNearCursor(window);
    }

    /// <summary>
    /// 把一条提醒显示在托盘提示里，作为 notify-send 失败后的退路。
    /// 没有托盘图标时返回 false，让通知链继续落到日志。
    /// </summary>
    public bool SetHint(string title, string body)
    {
        if (_disposed || _icon is null)
            return false;

        // 提醒可能从 AlertMonitor 的定时器线程进来，托盘属性只能改在 UI 线程。
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyHint(title, body));
            return true;
        }

        ApplyHint(title, body);
        return true;
    }

    private void ApplyHint(string title, string body)
    {
        if (_disposed || _icon is null)
            return;

        var text = string.IsNullOrEmpty(body) ? title : $"{title}：{body}";
        _icon.ToolTipText = text.Length <= 250 ? text : text[..250];

        _hintTimer ??= new DispatcherTimer { Interval = HintDuration };
        _hintTimer.Tick -= OnHintExpired;
        _hintTimer.Tick += OnHintExpired;
        _hintTimer.Stop();
        _hintTimer.Start();
    }

    private void OnHintExpired(object? sender, EventArgs e)
    {
        _hintTimer?.Stop();
        if (_icon is not null)
            _icon.ToolTipText = BaseTip;
    }

    private void Initialize()
    {
        var application = Application.Current;
        if (application is null)
        {
            Degrade("没有 Application 实例，托盘无法注册");
            return;
        }

        if (TrayEnvironment.UnsupportedReason() is { } reason)
        {
            Degrade(reason);
            return;
        }

        try
        {
            _glyph = TrayGlyph.Create(application);

            var menu = new NativeMenu();
            menu.Items.Add(MenuItem("显示面板", ShowPanel));
            menu.Items.Add(MenuItem("设置…", OpenSettings));
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(MenuItem("退出 Fanito", Quit));

            var icon = new TrayIcon
            {
                Icon = _glyph,
                ToolTipText = BaseTip,
                Menu = menu,
                IsVisible = true,
            };
            icon.Clicked += (_, _) => ShowPanel();

            TrayIcon.SetIcons(application, new TrayIcons { icon });
            _icon = icon;
            Mode = TrayMode.Icon;
            FallbackReason = null;
        }
        catch (Exception e) when (e is InvalidOperationException
                                      or NotSupportedException
                                      or PlatformNotSupportedException
                                      or ArgumentException
                                      or IOException)
        {
            Degrade("Avalonia 托盘创建失败：" + e.Message);
        }
    }

    /// <summary>
    /// 退化路径：不留图标，改写应用菜单里的启动器；失败也只记录，不影响程序本身运行。
    /// </summary>
    private void Degrade(string reason)
    {
        Mode = TrayMode.Launcher;
        FallbackReason = reason;

        if (DesktopLauncher.Ensure(out var path, out var error))
        {
            LauncherPath = path;
            LauncherError = null;
        }
        else
        {
            LauncherPath = DesktopLauncher.DefaultPath;
            LauncherError = error;
        }
    }

    private void Quit()
    {
        _exit();
    }

    private void OpenSettings()
    {
        if (_openSettings?.Invoke() is { } external)
        {
            WindowPlacement.ShowNearCursor(external);
            return;
        }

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

    private static NativeMenuItem MenuItem(string header, Action onClick)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => onClick();
        return item;
    }

    private static void ShutdownApplication()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _hintTimer?.Stop();
        _hintTimer = null;

        if (_icon is not null && Application.Current is { } application)
        {
            try
            {
                TrayIcon.SetIcons(application, new TrayIcons());
            }
            catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
            {
            }
        }

        _icon?.Dispose();
        _icon = null;
        _glyph = null;
    }
}