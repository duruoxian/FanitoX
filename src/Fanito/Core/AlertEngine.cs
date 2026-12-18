using Fanito.Models;

namespace Fanito.Core;

/// <summary>Fires a notification once a reading has stayed at or above its limit for 30 seconds.</summary>
public sealed class AlertEngine
{
    private const int SustainSeconds = 30;
    private const int RepeatMinutes = 5;
    private readonly Settings _settings;
    private readonly Dictionary<string, DateTime> _since = new();
    private readonly Dictionary<string, DateTime> _lastNotified = new();

    public AlertEngine(Settings settings) => _settings = settings;

    public void Evaluate(Snapshot snapshot, Action<string, string> notify)
    {
        var s = snapshot.Sample;
        Check("cpuTemp", _settings.CpuTemperature, s.CpuTemp, "CPU 温度", v => $"{v:0}°", notify);
        Check("cpuLoad", _settings.CpuUsage, s.CpuLoad, "CPU 占用", v => $"{v:0}%", notify);
        Check("memory", _settings.MemoryUsage, s.MemLoad, "内存占用", v => $"{v:0}%", notify);
        Check("disk", _settings.DiskUsage, s.DiskUsedPercent, "系统盘占用", v => $"{v:0}%", notify);
    }

    private void Check(string id, AlertRule rule, float? value, string title, Func<float, string> format, Action<string, string> notify)
    {
        if (!rule.Enabled || value is not float v || float.IsNaN(v))
        {
            _since.Remove(id);
            _lastNotified.Remove(id);
            return;
        }

        var now = DateTime.Now;
        if (v >= rule.Limit)
        {
            if (!_since.TryGetValue(id, out var since))
            {
                _since[id] = now;
                return;
            }

            if ((now - since).TotalSeconds < SustainSeconds)
                return;
            if (!_settings.AlertRepeat && _lastNotified.ContainsKey(id))
                return;
            if (_lastNotified.TryGetValue(id, out var last) && (now - last).TotalMinutes < RepeatMinutes)
                return;

            _lastNotified[id] = now;
            notify(title, $"已达 {format(v)}，上限 {format(rule.Limit)}，已持续 30 秒以上");
        }
        else
        {
            _since.Remove(id);
            _lastNotified.Remove(id);
        }
    }
}
