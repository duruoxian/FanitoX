namespace Fanito.Core;

public sealed record FanChannelResult(string Id, bool Success, string? Error = null);

/// <summary>ConfirmedMode 为最近一次确认的档位；部分交还失败时须同时检查 Error 和 Channels。</summary>
public sealed record FanControlResult(
    FanMode RequestedMode, FanMode ConfirmedMode, int? Percent,
    IReadOnlyList<FanChannelResult> Channels, string? Error = null)
{
    public bool Success => Error is null && Channels.All(c => c.Success);
}

public interface IFanController
{
    bool IsManual { get; }
    FanMode Mode { get; }
    bool IsProtected { get; }
    int? Percent { get; }

    Task<IReadOnlyList<FanState>> GetFansAsync(CancellationToken cancellationToken = default);
    Task<FanControlResult> ApplyModeAsync(FanMode mode, CancellationToken cancellationToken = default);
    Task<FanControlResult> SetPercentAsync(int percent, CancellationToken cancellationToken = default);
    Task<FanControlResult> ReleaseAsync(CancellationToken cancellationToken = default);

    /// <summary>传采集开始时刻；失败时传 null。看门狗独立运行，防止采集阻塞。</summary>
    void ObserveTemperature(float? chipTemp, DateTimeOffset sampledAt);
    void CheckFreshness();
}
