using Fanito.Models;

namespace Fanito.Core;

/// <summary>Drives every controllable fan: auto, a temperature curve, or manual with an optional hand-back timer.</summary>
public sealed class FanController : IDisposable
{
    public const float EmergencyTempC = 95f;
    private static readonly Dictionary<string, IFanControl> NoControls = new();
    private static readonly TimeSpan MaxSampleAge = TimeSpan.FromSeconds(10);
    private readonly Func<DateTime> _now;
    private readonly Func<Snapshot> _latest;
    private readonly Func<IReadOnlyDictionary<string, IFanControl>> _controls;
    private Snapshot? _previous;
    private bool _protect;
    private int _coolFrames;
    private static readonly TimeSpan ManualWriteStep = TimeSpan.FromMilliseconds(400);

    // The UI thread and the poll/write timer both touch the mode, the targets and the settings, so every
    // read and write of that state happens under this lock.
    private readonly object _sync = new();
    private readonly Settings _settings;
    private readonly MonitorService? _monitor;
    private readonly Dictionary<string, float> _applied = new();
    private readonly AutoResetEvent _writeSignal = new(false);
    private Timer? _timer;
    private Timer? _debounce;
    private Thread? _writer;
    private DateTime _manualSince = DateTime.MinValue;
    private DateTime _lastAttempt = DateTime.MinValue;
    private FanMode _mode = FanMode.Auto;
    // Set when the fans have been handed back to the firmware; the periodic tick must not take them again.
    private bool _released;
    private int _forceRequested;
    private volatile bool _disposed;

    public FanMode Mode
    {
        get
        {
            lock (_sync)
                return _mode;
        }
    }

    public event Action<FanMode>? ModeChanged;

    /// <summary>Read-only presentation state; querying it never changes the protection hysteresis.</summary>
    public bool ProtectionActive
    {
        get { lock (_sync) return _protect && !_released && _mode != FanMode.Auto; }
    }

    public FanController(Settings settings, MonitorService monitor)
        : this(settings, () => monitor.Latest,
            () => monitor.Source is RealSource real ? real.Controls : NoControls, () => DateTime.Now)
    {
        _monitor = monitor;
        monitor.Updated += OnSample;
    }

    internal FanController(Settings settings, Func<Snapshot> latest,
        Func<IReadOnlyDictionary<string, IFanControl>> controls, Func<DateTime> now)
    {
        _settings = settings;
        _latest = latest;
        _controls = controls;
        _now = now;
    }

    private void OnSample(Snapshot snapshot)
    {
        lock (_sync)
        {
            if (_disposed || _released || _mode == FanMode.Auto)
                return;
            bool previous = _protect;
            if (Protect(snapshot, _now()) != previous)
                RequestApply(force: true);
        }
    }

    // Called under _sync. A stale frame (including after sleep) cannot count towards recovery.
    private bool Protect(Snapshot snapshot, DateTime now)
    {
        var sample = snapshot.Sample;
        var age = now - sample.Time;
        bool distinct = !ReferenceEquals(snapshot, _previous);
        bool gap = _previous != null && (sample.Time - _previous.Sample.Time > MaxSampleAge
            || sample.Time < _previous.Sample.Time);
        _previous = snapshot;
        if (gap || snapshot.SensorError != null || age < TimeSpan.Zero || age > MaxSampleAge
            || sample.CpuTemp is not (> 0 and < EmergencyTempC)
            || sample.ChipTemp is not (> 0 and < EmergencyTempC))
        {
            _protect = true;
            _coolFrames = 0;
        }
        else if (_protect && distinct)
        {
            _coolFrames = sample.ChipTemp < 90 ? _coolFrames + 1 : 0;
            if (_coolFrames >= 2)
                _protect = false;
        }
        return _protect;
    }

    public void Start()
    {
        _timer = new Timer(_ => TickSafely(), null, 2000, 2000);
        // Fan writes talk to the BIOS/WMI mailbox and take milliseconds each. They run on their own thread
        // so a slider drag or a mode click never blocks the dispatcher.
        _writer = new Thread(WriteLoop)
        {
            IsBackground = true,
            Name = "fan-writer",
        };
        _writer.Start();
    }

    public void SetMode(FanMode mode)
    {
        bool notify;
        lock (_sync)
        {
            if (mode == FanMode.Manual)
            {
                // Entering manual (from auto, or after a hand-back) starts a new hand-back period.
                _manualSince = _now();
                _released = false;
                notify = _mode != mode;
                _mode = mode;
            }
            else
            {
                if (mode == _mode && !_released)
                    return;
                _mode = mode;
                // Auto hands the fans back; the other presets keep driving them.
                _released = mode == FanMode.Auto;
                notify = true;
            }
        }

        RequestApply(force: true);
        if (notify)
            ModeChanged?.Invoke(mode);
    }

    public void SetManual(string fanId, float percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        bool becameManual;
        bool immediate;
        TimeSpan wait = ManualWriteStep;
        lock (_sync)
        {
            IReadOnlyList<string> ids;
            if (_settings.LinkFans)
            {
                ids = _latest().Fans.Where(f => f.Controllable).Select(f => f.Id).ToList();
                if (ids.Count == 0)
                    ids = new[] { fanId };
            }
            else
            {
                ids = new[] { fanId };
            }

            foreach (string id in ids)
                _settings.ManualSpeeds[id] = percent;

            becameManual = _mode != FanMode.Manual || _released;
            _mode = FanMode.Manual;
            _released = false;
            // Every slider move restarts the hand-back clock, not only the first one.
            _manualSince = _now();
            TimeSpan sinceApply = _now() - _lastAttempt;
            immediate = becameManual || sinceApply < TimeSpan.Zero || sinceApply >= ManualWriteStep;
            if (!immediate)
                wait = ManualWriteStep - sinceApply;
        }

        if (immediate)
            RequestApply(force: true);
        else
            ScheduleApply(wait, force: true);
        if (becameManual)
            ModeChanged?.Invoke(FanMode.Manual);
    }

    /// <summary>Target percent this fan was last given, for the manual slider; read under the controller lock.</summary>
    public float ManualSpeed(string fanId)
    {
        lock (_sync)
            return _settings.ManualSpeeds.GetValueOrDefault(fanId, 50f);
    }

    internal (float Minimum, float Maximum) ManualRange(string fanId)
    {
        if (!Controls.TryGetValue(fanId, out var fan))
            return (0, 100);
        return (fan.MinPercent, fan.MaxPercent);
    }

    /// <summary>Current target percent per fan id, for drawing the target markers.</summary>
    public Dictionary<string, float> Targets()
    {
        lock (_sync)
        {
            var result = new Dictionary<string, float>();
            var controls = Controls;
            if (_mode == FanMode.Auto || _released || controls.Count == 0)
                return result;

            var snapshot = _latest();
            float curveValue = CurveTarget(snapshot);
            bool critical = Protect(snapshot, _now());
            foreach (var (id, control) in controls)
            {
                float target = _mode == FanMode.Manual ? _settings.ManualSpeeds.GetValueOrDefault(id, 50f) : curveValue;
                if (critical)
                    target = 100f;
                result[id] = ClampPercent(target, control);
            }

            return result;
        }
    }

    /// <summary>Hands every fan back to the firmware and stops the controller from taking them again.</summary>
    public void ReleaseAll()
    {
        lock (_sync)
        {
            _released = true;
            _applied.Clear();
        }

        Release();
    }

    private IReadOnlyDictionary<string, IFanControl> Controls => _controls();

    private float CurveTarget(Snapshot snapshot)
    {
        string name = _mode switch { FanMode.Quiet => "Quiet", FanMode.Strong => "Strong", _ => "Balanced" };
        if (!_settings.Curves.TryGetValue(name, out var curve))
            return 50f;
        return snapshot.Sample.ChipTemp is float temp ? curve.Evaluate(temp) : 100f;
    }

    private static float ClampPercent(float value, IFanControl control)
    {
        // A firmware table with a MaxLevel below the floor level gives min > max, which Math.Clamp rejects.
        float low = Math.Min(control.MinPercent, control.MaxPercent);
        float high = Math.Max(control.MinPercent, control.MaxPercent);
        return Math.Clamp(value, low, high);
    }

    private void RequestApply(bool force)
    {
        if (_disposed)
            return;
        if (force)
            Interlocked.Exchange(ref _forceRequested, 1);
        _writeSignal.Set();
    }

    private void ScheduleApply(TimeSpan delay, bool force)
    {
        if (_disposed)
            return;
        _debounce?.Dispose();
        if (delay < TimeSpan.Zero)
            delay = TimeSpan.Zero;
        _debounce = new Timer(_ => RequestApply(force), null, delay, Timeout.InfiniteTimeSpan);
    }

    private void WriteLoop()
    {
        while (true)
        {
            _writeSignal.WaitOne();
            if (_disposed)
                return;
            bool force = Interlocked.Exchange(ref _forceRequested, 0) == 1;
            try
            {
                Apply(force);
            }
            catch (Exception ex)
            {
                App.Log("fan apply: " + ex.Message);
            }
        }
    }

    internal void Apply(bool force)
    {
        var controls = Controls;
        if (controls.Count == 0)
            return;

        bool handBack;
        var plan = new List<(string Id, IFanControl Control, float Target)>();
        DateTime now;
        lock (_sync)
        {
            var snapshot = _latest();
            now = _now();
            // Respect the user's opt-out when Omen Gaming Hub owns the mailbox.
            if (!snapshot.HasControllableFan)
                return;
            handBack = _mode == FanMode.Auto || _released;
            if (!handBack)
            {
                bool critical = Protect(snapshot, now);
                float curveValue = CurveTarget(snapshot);
                foreach (var (id, control) in controls)
                {
                    if (!snapshot.Fans.Any(f => f.Id == id && f.Controllable))
                        continue;
                    float target = _mode == FanMode.Manual ? _settings.ManualSpeeds.GetValueOrDefault(id, 50f) : curveValue;
                    // Safety net the firmware would otherwise provide: never hold the fans low while the chip is critical.
                    if (critical)
                        target = 100f;
                    target = ClampPercent(target, control);
                    if (force || control.RequiresRefresh || !_applied.TryGetValue(id, out float last) || Math.Abs(last - target) >= 1f)
                        plan.Add((id, control, target));
                }
            }
        }

        if (handBack)
        {
            Release();
            return;
        }

        var written = new List<(string Id, float Target)>(plan.Count);
        foreach (var (id, control, target) in plan)
        {
            try
            {
                control.Set(target);
                // HP queues and confirms writes in the shared hub. Never cache an
                // unconfirmed request as successful here.
                if (!control.RequiresRefresh)
                    written.Add((id, target));
            }
            catch (Exception ex)
            {
                App.Log("fan set " + id + ": " + ex.Message);
            }
        }

        lock (_sync)
        {
            foreach (var (id, target) in written)
                _applied[id] = target;
            if (plan.Count > 0 && (force || written.Count > 0))
                _lastAttempt = now;
        }
    }

    /// <summary>Releases the firmware state; writes run outside the lock, but never on the UI thread.</summary>
    private void Release()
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

        lock (_sync)
        {
            _applied.Clear();
            _lastAttempt = _now();
        }
    }

    private void TickSafely()
    {
        try
        {
            // After a release (exit, or the hand-back below) the tick must leave the firmware alone.
            if (_disposed || _released)
                return;

            bool handBack = false;
            lock (_sync)
            {
                if (_mode == FanMode.Manual && _settings.HandBack != HandBack.Never)
                {
                    double minutes = _settings.HandBack switch { HandBack.Minutes15 => 15, HandBack.Minutes60 => 60, _ => 30 };
                    handBack = (_now() - _manualSince).TotalMinutes >= minutes;
                }
            }

            if (handBack)
                SetMode(FanMode.Auto);
            else
                RequestApply(force: false);
        }
        catch (Exception ex)
        {
            App.Log("fan: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_monitor != null)
            _monitor.Updated -= OnSample;
        _timer?.Dispose();
        _debounce?.Dispose();
        // Let the writer finish its current mailbox write, then hand the fans back once from this thread.
        _writeSignal.Set();
        try
        {
            _writer?.Join(TimeSpan.FromSeconds(3));
        }
        catch (ThreadStateException)
        {
        }

        ReleaseAll();
    }
}
