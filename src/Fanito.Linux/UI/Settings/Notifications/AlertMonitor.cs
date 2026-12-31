using Fanito.Core;

namespace Fanito.UI.Settings.Notifications;

/// <summary>
/// 超限提醒。规则语义与 Windows 版 Core/AlertEngine.cs 一致：
/// 读数连续 30 秒达到或超过阈值才通知，同一项 5 分钟内不重复（重复开关关掉时只通知一次）。
///
/// 面板隐藏后仍由同一后台采样任务推送读数。
/// </summary>
public sealed class AlertMonitor : IDisposable
{
    private const int SustainSeconds = 30;
    private static readonly TimeSpan SettingsFreshness = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(5);

    private readonly ISettingsStore _store;
    private readonly IAlertNotifier _notifier;
    private readonly Dictionary<string, DateTime> _since = new();
    private readonly Dictionary<string, DateTime> _lastNotified = new();
    private readonly object _gate = new();
    private AppSettings _settings;
    private DateTime _settingsLoadedAt = DateTime.MinValue;
    private bool _disposed;

    public AlertMonitor(ISettingsStore store, IAlertNotifier notifier)
    {
        _store = store;
        _notifier = notifier;
        _settings = store.Load();
        _settingsLoadedAt = DateTime.Now;
    }

    /// <summary>最近一次评估出的提醒文案，供设置页显示「上一次提醒」。</summary>
    public string? LastMessage { get; private set; }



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
        if (_disposed) return;
        ReloadIfStale();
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
    }
}