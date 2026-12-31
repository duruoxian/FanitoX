using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Fanito.Core;

namespace Fanito.UI;

public partial class SettingsWindow : Window
{
    public event Action? DisplaySettingsChanged;

    private sealed class AlertRowUi
    {
        public CheckBox Box = null!;
        public TextBox Text = null!;
    }

    private static readonly int[] Intervals = { 300, 500, 1000, 2000, 5000 };
    private readonly Settings _settings;
    private readonly Dictionary<string, AlertRowUi> _alertRows = new();
    private readonly DispatcherTimer _saveTimer;
    private string _preset = "Balanced";
    private bool _ready;
    private bool _savePending;
    private bool _saveErrorShown;
    private Fanito.Core.ThemeMode _appliedTheme;
    private int _appliedInterval;

    public SettingsWindow(int initialTab = 0)
    {
        InitializeComponent();
        Tabs.SelectedIndex = Math.Clamp(initialTab, 0, Tabs.Items.Count - 1);
        _settings = App.Current.Settings;
        CurveEditor.AccentBrush = ThemeManager.Get<Brush>("Accent");
        CurveEditor.PointsChanged += OnCurveEdited;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            FlushSave();
        };
        // The last edit inside the debounce window must still reach the disk when the window closes.
        Closed += (_, _) => FlushSave();
        BuildAlertRows();
        Load();
        _appliedTheme = _settings.Theme;
        _appliedInterval = _settings.RefreshIntervalMs;
        _ready = true;
        Activated += (_, _) =>
        {
            // Tray actions can update the same settings while this window remains open.
            _ready = false;
            try
            {
                PanelStyleBox.SelectedIndex = (int)_settings.PanelStyle;
                PanelPlacementBox.SelectedIndex = (int)_settings.PanelPlacement;
                KeepPanelOpenBox.IsChecked = _settings.KeepPanelOpen;
            }
            finally { _ready = true; }
        };
    }

    private void Load()
    {
        ThemeBox.SelectedIndex = (int)_settings.Theme;
        PanelStyleBox.SelectedIndex = (int)_settings.PanelStyle;
        PanelPlacementBox.SelectedIndex = (int)_settings.PanelPlacement;
        KeepPanelOpenBox.IsChecked = _settings.KeepPanelOpen;
        int intervalIndex = Array.IndexOf(Intervals, _settings.RefreshIntervalMs);
        IntervalBox.SelectedIndex = intervalIndex >= 0 ? intervalIndex : Array.IndexOf(Intervals, 1000);
        UnitBox.SelectedIndex = _settings.Fahrenheit ? 1 : 0;
        AutoStartBox.IsChecked = AutoStart.IsEnabled();
        TrayBox.SelectedIndex = Math.Clamp((int)_settings.Tray, 0, TrayBox.Items.Count - 1);
        foreach (var box in BlocksPanel.Children.OfType<CheckBox>())
            box.IsChecked = !_settings.HiddenBlocks.Contains((string)box.Tag);

        var latest = App.Current.Monitor.Latest;
        FanStatus.Text = latest.FanNote
            ?? (latest.HasControllableFan
                ? "这台电脑的风扇可以调速。"
                : "这台电脑现在没有可调速的风扇，模式按钮会保持灰色。曲线仍然可以编辑，留给以后接了可调速风扇的机器。");
        CurveBox.SelectedIndex = 1;
        ShowPreset("Balanced");
        HandBackBox.SelectedIndex = Math.Clamp((int)_settings.HandBack, 0, HandBackBox.Items.Count - 1);
        LinkBox.IsChecked = _settings.LinkFans;
        OmenHubBox.IsChecked = _settings.PauseWhenOmenHubRuns;

        SetAlert("cpuTemp", _settings.CpuTemperature);
        SetAlert("cpuLoad", _settings.CpuUsage);
        SetAlert("memory", _settings.MemoryUsage);
        SetAlert("disk", _settings.DiskUsage);
        SoundBox.IsChecked = _settings.AlertSound;
        RepeatBox.IsChecked = _settings.AlertRepeat;
    }

    private void ShowPreset(string name)
    {
        _preset = name;
        CurveEditor.TempMin = 30;
        CurveEditor.TempMax = 100;
        CurveEditor.Points = _settings.Curves[name].Points;
    }

    /// <summary>Renders the selected tab to a PNG; the window never has to be shown.</summary>
    public void RenderToPng(string path, Size clientSize)
    {
        if (Content is not FrameworkElement root)
            return;
        root.Measure(clientSize);
        root.Arrange(new Rect(0, 0, clientSize.Width, clientSize.Height));
        root.UpdateLayout();
        UiCapture.Save(root, path, cornerRadius: 8);
    }

    // ---- editing ------------------------------------------------------------------------------------------

    private void OnDirty(object sender, RoutedEventArgs e) => Apply();

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && CurveBox.SelectedItem is ComboBoxItem { Tag: string tag })
            ShowPreset(tag);
    }

    private void OnCurveEdited(object? sender, EventArgs e)
    {
        if (!_ready || CurveEditor.Points is null)
            return;
        // Dragging mutates the points in place; adding/removing replaces the list, so write it back.
        _settings.Curves[_preset].Points = CurveEditor.Points.ToList();
        RequestSave();
    }

    private void OnResetCurve(object sender, RoutedEventArgs e)
    {
        _settings.Curves[_preset] = FanCurve.Default(_preset);
        RequestSave();
        ShowPreset(_preset);
    }

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        bool enable = AutoStartBox.IsChecked == true;
        if (!AutoStart.Set(enable))
        {
            AutoStartBox.IsChecked = AutoStart.IsEnabled();
            string reason = AutoStart.LastFailure ?? "登录时启动需要创建一个计划任务。";
            MessageBox.Show(this, "没有设置成功：" + reason + " 请用管理员身份运行 Fanito 后再打开这个开关。", "Fanito", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void Apply()
    {
        if (!_ready)
            return;

        var panelStyle = (PanelStyle)Math.Clamp(PanelStyleBox.SelectedIndex, 0, 2);
        var panelPlacement = (PanelPlacement)Math.Clamp(PanelPlacementBox.SelectedIndex, 0, 5);
        bool keepPanelOpen = KeepPanelOpenBox.IsChecked == true;
        bool displayChanged = _settings.PanelStyle != panelStyle
            || _settings.PanelPlacement != panelPlacement
            || _settings.KeepPanelOpen != keepPanelOpen;
        _settings.PanelStyle = panelStyle;
        _settings.PanelPlacement = panelPlacement;
        _settings.KeepPanelOpen = keepPanelOpen;
        _settings.Theme = (Fanito.Core.ThemeMode)Math.Max(0, ThemeBox.SelectedIndex);
        if (IntervalBox.SelectedItem is ComboBoxItem { Tag: string intervalTag } && int.TryParse(intervalTag, out int interval))
            _settings.RefreshIntervalMs = interval;
        _settings.Fahrenheit = UnitBox.SelectedIndex == 1;
        _settings.Tray = (TrayReading)Math.Max(0, TrayBox.SelectedIndex);
        _settings.HiddenBlocks = BlocksPanel.Children.OfType<CheckBox>()
            .Where(box => box.IsChecked != true)
            .Select(box => (string)box.Tag)
            .ToList();
        _settings.HandBack = (HandBack)Math.Clamp(HandBackBox.SelectedIndex, 0, 3);
        _settings.LinkFans = LinkBox.IsChecked == true;
        _settings.PauseWhenOmenHubRuns = OmenHubBox.IsChecked == true;
        ReadAlert("cpuTemp", _settings.CpuTemperature);
        ReadAlert("cpuLoad", _settings.CpuUsage);
        ReadAlert("memory", _settings.MemoryUsage);
        ReadAlert("disk", _settings.DiskUsage);
        _settings.AlertSound = SoundBox.IsChecked == true;
        _settings.AlertRepeat = RepeatBox.IsChecked == true;

        // A settings tick used to rebuild the theme resources and restart the timer on every keystroke.
        if (_settings.Theme != _appliedTheme)
        {
            _appliedTheme = _settings.Theme;
            ThemeManager.Apply(_settings.Theme);
        }

        if (_settings.RefreshIntervalMs != _appliedInterval)
        {
            _appliedInterval = _settings.RefreshIntervalMs;
            App.Current.Monitor.Restart(_settings.RefreshIntervalMs);
        }

        RequestSave();
        if (displayChanged)
            DisplaySettingsChanged?.Invoke();
    }

    /// <summary>Edits are debounced: dragging a curve fires dozens of changes a second.</summary>
    private void RequestSave()
    {
        _savePending = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Writes immediately and tells the user when it failed instead of silently dropping the edit.</summary>
    private void FlushSave()
    {
        if (!_savePending)
            return;

        _savePending = false;
        _saveTimer.Stop();
        if (_settings.Save(App.Current.SettingsPath))
        {
            _saveErrorShown = false;
            return;
        }

        if (!_saveErrorShown && IsVisible)
        {
            _saveErrorShown = true;
            MessageBox.Show(this, "设置没有保存成功，可能是磁盘空间不足或没有写入权限。详细信息见日志文件。", "Fanito", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnDone(object sender, RoutedEventArgs e)
    {
        Apply();
        FlushSave();
        Close();
    }

    // ---- alert rows ---------------------------------------------------------------------------------------

    private void BuildAlertRows()
    {
        AddAlertRow("cpuTemp", "CPU 温度", "°C");
        AddAlertRow("cpuLoad", "CPU 占用", "%");
        AddAlertRow("memory", "内存占用", "%");
        AddAlertRow("disk", "系统盘占用", "%");
    }

    private void AddAlertRow(string key, string title, string unit)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var box = new CheckBox { Content = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };
        var text = new TextBox { Padding = new Thickness(6, 4, 6, 4), VerticalContentAlignment = VerticalAlignment.Center };
        var unitBlock = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = ThemeManager.Get<Brush>("TextSecondary") };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(unitBlock, 2);
        grid.Children.Add(box);
        grid.Children.Add(text);
        grid.Children.Add(unitBlock);
        AlertRows.Children.Add(grid);

        _alertRows[key] = new AlertRowUi { Box = box, Text = text };
        box.Checked += OnDirty;
        box.Unchecked += OnDirty;
        text.TextChanged += OnDirty;
    }

    private void SetAlert(string key, AlertRule rule)
    {
        var row = _alertRows[key];
        row.Box.IsChecked = rule.Enabled;
        row.Text.Text = rule.Limit.ToString("0", CultureInfo.InvariantCulture);
    }

    private void ReadAlert(string key, AlertRule rule)
    {
        var row = _alertRows[key];
        rule.Enabled = row.Box.IsChecked == true;
        if (float.TryParse(row.Text.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float limit))
            rule.Limit = limit;
    }
}
