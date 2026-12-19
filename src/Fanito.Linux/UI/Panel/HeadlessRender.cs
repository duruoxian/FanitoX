using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Fanito.Core;
using Fanito.Platform.Demo;

namespace Fanito.UI.Panel;

/// <summary>
/// --render-dir：用 Avalonia.Headless + Skia 把面板离屏画成 PNG，全程不弹真实窗口。
/// 只在 headless 平台里挂一个虚拟窗口，为的是拿到跟运行时一样的资源与主题环境。
///
/// 三次出图都是 Platform/Demo 的确定性假数据（同一 tick 逐字段相同），跑完即退出：
///   panel-linux.png              浅色，一栏 396 DIP
///   panel-linux-dark.png         深色，一栏
///   panel-linux-two-columns.png  浅色，两栏 620 DIP
///
/// 图按 1:1 像素出图：396 DIP 得到 396 px 宽，620 DIP 得到 620 px。
/// </summary>
internal static class HeadlessRender
{
    private const int DemoTick = 60;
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

        var snapshot = DemoSnapshotFactory.Create(DemoTick, FanMode.Auto);
        var history = DemoSnapshotFactory.CreateHistory(DemoWindow, snapshot.Sample.Time);

        var shots = new (string File, ThemeVariant Theme, int Layout)[]
        {
            ("panel-linux.png", ThemeVariant.Light, 0),
            ("panel-linux-dark.png", ThemeVariant.Dark, 0),
            ("panel-linux-two-columns.png", ThemeVariant.Light, 3),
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
            long bytes = new FileInfo(path).Length;
            Console.WriteLine($"render: {shot.File}  {width:0}×{height:0} px  {bytes} bytes");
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

    private static (double Width, double Height) Render(
        Application application,
        PanelView panel,
        Snapshot snapshot,
        IReadOnlyList<HistoryPoint> history,
        ThemeVariant theme,
        int layout,
        string path)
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
            Height = 800,
            Content = panel,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        panel.ApplyLayout(layout);
        panel.Update(snapshot, history);
        // 内容到位后再定一次档：两栏的"图表补高"要按真实内容的两栏高度算。
        panel.ApplyLayout(layout);
        Dispatcher.UIThread.RunJobs();

        double height = panel.NaturalHeight(width);
        panel.Height = height;
        window.Height = height;
        Dispatcher.UIThread.RunJobs();
        panel.Measure(new Size(width, height));
        panel.Arrange(new Rect(0, 0, width, height));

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
}