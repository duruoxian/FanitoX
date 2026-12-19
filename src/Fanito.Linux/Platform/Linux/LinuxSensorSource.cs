using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// hwmon / procfs / sysfs / cpufreq / RAPL / NVML 采集。骨架阶段只声明边界，
/// 具体枚举与解析由硬件后端填：coretemp/k10temp 毫摄氏度、nvme、drivetemp、
/// amdgpu 的功率与频率、RAPL energy_uj、NVML libnvidia-ml.so.1。
/// </summary>
public sealed class LinuxSensorSource : ISensorSource
{
    public string Name => "linux-sysfs";

    public Task<SensorSnapshot> ReadAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException("Linux 传感器采集尚未实现（hwmon/procfs/RAPL/NVML）。");
}