using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Fanito.Core;
using Fanito.Platform;
using Fanito.UI.Chrome;

namespace Fanito;

public partial class App : Application
{
    /// <summary>由 Program.Main 在 Avalonia 初始化前写入。</summary>
    internal static CommandLineOptions Options { get; set; } = new();

    public static PlatformServices Services { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = AppPaths.ForCurrentUser();
            Services = PlatformServices.CreateDefault(paths, Options.Demo);

            // 生命周期不靠窗口数量决定：面板关闭只隐藏、托盘常驻，退出统一走 Shutdown()。
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            if (CreateMainWindow(Services.SingleInstance, desktop) is { } window)
                desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// 单实例握手 + 主窗口。已有实例时转发 show 并立即走干净退出；
    /// 骨架阶段 Linux 单实例通道尚未接线（NotImplementedException），此时按唯一实例继续启动。
    /// </summary>
    private static ShellWindow? CreateMainWindow(ISingleInstance instance, IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            if (!instance.TryBecomePrimary())
            {
                instance.TrySend(SingleInstanceCommands.Show);
                desktop.Shutdown();
                return null;
            }

            instance.StartListening(command =>
            {
                if (command == SingleInstanceCommands.Exit)
                {
                    desktop.Shutdown();
                    return;
                }

                if (desktop.MainWindow is { } existing)
                {
                    existing.Show();
                    existing.Activate();
                }
            });
        }
        catch (NotImplementedException)
        {
            // 骨架阶段：单实例还没接，直接当首个实例。
        }

        var window = new ShellWindow { DataContext = Services };
        window.Closed += (_, _) => desktop.Shutdown();
        return window;
    }
}