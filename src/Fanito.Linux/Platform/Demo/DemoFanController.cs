using Fanito.Core;

namespace Fanito.Platform.Demo;

/// <summary>
/// 假风扇：百分比只存在内存里，转速按 800 + 22×百分比 推导，截图与手动档测试都用它。
/// 不访问任何硬件。
/// </summary>
public sealed class DemoFanController : IFanController
{
    private int _percent = 45;
    private FanMode _mode = FanMode.Auto;

    public FanMode Mode => _mode;

    public int Percent => _percent;

    public bool IsManual => _mode == FanMode.Manual;

    public Task<IReadOnlyList<FanState>> GetFansAsync(CancellationToken cancellationToken = default)
    {
        float cpu = _percent;
        float gpu = _percent * 0.9f;
        IReadOnlyList<FanState> fans = new[]
        {
            new FanState("hwmon0:fan1", "CPU Fan", Rpm(cpu), cpu, true, IsManual),
            new FanState("hwmon0:fan2", "GPU Fan", Rpm(gpu), gpu, true, IsManual),
        };
        return Task.FromResult(fans);
    }

    public Task ApplyModeAsync(FanMode mode, CancellationToken cancellationToken = default)
    {
        _mode = mode;
        _percent = mode switch
        {
            FanMode.Quiet => 30,
            FanMode.Balanced => 45,
            FanMode.Strong => 70,
            FanMode.Auto => 45,
            _ => _percent,
        };
        return Task.CompletedTask;
    }

    public Task SetPercentAsync(int percent, CancellationToken cancellationToken = default)
    {
        _mode = FanMode.Manual;
        _percent = Math.Clamp(percent, 0, 100);
        return Task.CompletedTask;
    }

    public Task ReleaseAsync(CancellationToken cancellationToken = default)
    {
        _mode = FanMode.Auto;
        _percent = 45;
        return Task.CompletedTask;
    }

    private static float Rpm(float percent) => 800f + percent * 22f;
}