using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Fanito.Core;
using Fanito.UI.Settings.Notifications;
using Fanito.UI.Settings.Tray;

namespace Fanito.UI.Settings;

/// <summary>
/// 设置页。所有读写都经过 Core 的接口（ISettingsStore / IAutoStart / IFanController /
/// ISingleInstance / ISensorSource），这里不拼 sysfs 路径、不判断具体平台实现。
///
/// 保存策略：开关与下拉框改动立刻写盘（统一 400ms 合并，避免拖动数值时狂写）；
/// 主题切换立刻改 RequestedThemeVariant，再落盘。
/// </summary>
public partial class SettingsView : UserControl
{
    private static readonly TimeSpan FanRefreshInterval = TimeSpan.FromSeconds(4);
    private const int MinIntervalMs = 300;
    private const int MaxIntervalMs = 5000;

    /// <summary>与 XAML 里 ComboBox 的条目一一对应（0.3 / 0.5 / 1 / 2 / 5 秒）。</summary>
    private static readonly int[] IntervalOptionsMs = { 300, 500, 1000, 2000, 5000 };

    private readonly DispatcherTimer _fanTimer = new() { Interval = FanRefreshInterval };

    private SettingsContext? _context;
    private AppSettings _settings = new();
    private FanArbitration? _arbitration;
    private ExternalFanManager? _external;
    private DispatcherTimer? _saveTimer;
    private bool _suppress;
    private bool _yieldedByDetection;
    private bool _scanning;
    private PanelStyle _loadedPanelStyle;
    private PanelPlacement _loadedPanelPlacement;
    private bool _loadedKeepPanel;

    public SettingsView()
    {
        InitializeComponent();
        _fanTimer.Tick += OnFanTimerTick;
    }

    /// <summary>刷新间隔变了。外壳（监控循环）订阅它重新设定采集周期。</summary>
    public event Action<int>? RefreshIntervalChanged;
    public event Action? SettingsSaved;

    public void Attach(SettingsContext context)
    {
        if (_context is not null)
            return;

        _context = context;
        _arbitration = new FanArbitration(context.Fans, context.Settings);
        _settings = context.Settings.Load();
        SyncDisplayControls();

        // 设置文件损坏时不再静默：原文件已改名为 *.corrupt-*，这里把原因显示出来。
        if (context.Settings.LastError is { } loadError)
            SetStatus(loadError, error: true);

        _suppress = true;
        try
        {
            AutoStartSwitch.IsChecked = SafeAutoStartEnabled();
            FanControlSwitch.IsChecked = SafeIsManual();
            YieldCheckBox.IsChecked = _settings.PauseWhenOmenHubRuns;
            HwmonPathInput.Text = _settings.HwmonPath ?? "";
            AlertSwitch.IsChecked = _settings.CpuTemperature.Enabled;
            ThresholdInput.Value = ClampThreshold(_settings.CpuTemperature.Limit);
            SyncIntervalSelection();
            PanelStyleCombo.SelectedIndex = (int)_settings.PanelStyle;
            PanelPlacementCombo.SelectedIndex = (int)_settings.PanelPlacement;
            KeepPanelCheck.IsChecked = _settings.KeepPanelOpen;
        }
        finally
        {
            _suppress = false;
        }

        ApplyTheme(_settings.Theme);
        RefreshAutoStartHint();
        RefreshTrayStatus();
        RefreshNotifyChannel();
        RefreshArbitration();
        _ = UpdateFanStatusAsync();
        _fanTimer.Start();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SettingsContext context)
            Attach(context);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _fanTimer.Stop();
        _saveTimer?.Stop();
    }

    // ---------------------------------------------------------------- 主题

    public void RefreshDisplayOptions()
    {
        if (_context is null) return;
        var latest = _context.Settings.Load();
        _settings.PanelStyle = latest.PanelStyle;
        _settings.PanelPlacement = latest.PanelPlacement;
        _settings.KeepPanelOpen = latest.KeepPanelOpen;
        _settings.PanelX = latest.PanelX;
        _settings.PanelY = latest.PanelY;
        SyncDisplayControls();
    }

    private void SyncDisplayControls()
    {
        bool suppressed = _suppress;
        _suppress = true;
        try
        {
            PanelStyleCombo.SelectedIndex = (int)(_loadedPanelStyle = _settings.PanelStyle);
            PanelPlacementCombo.SelectedIndex = (int)(_loadedPanelPlacement = _settings.PanelPlacement);
            KeepPanelCheck.IsChecked = _loadedKeepPanel = _settings.KeepPanelOpen;
        }
        finally { _suppress = suppressed; }
    }

    private void OnDisplayChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _context is null || PanelStyleCombo.SelectedIndex < 0 || PanelPlacementCombo.SelectedIndex < 0) return;
        _settings.PanelStyle = (PanelStyle)PanelStyleCombo.SelectedIndex;
        _settings.PanelPlacement = (PanelPlacement)PanelPlacementCombo.SelectedIndex;
        SaveNow("显示设置已保存");
    }

    private void OnKeepPanelChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppress || _context is null) return;
        _settings.KeepPanelOpen = KeepPanelCheck.IsChecked == true;
        SaveNow("显示设置已保存");
    }

    private void ApplyTheme(ThemeMode mode)
    {
        if (Application.Current is { } application)
        {
            application.RequestedThemeVariant = mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }

        ThemeSystemButton.Classes.Set("active", mode == ThemeMode.System);
        ThemeLightButton.Classes.Set("active", mode == ThemeMode.Light);
        ThemeDarkButton.Classes.Set("active", mode == ThemeMode.Dark);
    }

    private void OnThemeChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppress || _context is null || sender is not Button { Tag: string tag })
            return;
        if (!Enum.TryParse<ThemeMode>(tag, out var mode))
            return;

        _settings.Theme = mode;
        ApplyTheme(mode);
        SaveNow($"主题：{ThemeName(mode)}");
    }

    private static string ThemeName(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "浅色",
        ThemeMode.Dark => "深色",
        _ => "跟随系统",
    };

    // ---------------------------------------------------------------- 刷新间隔

    private void SyncIntervalSelection()
    {
        var index = Array.IndexOf(IntervalOptionsMs, _settings.RefreshIntervalMs);
        IntervalComboBox.SelectedIndex = index >= 0 ? index : 2;
    }

    /// <summary>
    /// 按索引取毫秒值，而不是读 ComboBoxItem.Tag：
    /// SelectionChanged 触发时容器可能还没实现，SelectedItem 偶尔为 null，按索引最稳。
    /// </summary>
    private void OnIntervalChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _context is null)
            return;

        var index = IntervalComboBox.SelectedIndex;
        if (index < 0 || index >= IntervalOptionsMs.Length)
            return;

        var milliseconds = Math.Clamp(IntervalOptionsMs[index], MinIntervalMs, MaxIntervalMs);
        _settings.RefreshIntervalMs = milliseconds;
        SaveNow($"刷新间隔：{milliseconds / 1000.0:0.#} 秒");
        RefreshIntervalChanged?.Invoke(milliseconds);
    }

    // ---------------------------------------------------------------- 开机自启

    private void OnAutoStartChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppress || _context is null)
            return;

        bool enable = AutoStartSwitch.IsChecked == true;
        string? error = null;

        // 演示模式的自启实现是空壳（NullAutoStart），写不出东西；
        // 这里直接说明原因，不要把「演示模式不落盘」显示成失败。
        if (_context.IsDemo)
        {
            _suppress = true;
            AutoStartSwitch.IsChecked = SafeAutoStartEnabled();
            _suppress = false;
            SetStatus("演示模式不写自启项（--demo 不落盘）。");
            return;
        }

        try
        {
            if (enable)
                _context.AutoStart.Enable();
            else
                _context.AutoStart.Disable();
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            error = ex.Message;
        }

        bool actual = SafeAutoStartEnabled();
        _settings.LaunchAtLogin = actual;

        _suppress = true;
        AutoStartSwitch.IsChecked = actual;
        _suppress = false;

        RefreshAutoStartHint();
        if (error is not null)
            SetStatus($"自启设置失败：{error}", error: true);
        else if (actual != enable)
            SetStatus(enable ? "自启没有生效：检查 ~/.config/autostart 是否可写。" : "自启项没能删除：检查文件权限。", error: true);
        else
            SetStatus(actual ? "已开启开机自启。" : "已关闭开机自启。");
    }

    private void RefreshAutoStartHint()
    {
        if (_context?.IsDemo == true)
        {
            AutoStartHint.Text = "演示模式不读写自启项；真实运行会写入 ~/.config/autostart/fanito.desktop。";
            return;
        }

        bool enabled = SafeAutoStartEnabled();
        AutoStartHint.Text = enabled
            ? "自启项已存在；程序换过目录的话，关掉再打开这个开关会重写 Exec 路径。"
            : "当前未启用。自启只负责启动，读写 pwm 仍依赖事先配置的 udev 规则。";
    }

    // ---------------------------------------------------------------- 风扇控制

    private async void OnFanControlChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppress || _context is null)
            return;

        bool enable = FanControlSwitch.IsChecked == true;

        // 有外部程序在管风扇且打开了「让位」：不抢，直接把开关拨回去。
        if (enable && _external is not null && _settings.PauseWhenOmenHubRuns)
        {
            _suppress = true;
            FanControlSwitch.IsChecked = false;
            _suppress = false;
            SetStatus($"检测到 {_external.Name} 正在管理风扇，已按设置让位。", error: true);
            return;
        }

        try
        {
            var result = enable
                ? await _context.Fans.ApplyModeAsync(FanMode.Balanced)
                : await _context.Fans.ReleaseAsync();
            if (!result.Success)
                throw new InvalidOperationException(result.Error);

            SetStatus(enable ? "已切换到均衡预设。" : "已交还固件自动控制。");
            _yieldedByDetection = false;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _suppress = true;
            FanControlSwitch.IsChecked = !enable;
            _suppress = false;
            SetStatus($"切换风扇控制失败：{ex.Message}", error: true);
        }

        await UpdateFanStatusAsync();
    }

    /// <summary>hwmon 路径保存到 AppSettings.HwmonPath；LinuxFanController 在下次启动时按它探测。</summary>
    private void OnHwmonPathChanged(object? sender, TextChangedEventArgs e)
    {
        if (_suppress || _context is null)
            return;

        var text = HwmonPathInput.Text?.Trim();
        _settings.HwmonPath = string.IsNullOrEmpty(text) ? null : text;
        SaveSoon();
    }

    private void OnYieldChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppress || _context is null)
            return;

        _settings.PauseWhenOmenHubRuns = YieldCheckBox.IsChecked == true;
        _yieldedByDetection = false;
        SaveSoon();
        RefreshArbitration();

        if (_settings.PauseWhenOmenHubRuns)
            _ = YieldIfNeededAsync();
    }

    private async Task YieldIfNeededAsync()
    {
        if (_arbitration is null)
            return;

        var (yielded, error) = await _arbitration.YieldIfNeededAsync();
        if (yielded)
        {
            _suppress = true;
            FanControlSwitch.IsChecked = false;
            _suppress = false;
            SetStatus($"检测到 {_external?.Name ?? "其它风扇软件"}，已自动交还风扇控制。");
            await UpdateFanStatusAsync();
        }
        else if (error is not null)
        {
            SetStatus($"自动让位失败：{error}", error: true);
        }
    }

    private async void OnRefreshFans(object? sender, RoutedEventArgs e)
    {
        RefreshArbitration();
        await UpdateFanStatusAsync();
        SetStatus("已刷新风扇状态。");
    }

    private async void OnFanTimerTick(object? sender, EventArgs e)
    {
        if (_context is null)
            return;

        await RefreshArbitrationAsync();

        if (_external is null)
        {
            _yieldedByDetection = false;
            return;
        }

        if (!_settings.PauseWhenOmenHubRuns || _yieldedByDetection)
            return;

        _yieldedByDetection = true;
        await YieldIfNeededAsync();
    }

    private void RefreshArbitration() => _ = RefreshArbitrationAsync();

    /// <summary>/proc 扫描放到线程池：cmdline 是每个 pid 一条，不该在定时器里同步读。</summary>
    private async Task RefreshArbitrationAsync()
    {
        var arbitration = _arbitration;
        if (arbitration is null || _scanning)
            return;

        _scanning = true;
        try
        {
            var external = await Task.Run(() => arbitration.Scan()).ConfigureAwait(true);
            _external = external;
            ArbitrationText.Text = external is null
                ? "没有检测到其它风扇管理程序。"
                : $"检测到 {external.Name}（PID {external.ProcessId}）可能在管风扇。";
        }
        finally
        {
            _scanning = false;
        }
    }

    private async Task UpdateFanStatusAsync()
    {
        if (_context is null)
            return;

        try
        {
            var fans = await _context.Fans.GetFansAsync();
            if (fans.Count == 0)
            {
                FanStatusText.Text = "没有可控制的风扇通道（可能是权限或驱动不支持 pwm）。";
            }
            else
            {
                FanStatusText.Text = string.Join(" · ", fans.Select(DescribeFan));
            }

            _suppress = true;
            FanControlSwitch.IsChecked = SafeIsManual();
            _suppress = false;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            FanStatusText.Text = "读取风扇失败：" + ex.Message;
        }
    }

    private static string DescribeFan(FanState fan)
    {
        var name = string.IsNullOrWhiteSpace(fan.Name) ? fan.Id : fan.Name;
        var rpm = fan.Rpm is float r ? $"{r:0} RPM" : "—";
        var percent = fan.Percent is float p ? $"{p:0}%" : "—";
        return fan.Controllable ? $"{name} {rpm} / {percent}" : $"{name} {rpm}（只读）";
    }

    // ---------------------------------------------------------------- 提醒

    private void OnAlertChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppress || _context is null)
            return;

        _settings.CpuTemperature.Enabled = AlertSwitch.IsChecked == true;
        SaveSoon();
        RefreshNotifyChannel();
    }

    private void OnThresholdChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_suppress || _context is null || ThresholdInput.Value is not decimal value)
            return;

        _settings.CpuTemperature.Limit = (float)value;
        SaveSoon();
    }

    private async void OnTestNotify(object? sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;

        TestNotifyButton.IsEnabled = false;
        try
        {
            var result = await _context.NotifierOrFallback.NotifyAsync(
                "Fanito 测试通知",
                $"超限提醒会走这条通道（阈值 {_settings.CpuTemperature.Limit:0}°C）。");

            NotifyChannelText.Text = $"通知通道：{ChannelName(result.Channel)}" +
                                     (result.Delivered ? "" : "（未送达桌面）");

            SetStatus(
                result.Delivered ? "测试通知已发送。" : $"测试通知未送达：{result.Error ?? "见日志"}",
                error: !result.Delivered);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            SetStatus("测试通知失败：" + ex.Message, error: true);
        }
        finally
        {
            TestNotifyButton.IsEnabled = true;
        }
    }

    private void RefreshNotifyChannel()
    {
        if (_context is null)
            return;

        var available = NotifySendLocator.Find() is not null;
        NotifyChannelText.Text = available
            ? "通知通道：notify-send 可用；失败时退回托盘提示，再退回日志。"
            : "通知通道：PATH 里没有 notify-send；提醒会退回托盘提示或日志。";
    }

    private static string ChannelName(string channel) => channel switch
    {
        "notify-send" => "notify-send",
        "tray" => "托盘提示",
        _ => "日志",
    };

    // ---------------------------------------------------------------- 托盘

    private void RefreshTrayStatus()
    {
        var reason = TrayEnvironment.UnsupportedReason();
        TrayStatusText.Text = reason is null
            ? "Avalonia TrayIcon 可用：左键开面板，右键菜单「显示面板 / 设置 / 退出」。"
            : $"托盘不可用（{reason}），已退化为「单实例 + .desktop 启动器」。";

        LauncherPathText.Text = DesktopLauncher.IsPresent
            ? "启动器：" + DesktopLauncher.DefaultPath
            : "";
    }

    private void OnWriteLauncher(object? sender, RoutedEventArgs e)
    {
        if (DesktopLauncher.Ensure(out var path, out var error))
        {
            LauncherPathText.Text = "启动器：" + path;
            SetStatus("启动器已写入应用菜单。");
        }
        else
        {
            LauncherPathText.Text = "启动器：写入失败";
            SetStatus("写启动器失败：" + error, error: true);
        }
    }

    // ---------------------------------------------------------------- 其他

    private void OnExit(object? sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
        {
            app.RequestExit();
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
            return;
        }

        try
        {
            _context?.SingleInstance.TrySend(SingleInstanceCommands.Exit);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            SetStatus("退出失败：" + ex.Message, error: true);
        }
    }

    private void SaveSoon()
    {
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer?.Stop();
                SaveNow(null);
            };
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow(string? message)
    {
        if (_context is null)
            return;

        try
        {
            // The panel can change display options while the settings page is still open.
            // Rebase unchanged fields and always preserve the latest dragged position.
            var latest = _context.Settings.Load();
            if (_settings.PanelStyle == _loadedPanelStyle) _settings.PanelStyle = latest.PanelStyle;
            if (_settings.PanelPlacement == _loadedPanelPlacement) _settings.PanelPlacement = latest.PanelPlacement;
            if (_settings.KeepPanelOpen == _loadedKeepPanel) _settings.KeepPanelOpen = latest.KeepPanelOpen;
            _settings.PanelX = latest.PanelX;
            _settings.PanelY = latest.PanelY;
            if (_context.Settings.TrySave(_settings, out string? error))
            {
                SyncDisplayControls();
                SettingsSaved?.Invoke();
                if (message is not null)
                    SetStatus(message);
            }
            else
            {
                SetStatus("保存设置失败：" + (error ?? _context.Settings.LastError ?? "未知原因"), error: true);
            }
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            SetStatus("保存设置失败：" + ex.Message, error: true);
        }
    }

    private void SetStatus(string text, bool error = false)
    {
        StatusText.Text = text;
        StatusText.Classes.Set("error", error);
    }

    private bool SafeAutoStartEnabled()
    {
        try
        {
            return _context?.AutoStart.IsEnabled == true;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return false;
        }
    }

    private bool SafeIsManual()
    {
        try
        {
            return _context is { } context && (context.Fans.Mode != FanMode.Auto || context.Fans.IsManual);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return false;
        }
    }

    private static decimal ClampThreshold(float limit)
        => Math.Clamp((decimal)limit, 50m, 110m);

    private static bool IsRecoverable(Exception e)
        => e is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException
            or NotImplementedException
            or ArgumentException;
}
