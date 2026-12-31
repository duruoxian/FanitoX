using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Fanito.Core;
using Fanito.Platform;
using Fanito.Platform.Linux;
using Fanito.UI.Chrome;
using Fanito.UI.Settings;

namespace Fanito;

public partial class App : Application
{
    /// <summary>由 Program.Main 在 Avalonia 初始化前写入。</summary>
    internal static CommandLineOptions Options { get; set; } = new();

    public static PlatformServices Services { get; private set; } = null!;

    /// <summary>面板、设置页、托盘共用的接口集合。</summary>
    public static SettingsContext? Context { get; private set; }

    private PanelWindow? _window;
    private SettingsRuntime? _runtime;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = AppPaths.ForCurrentUser();
            ISingleInstance? instance = null;

            try
            {
                try
                {
                    // 目录收紧到 0700；写不进去不阻止启动（设置页会把保存失败显示出来）。
                    paths.EnsureDirectories();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    Console.Error.WriteLine($"创建配置目录失败：{e.Message}");
                }

                // 生命周期不靠窗口数量决定：面板关闭只隐藏、托盘常驻，退出统一走 Shutdown()。
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                if (Options.Demo)
                    Services = PlatformServices.CreateDemo(paths);
                else
                {
                    instance = new LinuxSingleInstance(paths);
                    if (!instance.TryBecomePrimary())
                    {
                        instance.TrySend(ForwardCommand(Options));
                        instance.Dispose();
                        desktop.Shutdown();
                        base.OnFrameworkInitializationCompleted();
                        return;
                    }
                    Services = PlatformServices.CreateLinux(paths, instance);
                }

                Context = new SettingsContext
                {
                    Settings = Services.Settings,
                    AutoStart = Services.AutoStart,
                    Fans = Services.Fans,
                    SingleInstance = Services.SingleInstance,
                    Sensors = Services.Sensors,
                    History = Services.History,
                    Paths = Services.Paths,
                    IsDemo = Services.IsDemo,
                };

                _window = new PanelWindow(Context);
                desktop.MainWindow = _window;

                // 托盘、超限提醒、仲裁定时器都在这里接上，不再只是声明。
                _runtime = SettingsRuntime.Start(
                    Context,
                    () => _window,
                    ExitApplication,
                    // 单实例 --mode 已在硬件上生效，还得把面板档位同步过去。
                    mode => _window?.ApplyExternalMode(mode));
                _window.Sampled += _runtime.Alerts.Observe;
                Services.SingleInstance.StartListening(_runtime.Router.Handle);

                desktop.Exit += OnExit;

                if (!Options.Tray)
                    _window.ShowPanel();
            }
            catch (Exception e)
            {
                // 单实例目录不可用时不降级为「当首个实例继续跑」——那会双开并各自写 pwm。
                // 其他启动期异常也同样收口：打印原因后退出，而不是带着半初始化的 UI 继续。
                desktop.Exit -= OnExit;
                _window?.AllowClose();
                if (Services is not null)
                    Cleanup();
                else
                    instance?.Dispose();
                Console.Error.WriteLine($"启动失败：{e.Message}");
                desktop.Shutdown();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>第二个实例要执行的动作：设置页 / 面板，并带上 --tab/--mode 参数。</summary>
    private static string ForwardCommand(CommandLineOptions options)
    {
        // 设置页命令保留 --tab/--mode；接收端（SingleInstanceRouter）会解析这两个参数。
        var command = string.Equals(options.Tab, "settings", StringComparison.OrdinalIgnoreCase)
            ? "settings"
            : SingleInstanceCommands.Show;

        if (!string.IsNullOrWhiteSpace(options.Tab))
            command += " --tab=" + Clean(options.Tab);
        if (!string.IsNullOrWhiteSpace(options.Mode))
            command += " --mode=" + Clean(options.Mode);
        return command;
    }

    /// <summary>单实例通道是一行一条命令，参数里不能带换行。</summary>
    private static string Clean(string value)
        => value.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private void ExitApplication()
    {
        // 面板窗口的 Closing 默认只隐藏；退出前先放行，否则 Shutdown 会被 Cancel 拦住。
        _window?.AllowClose();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    /// <summary>设置页「退出」走这里，和托盘/--exit 共用同一条收尾路径。</summary>
    public void RequestExit() => ExitApplication();

    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
        => Cleanup();

    private void Cleanup()
    {
        try
        {
            _window?.Dispose();
            _runtime?.Dispose();
        }
        finally
        {
            try { (Services.Fans as IDisposable)?.Dispose(); }
            finally { Services.SingleInstance.Dispose(); }
        }
    }
}
