using Fanito.Core;

namespace Fanito.UI.Settings;

/// <summary>
/// 风扇接管仲裁：检测到别的程序也在管风扇、且用户打开了「自动让位」时，
/// 把 pwm 交还内核（IFanController.ReleaseAsync），不跟它抢。
///
/// 设置页和常驻循环共用这一份判断，避免「设置页说已让位、后台还在写 pwm」。
/// 它只调 Core 接口，不读也不写 sysfs。
/// </summary>
public sealed class FanArbitration
{
    private readonly IFanController _fans;
    private readonly ISettingsStore _settings;

    public FanArbitration(IFanController fans, ISettingsStore settings)
    {
        _fans = fans;
        _settings = settings;
    }

    /// <summary>最近一次扫描到的外部程序；没有则为 null。</summary>
    public ExternalFanManager? External { get; private set; }

    /// <summary>本进程是否因为外部程序而交还过控制权（外部程序退出后为 false）。</summary>
    public bool Yielded { get; private set; }

    /// <summary>扫描一次并刷新 <see cref="External"/>。同步执行，/proc 扫描在毫秒级。</summary>
    public ExternalFanManager? Scan()
    {
        External = ExternalFanManagerProbe.Scan();
        if (External is null)
            Yielded = false;
        return External;
    }

    /// <summary>
    /// 按当前设置决定要不要让位。返回 true 表示这次真的调用了交还。
    /// 不抛异常：写 pwm1_enable 失败（权限、驱动不支持）只记在返回值里由调用方提示。
    /// </summary>
    public async Task<(bool Yielded, string? Error)> YieldIfNeededAsync(CancellationToken cancellationToken = default)
    {
        var external = External ?? Scan();
        if (external is null)
            return (false, null);

        if (!_settings.Load().PauseWhenOmenHubRuns)
            return (false, null);

        try
        {
            if (!_fans.IsManual && _fans.Mode == FanMode.Auto)
                return (false, null);

            var result = await _fans.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            if (!result.Success)
                return (false, result.Error);
            Yielded = true;
            return (true, null);
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or InvalidOperationException
                                      or NotSupportedException)
        {
            return (false, e.Message);
        }
    }
}