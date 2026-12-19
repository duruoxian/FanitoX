namespace Fanito.Core;

/// <summary>
/// 一次采样的来源。Windows 版的实现是 LibreHardwareMonitor + 系统计数器；
/// Linux 版是 hwmon / procfs / sysfs / cpufreq / RAPL / NVML 的组合。
/// 实现方负责把派生字段（ChipTemp、TotalPowerW、FanValues）算好后写进快照。
/// </summary>
public interface ISensorSource
{
    /// <summary>人类可读的后端名，用于诊断和 --probe。</summary>
    string Name { get; }

    Task<SensorSnapshot> ReadAsync(CancellationToken cancellationToken = default);
}