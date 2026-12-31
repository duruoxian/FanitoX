using Avalonia.Controls;
using Avalonia;
using Fanito.Core;

namespace Fanito.UI.Panel;

/// <summary>Current readings only: no history query, chart series or process rows.</summary>
public partial class MinimalPanelView : UserControl
{
    public event Action? SettingsRequested;
    public event Action? DetailedRequested;
    public event Action? HideRequested;
    public event Action? PinRequested;
    public event Action<PanelStyle>? StyleRequested;
    public event Action? MenuClosed;
    public bool IsMenuOpen => ContextMenu?.IsOpen == true;
    private string _readings = "";
    private readonly MenuItem _pinMenuItem;

    public MinimalPanelView()
    {
        InitializeComponent();
        SettingsButton.Click += (_, _) => SettingsRequested?.Invoke();
        ExpandButton.Click += (_, _) => DetailedRequested?.Invoke();
        HideButton.Click += (_, _) => HideRequested?.Invoke();
        PinButton.Click += (_, _) => PinRequested?.Invoke();
        var menu = new ContextMenu();
        MenuItem Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        _pinMenuItem = Add("固定面板", () => PinRequested?.Invoke());
        Add("精简面板", () => StyleRequested?.Invoke(PanelStyle.Compact));
        Add("横条面板", () => StyleRequested?.Invoke(PanelStyle.Strip));
        Add("详细面板", () => DetailedRequested?.Invoke());
        Add("复制当前读数", () => _ = CopyReadings());
        Add("设置", () => SettingsRequested?.Invoke());
        Add("隐藏 (Esc)", () => HideRequested?.Invoke());
        menu.Closed += (_, _) => MenuClosed?.Invoke();
        ContextMenu = menu;
        MenuButton.Click += (_, _) => menu.Open(MenuButton);
        CopyButton.Click += async (_, _) =>
        {
            await CopyReadings();
        };
    }

    public void Update(Snapshot snapshot, AppSettings settings, FanMode mode, bool demo, string? error)
    {
        bool strip = settings.PanelStyle == PanelStyle.Strip;
        // Keep wrapped errors at a readable natural width. A smaller window scrolls the
        // whole surface horizontally, including header/footer buttons and the strip menu.
        Surface.Width = strip ? 420 : 320;
        Header.IsVisible = Footer.IsVisible = !strip;
        Surface.Padding = strip ? new Thickness(14, 8) : new Thickness(16, 12);
        CompactReadings.IsVisible = !strip;
        StripReadings.IsVisible = strip;
        FanReadings.IsVisible = !strip;
        var sample = snapshot.Sample;
        CpuTemperature.Text = PanelFormat.Temp(Finite(sample.CpuTemp), settings.Fahrenheit);
        GpuTemperature.Text = PanelFormat.Temp(Finite(sample.GpuTemp), settings.Fahrenheit);
        CpuUsage.Text = "CPU  " + PanelFormat.Pct(sample.CpuLoad);
        MemoryUsage.Text = "内存  " + PanelFormat.Pct(sample.MemLoad);
        StripTemperature.Text = PanelFormat.Temp(Finite(sample.ChipTemp), settings.Fahrenheit);
        StripCpu.Text = PanelFormat.Pct(sample.CpuLoad);
        StripMemory.Text = PanelFormat.Pct(sample.MemLoad);
        FanState? fan = snapshot.Fans.FirstOrDefault(f => Finite(f.Rpm) is not null) ?? snapshot.Fans.FirstOrDefault();
        bool rpm = Finite(fan?.Rpm) is not null;
        StripFanLabel.Text = rpm ? "风扇 rpm" : "风扇 %";
        StripFan.Text = rpm ? $"{fan!.Rpm:0}" : Finite(fan?.Percent) is float percent ? $"{percent:0}" : "—";
        FanReadings.Text = snapshot.Fans.Count == 0 ? "风扇  —" : string.Join("  ·  ", snapshot.Fans.Select(f =>
            f.Name + " " + (Finite(f.Rpm) is float r ? $"{r:0} rpm" : PanelFormat.Pct(f.Percent))));
        Status.Text = demo ? "演示数据 · 非本机读数" : snapshot.FanNote ?? (snapshot.HasControllableFan ? "" : "风扇由固件管理 · 只读监控");
        Status.IsVisible = !string.IsNullOrEmpty(Status.Text);
        WarningText.Text = string.Join(" · ", new[] { error, snapshot.SensorError }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct());
        Warning.IsVisible = !string.IsNullOrEmpty(WarningText.Text);
        HeaderAlert.IsVisible = Warning.IsVisible;
        ToolTip.SetTip(HeaderAlert, WarningText.Text);
        PinButton.Content = settings.KeepPanelOpen ? "已固定" : "固定";
        _pinMenuItem.Header = settings.KeepPanelOpen ? "取消固定" : "固定面板";
        ToolTip.SetTip(MenuButton, settings.KeepPanelOpen ? "面板已固定 · 菜单" : "面板菜单");
        ModeText.Text = mode switch { FanMode.Quiet => "安静", FanMode.Balanced => "均衡", FanMode.Strong => "强冷", FanMode.Manual => "手动", _ => "自动" };
        _readings = $"{sample.Time:yyyy-MM-dd HH:mm:ss}  CPU {CpuTemperature.Text} / {PanelFormat.Pct(sample.CpuLoad)}  GPU {GpuTemperature.Text}  内存 {PanelFormat.Pct(sample.MemLoad)}  {FanReadings.Text}";
        if (demo) _readings = "[演示数据] " + _readings;
        if (!string.IsNullOrEmpty(WarningText.Text)) _readings += "  " + WarningText.Text;
    }

    private static float? Finite(float? value) => value is float v && float.IsFinite(v) ? v : null;

    private async Task CopyReadings()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(_readings);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or IOException)
        {
            WarningText.Text = "无法访问剪贴板：" + e.Message;
            Warning.IsVisible = HeaderAlert.IsVisible = true;
            ToolTip.SetTip(HeaderAlert, WarningText.Text);
        }
    }
}
