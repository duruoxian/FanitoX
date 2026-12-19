using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Fanito.Core;
using Fanito.Models;
using DColor = System.Drawing.Color;
using DFont = System.Drawing.Font;
using DGraphics = System.Drawing.Graphics;
using DGraphicsUnit = System.Drawing.GraphicsUnit;
using DIcon = System.Drawing.Icon;
using DBitmap = System.Drawing.Bitmap;
using DBrush = System.Drawing.SolidBrush;
using DFontStyle = System.Drawing.FontStyle;
using DFormatFlags = System.Drawing.StringFormatFlags;
using DOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode;
using DPixelFormat = System.Drawing.Imaging.PixelFormat;
using DRectangleF = System.Drawing.RectangleF;
using DGraphicsPath = System.Drawing.Drawing2D.GraphicsPath;
using DInterpolationMode = System.Drawing.Drawing2D.InterpolationMode;
using DRectangle = System.Drawing.Rectangle;
using DSizeF = System.Drawing.SizeF;
using DSmoothMode = System.Drawing.Drawing2D.SmoothingMode;
using DStringAlignment = System.Drawing.StringAlignment;
using DStringFormat = System.Drawing.StringFormat;
using DTextHint = System.Drawing.Text.TextRenderingHint;
using WinForms = System.Windows.Forms;

namespace Fanito.UI;

/// <summary>Notification-area icon whose bitmap is the current reading, plus the right-click menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly WinForms.NotifyIcon _icon;
    private readonly ContextMenu _menu;
    private readonly MenuItem _autoStartItem;
    private readonly int _sizePx;
    private DIcon? _current;
    private string? _lastText;
    private bool _lastDark;

    public TrayIcon(App app)
    {
        _app = app;
        _sizePx = Math.Max(16, (int)Math.Round(16 * Native.DpiScaleAt(0, 0)));
        _current = Render(null, ThemeManager.IsTaskbarDark());
        _icon = new WinForms.NotifyIcon { Text = "Fanito", Icon = _current, Visible = true };
        _icon.Click += (_, _) => app.Panel.Toggle();
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Right)
                OpenMenu();
        };

        _menu = new ContextMenu { StaysOpen = false };
        AddMenuItem("打开面板", () => app.Panel.ShowNearTray());
        AddMenuItem("设置…", () => app.ShowSettings());
        _menu.Items.Add(new Separator());
        _autoStartItem = new MenuItem { Header = "登录时启动", IsCheckable = true, IsChecked = AutoStart.IsEnabled() };
        _autoStartItem.Click += (_, _) => ToggleAutoStart();
        _menu.Items.Add(_autoStartItem);
        _menu.Items.Add(new Separator());
        AddMenuItem("退出 Fanito", () => app.ExitApp());

        ThemeManager.TaskbarThemeChanged += RefreshTheme;
    }

    private void AddMenuItem(string header, Action onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        _menu.Items.Add(item);
    }

    private void RefreshTheme()
    {
        _lastText = null;
        Update(_app.Monitor.Latest);
    }

    private void ToggleAutoStart()
    {
        bool enable = _autoStartItem.IsChecked;
        if (!AutoStart.Set(enable))
        {
            _autoStartItem.IsChecked = AutoStart.IsEnabled();
            Notify("开机启动没有设置成功", AutoStart.LastFailure ?? "创建计划任务需要管理员权限。", true);
        }
    }

    private void OpenMenu()
    {
        // The menu only closes on an outside click while our process is the foreground one.
        Native.SetForegroundWindow(new WindowInteropHelper(_app.Panel).EnsureHandle());
        _menu.Placement = PlacementMode.MousePoint;
        _menu.IsOpen = true;
    }

    public void Update(Snapshot snapshot)
    {
        var s = snapshot.Sample;
        bool fahrenheit = _app.Settings.Fahrenheit;
        string? text = _app.Settings.Tray switch
        {
            TrayReading.Temperature => Format.Temp(s.ChipTemp, fahrenheit, "°"),
            TrayReading.Fan => FanText(snapshot),
            TrayReading.Power => s.TotalPowerW is float power ? $"{Math.Round(power)}W" : "—",
            TrayReading.Cpu => Format.Pct(s.CpuLoad).TrimEnd('%'),
            TrayReading.Memory => Format.Pct(s.MemLoad).TrimEnd('%'),
            TrayReading.Network => Format.RateShort(s.NetDownBps),
            _ => null,
        };
        // No reading available yet: fall back to the fan mark.
        if (text == "—")
            text = null;

        bool dark = ThemeManager.IsTaskbarDark();
        if (text != _lastText || dark != _lastDark)
        {
            var icon = Render(text, dark);
            _icon.Icon = icon;
            _current?.Dispose();
            _current = icon;
            _lastText = text;
            _lastDark = dark;
        }

        string tip = $"CPU {Format.Temp(s.CpuTemp, fahrenheit)}  GPU {Format.Temp(s.GpuTemp, fahrenheit)}  {Format.Pct(s.CpuLoad)}";
        if (_icon.Text != tip)
            _icon.Text = tip.Length <= 63 ? tip : tip[..63];
    }

    private static string? FanText(Snapshot snapshot)
    {
        var rpm = snapshot.Fans.FirstOrDefault(f => f.Rpm.HasValue);
        if (rpm is not null)
            return $"{rpm.Rpm!.Value / 1000:0.0}k";
        var percent = snapshot.Fans.FirstOrDefault(f => f.Percent.HasValue);
        return percent is null ? "—" : $"{Math.Round(percent.Percent!.Value)}%";
    }

    public void Notify(string title, string body, bool warning)
    {
        try
        {
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = body;
            _icon.BalloonTipIcon = warning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.None;
            _icon.ShowBalloonTip(8000);
        }
        catch
        {
        }
    }

    /// <summary>Draws the reading (or the fan mark) into a tray-sized icon in the taskbar's text colour.</summary>
    private DIcon Render(string? text, bool dark)
    {
        // The bitmap is only the source for the HICON: the icon is cloned, the HICON destroyed and the
        // bitmap has to be disposed here. The reading changes every second, so leaking it drains GDI handles.
        using var bitmap = RenderBitmap(text, dark, _sizePx);
        return ToIcon(bitmap);
    }

    internal static DIcon ToIcon(DBitmap bitmap)
    {
        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var temporary = DIcon.FromHandle(handle);
            return (DIcon)temporary.Clone();
        }
        finally
        {
            Native.DestroyIcon(handle);
        }
    }

    /// <summary>Writes every tray reading at 150% tray size, magnified, on light and dark taskbar colours.</summary>
    internal static void DumpTestIcons(string path)
    {
        const int size = 24, zoom = 6, gap = 12;
        string?[] texts = { null, "57°", "104°", "1.8k", "45W", "23%", "12M" };
        using var sheet = new DBitmap(texts.Length * (size * zoom + gap), 2 * (size * zoom + gap), DPixelFormat.Format32bppArgb);
        using (var g = DGraphics.FromImage(sheet))
        {
            g.Clear(DColor.FromArgb(247, 247, 250));
            using var darkTaskbar = new DBrush(DColor.FromArgb(32, 32, 39));
            g.FillRectangle(darkTaskbar, 0, size * zoom + gap, sheet.Width, size * zoom + gap);
            g.InterpolationMode = DInterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = DOffsetMode.Half;
            for (int row = 0; row < 2; row++)
            {
                for (int col = 0; col < texts.Length; col++)
                {
                    using var icon = RenderBitmap(texts[col], dark: row == 1, size);
                    g.DrawImage(icon, new DRectangle(gap / 2 + col * (size * zoom + gap), gap / 2 + row * (size * zoom + gap), size * zoom, size * zoom));
                }
            }
        }

        sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    internal static DBitmap RenderBitmap(string? text, bool dark, int size)
    {
        var bitmap = new DBitmap(size, size, DPixelFormat.Format32bppArgb);
        using var g = DGraphics.FromImage(bitmap);
        g.SmoothingMode = DSmoothMode.AntiAlias;
        g.TextRenderingHint = DTextHint.AntiAliasGridFit;
        g.PixelOffsetMode = DOffsetMode.HighQuality;
        var color = dark ? DColor.White : DColor.FromArgb(24, 24, 30);

        if (string.IsNullOrEmpty(text))
        {
            DrawGlyph(g, size, color);
        }
        else
        {
            // Shrink until the text fits the icon square; tray icons are tiny, so legibility beats size.
            float fontSize = size * 0.82f;
            DFont font;
            DSizeF measured;
            while (true)
            {
                font = new DFont("Segoe UI", fontSize, DFontStyle.Bold, DGraphicsUnit.Pixel);
                measured = g.MeasureString(text, font);
                if (fontSize <= size * 0.42f || (measured.Width <= size * 1.02f && measured.Height <= size * 1.04f))
                    break;
                font.Dispose();
                fontSize -= 0.5f;
            }

            using var brush = new DBrush(color);
            using var format = new DStringFormat { Alignment = DStringAlignment.Center, LineAlignment = DStringAlignment.Center, FormatFlags = DFormatFlags.NoWrap };
            g.DrawString(text, font, brush, new DRectangleF(-1, -1, size + 2, size + 2), format);
            font.Dispose();
        }

        return bitmap;
    }

    private static void DrawGlyph(DGraphics g, int size, DColor color)
    {
        float scale = size / 2f * 0.92f;
        using var brush = new DBrush(color);
        var state = g.Save();
        g.TranslateTransform(size / 2f, size / 2f);
        for (int i = 0; i < 5; i++)
        {
            var bladeState = g.Save();
            g.RotateTransform(72f * i);
            using var path = new DGraphicsPath();
            float[] flat = { 0.167f, -0.199f, 0.20f, -0.45f, 0.30f, -0.70f, 0.50f, -0.866f, 0.704f, -0.748f, 0.860f, -0.563f, 0.94f, -0.342f, 0.60f, -0.20f, 0.42f, -0.10f, 0.26f, 0f };
            for (int k = 0; k + 6 < flat.Length; k += 6)
                path.AddBezier(flat[k] * scale, flat[k + 1] * scale, flat[k + 2] * scale, flat[k + 3] * scale, flat[k + 4] * scale, flat[k + 5] * scale, flat[k + 6] * scale, flat[k + 7] * scale);
            path.CloseFigure();
            g.FillPath(brush, path);
            g.Restore(bladeState);
        }

        g.FillEllipse(brush, -0.26f * scale, -0.26f * scale, 0.52f * scale, 0.52f * scale);
        g.Restore(state);
    }

    public void Dispose()
    {
        ThemeManager.TaskbarThemeChanged -= RefreshTheme;
        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch
        {
        }

        _current?.Dispose();
        _current = null;
    }
}
