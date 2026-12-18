namespace Fanito.Models;

/// <summary>One chassis or GPU fan as exposed by the sensor library.</summary>
public sealed record FanInfo(
    string Id,
    string Name,
    float? Rpm,
    float? MinRpm,
    float? MaxRpm,
    float? Percent,
    bool Controllable);

public sealed record ProcInfo(string Name, float Percent);

/// <summary>One point in time of every tracked reading.</summary>
public sealed class Sample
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
    public float[] FanValues { get; set; } = Array.Empty<float>();
}

public sealed class Snapshot
{
    public Sample Sample { get; init; } = new();
    public IReadOnlyList<FanInfo> Fans { get; init; } = Array.Empty<FanInfo>();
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
