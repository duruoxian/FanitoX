using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// hp-wmi 暴露的 hwmon 写入口。骨架阶段只声明边界：
/// 先写 pwm1_enable=1 再写 pwm1/pwm2，交还写 pwm1_enable=2；保活由内核 90s delayed_work 负责。
/// 两路 pwm 共用 pwm1_enable，所以接口按驱动整体交还。
/// </summary>
public sealed class LinuxFanController : IFanController
{
    
    public LinuxFanController(AppPaths paths) => Paths = paths;

    public AppPaths Paths { get; }

    public string SysfsRoot => "/sys/class/hwmon";

    public bool IsManual => false;

    public Task<IReadOnlyList<FanState>> GetFansAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException("读取 /sys/class/hwmon/*/fanN_input 与 pwmN 尚未实现。");

    public Task ApplyModeAsync(FanMode mode, CancellationToken cancellationToken = default)
        => throw new NotImplementedException("按档位写 pwm 尚未实现。");

    public Task SetPercentAsync(int percent, CancellationToken cancellationToken = default)
        => throw new NotImplementedException("手动百分比写 pwm 尚未实现。");

    public Task ReleaseAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException("交还 pwm1_enable=2 尚未实现。");
}