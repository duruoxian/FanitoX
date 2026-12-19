using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Fanito.Core;
using Fanito.Platform;
using Fanito.Platform.Linux;

namespace Fanito;

internal static class Program
{
    internal static class ExitCodes
    {
        internal const int Ok = 0;
        internal const int Failure = 1;
        internal const int NotImplemented = 3;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var options = CommandLineOptions.Parse(args);
        App.Options = options;

        if (options.Version)
        {
            Console.WriteLine($"fanito {VersionText()} ({RuntimeInformation.RuntimeIdentifier})");
            return ExitCodes.Ok;
        }

        var paths = AppPaths.ForCurrentUser();

        if (options.Exit)
            return RelayExit(paths);

        if (options.Probe)
            return Probe(paths, options);

        // 离屏出图：Avalonia.Headless + Skia 直接把面板画成 PNG，不经过桌面，写完即退出。
        if (options.RenderDir is not null)
            return UI.Panel.HeadlessRender.Run(options.RenderDir);

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>--demo 只会换实现，不影响这里的启动路径。</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static int RelayExit(AppPaths paths)
    {
        try
        {
            using var instance = new UnixSocketSingleInstance(paths);
            return instance.TrySend(SingleInstanceCommands.Exit) ? ExitCodes.Ok : ExitCodes.Failure;
        }
        catch (NotImplementedException e)
        {
            Console.Error.WriteLine($"--exit 转发失败：{e.Message}");
            return ExitCodes.NotImplemented;
        }
    }

    private static int Probe(AppPaths paths, CommandLineOptions options)
    {
        Console.WriteLine($"fanito {VersionText()}");
        Console.WriteLine($"runtime    : {RuntimeInformation.RuntimeIdentifier}");
        Console.WriteLine($"os         : {RuntimeInformation.OSDescription}");
        Console.WriteLine($"demo       : {options.Demo}");
        Console.WriteLine($"config     : {paths.ConfigDir}");
        Console.WriteLine($"state      : {paths.StateDir}");
        Console.WriteLine($"runtime-dir: {paths.RuntimeDir}");
        Console.WriteLine($"socket     : {paths.SocketFile}");
        Console.WriteLine("note       : 传感器明细由 LinuxSensorSource 采集：hwmon / RAPL / platform_profile 缺项表示系统没有对应接口。");
        return ExitCodes.Ok;
    }

    private static string VersionText()
    {
        var assembly = typeof(Program).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString(3) ?? "0.0.0"
            : informational;
    }
}