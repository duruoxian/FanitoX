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

        /// <summary>保留旧值，避免脚本里对 3 的判断行为突变；正常路径不再返回它。</summary>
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

    /// <summary>
    /// 把 exit 转发给正在运行的实例。成功 0，找不到实例/通道不可用 1。
    /// 这里与 App / PlatformServices 共用 <see cref="LinuxSingleInstance"/>，不再是未实现的桩。
    /// </summary>
    private static int RelayExit(AppPaths paths)
    {
        try
        {
            using var instance = new LinuxSingleInstance(paths);
            bool sent = instance.TrySend(SingleInstanceCommands.Exit);
            if (!sent)
                Console.Error.WriteLine($"--exit：没有找到运行中的实例（socket: {instance.SocketPath}）");
            return sent ? ExitCodes.Ok : ExitCodes.Failure;
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or ArgumentException
                                      or PlatformNotSupportedException
                                      or System.Security.SecurityException)
        {
            Console.Error.WriteLine($"--exit 转发失败：{e.Message}");
            return ExitCodes.Failure;
        }
    }

    private static int Probe(AppPaths paths, CommandLineOptions options)
    {
        Console.WriteLine($"fanito {VersionText()}");
        Console.WriteLine($"runtime    : {RuntimeInformation.RuntimeIdentifier}");
        Console.WriteLine($"os         : {RuntimeInformation.OSDescription}");
        Console.WriteLine($"demo       : {options.Demo}");
        Console.WriteLine($"config     : {paths.ConfigDir}");
        Console.WriteLine($"settings   : {paths.SettingsFile}");
        Console.WriteLine($"state      : {paths.StateDir}");
        Console.WriteLine($"history    : {paths.HistoryFile}");
        Console.WriteLine($"log        : {paths.LogFile}");
        Console.WriteLine($"runtime-dir: {paths.RuntimeDir}");
        Console.WriteLine($"socket     : {paths.SocketFile}");
        Console.WriteLine("note       : 传感器明细由 LinuxSensorSource 采集：hwmon / RAPL / platform_profile 缺项表示系统没有对应接口。");
        Console.WriteLine();
        Console.Write(HwmonProbe.Describe());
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