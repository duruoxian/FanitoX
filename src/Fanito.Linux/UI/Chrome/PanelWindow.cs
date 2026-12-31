using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    private PanelView? _panel;
    internal bool DetailedViewCreated => _panel is not null;
    private readonly MinimalPanelView _minimal = new();
    private readonly DispatcherTimer _positionSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _dragging;
    private PanelPlacement? _appliedPlacement;
    private PanelStyle? _appliedStyle;
    private Size _placedSize;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _stop = new();
    private readonly Timer _watchdog;
    private string? _controlError;
    internal event Action<SensorSnapshot>? Sampled;

    private AppSettings _settings;
    private DateTime _settingsLoadedAt = DateTime.MinValue;
    private Snapshot _snapshot = new();
    private int _rangeMinutes = 30;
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
        Content = _settings.PanelStyle == PanelStyle.Detailed ? EnsureDetailedPanel() : _minimal;

        _minimal.SettingsRequested += OpenSettings;
        _minimal.HideRequested += HidePanel;
        _minimal.DetailedRequested += () => ChangeDisplay(s => s.PanelStyle = PanelStyle.Detailed);
        _minimal.StyleRequested += style => ChangeDisplay(s => s.PanelStyle = style);
        _minimal.MenuClosed += ScheduleDeactivateHide;
        _minimal.PinRequested += () => ChangeDisplay(s => s.KeepPanelOpen = !s.KeepPanelOpen);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { HidePanel(); e.Handled = true; } };
        Deactivated += (_, _) =>
        {
            SavePosition(endDrag: true);
            ScheduleDeactivateHide();
        };
        AddHandler(PointerPressedEvent, OnDragHeader, RoutingStrategies.Bubble);
        AddHandler(PointerReleasedEvent, (_, _) => SavePosition(endDrag: true), RoutingStrategies.Bubble, handledEventsToo: true);
        PositionChanged += (_, _) =>
        {
            if (!_dragging) return;
            _positionSaveTimer.Stop();
            _positionSaveTimer.Start();
        };
        _positionSaveTimer.Tick += (_, _) => SavePosition();

        _watchdog = new Timer(_ =>
        {
            try { context.Fans.CheckFreshness(); }
            catch (Exception e) { System.Diagnostics.Trace.TraceError(e.ToString()); }
        }, null, 1000, 1000);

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

    // Most launches stay in a lightweight style. Build charts, fan cards and detailed
    // controls only when they are first requested, then keep that view for style switches.
    private PanelView EnsureDetailedPanel()
    {
        if (_panel is not null) return _panel;
        var panel = new PanelView { IsDemo = _context.IsDemo, Mode = _context.Fans.Mode };
        panel.SettingsRequested += (_, _) => OpenSettings();
        panel.QuitRequested += (_, _) => RequestExit();
        panel.ModeRequested += OnModeRequested;
        panel.ManualSpeedRequested += OnManualSpeedRequested;
        panel.RangeChanged += OnRangeChanged;
        panel.ContentHeightChanged += (_, _) => FitToContent();
        return _panel = panel;
    }

    private void ScheduleDeactivateHide()
    {
        // Native popup menus may deactivate their owner before Opened is raised.
        // Check after the popup has settled and check again when the menu closes.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && !IsActive && !_settings.KeepPanelOpen && !_minimal.IsMenuOpen)
                HidePanel();
        }, DispatcherPriority.Background);
    }

    /// <summary>托盘左键 / 单实例 show：显示并摆到光标附近。</summary>
    public void ShowPanel()
    {
        if (_disposed)
            return;

        SavePosition(endDrag: true);
        _settingsLoadedAt = DateTime.MinValue;
        ReloadSettingsIfStale();
        _appliedPlacement = null;
        _appliedStyle = null;
        Show();
        Render();
        WindowPlacement.Place(this, _settings);
        _appliedPlacement = _settings.PanelPlacement;
        Activate();
        _ = RefreshAsync();
    }

    public void HidePanel() { SavePosition(endDrag: true); Hide(); }

    private void OnDragHeader(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.GetPosition(this).Y > 42)
            return;
        for (var source = e.Source as Control; source is not null; source = source.Parent as Control)
            if (source is Button or RadioButton or ComboBox) return;
        _dragging = true;
        BeginMoveDrag(e);
        _positionSaveTimer.Stop();
        _positionSaveTimer.Start();
    }

    private void SavePosition(bool endDrag = false)
    {
        _positionSaveTimer.Stop();
        if (!_dragging || _disposed) return;
        // Native move loops may not deliver PointerReleased. Keep observing after a debounce save:
        // a pause in the middle of a long drag must not lose its final position.
        var latest = _context.Settings.Load();
        latest.PanelPlacement = PanelPlacement.Remember;
        latest.PanelX = Position.X;
        latest.PanelY = Position.Y;
        if (!_context.Settings.TrySave(latest, out var error))
            _controlError = "保存面板位置失败：" + error;
        _settings = latest;
        _settingsLoadedAt = DateTime.Now;
        if (endDrag) _dragging = false;
    }

    private void ChangeDisplay(Action<AppSettings> change)
    {
        SavePosition(endDrag: true);
        var latest = _context.Settings.Load();
        change(latest);
        if (!_context.Settings.TrySave(latest, out var error))
            _controlError = "保存显示设置失败：" + error;
        _settings = latest;
        _settingsLoadedAt = DateTime.Now;
        Render();
    }

    internal void ShowControlError(string message)
    {
        _controlError = message;
        Render();
    }

    public void ApplyExternalMode(FanMode mode)
    {
        if (_disposed) return;
        _controlError = null;
        Render();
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

            var token = _stop.Token;
            var snapshot = await Task.Run(() => CollectAsync(token), token);
            if (_disposed) return;
            _snapshot = snapshot;
            _failures = 0;
            Render();
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (Exception e) when (IsRecoverable(e))
        {
            if (!_disposed && ++_failures >= 3)
                Render("采集失败：" + e.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private async Task<Snapshot> CollectAsync(CancellationToken token)
    {
        Snapshot snapshot;
        if (_context.IsDemo)
            snapshot = DemoSnapshotFactory.Create(Interlocked.Increment(ref _demoTick), _context.Fans.Mode);
        else
        {
            var sample = await ReadProtectedAsync(_context.Sensors, _context.Fans, token);
            var fans = await _context.Fans.GetFansAsync(token);
            snapshot = BuildSnapshot(sample, fans);
        }

        token.ThrowIfCancellationRequested();
        _context.History.Add(snapshot.Sample);
        _context.History.MaybeSave(snapshot.Sample.Time, force: false);
        Sampled?.Invoke(snapshot.Sample);
        return snapshot;
    }

    internal static async Task<SensorSnapshot> ReadProtectedAsync(
        ISensorSource sensors, IFanController fans, CancellationToken token)
    {
        var started = DateTimeOffset.UtcNow;
        SensorSnapshot sample;
        try { sample = await sensors.ReadAsync(token).ConfigureAwait(false); }
        catch
        {
            if (!token.IsCancellationRequested)
                fans.ObserveTemperature(null, started);
            throw;
        }
        token.ThrowIfCancellationRequested();
        fans.ObserveTemperature(sample.ChipTemp, started);
        return sample;
    }

    private void Render(string? error = null)
    {
        // CollectAsync still updates history, protection and alerts while hidden.
        // Rebuild visual series only when there is a visible consumer.
        if (_disposed || !IsVisible) return;
        var fans = _context.Fans;
        bool detailed = _settings.PanelStyle == PanelStyle.Detailed;
        var target = detailed ? (Control)EnsureDetailedPanel() : _minimal;
        if (!ReferenceEquals(Content, target)) Content = target;
        string? status = string.Join(" · ", new[] { error, _controlError,
            fans.IsProtected ? "温度过高或采样异常，已进入保护模式。" : null }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct());
        if (status.Length == 0) status = null;
        if (!detailed)
        {
            _minimal.Update(_snapshot, _settings, fans.Mode, _context.IsDemo, status);
            FitToContent();
            return;
        }
        var panel = EnsureDetailedPanel();
        panel.Fahrenheit = _settings.Fahrenheit;
        panel.HiddenBlocks = _settings.HiddenBlocks;
        panel.ManualSpeeds = _snapshot.Fans.ToDictionary(f => f.Id, f => (float?)fans.Percent ?? f.Percent ?? 50f);
        panel.Mode = fans.Mode;
        panel.SensorError = status;
        panel.Update(_snapshot, _context.History.GetWindow(TimeSpan.FromMinutes(_rangeMinutes), _snapshot.Sample.Time));
        FitToContent();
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
        var limits = new PanelSizeLimits(double.PositiveInfinity, maxHeight);
        Avalonia.Platform.Screen? current = null;
        try
        {
            bool willPlace = !_dragging && (_appliedPlacement != _settings.PanelPlacement || _appliedStyle != _settings.PanelStyle);
            current = (willPlace ? WindowPlacement.PanelScreen(this, _settings) : null)
                ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (current is { } screen)
            {
                double scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
                limits = PanelSizeLimits.FromWorkArea(screen.WorkingArea, scale);
                maxHeight = limits.Height;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException)
        {
        }

        if (_settings.PanelStyle != PanelStyle.Detailed)
        {
            Width = limits.FitWidth(_settings.PanelStyle == PanelStyle.Strip ? 420 : 320);
            _minimal.Measure(new Size(Width, double.PositiveInfinity));
            Height = limits.FitHeight(_minimal.DesiredSize.Height);
            PositionAfterFit(current);
            return;
        }

        var panel = EnsureDetailedPanel();
        int chosen = panel.ChooseLayout(maxHeight);
        panel.ApplyLayout(chosen);

        var layout = panel.CurrentLayout;
        Width = layout.Width;
        Height = Math.Min(Math.Max(1, maxHeight), Math.Max(200, panel.NaturalHeight(layout.Width)));
        PositionAfterFit(current);
    }

    private void PositionAfterFit(Avalonia.Platform.Screen? current)
    {
        var size = new Size(Width, Height);
        bool anchored = _settings.PanelPlacement is PanelPlacement.TopLeft or PanelPlacement.TopRight
            or PanelPlacement.BottomLeft or PanelPlacement.BottomRight;
        if (!_dragging && (_appliedPlacement != _settings.PanelPlacement || _appliedStyle != _settings.PanelStyle
            || anchored && size != _placedSize))
        {
            WindowPlacement.Place(this, _settings);
            _appliedPlacement = _settings.PanelPlacement;
            _appliedStyle = _settings.PanelStyle;
            _placedSize = size;
        }
        else if (current is not null) WindowPlacement.Constrain(this, current);
    }

    private void OnRangeChanged(int minutes)
    {
        _rangeMinutes = Math.Clamp(minutes, 1, 60);
        _ = RefreshAsync();
    }

    private async void OnModeRequested(FanMode mode)
        => await ApplyAsync(() => _context.Fans.ApplyModeAsync(mode));

    private async void OnManualSpeedRequested(string id, float percent)
        => await ApplyAsync(() => _context.Fans.SetPercentAsync((int)Math.Round(percent)));

    private async Task ApplyAsync(Func<Task<FanControlResult>> command)
    {
        try
        {
            var result = await command();
            _controlError = result.Error;
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            _controlError = "风扇控制失败：" + e.Message;
        }
        Render();
    }

    private void OpenSettings()
    {
        if (_settingsWindow is { } existing)
        {
            WindowPlacement.ShowNearCursor(existing);
            return;
        }

        var window = new SettingsWindow(_context);
        window.SettingsSaved += () =>
        {
            _dragging = false;
            _positionSaveTimer.Stop();
            _settingsLoadedAt = DateTime.MinValue;
            ReloadSettingsIfStale();
            Render();
        };
        window.Closed += (_, _) => { _settingsWindow = null; _settingsLoadedAt = DateTime.MinValue; ReloadSettingsIfStale(); Render(); };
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
        _positionSaveTimer.Stop();
        _stop.Cancel();
        _watchdog.Dispose();
        _stop.Dispose();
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
