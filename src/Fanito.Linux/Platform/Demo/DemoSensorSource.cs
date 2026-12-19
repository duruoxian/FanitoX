using Fanito.Core;

namespace Fanito.Platform.Demo;

/// <summary>
/// 确定性假数据：每条读数都是 tick 的纯函数（固定正弦温度/负载 + 固定风扇曲线），
/// 不读时钟、不用随机数。同一个 tick 反复调用 <see cref="SampleAt"/> 得到逐字段相同的结果，
/// 所以离屏截图、历史回填、UI 冒烟测试都能复现。
///
/// 两路风扇的百分比由芯片温度（CPU 与 GPU 取高）经「均衡」曲线求得，
/// 与 <see cref="DemoFanController"/> 的自动档共用同一条曲线，面板上的风扇条才会跟温度图对得上。
/// </summary>
public sealed class DemoSensorSource : ISensorSource
{
    /// <summary>演示时间线起点。渲染模式用这条固定时间线，而不是 DateTime.Now。</summary>
    public static readonly DateTime DefaultStart = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Local);

    /// <summary>风扇百分比曲线：固定用「均衡」，不读设置，避免演示结果随用户配置漂移。</summary>
    private static readonly FanCurve FanPercentCurve = FanCurve.Default("Balanced");

    private readonly DateTime _start;
    private readonly TimeSpan _step;
    private int _tick;

    public DemoSensorSource(DateTime? start = null, TimeSpan? step = null)
    {
        _start = start ?? DefaultStart;
        _step = step ?? TimeSpan.FromSeconds(1);
        if (_step <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(step), "采样步长必须大于 0。");
    }

    public string Name => "demo";

    /// <summary>时间线起点（第 0 个采样的时间）。</summary>
    public DateTime Start => _start;

    /// <summary>相邻采样的间隔。</summary>
    public TimeSpan Step => _step;

    public Task<SensorSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tick = Interlocked.Increment(ref _tick);
        return Task.FromResult(SampleAt(tick));
    }

    /// <summary>
    /// 第 <paramref name="tick"/> 个采样（从 0 开始，ReadAsync 首次给 1）的纯函数。
    /// 不碰内部计数器、不碰时钟，历史回填可以从任意序号重放。
    /// </summary>
    public SensorSnapshot SampleAt(int tick)
    {
        if (tick < 0)
            throw new ArgumentOutOfRangeException(nameof(tick));

        double t = tick;

        var cpuTemp = F(58 + 9 * Math.Sin(t / 7.0));
        var gpuTemp = F(52 + 6 * Math.Sin(t / 11.0 + 1.2));
        var cpuLoad = F(38 + 20 * Math.Sin(t / 5.0 + 0.6));
        var gpuLoad = F(26 + 18 * Math.Sin(t / 9.0));

        // 派生字段在采集端一次算好，下游图表/提醒不再重复计算（与真实后端同一约定）。
        var chipTemp = Math.Max(cpuTemp, gpuTemp);
        var cpuFanPercent = MathF.Round(FanPercentCurve.Evaluate(chipTemp));
        var gpuFanPercent = MathF.Round(cpuFanPercent * 0.9f, 1);

        const float memTotal = 32f;
        var memUsed = F(12.4f + 2.1 * Math.Sin(t / 17.0));
        var battery = (int)Math.Clamp(86 - Math.Floor(t / 60.0), 12, 100);

        var snapshot = new SensorSnapshot
        {
            Time = _start + TimeSpan.FromTicks(_step.Ticks * tick),
            CpuTemp = cpuTemp,
            GpuTemp = gpuTemp,
            SsdTemp = F(41 + 2 * Math.Sin(t / 23.0)),
            BatteryTemp = F(29 + Math.Sin(t / 31.0)),
            ChipTemp = chipTemp,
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
            FanValues = new[] { cpuFanPercent, gpuFanPercent },
        };

        snapshot.TotalPowerW = F((snapshot.CpuPowerW ?? 0) + (snapshot.GpuPowerW ?? 0));
        return snapshot;
    }

    private static float F(double value) => (float)Math.Round(value, 1);
}