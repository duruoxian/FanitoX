using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Fanito.Core;
using Fanito.Models;
using Fanito.UI.Controls;
using WinForms = System.Windows.Forms;

namespace Fanito.UI;

/// <summary>The popover that opens under the tray icon: fan modes, temperature history, system blocks, top apps.</summary>
public partial class PanelWindow : Window
{
    private sealed class FanRow
    {
        public TextBlock Value = null!;
        public TextBlock Stats = null!;
        public TextBlock ManualLabel = null!;
        public FanBar Bar = new();
        public Slider Slider = null!;
        public Grid ManualPanel = null!;
        public FrameworkElement Root = null!;
    }

    private sealed record LegendItem(string Key, FrameworkElement Root);

    private readonly App _app;
    private readonly List<FanRow> _rows = new();
    private readonly List<LegendItem> _legend = new();
    private IReadOnlyList<Sample> _window = Array.Empty<Sample>();
    private FanInfo[] _rowFans = Array.Empty<FanInfo>();
    private TimeSpan _range = TimeSpan.FromMinutes(30);
    private DateTime _hiddenAt = DateTime.MinValue;
    private double _fitHeight;
    private bool _syncing;
    private bool _initialized;
    private bool _topExpanded;

    public PanelWindow()
    {
        InitializeComponent();
        _app = App.Current;
        HeaderGlyph.Fill = Res<Brush>("TextPrimary");

        CardCpu.Title = "CPU";
        CardCpu.SeriesBrush = Res<Brush>("SeriesCpu");
        CardMem.Title = "内存";
        CardMem.SeriesBrush = Res<Brush>("SeriesBattery");
        CardGpu.Title = "GPU";
        CardGpu.SeriesBrush = Res<Brush>("SeriesGpu");
        CardNet.Title = "网络";
        CardNet.SeriesBrush = Res<Brush>("SeriesFan");
        CardDisk.Title = "存储";
        CardDisk.SeriesBrush = Res<Brush>("SeriesSsd");
        CardPower.Title = "电源";
        CardPower.SeriesBrush = Res<Brush>("SeriesGpu");

        BuildLegend();
        HoverInfo.Text = "悬停曲线查看当时的读数";
        _initialized = true;

        _app.Fans.ModeChanged += mode => Dispatcher.InvokeAsync(() => SyncMode(mode));
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    private static T Res<T>(string key) => ThemeManager.Get<T>(key);

    private void OnThemeChanged()
    {
        HeaderGlyph.Fill = Res<Brush>("TextPrimary");
        BuildLegend();
        if (IsVisible)
            Update(_app.Monitor.Latest);
    }

    private void BuildLegend()
    {
        Legend.Children.Clear();
        _legend.Clear();
        AddLegendItem("cpu", "CPU", "SeriesCpu");
        AddLegendItem("gpu", "GPU", "SeriesGpu");
        AddLegendItem("ssd", "SSD", "SeriesSsd");
        AddLegendItem("battery", "电池", "SeriesBattery");
    }

    private void AddLegendItem(string key, string label, string brushKey)
    {
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Res<Brush>(brushKey), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        var text = new TextBlock { Text = label, Foreground = Res<Brush>("TextSecondary"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0) };
        item.Children.Add(dot);
        item.Children.Add(text);
        Legend.Children.Add(item);
        _legend.Add(new LegendItem(key, item));
    }

    // ---- showing and hiding -------------------------------------------------------------------------------

    public void Toggle()
    {
        // The click that dismisses an open panel also arrives here a moment later; don't reopen it.
        if (DateTime.Now - _hiddenAt < TimeSpan.FromMilliseconds(400))
            return;
        if (IsVisible)
            HidePanel();
        else
            ShowNearTray();
    }

    public void ShowNearTray()
    {
        Update(_app.Monitor.Latest);
        PositionNearCursor();
        if (!IsVisible)
            Show();
        Activate();
    }

    public void HidePanel()
    {
        if (!IsVisible)
            return;
        Hide();
        _hiddenAt = DateTime.Now;
    }

    private void OnDeactivated(object sender, EventArgs e) => HidePanel();

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Normal)
            WindowState = WindowState.Normal;
    }

    private void OnSourceInitialized(object sender, EventArgs e) => PositionNearCursor();

    /// <summary>Size to the content (capped at the work area) and sit against the taskbar next to the cursor.</summary>
    private void PositionNearCursor()
    {
        var cursor = WinForms.Cursor.Position;
        var work = WinForms.Screen.FromPoint(cursor).WorkingArea;
        double scale = Native.DpiScaleAt(cursor.X, cursor.Y);
        double workLeft = work.Left / scale, workTop = work.Top / scale;
        double workRight = work.Right / scale, workBottom = work.Bottom / scale;

        double maxHeight = Math.Max(120, workBottom - workTop - 16);
        ContentRoot.Measure(new Size(Width, maxHeight));
        Height = _fitHeight = Math.Min(maxHeight, Math.Ceiling(ContentRoot.DesiredSize.Height));

        double left = Math.Clamp(cursor.X / scale - Width + 24, workLeft + 8, Math.Max(workLeft + 8, workRight - Width - 8));
        Left = left;
        Top = Math.Max(workTop + 8, workBottom - Height - 8);
    }

    // ---- event handlers -----------------------------------------------------------------------------------

    private void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _syncing || sender is not RadioButton { Tag: string tag })
            return;
        if (Enum.TryParse<FanMode>(tag, out var mode) && mode != _app.Fans.Mode)
            _app.Fans.SetMode(mode);
    }

    private void SyncMode(FanMode mode)
    {
        _syncing = true;
        ModeAuto.IsChecked = mode == FanMode.Auto;
        ModeQuiet.IsChecked = mode == FanMode.Quiet;
        ModeBalanced.IsChecked = mode == FanMode.Balanced;
        ModeStrong.IsChecked = mode == FanMode.Strong;
        ModeManual.IsChecked = mode == FanMode.Manual;
        _syncing = false;
    }

    private void OnRangeChecked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || sender is not RadioButton { Tag: string tag })
            return;
        _range = TimeSpan.FromMinutes(double.Parse(tag, CultureInfo.InvariantCulture));
        Chart.HoverIndex = -1;
        Update(_app.Monitor.Latest);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => _app.ShowSettings();

    private void OnQuitClick(object sender, RoutedEventArgs e) => _app.ExitApp();

    private void OnChartMouseMove(object sender, MouseEventArgs e)
    {
        int index = Chart.IndexAt(e.GetPosition(Chart).X);
        if (index < 0 || index >= _window.Count)
        {
            Chart.HoverIndex = -1;
            return;
        }

        Chart.HoverIndex = index;
        var sample = _window[index];
        bool f = _app.Settings.Fahrenheit;
        var parts = new List<string> { sample.Time.ToString("HH:mm:ss") };
        if (sample.CpuTemp is float cpu)
            parts.Add("CPU " + Format.Temp(cpu, f));
        if (sample.GpuTemp is float gpu)
            parts.Add("GPU " + Format.Temp(gpu, f));
        if (sample.SsdTemp is float ssd)
            parts.Add("SSD " + Format.Temp(ssd, f));
        if (sample.BatteryTemp is float battery)
            parts.Add("电池 " + Format.Temp(battery, f));
        var speeds = sample.FanValues.Where(v => !float.IsNaN(v)).Select(v => $"{v:0}").ToList();
        if (speeds.Count > 0)
            parts.Add("风扇 " + string.Join(" / ", speeds) + " rpm");
        HoverInfo.Text = string.Join("   ", parts);
    }

    private void OnChartMouseLeave(object sender, MouseEventArgs e)
    {
        Chart.HoverIndex = -1;
        HoverInfo.Text = "悬停曲线查看当时的读数";
    }

    // ---- offscreen capture -------------------------------------------------------------------------------

    /// <summary>Lays the panel out at its full height, without the demo note, and renders it to a PNG.</summary>
    public void RenderToPng(string path)
    {
        Update(_app.Monitor.Latest);
        // The demo banner is true but noisy in a screenshot; the README caption says the data is demo data.
        HeaderNote.Visibility = Visibility.Collapsed;
        ErrorNote.Visibility = Visibility.Collapsed;
        ContentRoot.Measure(new Size(Width, 4000));
        ContentRoot.Arrange(new Rect(0, 0, Width, Math.Ceiling(ContentRoot.DesiredSize.Height)));
        ContentRoot.UpdateLayout();
        UiCapture.Save(ContentRoot, path, cornerRadius: 12);
    }

    // ---- refreshing ---------------------------------------------------------------------------------------

    public void Update(Snapshot snapshot)
    {
        var s = snapshot.Sample;
        var settings = _app.Settings;
        bool f = settings.Fahrenheit;

        bool controllable = snapshot.HasControllableFan;
        ModeBar.IsEnabled = controllable;
        ModeBar.Opacity = controllable ? 1.0 : 0.45;
        HeaderNote.Text = _app.IsDemo
            ? "演示数据，不是这台电脑的真实读数"
            : _app.NoElevate
                ? "普通权限运行：没有 CPU 温度和功耗"
                : snapshot.FanNote ?? (controllable ? "" : "风扇由固件管理，只能监控");
        HeaderNote.Visibility = HeaderNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // At normal rights the header note already says why; the red box is for real failures.
        bool showError = snapshot.SensorError is not null && !_app.NoElevate;
        ErrorNote.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
        if (showError)
            ErrorNoteText.Text = snapshot.SensorError!;
        SyncMode(_app.Fans.Mode);

        bool cpuOk = s.CpuTemp.HasValue, gpuOk = s.GpuTemp.HasValue;
        ChipTitle.Text = cpuOk && gpuOk ? "CPU · GPU" : cpuOk ? "CPU" : gpuOk ? "GPU" : "芯片";
        TempValue.Text = Format.Temp(s.ChipTemp, f);

        _window = _app.Monitor.History.GetWindow(_range, s.Time);
        float peak = float.MinValue;
        foreach (var x in _window)
        {
            if (x.ChipTemp is float c && c > peak)
                peak = c;
        }

        TempMax.Text = peak > float.MinValue ? $"最高 {Format.Temp(peak, f)}" : "最高 —";

        var series = new List<ChartSeries>(4);
        AddSeries(series, "cpu", "CPU", cpuOk, x => x.CpuTemp, "SeriesCpu", f);
        AddSeries(series, "gpu", "GPU", gpuOk, x => x.GpuTemp, "SeriesGpu", f);
        AddSeries(series, "ssd", "SSD", s.SsdTemp.HasValue, x => x.SsdTemp, "SeriesSsd", f);
        AddSeries(series, "battery", "电池", s.BatteryTemp.HasValue, x => x.BatteryTemp, "SeriesBattery", f);
        Chart.MinY = f ? 86 : 30;
        Chart.MaxY = f ? 212 : 100;
        Chart.Series = series;

        UpdateFans(snapshot);
        UpdateCards(snapshot);
        UpdateTopApps(snapshot);

        // Grow or shrink with the content (e.g. when fans appear) without moving on every tick.
        if (IsVisible && Math.Abs(ContentRoot.DesiredSize.Height - _fitHeight) > 8)
            PositionNearCursor();
    }

    private void AddSeries(List<ChartSeries> series, string key, string label, bool has, Func<Sample, float?> getter, string brushKey, bool fahrenheit)
    {
        var item = _legend.FirstOrDefault(l => l.Key == key);
        if (item is not null)
            item.Root.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (!has)
            return;
        series.Add(new ChartSeries(label, Res<Brush>(brushKey), _window.Select(x => getter(x) is float v ? (double?)Format.ToDisplayTemp(v, fahrenheit) : null).ToList()));
    }

    private void UpdateFans(Snapshot snapshot)
    {
        var rpmFans = snapshot.Fans.Select((fan, index) => (Fan: fan, Index: index)).Where(x => x.Fan.Rpm.HasValue).ToList();
        FanChartSection.Visibility = rpmFans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rpmFans.Count > 0)
        {
            float maxRpm = 1500f;
            foreach (var x in rpmFans)
                maxRpm = Math.Max(maxRpm, x.Fan.Rpm!.Value);
            FanChart.MaxY = Math.Ceiling(maxRpm / 500f) * 500f;
            FanChart.Series = rpmFans.Select((x, k) => new ChartSeries(
                x.Fan.Name,
                Res<Brush>(k == 0 ? "SeriesFan" : k == 1 ? "SeriesBattery" : "SeriesCpu"),
                _window.Select(sample => x.Index < sample.FanValues.Length && !float.IsNaN(sample.FanValues[x.Index]) ? (double?)sample.FanValues[x.Index] : null).ToList())).ToList();
        }

        EnsureFanRows(snapshot.Fans);
        var targets = _app.Fans.Targets();
        bool manual = _app.Fans.Mode == FanMode.Manual;
        for (int i = 0; i < _rows.Count; i++)
        {
            var fan = snapshot.Fans[i];
            var row = _rows[i];
            row.Value.Text = fan.Rpm is float rpm ? $"{rpm:0} rpm" : fan.Percent is float percent ? $"{percent:0}%" : "—";
            row.Stats.Text = fan.Rpm.HasValue
                ? $"{fan.MinRpm:0} – {fan.MaxRpm:0} rpm"
                : fan.Controllable ? "可调速" : "固件控制";
            row.Bar.ScaleMax = fan.MaxRpm is float max && max > 2500 ? max : 2500f;
            row.Bar.Rpm = fan.Rpm;
            row.Bar.Percent = fan.Percent;
            row.Bar.TargetPercent = fan.Controllable && targets.TryGetValue(fan.Id, out float target) ? target : null;

            bool showManual = manual && fan.Controllable;
            row.ManualPanel.Visibility = showManual ? Visibility.Visible : Visibility.Collapsed;
            if (showManual && !row.Slider.IsMouseCaptureWithin)
            {
                _syncing = true;
                row.Slider.Value = Math.Round(_app.Settings.ManualSpeeds.GetValueOrDefault(fan.Id, 50));
                row.ManualLabel.Text = $"{row.Slider.Value:0}%";
                _syncing = false;
            }
        }
    }

    private void EnsureFanRows(IReadOnlyList<FanInfo> fans)
    {
        bool same = fans.Count == _rowFans.Length && fans.Select(f => f.Id).SequenceEqual(_rowFans.Select(f => f.Id));
        if (!same)
        {
            FansHost.Children.Clear();
            _rows.Clear();
            _rowFans = fans.ToArray();
            foreach (var fan in fans)
            {
                var row = BuildFanRow(fan);
                _rows.Add(row);
                FansHost.Children.Add(row.Root);
            }
        }

        FansSection.Visibility = fans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FanRow BuildFanRow(FanInfo fan)
    {
        // Same vertical rhythm as the system cards, so the two rows line up.
        var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(0, 0, 8, 0) };
        var grid = new Grid();
        card.Child = grid;
        for (int i = 0; i < 5; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var name = new TextBlock { Text = fan.Name, FontSize = 12, Foreground = Res<Brush>("TextSecondary") };
        var value = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(value, 1);
        var stats = new TextBlock { FontSize = 12, Foreground = Res<Brush>("TextSecondary"), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(stats, 2);
        var bar = new FanBar { Height = 8, Margin = new Thickness(0, 6, 0, 3) };
        Grid.SetRow(bar, 3);

        var manual = new Grid { Margin = new Thickness(0, 4, 0, -3) };
        manual.ColumnDefinitions.Add(new ColumnDefinition());
        manual.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        var slider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        manual.Children.Add(slider);
        manual.Children.Add(label);
        Grid.SetRow(manual, 4);

        grid.Children.Add(name);
        grid.Children.Add(value);
        grid.Children.Add(stats);
        grid.Children.Add(bar);
        grid.Children.Add(manual);

        slider.ValueChanged += (_, _) =>
        {
            if (_syncing)
                return;
            label.Text = $"{slider.Value:0}%";
            _app.Fans.SetManual(fan.Id, (float)slider.Value);
        };

        return new FanRow { Value = value, Stats = stats, ManualLabel = label, Bar = bar, Slider = slider, ManualPanel = manual, Root = card };
    }

    private Visibility BlockVisibility(string key) => _app.Settings.HiddenBlocks.Contains(key) ? Visibility.Collapsed : Visibility.Visible;

    private void UpdateCards(Snapshot snapshot)
    {
        var s = snapshot.Sample;
        bool f = _app.Settings.Fahrenheit;

        CardCpu.Visibility = BlockVisibility("cpu");
        CardMem.Visibility = BlockVisibility("memory");
        CardGpu.Visibility = BlockVisibility("gpu");
        CardNet.Visibility = BlockVisibility("network");
        CardDisk.Visibility = BlockVisibility("storage");
        CardPower.Visibility = BlockVisibility("power");

        CardCpu.Sub = Format.Pct(s.CpuLoad);
        CardCpu.Value = s.CpuClockMhz is float clock ? $"{clock / 1000:0.0#} GHz" : "—";
        CardCpu.SetSeries(x => x.CpuLoad, _window);

        CardMem.Sub = s.MemUsedGb is double used ? $"{Format.Gb(used)} GB" : "—";
        CardMem.Value = $"{Format.Pct(s.MemLoad)} · {Format.Gb(snapshot.MemTotalGb)} GB";
        CardMem.SetSeries(x => x.MemLoad, _window);

        // Hybrid-graphics laptops park the discrete GPU when idle; it then vanishes from the sensor list.
        bool gpuMissing = !s.GpuLoad.HasValue && !s.GpuTemp.HasValue;
        CardGpu.Sub = gpuMissing ? "休眠" : Format.Temp(s.GpuTemp, f);
        CardGpu.Value = gpuMissing ? "独显休眠中，无读数" : $"{Format.Pct(s.GpuLoad)} · {Format.Watts(s.GpuPowerW)}";
        CardGpu.SetSeries(x => x.GpuLoad, _window);

        CardNet.Sub = $"↓ {Format.RateCompact(s.NetDownBps)}";
        CardNet.Value = $"↑ {Format.RateCompact(s.NetUpBps)}";
        CardNet.SetSeries(x => x.NetDownBps is double down ? (float)down : null, _window);

        double diskUsed = snapshot.DiskTotalGb - snapshot.DiskFreeGb;
        CardDisk.Sub = snapshot.DiskTotalGb > 0 ? $"已用 {Format.Gb(diskUsed)} GB" : "—";
        CardDisk.Value = snapshot.DiskTotalGb > 0 ? $"{Format.Pct(s.DiskUsedPercent)} · {Format.Gb(snapshot.DiskTotalGb)} GB" : "";
        CardDisk.SetSeries(x => x.DiskWriteBps is double write ? (float)write : x.DiskUsedPercent, _window);

        CardPower.Sub = !s.OnAc && s.BatteryPowerW is float draw
            ? $"放电 {draw:0} W"
            : s.BatteryCharging && s.BatteryPowerW is float charge
                ? $"充电 {charge:0} W"
                : s.OnAc && s.TotalPowerW is float total ? $"{total:0} W" : "—";
        CardPower.Value = s.BatteryLevel is not int level ? ""
            : s.OnAc ? (s.BatteryCharging ? $"充电中 {level}%" : $"电池 {level}%")
            : $"电池供电 {level}%";
        CardPower.SetSeries(x => x.OnAc ? x.TotalPowerW : x.BatteryPowerW, _window);
    }

    private void UpdateTopApps(Snapshot snapshot)
    {
        bool any = snapshot.TopProcesses.Count > 0;
        TopAppsSection.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any)
            return;
        int shown = _topExpanded ? snapshot.TopProcesses.Count : Math.Min(3, snapshot.TopProcesses.Count);
        TopAppsToggle.Content = _topExpanded ? "收起" : $"展开 {snapshot.TopProcesses.Count - 3}";
        TopAppsToggle.Visibility = snapshot.TopProcesses.Count > 3 ? Visibility.Visible : Visibility.Collapsed;
        TopAppsHost.Children.Clear();
        for (int i = 0; i < shown; i++)
            TopAppsHost.Children.Add(BuildProcRow(snapshot.TopProcesses[i]));
    }

    private void OnTopAppsToggle(object sender, RoutedEventArgs e)
    {
        _topExpanded = !_topExpanded;
        UpdateTopApps(_app.Monitor.Latest);
        if (IsVisible)
            PositionNearCursor();
    }

    private static FrameworkElement BuildProcRow(ProcInfo process)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

        var name = new TextBlock { Text = process.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

        // Two star columns sized by the percentage: the fill Border in the first one becomes the bar.
        var track = new Border { Height = 8, Background = Res<Brush>("TrackBg"), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var fillHost = new Grid();
        fillHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(process.Percent, 0.2), GridUnitType.Star) });
        fillHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - process.Percent, 0.2), GridUnitType.Star) });
        fillHost.Children.Add(new Border { Background = Res<Brush>("Accent"), CornerRadius = new CornerRadius(4) });
        track.Child = fillHost;

        var percent = new TextBlock { Text = $"{process.Percent:0.0}%", Foreground = Res<Brush>("TextSecondary"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        Grid.SetColumn(track, 1);
        Grid.SetColumn(percent, 2);
        grid.Children.Add(name);
        grid.Children.Add(track);
        grid.Children.Add(percent);
        return grid;
    }
}
