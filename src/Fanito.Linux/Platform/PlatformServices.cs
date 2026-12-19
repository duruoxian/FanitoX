using Fanito.Core;
using Fanito.Platform.Demo;
using Fanito.Platform.Linux;

namespace Fanito.Platform;

/// <summary>
/// 组合根：把 Core 的六个接口接到具体实现上。界面层只拿这个对象，
/// 演示模式与真实运行在这里分叉，其余代码不判断平台。
/// </summary>
public sealed class PlatformServices
{
    public required ISensorSource Sensors { get; init; }
    public required IFanController Fans { get; init; }
    public required ISettingsStore Settings { get; init; }
    public required IHistoryStore History { get; init; }
    public required IAutoStart AutoStart { get; init; }
    public required ISingleInstance SingleInstance { get; init; }
    public required AppPaths Paths { get; init; }
    public bool IsDemo { get; init; }

    public static PlatformServices CreateDefault(AppPaths paths, bool demo)
        => demo ? CreateDemo(paths) : CreateLinux(paths);

    public static PlatformServices CreateLinux(AppPaths paths) => new()
    {
        Paths = paths,
        IsDemo = false,
        Sensors = new LinuxSensorSource(),
        Fans = new LinuxFanController(paths),
        // 三个实现都使用原子写/真实单实例；JsonSettingsStore / JsonHistoryStore /
        // UnixSocketSingleInstance / DesktopAutoStart 曾是未实现的桩，不能接在这里。
        Settings = new LinuxSettingsStore(paths),
        History = new LinuxHistoryStore(paths),
        AutoStart = new LinuxAutoStart(paths),
        SingleInstance = new LinuxSingleInstance(paths),
    };

    public static PlatformServices CreateDemo(AppPaths paths) => new()
    {
        Paths = paths,
        IsDemo = true,
        Sensors = new DemoSensorSource(),
        Fans = new DemoFanController(),
        Settings = new InMemorySettingsStore(),
        History = new NullHistoryStore(),
        AutoStart = new NullAutoStart(),
        SingleInstance = new NullSingleInstance(),
    };
}