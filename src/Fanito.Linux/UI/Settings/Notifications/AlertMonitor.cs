using Fanito.Core;

namespace Fanito.UI.Settings.Notifications;

/// <summary>
/// 超限提醒。规则语义与 Windows 版 Core/AlertEngine.cs 一致：
/// 读数连续 30 秒达到或超过阈值才通知，同一项 5 分钟内不重复（重复开关关掉时只通知一次）。
///
/// 为什么自己起定时器而不是等面板推送读数：
/// 托盘常驻、面板可能一直不打开，提醒必须在没有人看面板时也能触发。
/// 采样周期固定 5 秒，分辨率足够判断「持续 30 秒」，也不会因为设置里的刷新间隔（0.3 秒）把
/// 传感器读成热点。
/// </summary>
public sealed class AlertMonitor : IDisposable
{
    private const int SustainSeconds = 30;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SettingsFreshness = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(5);

    private readonly ISensorSource _sensors;
    private readonly ISettingsStore _store;
    private readonly IAlertNotifier _notifier;
    private readonly Dictionary<string, DateTime> _since = new();
    private readonly Dictionary<string, DateTime> _lastNotified = new();
    private readonly object _gate = new();
    private Timer? _timer;
    private AppSettings _settings;
    private DateTime _settingsLoadedAt = DateTime.MinValue;
    private int _ticking;
    private bool _disposed;

    public AlertMonitor(ISensorSource sensors, ISettingsStore store, IAlertNotifier notifier)
    {
        _sensors = sensors;
        _store = store;
        _notifier = notifier;
        _settings = store.Load();
        _settingsLoadedAt = DateTime.Now;
    }

    /// <summary>最近一次评估出的提醒文案，供设置页显示「上一次提醒」。</summary>
    public string? LastMessage { get; private set; }

    /// <summary>最近一次采集/评估失败的原因；成功时为 null。</summary>
    public string? LastError { get; private set; }

    /// <summary>最近一次非 IO 类（编程/状态）异常，保留完整对象与堆栈供诊断。</summary>
    public Exception? LastException { get; private set; }

    public void Start()
    {
        if (_disposed)
            return;
        _timer ??= new Timer(_ => TickAsync(), null, TimeSpan.Zero, PollInterval);
    }

    /// <summary>停止并释放定时器；之后可以再次 Start（会新建一个）。</summary>
    public void Stop()
    {
        var timer = Interlocked.Exchange(ref _timer, null);
        if (timer is null)
            return;

        try
        {
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }

        timer.Dispose();
    }

    /// <summary>立即重新读一次设置（设置页保存后调用，避免等到下次刷新）。</summary>
    public void ReloadSettings()
    {
        lock (_gate)
        {
            _settings = _store.Load();
            _settingsLoadedAt = DateTime.Now;
        }
    }

    /// <summary>用一条已有快照评估；面板或托盘拿到读数时可以直接喂进来，省一次采集。</summary>
    public void Observe(SensorSnapshot snapshot)
    {
        AppSettings settings;
        lock (_gate)
        {
            settings = _settings;
        }

        Check("cpuTemp", settings.CpuTemperature, snapshot.CpuTemp, "CPU 温度", v => $"{v:0}°");
        Check("cpuLoad", settings.CpuUsage, snapshot.CpuLoad, "CPU 占用", v => $"{v:0}%");
        Check("memory", settings.MemoryUsage, snapshot.MemLoad, "内存占用", v => $"{v:0}%");
        Check("disk", settings.DiskUsage, snapshot.DiskUsedPercent, "系统盘占用", v => $"{v:0}%");
    }

    private async void TickAsync()
    {
        if (_disposed)
            return;
        if (Interlocked.Exchange(ref _ticking, 1) == 1)
            return;

        try
        {
            ReloadIfStale();
            var snapshot = await _sensors.ReadAsync().ConfigureAwait(false);
            Observe(snapshot);
            LastError = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            // 采集/文件类失败：下一轮再试，不升级成进程错误。
            LastError = e.Message;
        }
        catch (Exception e)
        {
            // 编程/状态错误不能只压成一行文本：保留完整异常并写到 Trace，避免被静默吞掉。
            LastError = e.ToString();
            LastException = e;
            System.Diagnostics.Trace.TraceError("AlertMonitor tick failed: " + e);
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private static bool IsRecoverable(Exception e)
        => e is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException
            or ObjectDisposedException;

    private void ReloadIfStale()
    {
        lock (_gate)
        {
            if (DateTime.Now - _settingsLoadedAt < SettingsFreshness)
                return;

            _settings = _store.Load();
            _settingsLoadedAt = DateTime.Now;
        }
    }

    private void Check(string id, AlertRule rule, float? value, string title, Func<float, string> format)
    {
        string? body = null;

        // 定时器线程（TickAsync）与 UI 线程（Observe）都会进来：状态字典统一在 _gate 下改。
        lock (_gate)
        {
            if (!rule.Enabled || value is not float v || float.IsNaN(v))
            {
                _since.Remove(id);
                _lastNotified.Remove(id);
                return;
            }

            var now = DateTime.Now;
            if (v < rule.Limit)
            {
                _since.Remove(id);
                _lastNotified.Remove(id);
                return;
            }

            if (!_since.TryGetValue(id, out var since))
            {
                _since[id] = now;
                return;
            }

            if ((now - since).TotalSeconds < SustainSeconds)
                return;
            if (!_settings.AlertRepeat && _lastNotified.ContainsKey(id))
                return;
            if (_lastNotified.TryGetValue(id, out var last) && now - last < RepeatWindow)
                return;

            _lastNotified[id] = now;
            body = $"已达 {format(v)}，上限 {format(rule.Limit)}，已持续 30 秒以上";
        }

        LastMessage = $"{title} {body}";
        _ = _notifier.NotifyAsync($"Fanito 提醒：{title}", body, urgent: true);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }
}