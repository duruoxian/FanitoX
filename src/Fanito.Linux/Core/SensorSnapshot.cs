namespace Fanito.Core;

/// <summary>
/// 一次采样的全部读数。字段名与 Windows 版 Models/Snapshot.cs 的 Sample 一一对应，
/// 保留同样的名字和 JSON 键，两个平台共用这一份结构，只由各自的 ISensorSource 负责填充。
///
/// ChipTemp / TotalPowerW / FanValues 属于派生字段：由采集端在组装快照时算好后写入，
/// 下游（历史、图表、提醒）不再重复计算。
/// </summary>
public sealed class SensorSnapshot
{
    public DateTime Time { get; set; }
    public float? CpuTemp { get; set; }
    public float? GpuTemp { get; set; }
    public float? SsdTemp { get; set; }
    public float? BatteryTemp { get; set; }
    public float? ChipTemp { get; set; }
    public float? CpuLoad { get; set; }
    public float? CpuClockMhz { get; set; }
    public float? GpuLoad { get; set; }
    public float? GpuClockMhz { get; set; }
    public float? GpuPowerW { get; set; }
    public float? CpuPowerW { get; set; }
    public float? MemLoad { get; set; }
    public double? MemUsedGb { get; set; }
    public double? NetDownBps { get; set; }
    public double? NetUpBps { get; set; }
    public float? DiskUsedPercent { get; set; }
    public double? DiskReadBps { get; set; }
    public double? DiskWriteBps { get; set; }
    public int? BatteryLevel { get; set; }
    public float? BatteryHealthPercent { get; set; }
    public bool BatteryCharging { get; set; }
    public bool OnAc { get; set; }
    public float? BatteryPowerW { get; set; }
    public float? TotalPowerW { get; set; }
    /// <summary>真实设备使用 PwmChannel.Id。演示与旧数据没有 ID。</summary>
    public string[] FanIds { get; set; } = Array.Empty<string>();

    internal float? FanValue(string id, int fallbackIndex, bool percent)
    {
        // 老版本只收集 fanN_input，不能将旧下标猜成真实 hwmon 通道。
        int index = FanIds.Length > 0 ? Array.IndexOf(FanIds, id)
            : id.StartsWith("hwmon", StringComparison.Ordinal) || id == "acpi:platform_profile" ? -1 : fallbackIndex;
        if (index < 0 || index >= FanValues.Length || !float.IsFinite(FanValues[index]))
            return null;
        bool isPercent = index < FanValuesArePercent.Length && FanValuesArePercent[index];
        return isPercent == percent ? FanValues[index] : null;
    }

    public float[] FanValues { get; set; } = Array.Empty<float>();

    /// <summary>
    /// FanValues 里对应项是不是百分比：没有 fanN_input、只有 pwmN 的通道为 true。
    /// 与 Windows 版 Sample.FanValuesArePercent 同一含义；空数组表示全是 rpm。
    /// </summary>
    public bool[] FanValuesArePercent { get; set; } = Array.Empty<bool>();
}

/// <summary>一路风扇的读数（Linux 上是 hwmon 的 fanN_input 与 pwmN）。</summary>
public sealed record FanState(
    string Id,
    string Name,
    float? Rpm,
    float? Percent,
    bool Controllable,
    bool Manual = false);

/// <summary>一段采样窗口内的整条快照，附带展示用的整机信息。</summary>
public sealed class Snapshot
{
    public SensorSnapshot Sample { get; init; } = new();
    public IReadOnlyList<FanState> Fans { get; init; } = Array.Empty<FanState>();
    public IReadOnlyList<ProcInfo> TopProcesses { get; init; } = Array.Empty<ProcInfo>();
    public double MemTotalGb { get; init; }
    public double DiskTotalGb { get; init; }
    public double DiskFreeGb { get; init; }
    public string CpuName { get; init; } = "";
    public string GpuName { get; init; } = "";
    public string? SensorError { get; init; }
    public string? FanNote { get; init; }
    public bool HasControllableFan => Fans.Any(f => f.Controllable);
}

/// <summary>Top 进程按名字聚合后的一条。</summary>
public sealed record ProcInfo(string Name, float Percent);