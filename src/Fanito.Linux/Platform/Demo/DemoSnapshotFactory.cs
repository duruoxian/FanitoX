using Fanito.Core;

namespace Fanito.Platform.Demo;

/// <summary>
/// 演示场景：把 <see cref="DemoSensorSource"/>、<see cref="DemoFanController"/> 和一份固定的进程名单
/// 拼成界面要的 <see cref="Snapshot"/>，并提供按固定时间线回填的历史点。
///
/// 进程固定 8 个、风扇固定 2 路、温度/风扇读数只由 tick 决定，
/// 所以 --render-dir 在同一 tick 上重复渲染得到同一张图，没有硬件的机器也能跑完整面板。
/// </summary>
public static class DemoSnapshotFactory
{
    /// <summary>应用列表固定 8 条，与 Windows 版面板的“占用 CPU 最多的应用”同一形状。</summary>
    public const int ProcessCount = 8;

    public static readonly IReadOnlyList<ProcInfo> Processes = new ProcInfo[]
    {
        new("chrome", 11.4f),
        new("code", 8.7f),
        new("gnome-shell", 6.2f),
        new("Xorg", 4.8f),
        new("dotnet", 3.9f),
        new("firefox", 3.1f),
        new("pipewire", 2.4f),
        new("steam", 1.8f),
    };

    /// <summary>整机信息也固定，避免演示截图里出现宿主机型号。</summary>
    public const string CpuName = "AMD Ryzen 9 7945HX";

    public const string GpuName = "NVIDIA GeForce RTX 4070 Laptop GPU";

    public const double MemTotalGb = 32;

    public const double DiskTotalGb = 1024;

    /// <summary>第 <paramref name="tick"/> 个采样对应的完整快照（含 2 路风扇与 8 个进程）。</summary>
    public static Snapshot Create(int tick = 60, FanMode mode = FanMode.Auto, DateTime? start = null)
    {
        var sensors = new DemoSensorSource(start);
        return Compose(sensors.SampleAt(tick), mode);
    }

    /// <summary>
    /// 回填用历史：<paramref name="window"/> 跨度、<paramref name="step"/> 步长（缺省 2 秒，与历史存储抽稀一致），
    /// 最后一个点正好落在 <paramref name="endTime"/>。同一组参数两次调用逐点相同。
    /// </summary>
    public static IReadOnlyList<HistoryPoint> CreateHistory(
        TimeSpan window,
        DateTime endTime,
        TimeSpan? step = null)
    {
        var spacing = step ?? TimeSpan.FromSeconds(2);
        if (window <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window), "历史窗口必须大于 0。");
        if (spacing <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(step), "历史步长必须大于 0。");
        if (spacing > window)
            spacing = window;

        var count = (int)(window.Ticks / spacing.Ticks) + 1;
        var start = endTime - TimeSpan.FromTicks(spacing.Ticks * (count - 1));

        var sensors = new DemoSensorSource(start, spacing);
        var points = new List<HistoryPoint>(count);
        for (var i = 0; i < count; i++)
        {
            // 走一遍 Compose：和实时快照一样把 FanValues 换成转速，风扇图和悬停才是 rpm。
            var sample = Compose(sensors.SampleAt(i), FanMode.Auto).Sample;
            points.Add(new HistoryPoint(sample));
        }

        return points;
    }

    private static Snapshot Compose(SensorSnapshot sample, FanMode mode)
    {
        var fans = new DemoFanController();
        if (mode != FanMode.Auto)
            fans.ApplyModeAsync(mode).GetAwaiter().GetResult();

        // 只有自动档跟着温度走；手动/固定档位保留各自百分比，方便截出“手动 46%”这一帧。
        fans.SetTemperature(sample.ChipTemp ?? 58f);

        var states = fans.GetFansAsync().GetAwaiter().GetResult();
        var diskUsed = sample.DiskUsedPercent ?? 0f;

        // 与 Windows 版 MonitorService 同一约定：历史里的 FanValues 存转速，没有转速才退回百分比。
        // 演示快照也按这个口径填，面板的风扇图才和真实采集同一条 rpm 纵轴。
        sample.FanValues = states.Select(fan => fan.Rpm ?? fan.Percent ?? float.NaN).ToArray();
        sample.FanValuesArePercent = states.Select(fan => fan.Rpm is null && fan.Percent is not null).ToArray();

        return new Snapshot
        {
            Sample = sample,
            Fans = states,
            TopProcesses = Processes,
            MemTotalGb = MemTotalGb,
            DiskTotalGb = DiskTotalGb,
            DiskFreeGb = Math.Round(DiskTotalGb * (1 - diskUsed / 100), 1),
            CpuName = CpuName,
            GpuName = GpuName,
            SensorError = null,
            FanNote = null,
        };
    }
}