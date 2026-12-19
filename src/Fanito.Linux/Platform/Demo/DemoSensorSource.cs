using Fanito.Core;

namespace Fanito.Platform.Demo;

/// <summary>
/// 确定性假数据：由内部计数器和固定的起始时间推导，不读时钟、不用随机数，
/// 同一次运行的每个 tick 都可复现，离屏截图因此稳定。
/// </summary>
public sealed class DemoSensorSource : ISensorSource
{
    private readonly DateTime _start;
    private readonly TimeSpan _step;
    private int _tick;

    public DemoSensorSource(DateTime? start = null, TimeSpan? step = null)
    {
        _start = start ?? new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Local);
        _step = step ?? TimeSpan.FromSeconds(1);
    }

    public string Name => "demo";

    public Task<SensorSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        int tick = Interlocked.Increment(ref _tick);
        double t = tick;

        float cpuTemp = F(58 + 9 * Math.Sin(t / 7.0));
        float gpuTemp = F(52 + 6 * Math.Sin(t / 11.0 + 1.2));
        float cpuLoad = F(38 + 20 * Math.Sin(t / 5.0 + 0.6));
        float gpuLoad = F(26 + 18 * Math.Sin(t / 9.0));
        float fanPercent = F(45 + 12 * Math.Sin(t / 13.0));
        const float memTotal = 32f;
        float memUsed = F(12.4f + 2.1 * Math.Sin(t / 17.0));
        int battery = (int)Math.Clamp(86 - Math.Floor(t / 60.0), 12, 100);

        var snapshot = new SensorSnapshot
        {
            Time = _start + TimeSpan.FromTicks(_step.Ticks * tick),
            CpuTemp = cpuTemp,
            GpuTemp = gpuTemp,
            SsdTemp = F(41 + 2 * Math.Sin(t / 23.0)),
            BatteryTemp = F(29 + Math.Sin(t / 31.0)),
            ChipTemp = Math.Max(cpuTemp, gpuTemp),
            CpuLoad = cpuLoad,
            CpuClockMhz = F(3200 + 900 * Math.Sin(t / 6.0)),
            GpuLoad = gpuLoad,
            GpuClockMhz = F(1150 + 220 * Math.Sin(t / 8.0)),
            GpuPowerW = F(38 + 14 * Math.Sin(t / 9.0)),
            CpuPowerW = F(24 + 10 * Math.Sin(t / 5.0 + 0.9)),
            MemLoad = F(memUsed / memTotal * 100),
            MemUsedGb = Math.Round(memUsed, 1),
            NetDownBps = 240_000 + 180_000 * Math.Sin(t / 3.0),
            NetUpBps = 48_000 + 32_000 * Math.Sin(t / 4.0 + 2.0),
            DiskUsedPercent = 62.4f,
            DiskReadBps = 120_000 + 90_000 * Math.Sin(t / 5.5),
            DiskWriteBps = 60_000 + 40_000 * Math.Sin(t / 6.5 + 1.0),
            BatteryLevel = battery,
            BatteryHealthPercent = 94.2f,
            BatteryCharging = tick % 600 < 300,
            OnAc = tick % 600 < 300,
            BatteryPowerW = F(7.5 + 2.5 * Math.Sin(t / 10.0)),
            FanValues = new[] { fanPercent, F(fanPercent * 0.9f) },
        };
        snapshot.TotalPowerW = (snapshot.CpuPowerW ?? 0) + (snapshot.GpuPowerW ?? 0);
        return Task.FromResult(snapshot);
    }

    private static float F(double value) => (float)Math.Round(value, 1);
}