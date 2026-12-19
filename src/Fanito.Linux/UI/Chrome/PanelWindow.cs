using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Fanito.Core;
using Fanito.Platform.Demo;
using Fanito.Platform.Linux;
using Fanito.UI.Panel;
using Fanito.UI.Settings;
using Fanito.UI.Settings.Tray;

namespace Fanito.UI.Chrome;

/// <summary>
/// 真实运行时的主窗口：里面是 <see cref="PanelView"/>，由它自己按设置里的刷新间隔采样、
/// 写历史、更新面板。托盘「显示面板」/ 第二次启动转发 show 都通过 <see cref="ShowPanel"/> 打开它，
/// 关闭窗口只是隐藏（托盘常驻，退出统一走 desktop.Shutdown）。
/// </summary>
public sealed class PanelWindow : Window, IDisposable
{
    private static readonly TimeSpan SettingsFreshness = TimeSpan.FromSeconds(10);

    private readonly SettingsContext _context;
    private readonly PanelView _panel = new();
    private readonly DispatcherTimer _timer;
    private readonly object _tickGate = new();

    private AppSettings _settings;
    private DateTime _settingsLoadedAt = DateTime.MinValue;
    private Snapshot _snapshot = new();
    private int _rangeMinutes = 30;
    private FanMode _mode = FanMode.Auto;
    private Window? _settingsWindow;
    private int _failures;
    private int _ticking;
    private int _demoTick = 60;
    private bool _opened;
    private bool _allowClose;
    private bool _disposed;

    public PanelWindow(SettingsContext context)
    {
        _context = context;
        _settings = context.Settings.Load();
        _settingsLoadedAt = DateTime.Now;

        Title = "Fanito";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = PanelView.NarrowWidth;
        Height = 560;
        Content = _panel;

        _panel.IsDemo = context.IsDemo;
        _panel.SettingsRequested += (_, _) => OpenSettings();
        _panel.QuitRequested += (_, _) => RequestExit();
        _panel.ModeRequested += OnModeRequested;
        _panel.ManualSpeedRequested += OnManualSpeedRequested;
        _panel.RangeChanged += OnRangeChanged;
        _panel.ContentHeightChanged += (_, _) => FitToContent();

        _mode = context.Fans is LinuxFanController controller && controller.IsManual
            ? FanMode.Manual
            : FanMode.Auto;
        _panel.Mode = _mode;

        Closing += OnClosing;
        Opened += async (_, _) =>
        {
            _opened = true;
            await RefreshAsync();
        };

        _timer = new DispatcherTimer { Interval = RefreshInterval() };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
    }

    /// <summary>托盘左键 / 单实例 show：显示并摆到光标附近。</summary>
    public void ShowPanel()
    {
        if (_disposed)
            return;

        WindowPlacement.ShowNearCursor(this);
        _ = RefreshAsync();
    }

    public void HidePanel() => Hide();

/// <summary>
/// 单实例转发的 --mode：路由已经在风扇控制器上应用成功，这里把面板档位同步过去再刷新。
/// 否则下一次 RefreshAsync 会用旧的 _mode 覆盖模式条，界面与 pwm 实际档位对不上。
/// </summary>
public void ApplyExternalMode(FanMode mode)
{
    if (_disposed)
        return;

    _mode = mode;
    _panel.Mode = mode;
    _ = RefreshAsync();
}

    private TimeSpan RefreshInterval()
        => TimeSpan.FromMilliseconds(Math.Clamp(_settings.RefreshIntervalMs, 300, 5000));

    private void ReloadSettingsIfStale()
    {
        if (DateTime.Now - _settingsLoadedAt < SettingsFreshness)
            return;

        _settings = _context.Settings.Load();
        _settingsLoadedAt = DateTime.Now;
        _timer.Interval = RefreshInterval();
    }

    private async Task RefreshAsync()
    {
        if (_disposed)
            return;
        if (Interlocked.Exchange(ref _ticking, 1) == 1)
            return;

        try
        {
            ReloadSettingsIfStale();

            SensorSnapshot sample;
            if (_context.IsDemo)
            {
                _snapshot = DemoSnapshotFactory.Create(Interlocked.Increment(ref _demoTick), _mode);
                sample = _snapshot.Sample;
            }
            else
            {
                sample = await _context.Sensors.ReadAsync().ConfigureAwait(true);
                var fans = await _context.Fans.GetFansAsync().ConfigureAwait(true);
                _snapshot = BuildSnapshot(sample, fans);
            }

            _context.History.Add(sample);
            _context.History.MaybeSave(sample.Time, force: false);

            _failures = 0;

            _panel.Fahrenheit = _settings.Fahrenheit;
            _panel.HiddenBlocks = _settings.HiddenBlocks;
            _panel.ManualSpeeds = _settings.ManualSpeeds;
            _panel.Mode = _mode;
            _panel.SensorError = null;
            _panel.Update(_snapshot, _context.History.GetWindow(TimeSpan.FromMinutes(_rangeMinutes), sample.Time));
            FitToContent();
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            // 偶发的 sysfs 读取失败不要每帧弹错误条；连续失败才显示。
            if (++_failures >= 3)
                _panel.SensorError = "采集失败：" + e.Message;
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private Snapshot BuildSnapshot(SensorSnapshot sample, IReadOnlyList<FanState> fans)
    {
        var sensor = _context.Sensors as LinuxSensorSource;

        string? fanNote = null;
        if (_context.Fans is LinuxFanController controller)
        {
            var state = controller.State;
            if (state.ReadOnly)
                fanNote = state.Reason;
        }

        return new Snapshot
        {
            Sample = sample,
            Fans = fans,
            TopProcesses = Array.Empty<ProcInfo>(),
            MemTotalGb = sensor?.MemTotalGb ?? 0,
            DiskTotalGb = sensor?.DiskTotalGb ?? 0,
            DiskFreeGb = sensor?.DiskFreeGb ?? 0,
            FanNote = fanNote,
        };
    }

    private void FitToContent()
    {
        // 窗口还没进视觉树时量出来的高度不可信（样式资源没生效）。
        if (!_opened)
            return;

        double maxHeight = 900;
        try
        {
            if (Screens.Primary is { } screen)
            {
                double scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
                maxHeight = screen.WorkingArea.Height / scale - 24;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException)
        {
        }

        int chosen = _panel.ChooseLayout(maxHeight);
        _panel.ApplyLayout(chosen);

        var layout = _panel.CurrentLayout;
        Width = layout.Width;
        Height = Math.Max(200, _panel.NaturalHeight(layout.Width));
    }

    private void OnRangeChanged(int minutes)
    {
        _rangeMinutes = Math.Clamp(minutes, 1, 60);
        _ = RefreshAsync();
    }

    private async void OnModeRequested(FanMode mode)
    {
        try
        {
            if (mode == FanMode.Auto)
                await _context.Fans.ReleaseAsync().ConfigureAwait(true);
            else
                await _context.Fans.ApplyModeAsync(mode).ConfigureAwait(true);

            _mode = mode;
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            _panel.SensorError = "切换风扇模式失败：" + e.Message;
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    private async void OnManualSpeedRequested(string id, float percent)
    {
        try
        {
            int value = (int)Math.Round(Math.Clamp(percent, 0f, 100f));
            _settings.ManualSpeeds[id] = value;
            await _context.Fans.SetPercentAsync(value).ConfigureAwait(true);
            _mode = FanMode.Manual;
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            _panel.SensorError = "写入风扇转速失败：" + e.Message;
        }

        await RefreshAsync().ConfigureAwait(true);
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

    private static void Shutdown()
    {
        if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    /// <summary>退出统一走 App 的收尾路径（先放行 Closing，再释放托盘/单实例/风扇）。</summary>
    private void RequestExit()
    {
        if (Application.Current is App app)
        {
            app.RequestExit();
            return;
        }

        AllowClose();
        Shutdown();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || _disposed)
            return;

        // 用户点关闭只隐藏：托盘还要常驻，退出走托盘菜单 / --exit。
        e.Cancel = true;
        Hide();
    }

    /// <summary>真正退出前调用：允许窗口被关闭，避免 Shutdown 被 Closing 的 Cancel 拦住。</summary>
    public void AllowClose() => _allowClose = true;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _timer.Stop();
        _settingsWindow?.Close();
        _settingsWindow = null;
    }

    private static bool IsRecoverable(Exception e)
        => e is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException
            or PlatformNotSupportedException
            or ArgumentException
            or ObjectDisposedException;
}