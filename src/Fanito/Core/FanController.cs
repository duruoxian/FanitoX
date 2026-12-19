using Fanito.Models;

namespace Fanito.Core;

/// <summary>Drives every controllable fan: auto, a temperature curve, or manual with an optional hand-back timer.</summary>
public sealed class FanController : IDisposable
{
    public const float EmergencyTempC = 95f;
    private static readonly Dictionary<string, IFanControl> NoControls = new();
    // HP's mailbox drops the user-defined fan state after 120 s, so it has to be re-armed well inside that.
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(60);
    private readonly Settings _settings;
    private readonly MonitorService _monitor;
    private readonly Dictionary<string, float> _applied = new();
    private Timer? _timer;
    private DateTime _manualSince = DateTime.MinValue;
    private DateTime _lastApply = DateTime.MinValue;
    private FanMode _mode;

    public FanMode Mode => _mode;
    public event Action<FanMode>? ModeChanged;

    public FanController(Settings settings, MonitorService monitor)
    {
        _settings = settings;
        _monitor = monitor;
    }

    public void Start() => _timer = new Timer(_ => TickSafely(), null, 2000, 2000);

    public void SetMode(FanMode mode)
    {
        if (mode == _mode)
            return;
        _mode = mode;
        if (mode == FanMode.Manual)
            _manualSince = DateTime.Now;
        Apply(force: true);
        ModeChanged?.Invoke(mode);
    }

    public void SetManual(string fanId, float percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (_settings.LinkFans)
        {
            var ids = _monitor.Latest.Fans.Where(f => f.Controllable).Select(f => f.Id).ToList();
            if (ids.Count == 0)
                ids.Add(fanId);
            foreach (var id in ids)
                _settings.ManualSpeeds[id] = percent;
        }
        else
        {
            _settings.ManualSpeeds[fanId] = percent;
        }

        if (_mode != FanMode.Manual)
            SetMode(FanMode.Manual);
        else if ((DateTime.Now - _lastApply).TotalMilliseconds >= 400)
            Apply(force: true);
    }

    /// <summary>Current target percent per fan id, for drawing the target markers.</summary>
    public Dictionary<string, float> Targets()
    {
        var result = new Dictionary<string, float>();
        var controls = Controls;
        if (_mode == FanMode.Auto || controls.Count == 0)
            return result;

        float curveValue = CurveTarget();
        bool critical = _monitor.Latest.Sample.ChipTemp is float temp && temp >= EmergencyTempC;
        foreach (var (id, control) in controls)
        {
            float target = _mode == FanMode.Manual ? _settings.ManualSpeeds.GetValueOrDefault(id, 50f) : curveValue;
            if (critical)
                target = 100f;
            result[id] = Math.Clamp(target, control.MinPercent, control.MaxPercent);
        }

        return result;
    }

    /// <summary>Hands every fan back to the firmware. Called on mode Auto, on exit and on shutdown.</summary>
    public void ReleaseAll()
    {
        foreach (var control in Controls.Values)
        {
            try
            {
                control.Release();
            }
            catch (Exception ex)
            {
                App.Log("fan release: " + ex.Message);
            }
        }

        _applied.Clear();
    }

    private IReadOnlyDictionary<string, IFanControl> Controls => (_monitor.Source as RealSource)?.Controls ?? NoControls;

    private float CurveTarget()
    {
        string name = _mode switch { FanMode.Quiet => "Quiet", FanMode.Strong => "Strong", _ => "Balanced" };
        if (!_settings.Curves.TryGetValue(name, out var curve))
            return 50f;
        return _monitor.Latest.Sample.ChipTemp is float temp ? curve.Evaluate(temp) : 100f;
    }

    private void Apply(bool force)
    {
        var controls = Controls;
        if (controls.Count == 0)
            return;
        if (_mode == FanMode.Auto)
        {
            ReleaseAll();
            return;
        }

        // Nobody owns the fans right now (e.g. Omen Gaming Hub is running): stop writing and let the
        // firmware's own timeout end our state rather than fighting over the mailbox.
        if (!_monitor.Latest.HasControllableFan)
            return;

        float? temp = _monitor.Latest.Sample.ChipTemp;
        float curveValue = CurveTarget();
        // HP's mailbox state expires after 120 s, so re-send the levels even when nothing changed.
        bool keepAlive = DateTime.Now - _lastApply >= KeepAlive;
        foreach (var (id, control) in controls)
        {
            float target = _mode == FanMode.Manual ? _settings.ManualSpeeds.GetValueOrDefault(id, 50f) : curveValue;
            // Safety net the firmware would otherwise provide: never hold the fans low while the chip is critical.
            if (temp is float t && t >= EmergencyTempC)
                target = 100f;
            target = Math.Clamp(target, control.MinPercent, control.MaxPercent);
            try
            {
                if (force || keepAlive || !_applied.TryGetValue(id, out float last) || Math.Abs(last - target) >= 1f)
                {
                    control.Set(target);
                    _applied[id] = target;
                }
            }
            catch (Exception ex)
            {
                App.Log("fan set " + id + ": " + ex.Message);
            }
        }

        _lastApply = DateTime.Now;
    }

    private void TickSafely()
    {
        try
        {
            if (!_monitor.Latest.HasControllableFan)
                return;
            if (_mode == FanMode.Manual && _settings.HandBack != HandBack.Never)
            {
                double minutes = _settings.HandBack switch { HandBack.Minutes15 => 15, HandBack.Minutes60 => 60, _ => 30 };
                if ((DateTime.Now - _manualSince).TotalMinutes >= minutes)
                    SetMode(FanMode.Auto);
            }

            Apply(force: false);
        }
        catch (Exception ex)
        {
            App.Log("fan: " + ex.Message);
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        ReleaseAll();
    }
}
