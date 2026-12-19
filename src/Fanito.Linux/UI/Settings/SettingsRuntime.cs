using Avalonia.Controls;
using Avalonia.Threading;
using Fanito.Core;
using Fanito.UI.Settings.Notifications;
using Fanito.UI.Settings.Tray;

namespace Fanito.UI.Settings;

/// <summary>
/// 托盘、提醒、单实例路由、风扇仲裁的组合根。组合根（App）只需要调用一次 Start，
/// 之后托盘菜单、超限通知、第二次启动的 show 转发都有归属。
///
/// 它不注册 ISingleInstance.StartListening：监听入口属于 App，重复注册会抢掉已有的接收循环。
/// 调用方拿到 <see cref="Router"/> 后自己 StartListening(Router.Handle) 即可。
/// </summary>
public sealed class SettingsRuntime : IDisposable
{
    private static readonly TimeSpan ArbitrationInterval = TimeSpan.FromSeconds(10);

    private readonly FanArbitration _arbitration;
    private readonly DispatcherTimer? _arbitrationTimer;
    private bool _ticking;
    private bool _disposed;

    private SettingsRuntime(
        TrayHost tray,
        AlertMonitor alerts,
        SingleInstanceRouter router,
        FanArbitration arbitration,
        DispatcherTimer? arbitrationTimer)
    {
        Tray = tray;
        Alerts = alerts;
        Router = router;
        _arbitration = arbitration;
        _arbitrationTimer = arbitrationTimer;
    }

    public TrayHost Tray { get; }

    public AlertMonitor Alerts { get; }

    public SingleInstanceRouter Router { get; }

    /// <summary>最近一次仲裁失败的原因（写 pwm1_enable 没权限等）；没有则为 null。</summary>
    public string? LastArbitrationError { get; private set; }

    /// <summary>最近一次非 IO 类仲裁异常，保留完整对象与堆栈供诊断。</summary>
    public Exception? LastArbitrationException { get; private set; }

    public static SettingsRuntime Start(
        SettingsContext context,
        Func<Window?>? panel = null,
        Action? exit = null,
        Action<FanMode>? modeApplied = null)
    {
        var notifier = context.Notifier as AlertNotifier ?? new AlertNotifier(context.Paths);
        var tray = TrayHost.Start(context, panel, exit);
        notifier.TrayHint = tray.SetHint;

        var alerts = new AlertMonitor(context.Sensors, context.Settings, notifier);
        alerts.Start();

        var arbitration = new FanArbitration(context.Fans, context.Settings);
        var router = new SingleInstanceRouter(context, panel, exit, modeApplied);

        DispatcherTimer? timer = null;
        try
        {
            timer = new DispatcherTimer { Interval = ArbitrationInterval };
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            // 没有 Dispatcher 的宿主（例如纯命令行）就不起仲裁循环，其余功能不受影响。
            timer = null;
        }

        var runtime = new SettingsRuntime(tray, alerts, router, arbitration, timer);
        if (timer is not null)
        {
            timer.Tick += (_, _) => runtime.OnArbitrationTick();
            timer.Start();
        }

        return runtime;
    }

    /// <summary>手动触发一次仲裁（设置页切换「让位」后可以立刻生效）。</summary>
    public async Task<(bool Yielded, string? Error)> YieldNowAsync()
    {
        await Task.Run(() => _arbitration.Scan()).ConfigureAwait(true);
        var result = await _arbitration.YieldIfNeededAsync().ConfigureAwait(true);
        LastArbitrationError = result.Error;
        return result;
    }

    private async void OnArbitrationTick()
    {
        if (_disposed || _ticking)
            return;

        _ticking = true;
        try
        {
            // /proc 扫描放到线程池：每个 pid 都要读 comm/cmdline，不该占 UI 线程。
            await Task.Run(() => _arbitration.Scan()).ConfigureAwait(true);
            var result = await _arbitration.YieldIfNeededAsync().ConfigureAwait(true);
            LastArbitrationError = result.Error;
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            // 采样/权限类失败：记录原因，下一轮再试。
            LastArbitrationError = e.Message;
        }
        catch (Exception e)
        {
            // 编程/状态错误保留完整异常并写到 Trace，不要压成一行文本吞掉。
            LastArbitrationError = e.ToString();
            LastArbitrationException = e;
            System.Diagnostics.Trace.TraceError("SettingsRuntime arbitration tick failed: " + e);
        }
        finally
        {
            _ticking = false;
        }
    }

    private static bool IsRecoverable(Exception e)
        => e is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException
            or ObjectDisposedException;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _arbitrationTimer?.Stop();
        // DispatcherTimer 没有 Dispose；Stop 之后不会再有 Tick，事件源随运行时对象一起释放。
        _ticking = false;

        Alerts.Dispose();
        Tray.Dispose();
    }
}