using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Fanito.Core;
using Fanito.Platform;
using Fanito.Platform.Demo;
using Fanito.UI.Charts;
using Fanito.UI.Chrome;
using Fanito.UI.Settings;

namespace Fanito.UI.Panel;

/// <summary>
/// --render-dir：用 Avalonia.Headless + Skia 把面板与设置页离屏画成 PNG，全程不弹真实窗口。
/// 只在 headless 平台里挂一个虚拟窗口，为的是拿到跟运行时一样的资源与主题环境。
///
/// 出图清单与 Windows 版同一套命名规则（Linux 名字在 Windows 名字里插 -linux；深色用 -dark 后缀）：
///   panel-linux.png / panel-linux-dark.png        浅 / 深，一栏 396 DIP
///   panel-linux-two-columns.png                   浅，两栏 620 DIP（Layouts[3]）
///   panel-linux-layout1.png / -layout2.png        浅，第 1 / 2 档更矮的一栏布局
///   panel-linux-scroll.png / -scroll-dark.png     浅 / 深，按 420 DIP 定高，ScrollViewer 出滚动条
///   panel-linux-scroll-narrow.png                 浅，一栏 396 宽同样按 420 DIP 压高
///   settings-linux.png / settings-linux-dark.png  浅 / 深，设置页（Linux 是单页）
///
/// 全部是 Platform/Demo 的确定性假数据（同一 tick 逐字段相同），跑完即退出。
/// 图按 1:1 像素出图：396 DIP 得到 396 px 宽，620 DIP 得到 620 px。
/// </summary>
internal static class HeadlessRender
{
    private const int DemoTick = 60;

    /// <summary>矮屏核对图的高度，与 Windows 版 RenderOverflowToPng 用的 420 DIP 对齐。</summary>
    private const double ScrollHeight = 420;

    /// <summary>设置页的出图宽度，取 SettingsWindow 的默认宽度。</summary>
    private const double SettingsWidth = 560;

    private static readonly TimeSpan DemoWindow = TimeSpan.FromMinutes(30);

    public static int Run(string directory)
    {
        string dir = Path.GetFullPath(directory);
        Directory.CreateDirectory(dir);

        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .With(new FontManagerOptions
            {
                // 截图里的中文靠系统字体回退；列出的几款按平台存在与否自动命中。
                FontFallbacks = new[]
                {
                    new FontFallback { FontFamily = new FontFamily("Microsoft YaHei UI") },
                    new FontFallback { FontFamily = new FontFamily("Noto Sans CJK SC") },
                    new FontFallback { FontFamily = new FontFamily("WenQuanYi Micro Hei") },
                    new FontFallback { FontFamily = new FontFamily("DejaVu Sans") },
                },
            })
            .SetupWithoutStarting();

        if (Application.Current is not { } application)
        {
            Console.Error.WriteLine("--render-dir：Avalonia 没有初始化，出图中止。");
            return 1;
        }

        VerifyLazyDetailedView();
        VerifyNarrowMinimalViews(dir);
        var snapshot = DemoSnapshotFactory.Create(DemoTick, FanMode.Auto);
        var history = DemoSnapshotFactory.CreateHistory(DemoWindow, snapshot.Sample.Time);

        foreach (var style in new[] { PanelStyle.Compact, PanelStyle.Strip })
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            RenderMinimal(application, snapshot, style, theme, dir, error: null);
        RenderMinimal(application, new Snapshot(), PanelStyle.Compact, ThemeVariant.Light, dir, "传感器不可用，已交回固件保护。");
        foreach (var style in new[] { PanelStyle.Compact, PanelStyle.Strip })
            RenderMinimal(application, new Snapshot(), style, ThemeVariant.Light, dir,
                string.Concat(Enumerable.Repeat("传感器不可用，已交回固件保护。请检查设备连接与读取权限。", 24)), fixedHeight: 170);

        var shots = new (string File, ThemeVariant Theme, int Layout)[]
        {
            ("panel-linux.png", ThemeVariant.Light, 0),
            ("panel-linux-dark.png", ThemeVariant.Dark, 0),
            ("panel-linux-two-columns.png", ThemeVariant.Light, 3),
            // 更矮的一栏布局：Windows 的 panel-layout1/2 在 Linux 上叫 panel-linux-layout1/2。
            ("panel-linux-layout1.png", ThemeVariant.Light, 1),
            ("panel-linux-layout2.png", ThemeVariant.Light, 2),
        };

        foreach (var shot in shots)
        {
            string path = Path.Combine(dir, shot.File);
            // 每张图用一个新实例：一个控件只能有一个视觉父级，窗口关掉也不会自动解除。
            var panel = new PanelView
            {
                IsDemo = false,
                Fahrenheit = false,
                Mode = FanMode.Auto,
            };
            var (width, height) = Render(application, panel, snapshot, history, shot.Theme, shot.Layout, path);
            Report(shot.File, width, height, path);
        }

        // 矮屏滚动：最紧凑的两栏档定高 420 DIP，内容装不下，ScrollViewer 出滚动条。
        foreach (var (file, theme, layout) in new[]
                 {
                     ("panel-linux-scroll.png", ThemeVariant.Light, 3),
                     ("panel-linux-scroll-dark.png", ThemeVariant.Dark, 3),
                     // 一栏 396 宽也按 420 DIP 压一次：两种宽度下页脚都在视口里。
                     ("panel-linux-scroll-narrow.png", ThemeVariant.Light, 0),
                 })
        {
            string path = Path.Combine(dir, file);
            var panel = new PanelView
            {
                IsDemo = false,
                Fahrenheit = false,
                Mode = FanMode.Auto,
            };
            var (width, height) = Render(application, panel, snapshot, history, theme, layout, path, ScrollHeight);
            Report(file, width, height, path);
        }

        // 设置页：Linux 是单页，浅深各一张，命名沿用 panel-linux 的平台后缀规则。
        var settingsContext = CreateSettingsContext();
        foreach (var (file, theme) in new[]
                 {
                     ("settings-linux.png", ThemeVariant.Light),
                     ("settings-linux-dark.png", ThemeVariant.Dark),
                 })
        {
            RenderSettings(application, settingsContext, theme, Path.Combine(dir, file));
        }

        // 顺带把四档布局在几个典型工作区高度下的选择打出来，方便和 Windows 版的行为对照。
        // 面板要挂进窗口量，样式和资源才和真实运行时一致。
        Console.WriteLine("layouts:");
        var probe = new PanelView { IsDemo = false, Mode = FanMode.Auto };
        var probeWindow = new Window
        {
            SystemDecorations = SystemDecorations.None,
            Background = Brushes.Transparent,
            Width = PanelView.NarrowWidth,
            Height = 900,
            Content = probe,
        };
        probeWindow.Show();
        probe.Update(snapshot, history);
        Dispatcher.UIThread.RunJobs();

        // 语义自检：风扇纵轴按 rpm 取、悬停单位是 rpm；温度刻度按整步长（30–100 → 20/40/60/80/100）。
        probe.SetHoverIndex(history.Count - 1);
        Console.WriteLine($"fan axis: max {probe.FanAxisMax:0} rpm; hover \"{probe.HoverText}\"");
        var ticks = HistoryChart.ComputeAxis(30, 100, 146);
        var labels = new List<string>();
        for (int k = 0; k <= ticks.Divisions; k++)
            labels.Add((ticks.Min + ticks.Step * k).ToString("0"));
        Console.WriteLine($"temp ticks: {string.Join("/", labels)} (step {ticks.Step:0}, {ticks.Min:0}–{ticks.Max:0})");
        probe.ApplyLayout(0);
        Dispatcher.UIThread.RunJobs();
        int detachCount = 0;
        probe.FindControl<Control>("TempChartCard")!.DetachedFromVisualTree += (_, _) => detachCount++;
        probe.ApplyLayout(0);
        Dispatcher.UIThread.RunJobs();
        if (detachCount != 0) throw new InvalidOperationException("Stable layout should not detach detailed controls.");
        Console.WriteLine("stable layout: no detailed control detachments");
        probe.ProbeMetrics();

        // 回归核对：整机只有 pwmN、没有 fanN_input 时，风扇历史仍按 0–100 画，而不是整块消失。
        var pwmSample = DemoSnapshotFactory.Create(DemoTick, FanMode.Auto).Sample;
        pwmSample.FanValues = new[] { 55f, 50f };
        pwmSample.FanValuesArePercent = new[] { true, true };
        var pwmSnapshot = new Snapshot
        {
            Sample = pwmSample,
            Fans = DemoSnapshotFactory.Create(DemoTick, FanMode.Auto).Fans
                .Select(fan => new FanState(fan.Id, fan.Name, null, fan.Percent, fan.Controllable, fan.Manual))
                .ToArray(),
        };
        var pwmPanel = new PanelView { IsDemo = false, Mode = FanMode.Auto };
        var pwmWindow = new Window
        {
            SystemDecorations = SystemDecorations.None,
            Background = Brushes.Transparent,
            Width = PanelView.NarrowWidth,
            Height = 900,
            Content = pwmPanel,
        };
        pwmWindow.Show();
        pwmPanel.ApplyLayout(0);
        pwmPanel.Update(pwmSnapshot, new[] { new HistoryPoint(pwmSample) });
        pwmPanel.SetHoverIndex(0);
        Dispatcher.UIThread.RunJobs();
        Console.WriteLine(
            $"percent fallback: visible={pwmPanel.FanChartVisible} title=\"{pwmPanel.FanChartHeader}\" " +
            $"axis={pwmPanel.FanAxisMax:0} hover=\"{pwmPanel.HoverText}\"");
        pwmWindow.Close();

        for (int i = 0; i < PanelView.Layouts.Length; i++)
        {
            var spec = PanelView.Layouts[i];
            probe.ApplyLayout(i);
            Console.WriteLine($"  spec #{i} {spec.Describe()} -> {probe.NaturalHeight(spec.Width):0} DIP at {spec.Width:0}");
        }

        foreach (double height in new[] { 1000.0, 896.0, 860.0, 820.0, 700.0, 656.0, 600.0, 540.0 })
        {
            int chosen = probe.ChooseLayout(height);
            var layout = PanelView.Layouts[chosen];
            Console.WriteLine($"  {height:0} DIP -> #{chosen} {layout.Describe()}, content {probe.NaturalHeight(layout.Width):0} DIP");
        }

        probeWindow.Close();

        return 0;
    }

    private static void VerifyLazyDetailedView()
    {
        var context = CreateSettingsContext();
        var settings = context.Settings.Load();
        settings.PanelStyle = PanelStyle.Compact;
        settings.KeepPanelOpen = true;
        context.Settings.Save(settings);
        using var panel = new PanelWindow(context);
        if (panel.DetailedViewCreated)
            throw new InvalidOperationException("Compact startup should not construct the detailed view.");
        panel.ShowPanel();
        Dispatcher.UIThread.RunJobs();
        if (panel.DetailedViewCreated)
            throw new InvalidOperationException("Showing compact must leave the detailed view unconstructed.");
        settings.PanelStyle = PanelStyle.Detailed;
        context.Settings.Save(settings);
        panel.ShowPanel();
        Dispatcher.UIThread.RunJobs();
        if (!panel.DetailedViewCreated || panel.Content is not PanelView)
            throw new InvalidOperationException("Switching to detailed should create its view.");
        var detailed = panel.Content;
        settings.PanelStyle = PanelStyle.Strip;
        context.Settings.Save(settings);
        panel.ShowPanel();
        settings.PanelStyle = PanelStyle.Detailed;
        context.Settings.Save(settings);
        panel.ShowPanel();
        if (!ReferenceEquals(detailed, panel.Content))
            throw new InvalidOperationException("Style switches should reuse the existing detailed view.");
        panel.AllowClose();
        panel.Close();
        Console.WriteLine("lazy detailed view: compact startup and style roundtrip passed");
    }

    private static void Report(string file, double width, double height, string path)
        => Console.WriteLine($"render: {file}  {width:0}×{height:0} px  {new FileInfo(path).Length} bytes");

    private static void VerifyNarrowMinimalViews(string directory)
    {
        const double width = 230, height = 170;
        string message = string.Concat(Enumerable.Repeat("传感器不可用，请检查设备连接与读取权限。", 40));
        foreach (var style in new[] { PanelStyle.Compact, PanelStyle.Strip })
        {
            var view = new MinimalPanelView();
            var window = new Window
            {
                Width = width, Height = height, Content = view,
                SystemDecorations = SystemDecorations.None,
            };
            window.Show();
            try
            {
                view.Update(new Snapshot(), new AppSettings { PanelStyle = style }, FanMode.Auto, false, message);
                view.Measure(new Size(width, height));
                view.Arrange(new Rect(0, 0, width, height));
                view.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var surface = view.FindControl<ScrollViewer>("SurfaceScroll")!;
                var body = view.FindControl<ScrollViewer>("BodyScroll")!;
                double naturalWidth = style == PanelStyle.Strip ? 420 : 320;
                if (Math.Abs(surface.Extent.Width - naturalWidth) > 0.5
                    || surface.Extent.Width <= surface.Viewport.Width
                    || body.Extent.Height <= body.Viewport.Height
                    || view.FindControl<TextBlock>("WarningText")!.Text != message)
                    throw new InvalidOperationException("Narrow minimal views must keep complete warnings in bounded, scrollable content.");
                surface.Offset = new Vector(surface.Extent.Width - surface.Viewport.Width, 0);
                view.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var button = view.FindControl<Control>(style == PanelStyle.Strip ? "MenuButton" : "HideButton")!;
                var buttonPosition = button.TranslatePoint(default, view)!.Value;
                if (surface.Offset.X <= 0 || buttonPosition.X < -0.5
                    || buttonPosition.X + button.Bounds.Width > width + 0.5
                    || buttonPosition.Y < -0.5 || buttonPosition.Y + button.Bounds.Height > height + 0.5)
                    throw new InvalidOperationException("The menu/close control must be reachable by horizontal scrolling.");
                body.Offset = new Vector(0, body.Extent.Height - body.Viewport.Height);
                view.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                if (body.Offset.Y <= 0 || Math.Abs(body.Offset.Y - (body.Extent.Height - body.Viewport.Height)) > 0.5)
                    throw new InvalidOperationException("The end of long warnings must remain reachable by vertical scrolling.");
                string file = $"panel-linux-{style.ToString().ToLowerInvariant()}-narrow.png";
                using var bitmap = new RenderTargetBitmap(new PixelSize((int)width, (int)height), new Vector(96, 96));
                bitmap.Render(view);
                bitmap.Save(Path.Combine(directory, file));
                Console.WriteLine($"narrow minimal: {style} content {surface.Extent.Width:0} DIP, horizontal {surface.Offset.X:0}, vertical {body.Offset.Y:0}");
            }
            finally { window.Close(); }
        }
    }

    private static void RenderMinimal(Application app, Snapshot snapshot, PanelStyle style, ThemeVariant theme, string dir, string? error, double? fixedHeight = null)
    {
        app.RequestedThemeVariant = theme;
        double width = style == PanelStyle.Strip ? 420 : 320;
        var view = new MinimalPanelView();
        var window = new Window { Width = width, Height = 500, Content = view, SystemDecorations = SystemDecorations.None };
        window.Show();
        view.Update(snapshot, new AppSettings { PanelStyle = style }, FanMode.Auto, error is null, error);
        Dispatcher.UIThread.RunJobs();
        view.Measure(new Size(width, double.PositiveInfinity));
        double height = fixedHeight ?? Math.Ceiling(view.DesiredSize.Height);
        view.Height = height;
        window.Height = height;
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        string file = $"panel-linux-{style.ToString().ToLowerInvariant()}{(theme == ThemeVariant.Dark ? "-dark" : "")}{(fixedHeight is not null ? "-scroll" : error is null ? "" : "-unavailable")}.png";
        string path = Path.Combine(dir, file);
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)width, (int)height), new Vector(96, 96));
        bitmap.Render(view);
        bitmap.Save(path);
        if (fixedHeight is not null)
        {
            var scroll = view.FindControl<ScrollViewer>("BodyScroll")!;
            if (scroll.Extent.Height <= scroll.Viewport.Height)
                throw new InvalidOperationException("Long safety messages must remain scrollable on short screens.");
            if (style == PanelStyle.Compact)
            {
                if (!view.FindControl<Control>("HeaderAlert")!.IsVisible)
                    throw new InvalidOperationException("A clipped warning needs an always-visible attention indicator.");
                foreach (string name in new[] { "Header", "Footer" })
                {
                    var control = view.FindControl<Control>(name)!;
                    var top = control.TranslatePoint(default, view)!.Value.Y;
                    if (top < 0 || top + control.Bounds.Height > height + 0.5)
                        throw new InvalidOperationException("Compact exit/settings controls must stay in the short viewport.");
                }
            }
            Console.WriteLine($"minimal scroll: {style} extent {scroll.Extent.Height:0} / viewport {scroll.Viewport.Height:0}");
        }
        if (fixedHeight is null && height > (style == PanelStyle.Strip ? 150 : 380))
            throw new InvalidOperationException("Minimal panel exceeded its expected height.");
        if (style == PanelStyle.Strip && view.FindControl<Control>("CompactReadings")!.IsVisible)
            throw new InvalidOperationException("Strip should hide compact readings.");
        if (error is not null && !view.FindControl<Control>("Warning")!.IsVisible)
            throw new InvalidOperationException("Safety status must be visible in the compact panel.");
        window.Close();
        Report(file, width, height, path);
    }

    private static (double Width, double Height) Render(
        Application application,
        PanelView panel,
        Snapshot snapshot,
        IReadOnlyList<HistoryPoint> history,
        ThemeVariant theme,
        int layout,
        string path,
        double? fixedHeight = null)
    {
        application.RequestedThemeVariant = theme;

        double width = PanelView.Layouts[layout].Width;
        panel.Width = width;

        // 挂进一个 headless 窗口只是为了拿到完整的资源/主题环境；headless 平台不会真的显示它。
        // 先挂上再排版：样式（卡片内边距、字号）只有进了树才会生效，量出来的自然高度才是真的。
        var window = new Window
        {
            SystemDecorations = SystemDecorations.None,
            Background = Brushes.Transparent,
            Width = width,
            Height = fixedHeight ?? 800,
            Content = panel,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        panel.ApplyLayout(layout);
        panel.Update(snapshot, history);
        // 内容到位后再定一次档：两栏的"图表补高"要按真实内容的两栏高度算。
        panel.ApplyLayout(layout);
        Dispatcher.UIThread.RunJobs();

        // 矮屏走固定高度（内容超高、出滚动条）；其余按内容自然高度出图。
        double height = fixedHeight ?? panel.NaturalHeight(width);
        panel.Height = height;
        window.Height = height;
        Dispatcher.UIThread.RunJobs();
        panel.Measure(new Size(width, height));
        panel.Arrange(new Rect(0, 0, width, height));

        if (fixedHeight is not null)
        {
            // ScrollViewer 只有跑完一次完整布局才知道视口高度，滚动条要在这之后再刷一次才出现
            // （与 Windows 版 RenderOverflowToPng 的收尾顺序一致）。
            panel.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // 页脚必须留在 ScrollViewer 外面：底边要在视口之内，「设置/退出」才始终点得到。
            var footer = panel.FindControl<Control>("Footer");
            if (footer is not null)
            {
                var bottom = footer.TranslatePoint(new Point(0, footer.Bounds.Height), panel);
                Console.WriteLine($"footer: bottom {bottom?.Y ?? -1:0} / viewport {height:0} (visible={(bottom?.Y ?? double.MaxValue) <= height + 0.5})");
            }
        }

        // 1:1 像素出图。RenderTargetBitmap 对 DPI 的缩放倍率与位图尺寸会叠乘，
        // 用 96 DPI + DIP 尺寸的位图最稳：396 DIP 就是 396 px，不依赖平台缩放。
        var pixelSize = new PixelSize((int)Math.Ceiling(width), (int)Math.Ceiling(height));

        using (var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96)))
        {
            bitmap.Render(panel);
            bitmap.Save(path);
        }

        window.Close();
        return (width, height);
    }

    /// <summary>
    /// 设置页截图。Linux 的设置页是单页（没有 Windows 那四个标签页），所以按 560 DIP 宽量出自然高度，
    /// 一次把整页画下来；数据用演示实现，不读写磁盘。
    /// </summary>
    private static void RenderSettings(
        Application application,
        SettingsContext context,
        ThemeVariant theme,
        string path)
    {
        application.RequestedThemeVariant = theme;

        var view = new SettingsView();
        view.Attach(context);
        // Attach 内部会按设置里的 Theme 再切一次主题；截图要的是调用方指定的这一套。
        application.RequestedThemeVariant = theme;

        var window = new Window
        {
            SystemDecorations = SystemDecorations.None,
            Background = Brushes.Transparent,
            Width = SettingsWidth,
            Height = 900,
            Content = view,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        double width = SettingsWidth;
        view.Width = width;
        // 相邻宽度量两次，第二次才不会被 Avalonia 当成同约束的缓存（与 PanelView.MeasureHeight 同一个原因）。
        view.Measure(new Size(width + 0.5, double.PositiveInfinity));
        view.Measure(new Size(width, double.PositiveInfinity));
        double height = Math.Ceiling(view.DesiredSize.Height);

        view.Height = height;
        window.Height = height;
        Dispatcher.UIThread.RunJobs();
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var pixelSize = new PixelSize((int)Math.Ceiling(width), (int)Math.Ceiling(height));
        using (var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96)))
        {
            bitmap.Render(view);
            bitmap.Save(path);
        }

        window.Close();
        Report(Path.GetFileName(path), width, height, path);
    }

    /// <summary>设置页只读不写：演示实现都不碰磁盘，AppPaths 仅用于界面里的路径提示。</summary>
    private static SettingsContext CreateSettingsContext()
    {
        var paths = AppPaths.ForCurrentUser();
        var demo = PlatformServices.CreateDemo(paths);
        return new SettingsContext
        {
            Settings = demo.Settings,
            AutoStart = demo.AutoStart,
            Fans = demo.Fans,
            SingleInstance = demo.SingleInstance,
            Sensors = demo.Sensors,
            History = demo.History,
            Paths = paths,
            IsDemo = true,
        };
    }
}
