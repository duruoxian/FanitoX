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
    /// <summary>An empty sample that only breaks the line where the machine was suspended or restarted.</summary>
    public bool IsGap { get; set; }

    /// <summary>For a gap sample: this point is where a new session started, so older runs are dropped on load.</summary>
    public bool GapBreaksRun { get; set; }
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
    /// <summary>
    /// One value per fan, in the order of <see cref="Snapshot.Fans"/>: RPM when the fan reports a speed and
    /// percent for fans that only expose a duty cycle (GPU fans). <see cref="FanValuesArePercent"/> says which.
    /// </summary>
    public float[] FanValues { get; set; } = Array.Empty<float>();

    /// <summary>True for a FanValues entry that is a percent rather than an RPM.</summary>
    public bool[] FanValuesArePercent { get; set; } = Array.Empty<bool>();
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
    /// <summary>A failed HP fan mailbox write / speed read; shown to the user rather than only logged.</summary>
    public string? FanError { get; init; }
    public string? FanNote { get; init; }
    /// <summary>The sensor backend is still being opened on a background thread.</summary>
    public bool Initializing { get; init; }
    public bool HasControllableFan => Fans.Any(f => f.Controllable);
}
