using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Fanito.Core;
using Fanito.Models;
using WinForms = System.Windows.Forms;

namespace Fanito.UI;

public partial class PanelWindow
{
    private PanelStyle? _displayStyle;
    private bool _displayMenuOpen;
    private bool _dragging;
    private System.Drawing.Point? _dragPosition;

    private void UpdateDetailDemand() => _app.Monitor.SetDetailDemand(
        IsVisible && _app.Settings.PanelStyle == PanelStyle.Detailed);

    private void ApplyDisplayStyle()
    {
        PanelStyle style = _app.Settings.PanelStyle;
        if (_displayStyle == style)
            return;
        _displayStyle = style;
        bool detailed = style == PanelStyle.Detailed, strip = style == PanelStyle.Strip;
        if (detailed)
            EnsureDetailedView();
        if (_detailedCreated)
            LayoutRoot.Visibility = detailed ? Visibility.Visible : Visibility.Collapsed;
        MinimalScroll.Visibility = detailed ? Visibility.Collapsed : Visibility.Visible;
        foreach (var control in new FrameworkElement[] { MinimalHeader, MinimalTemperatures, MinimalSystem, MinimalFans, MinimalFooter })
            control.Visibility = strip ? Visibility.Collapsed : Visibility.Visible;
        StripRow.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
        MinimalRoot.Padding = strip ? new Thickness(16, 11, 10, 11) : new Thickness(18, 14, 18, 14);
        UpdateDetailDemand();
    }

    public void ApplyDisplaySettings()
    {
        _dragPosition = null;
        ApplyDisplayStyle();
        Update(_app.Monitor.Latest);
        if (IsVisible)
            PositionNearCursor();
    }

    private double ActiveNaturalHeight(double width) => _app.Settings.PanelStyle == PanelStyle.Detailed
        ? NaturalHeight(width) : DesiredHeight(MinimalRoot, width);

    private void UpdateMinimal(Snapshot snapshot)
    {
        var s = snapshot.Sample;
        bool fahrenheit = _app.Settings.Fahrenheit;
        MinimalUnit.Text = fahrenheit ? "°F" : "°C";
        MinimalCpuTemp.Text = Format.Temp(s.CpuTemp, fahrenheit);
        MinimalGpuTemp.Text = Format.Temp(s.GpuTemp, fahrenheit);
        MinimalCpuLoad.Text = StripCpu.Text = Format.Pct(s.CpuLoad);
        MinimalMemory.Text = StripMemory.Text = Format.Pct(s.MemLoad);
        StripTemp.Text = Format.Temp(s.ChipTemp ?? s.CpuTemp ?? s.GpuTemp, fahrenheit);
        StripTemp.ToolTip = $"CPU {MinimalCpuTemp.Text} · GPU {MinimalGpuTemp.Text}";

        var speeds = new List<string>(snapshot.Fans.Count);
        string firstSpeed = "—";
        foreach (var fan in snapshot.Fans)
        {
            string number, unit;
            if (fan.Rpm is float rpm && float.IsFinite(rpm))
            { number = rpm.ToString("0", CultureInfo.InvariantCulture); unit = " rpm"; }
            else if (fan.Percent is float percent && float.IsFinite(percent))
            { number = percent.ToString("0", CultureInfo.InvariantCulture); unit = "%"; }
            else
                continue;
            if (speeds.Count == 0) firstSpeed = number + (unit == "%" ? "%" : "");
            speeds.Add(fan.Name + " " + number + unit);
        }
        MinimalFanValue.Text = speeds.Count == 0 ? "由固件管理" : string.Join(" · ", speeds);
        MinimalFanValue.ToolTip = MinimalFanValue.Text;
        StripFan.Text = firstSpeed;
        StripFan.ToolTip = MinimalFanValue.Text;
        MinimalMode.Text = ModeLabel(_app.Fans.Mode) + "模式";
        MinimalPin.Content = _app.Settings.KeepPanelOpen ? "已固定" : "固定";

        var notes = new List<string>(3);
        if (_app.IsDemo) notes.Add("演示数据");
        if (snapshot.Initializing) notes.Add("正在初始化传感器…");
        else if (_app.NoElevate) notes.Add("普通权限：部分温度不可用");
        if (!string.IsNullOrWhiteSpace(snapshot.FanNote)) notes.Add(snapshot.FanNote!);
        else if (!_app.IsDemo && !snapshot.HasControllableFan) notes.Add("风扇由固件管理");
        if (_app.Fans.ProtectionActive) notes.Add("保护模式：已请求全速散热");
        MinimalNote.Text = string.Join(" · ", notes);
        MinimalNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Preserve every failure and protection message in the small views as well as the full panel.
        MinimalError.Text = string.Join(" · ", new[] { snapshot.SensorError, snapshot.FanError }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
        MinimalError.Visibility = MinimalError.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ModeLabel(FanMode mode) => mode switch
    { FanMode.Auto => "自动", FanMode.Quiet => "安静", FanMode.Balanced => "均衡", FanMode.Strong => "强冷", _ => "手动" };

    private void OnHideClick(object sender, RoutedEventArgs e) => HidePanel();
    private void OnDetailedClick(object sender, RoutedEventArgs e) => SetDisplayStyle(PanelStyle.Detailed);
    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _app.Settings.KeepPanelOpen = !_app.Settings.KeepPanelOpen;
        SaveDisplaySettings();
        Update(_app.Monitor.Latest);
    }

    private void SetDisplayStyle(PanelStyle style)
    {
        _app.Settings.PanelStyle = style;
        ApplyDisplaySettings();
        SaveDisplaySettings();
    }

    private void SaveDisplaySettings()
    {
        if (!_app.Settings.Save(_app.SettingsPath))
            _app.Tray.Notify("设置未保存", "无法保存显示设置，请检查数据目录权限。", true);
    }

    private void OnDisplayMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        var styles = new MenuItem { Header = "展示样式" };
        foreach (var (style, label) in new[] { (PanelStyle.Compact, "精简"), (PanelStyle.Detailed, "详细"), (PanelStyle.Strip, "横条") })
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = _app.Settings.PanelStyle == style };
            item.Click += (_, _) => SetDisplayStyle(style);
            styles.Items.Add(item);
        }
        menu.Items.Add(styles);
        var modes = new MenuItem { Header = "风扇模式", IsEnabled = _app.Monitor.Latest.HasControllableFan };
        foreach (FanMode mode in Enum.GetValues<FanMode>())
        {
            var item = new MenuItem { Header = ModeLabel(mode), IsCheckable = true, IsChecked = _app.Fans.Mode == mode };
            item.Click += (_, _) =>
            {
                _app.Fans.SetMode(mode);
                if (mode == FanMode.Manual) SetDisplayStyle(PanelStyle.Detailed);
            };
            modes.Items.Add(item);
        }
        menu.Items.Add(modes);
        var pin = new MenuItem { Header = "保持显示", IsCheckable = true, IsChecked = _app.Settings.KeepPanelOpen };
        pin.Click += (_, _) => OnPinClick(sender, e);
        menu.Items.Add(pin);
        var copy = new MenuItem { Header = "复制当前读数" };
        copy.Click += (_, _) => CopyReadings();
        menu.Items.Add(copy);
        menu.Items.Add(new Separator());
        var settings = new MenuItem { Header = "设置…" };
        settings.Click += (_, _) => _app.ShowSettings();
        menu.Items.Add(settings);
        var hide = new MenuItem { Header = "隐藏    Esc" };
        hide.Click += (_, _) => HidePanel();
        menu.Items.Add(hide);
        _displayMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _displayMenuOpen = false;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsVisible && !IsActive && !_app.Settings.KeepPanelOpen)
                    HidePanel();
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        menu.IsOpen = true;
    }

    private void CopyReadings()
    {
        UpdateMinimal(_app.Monitor.Latest);
        string unit = _app.Settings.Fahrenheit ? "F" : "C";
        string text = $"Fanito{(_app.IsDemo ? " · 演示数据" : "")}\nCPU {MinimalCpuTemp.Text}{unit} · {MinimalCpuLoad.Text}\nGPU {MinimalGpuTemp.Text}{unit}\n内存 {MinimalMemory.Text}\n风扇 {MinimalFanValue.Text}";
        if (MinimalNote.Text.Length > 0) text += "\n" + MinimalNote.Text;
        if (MinimalError.Text.Length > 0) text += "\n" + MinimalError.Text;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException)
        { _app.Tray.Notify("暂时无法复制", "剪贴板正在被其它应用使用，请稍后再试。", false); }
    }

    private System.Drawing.Point PlacementAnchor()
    {
        var settings = _app.Settings;
        if (_dragPosition is { } drag)
            return drag;
        if (settings.PanelPlacement == PanelPlacement.Remember && settings.PanelX is double x && settings.PanelY is double y)
            return new System.Drawing.Point((int)Math.Clamp(x, int.MinValue, int.MaxValue), (int)Math.Clamp(y, int.MinValue, int.MaxValue));
        return _anchor ?? WinForms.Cursor.Position;
    }

    private void PlaceWithinWorkArea(System.Drawing.Point anchor, double scale, double left, double top, double right, double bottom)
    {
        var settings = _app.Settings;
        bool saved = settings.PanelPlacement == PanelPlacement.Remember && settings.PanelX.HasValue && settings.PanelY.HasValue;
        double x = anchor.X / scale - Width + 24, y = bottom - Height - 8;
        if (_dragPosition.HasValue || saved)
        { x = anchor.X / scale; y = anchor.Y / scale; }
        else
        {
            if (settings.PanelPlacement is PanelPlacement.TopLeft or PanelPlacement.BottomLeft) x = left + 8;
            if (settings.PanelPlacement is PanelPlacement.TopRight or PanelPlacement.BottomRight) x = right - Width - 8;
            if (settings.PanelPlacement is PanelPlacement.TopLeft or PanelPlacement.TopRight) y = top + 8;
        }
        Left = Math.Clamp(x, left + 8, Math.Max(left + 8, right - Width - 8));
        Top = Math.Clamp(y, top + 8, Math.Max(top + 8, bottom - Height - 8));
        // WPF's virtual-desktop DIPs depend on the current monitor. Place the HWND in physical
        // pixels too, so monitors with a different scale or a negative origin stay aligned.
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Native.SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(Left * scale), (int)Math.Round(Top * scale),
                (int)Math.Ceiling(Width * scale), (int)Math.Ceiling(Height * scale), 0x0014);
    }

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsButtonSource(e.OriginalSource as DependencyObject))
            return;
        _dragging = true;
        try { DragMove(); }
        finally { _dragging = false; }
        // PointToScreen includes the destination monitor's DPI and virtual-desktop origin.
        Point position = PointToScreen(new Point(0, 0));
        _dragPosition = new System.Drawing.Point((int)Math.Round(position.X), (int)Math.Round(position.Y));
        _app.Settings.PanelPlacement = PanelPlacement.Remember;
        _app.Settings.PanelX = _dragPosition.Value.X;
        _app.Settings.PanelY = _dragPosition.Value.Y;
        PositionNearCursor();
        SaveDisplaySettings();
        e.Handled = true;
    }

    private static bool IsButtonSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    /// <summary>Demo-only screenshot hook. Real warning and demo labels remain visible.</summary>
    public void RenderStyleToPng(string path, PanelStyle style, Snapshot? snapshot = null)
    {
        _app.Settings.PanelStyle = style;
        ApplyDisplayStyle();
        Update(snapshot ?? _app.Monitor.Latest);
        Width = style == PanelStyle.Strip ? 440 : style == PanelStyle.Compact ? 320 : NarrowWidth;
        SurfaceRoot.UpdateLayout();
        SurfaceRoot.Measure(new Size(Width, double.PositiveInfinity));
        double height = Math.Ceiling(SurfaceRoot.DesiredSize.Height);
        SurfaceRoot.Arrange(new Rect(0, 0, Width, height));
        UiCapture.Save(SurfaceRoot, path, cornerRadius: 12);
        if (style != PanelStyle.Detailed && _detailedCreated && (Chart.IsVisible || TopAppsSection.IsVisible))
            throw new InvalidOperationException("A minimal view exposed the detailed visual tree.");
        App.Log($"render {System.IO.Path.GetFileName(path)}: {Width:0}×{height:0} DIP ({style})");
    }
}
