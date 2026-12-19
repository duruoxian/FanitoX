namespace Fanito.Core;

/// <summary>
/// 写风扇的唯一入口。策略（95°C 满速、曲线求值、HandBack、LinkFans）在调用方，
/// 这里只按“驱动”粒度做事：Linux 上 pwm1 与 pwm2 共用 pwm1_enable，
/// 因此接口按驱动交还，而不是按单路。
/// </summary>
public interface IFanController
{
    /// <summary>当前是否处于手动接管（pwm1_enable=1）。</summary>
    bool IsManual { get; }

    /// <summary>读回可控制的风扇及其转速/百分比。</summary>
    Task<IReadOnlyList<FanState>> GetFansAsync(CancellationToken cancellationToken = default);

    /// <summary>按档位施加曲线结果。</summary>
    Task ApplyModeAsync(FanMode mode, CancellationToken cancellationToken = default);

    /// <summary>手动档：给定统一的百分比（0-100）。</summary>
    Task SetPercentAsync(int percent, CancellationToken cancellationToken = default);

    /// <summary>交还控制权：Linux 写 pwm1_enable=2，让内核恢复自动。</summary>
    Task ReleaseAsync(CancellationToken cancellationToken = default);
}