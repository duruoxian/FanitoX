using Fanito.Core;

namespace Fanito.Platform.Demo;

/// <summary>
/// 假风扇：固定两路（CPU / GPU），百分比只存在内存里，转速按区间线性推导。
/// 不访问 hwmon，也不受机器有没有风扇影响；同样的模式与温度序列得到同样的读数。
/// 自动档跟随 <see cref="SetTemperature"/> 给进来的芯片温度，
/// 曲线与 <see cref="DemoSensorSource"/> 的 FanValues 是同一条「均衡」曲线，两处数值对得上。
/// </summary>
public sealed class DemoFanController : IFanController
{
    /// <summary>自动档曲线：固定「均衡」，与 DemoSensorSource 共用。</summary>
    private static readonly FanCurve AutoCurve = FanCurve.Default("Balanced");

    private int _percent = 46;
    private FanMode _mode = FanMode.Auto;
    private float _chipTemp = 58f;

    public FanMode Mode => _mode;

    public int? Percent => _percent;
    public bool IsProtected => false;
    public void ObserveTemperature(float? chipTemp, DateTimeOffset sampledAt)
    {
        if (chipTemp is float t && float.IsFinite(t))
            SetTemperature(t);
    }
    public void CheckFreshness() { }

    public bool IsManual => _mode == FanMode.Manual;

    /// <summary>
    /// 让自动档跟随给定温度。演示采集每 tick 调一次，风扇条就会随温度曲线动；
    /// 手动与其他档位不受影响（那些档位是用户显式选的固定百分比）。
    /// </summary>
    public void SetTemperature(float chipTemp)
    {
        _chipTemp = chipTemp;
        if (_mode == FanMode.Auto)
            _percent = CurvePercent(chipTemp);
    }

    public Task<IReadOnlyList<FanState>> GetFansAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var cpu = (float)_percent;
        var gpu = MathF.Round(_percent * 0.9f, 1);

        // 两路都算可控：演示界面不区分“只读转速”，手动滑块与目标标记都要能画。
        IReadOnlyList<FanState> fans = new[]
        {
            new FanState("demo:fan1", "CPU 风扇", Rpm(cpu, 800f, 22f), cpu, Controllable: true, Manual: IsManual),
            new FanState("demo:fan2", "GPU 风扇", Rpm(gpu, 700f, 20f), gpu, Controllable: true, Manual: IsManual),
        };
        return Task.FromResult(fans);
    }

    public Task<FanControlResult> ApplyModeAsync(FanMode mode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _mode = mode;
        _percent = mode switch
        {
            FanMode.Quiet => 30,
            FanMode.Balanced => 45,
            FanMode.Strong => 70,
            FanMode.Auto => CurvePercent(_chipTemp),
            _ => _percent, // Manual：保留当前百分比，等 SetPercent
        };
        return Task.FromResult(new FanControlResult(_mode, _mode, _percent, []));
    }

    public Task<FanControlResult> SetPercentAsync(int percent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _mode = FanMode.Manual;
        _percent = Math.Clamp(percent, 30, 100);
        return Task.FromResult(new FanControlResult(_mode, _mode, _percent, []));
    }

    public Task<FanControlResult> ReleaseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _mode = FanMode.Auto;
        _percent = CurvePercent(_chipTemp);
        return Task.FromResult(new FanControlResult(_mode, _mode, _percent, []));
    }

    private static int CurvePercent(float chipTemp)
        => (int)Math.Round(Math.Clamp(AutoCurve.Evaluate(chipTemp), 0f, 100f));

    private static float Rpm(float percent, float idleRpm, float rpmPerPercent)
        => idleRpm + percent * rpmPerPercent;
}