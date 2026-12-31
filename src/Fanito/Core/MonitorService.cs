using System.Diagnostics;
using System.IO;
using Fanito.Models;

namespace Fanito.Core;

public interface IDataSource
{
    string CpuName { get; }
    string GpuName { get; }
    string? Error { get; }
    double MemTotalGb { get; }
    double DiskTotalGb { get; }
    double DiskFreeGb { get; }
    void Read(Sample sample, List<FanInfo> fans, List<ProcInfo> topProcesses, DateTime now);
    void Close();
}

/// <summary>Real hardware: LibreHardwareMonitor, HP's BIOS mailbox for the fans, and the driver-free system counters.</summary>
public sealed class RealSource : IDataSource
{
    private static readonly string[] OmenHubProcesses = { "OmenCommandCenterBackground", "OmenCommandCenter" };
    private static readonly TimeSpan HpRetry = TimeSpan.FromSeconds(30);
    private readonly LhmReader _lhm = new();
    private readonly SystemMonitor _sys = new();
    private readonly Settings _settings;
    private readonly Dictionary<string, IFanControl> _controls = new();
    private readonly object _controlsSync = new();
    private readonly Dictionary<string, LhmFanControl> _lhmControls = new();
    private readonly List<ProcInfo> _top = new();
    private HpFanHub? _hp;
    private DateTime _lastProcAt = DateTime.MinValue;
    private DateTime _lastHubCheck = DateTime.MinValue;
    private DateTime _lastHpAttempt = DateTime.MinValue;
    private DateTime _lastFlagCheck = DateTime.MinValue;
    private bool _hubRunning;
    private bool _cpuTempEverSeen;
    private volatile bool _detailDemand = true;
    private bool _detailsWereActive = true;
    private int _reads;

    public void SetDetailDemand(bool enabled) => _detailDemand = enabled;

    public RealSource(Settings settings)
    {
        _settings = settings;
        _lhm.Open();
        EnsureHp();
        SyncControls();
    }

    /// <summary>Snapshot of the controllable fans: the poll thread replaces the table while the UI reads it.</summary>
    public IReadOnlyDictionary<string, IFanControl> Controls
    {
        get
        {
            lock (_controlsSync)
                return new Dictionary<string, IFanControl>(_controls);
        }
    }
    public string CpuName => _lhm.CpuName;
    public string GpuName => _lhm.GpuName;
    public string? Error { get; private set; }
    public string? FanError { get; private set; }
    public string? FanNote { get; private set; }
    public double MemTotalGb => _sys.MemTotalGb;
    public double DiskTotalGb => _sys.DiskTotalGb;
    public double DiskFreeGb => _sys.DiskFreeGb;

    /// <summary>
    /// Rebuilds the controllable-fan table from what the sensors report right now. Fans that appear after
    /// start-up get a control object and fans that vanished lose theirs, so the controller never writes a
    /// control that no longer exists.
    /// </summary>
    private void SyncControls()
    {
        lock (_controlsSync)
        {
            var seen = new HashSet<string>();
            foreach (var (id, control) in _lhm.Controls)
            {
                seen.Add(id);
                if (!_lhmControls.TryGetValue(id, out var wrapped) || !ReferenceEquals(wrapped.Control, control))
                    _lhmControls[id] = new LhmFanControl(id, control);
            }

            foreach (string id in _lhmControls.Keys.Where(id => !seen.Contains(id)).ToList())
                _lhmControls.Remove(id);

            _controls.Clear();
            foreach (var (id, wrapped) in _lhmControls)
                _controls[id] = wrapped;
            if (_hp is not null && _hp.SoftwareFanControl && HpBios.IsWritableBoard)
            {
                _controls[_hp.Cpu.Id] = _hp.Cpu;
                _controls[_hp.Gpu.Id] = _hp.Gpu;
            }
        }
    }

    /// <summary>
    /// Opens the HP mailbox, and keeps retrying: the first attempt after boot can fail while the WMI
    /// service is still starting, which used to leave the whole session read-only.
    /// </summary>
    private void EnsureHp()
    {
        if (_hp is not null || !Elevation.IsAdmin() || !HpBios.IsHpBoard)
            return;
        if (DateTime.Now - _lastHpAttempt < HpRetry)
            return;
        _lastHpAttempt = DateTime.Now;
        var hub = new HpFanHub();
        if (hub.Initialize())
            _hp = hub;
        else
            hub.Dispose();
    }

    public void Read(Sample sample, List<FanInfo> fans, List<ProcInfo> topProcesses, DateTime now)
    {
        _lhm.Read(sample, fans);
        _sys.Read(sample, now);

        if (Elevation.IsAdmin() && HpBios.IsHpBoard)
        {
            EnsureHp();
            // The firmware flag can read as false while the mailbox wakes up; retry it periodically.
            if (_hp is not null && !_hp.SoftwareFanControl && now - _lastFlagCheck >= HpRetry)
            {
                _lastFlagCheck = now;
                _hp.RefreshSoftwareFanControl();
            }
        }

        // After both sources read: new fans from the library and the HP mailbox controls appear together.
        SyncControls();

        if (_hp is not null)
        {
            if ((now - _lastHubCheck).TotalSeconds >= 5)
            {
                _hubRunning = IsOmenHubRunning();
                _lastHubCheck = now;
            }

            // Omen Gaming Hub talks to the same mailbox. By default we still drive the fans and just warn;
            // the user can opt out in settings if the two start overriding each other.
            bool pause = _hubRunning && _settings.PauseWhenOmenHubRuns;
            _hp.ReadFans(fans, writable: !pause);
            FanError = _hp.Error;
            FanNote = !_hubRunning
                ? null
                : pause
                    ? "Omen Gaming Hub 正在运行，按设置暂不控制风扇。"
                    // The panel shows the first sentence on one line and puts the rest in a tooltip.
                    : "Omen Gaming Hub 也在运行，它可能改掉这里设的风扇档位。风扇转速来回跳的话，请在设置里打开“检测到它时不控制风扇”，或退出它。";
        }
        else
        {
            FanError = null;
        }

        if (!_detailDemand)
        {
            if (_detailsWereActive)
            {
                _top.Clear();
                _sys.ResetProcessBaseline();
                _lastProcAt = DateTime.MinValue;
            }
            _detailsWereActive = false;
        }
        else if ((now - _lastProcAt).TotalMilliseconds >= 2000)
        {
            _detailsWereActive = true;
            _top.Clear();
            _top.AddRange(_sys.TopProcesses(now, 5));
            _lastProcAt = now;
        }

        topProcesses.AddRange(_top);

        _reads++;
        _cpuTempEverSeen |= sample.CpuTemp is not null;
        if (!_cpuTempEverSeen && _reads == 10 && _lhm.SwitchToPawnIo())
        {
            _cpuTempEverSeen = false;
            App.Log("switched hardware driver to PawnIO");
        }

        // Recomputed on every read, so a recovered sensor / driver stops showing the old failure.
        Error = _lhm.Error;
        if (Error is null && !_cpuTempEverSeen && _reads >= 15)
        {
            Error = Elevation.IsAdmin()
                ? "读不到 CPU 温度：传感器库的便携驱动没能加载（可能被杀毒软件拦截），机器上也没有可用的 PawnIO 驱动。"
                : "当前是普通权限运行，读不到 CPU 温度和功耗。以管理员身份启动 Fanito 即可读取。";
        }
    }

    private static bool IsOmenHubRunning()
    {
        try
        {
            foreach (string name in OmenHubProcesses)
            {
                var processes = Process.GetProcessesByName(name);
                bool found = processes.Length > 0;
                foreach (var process in processes)
                    process.Dispose();
                if (found)
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public void Close()
    {
        _hp?.Dispose();
        _lhm.Dispose();
    }
}

/// <summary>Deterministic fake readings driven by the clock, so the UI can be exercised without hardware or admin rights.</summary>
public sealed class DemoSource : IDataSource
{
    public string CpuName => "Intel Core i7-13620H（演示数据）";
    public string GpuName => "NVIDIA GeForce RTX 4060 Laptop GPU（演示）";
    public string? Error => null;
    public double MemTotalGb => 15.7;
    public double DiskTotalGb => 476.9;
    public double DiskFreeGb => 279.1;

    public void Read(Sample s, List<FanInfo> fans, List<ProcInfo> topProcesses, DateTime now)
    {
        double t = now.TimeOfDay.TotalSeconds;
        double w = 0.5 + 0.5 * Math.Sin(t / 37.0) * Math.Sin(t / 211.0 + 1.0);
        double gpu = Math.Max(0, Math.Sin(t / 97.0));

        s.CpuTemp = (float)(48 + 34 * w) + Noise(now, 0.6f);
        s.GpuTemp = (float)(40 + 28 * gpu) + Noise(now, 0.8f);
        s.SsdTemp = (float)(36 + 6 * Math.Abs(Math.Sin(t / 500.0)));
        s.BatteryTemp = (float)(29 + 2 * Math.Abs(Math.Sin(t / 800.0)));
        s.CpuLoad = (float)Math.Clamp(8 + 70 * w + 6 * Math.Sin(t / 3.1), 0, 100);
        s.CpuClockMhz = (float)(1200 + 3300 * w);
        s.GpuLoad = (float)Math.Clamp(2 + 60 * gpu, 0, 100);
        s.GpuClockMhz = (float)(210 + 2000 * gpu);
        s.GpuPowerW = (float)(4 + 88 * gpu);
        s.CpuPowerW = (float)(6 + 52 * w);
        s.MemLoad = (float)Math.Clamp(58 + 6 * Math.Sin(t / 240.0), 0, 100);
        s.MemUsedGb = Math.Round(s.MemLoad.Value / 100 * MemTotalGb, 1);
        s.NetDownBps = Math.Max(0, 900_000 * (0.3 + 0.7 * Math.Abs(Math.Sin(t / 13.0))));
        s.NetUpBps = Math.Max(0, 40_000 * (0.2 + 0.8 * Math.Abs(Math.Sin(t / 7.0))));
        s.DiskUsedPercent = (float)((DiskTotalGb - DiskFreeGb) / DiskTotalGb * 100);
        s.DiskReadBps = 2_000_000 * (0.2 + 0.8 * Math.Abs(Math.Sin(t / 5.0)));
        s.DiskWriteBps = 800_000 * (0.1 + 0.9 * Math.Abs(Math.Sin(t / 9.0)));
        s.OnAc = true;
        s.BatteryLevel = 100;
        s.BatteryHealthPercent = 85.8f;

        // Two chassis fans, like the HP Victus this was built on.
        double rpm = 1400 + 3100 * w;
        fans.Add(new FanInfo("demo:cpu", "CPU 风扇", (float)rpm, 400f, 4500f, null, true));
        fans.Add(new FanInfo("demo:gpu", "GPU 风扇", (float)(rpm * 0.92), 400f, 4500f, null, true));

        topProcesses.Add(new ProcInfo("chrome", (float)Math.Clamp(4 + 30 * w, 0, 100)));
        topProcesses.Add(new ProcInfo("Code", (float)Math.Clamp(2 + 14 * w, 0, 100)));
        topProcesses.Add(new ProcInfo("msedge", (float)Math.Clamp(1 + 9 * w, 0, 100)));
        topProcesses.Add(new ProcInfo("Steam", (float)Math.Clamp(1 + 5 * w, 0, 100)));
        topProcesses.Add(new ProcInfo("explorer", (float)Math.Clamp(0.4 + 1.5 * w, 0, 100)));
    }

    public void Close()
    {
    }

    private static float Noise(DateTime now, float amplitude)
        => amplitude * (float)((double)((ulong)now.Ticks / 500_000 * 2654435761 % 10007) / 10007 * 2 - 1);
}

public sealed class MonitorService : IDisposable
{
    private readonly Settings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IDataSource? _source;
    private Timer? _timer;
    private volatile bool _disposed;
    private volatile bool _detailDemand = true;

    public HistoryStore History { get; }
    private volatile Snapshot _latest = new() { Initializing = true };
    public Snapshot Latest => _latest;
    public bool IsDemo { get; }
    public IDataSource? Source => _source;
    public bool IsInitialized => _source is not null;
    public event Action<Snapshot>? Updated;

    /// <summary>Only the expanded UI needs per-process enumeration; sensors remain live.</summary>
    public void SetDetailDemand(bool enabled) => _detailDemand = enabled;

    public MonitorService(Settings settings, bool demo)
    {
        _settings = settings;
        IsDemo = demo;
        // Demo history is regenerated on every run, so it never touches the file on disk.
        History = new HistoryStore(demo ? null : Path.Combine(Settings.DefaultDir, "thermal-history.json"), load: false);
    }

    /// <summary>
    /// Opens the sensor backend and fills the history. Called from a background thread: the portable driver
    /// cleanup alone can sleep for seconds, and the panel must be on screen before that.
    /// </summary>
    public void Initialize()
    {
        IDataSource source = IsDemo ? new DemoSource() : new RealSource(_settings);
        var fake = new List<Sample>();
        if (IsDemo)
        {
            for (int i = 3600; i >= 1; i -= 2)
            {
                var sample = new Sample { Time = DateTime.Now.AddSeconds(-i) };
                var fans = new List<FanInfo>();
                source.Read(sample, fans, new List<ProcInfo>(), sample.Time);
                FillSample(sample, fans);
                fake.Add(sample);
            }
        }

        History.Load();

        Snapshot snapshot;
        _gate.Wait();
        try
        {
            if (_disposed)
            {
                source.Close();
                return;
            }

            _source = source;
            if (IsDemo)
                History.Prefill(fake);
            snapshot = PollCore();
        }
        finally
        {
            _gate.Release();
        }

        Updated?.Invoke(snapshot);
    }

    public void Start(int intervalMs)
    {
        _timer?.Dispose();
        int ms = Math.Clamp(intervalMs, 300, 5000);
        _timer = new Timer(OnTick, null, ms, ms);
    }

    public void Restart(int intervalMs) => Start(intervalMs);

    /// <summary>Replaces the initializing placeholder with a readable error when the backend cannot be opened.</summary>
    public void FailInitialization(string message)
    {
        var snapshot = new Snapshot
        {
            Sample = new Sample { Time = DateTime.Now },
            SensorError = message,
        };
        _latest = snapshot;
        Updated?.Invoke(snapshot);
    }

    /// <summary>One reading. Before <see cref="Initialize"/> has finished this returns the placeholder snapshot.</summary>
    public Snapshot Poll()
    {
        _gate.Wait();
        try
        {
            return PollCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Callers hold <see cref="_gate"/>.</summary>
    private Snapshot PollCore()
    {
        var source = _source;
        if (source is null)
            return Latest;

        var now = DateTime.Now;
        var sample = new Sample { Time = now };
        var fans = new List<FanInfo>();
        var top = new List<ProcInfo>();
        try
        {
            if (source is RealSource real)
                real.SetDetailDemand(_detailDemand);
            source.Read(sample, fans, top, now);
        }
        catch (Exception ex)
        {
            // Preserve the last known write permissions, never the old temperatures.
            var failed = new Snapshot
            {
                Sample = new Sample { Time = now },
                Fans = Latest.Fans,
                SensorError = "传感器采集失败：" + ex.Message,
            };
            _latest = failed;
            return failed;
        }
        FillSample(sample, fans);

        var snapshot = new Snapshot
        {
            Sample = sample,
            Fans = fans,
            TopProcesses = top,
            MemTotalGb = source.MemTotalGb,
            DiskTotalGb = source.DiskTotalGb,
            DiskFreeGb = source.DiskFreeGb,
            CpuName = source.CpuName,
            GpuName = source.GpuName,
            SensorError = source.Error,
            FanError = (source as RealSource)?.FanError,
            FanNote = (source as RealSource)?.FanNote,
        };
        History.Add(sample);
        History.MaybeSave(now, false);
        _latest = snapshot;
        return snapshot;
    }

    /// <summary>Derived values every sample needs, shared by the live poll and the demo prefill.</summary>
    internal static void FillSample(Sample sample, List<FanInfo> fans)
    {
        sample.ChipTemp = Max(sample.ChipTemp, Max(sample.CpuTemp, sample.GpuTemp));
        sample.TotalPowerW = !sample.OnAc ? sample.BatteryPowerW : Max(sample.CpuPowerW, sample.GpuPowerW, sum: true);
        sample.FanValues = fans.Select(f => f.Rpm ?? f.Percent ?? float.NaN).ToArray();
        sample.FanValuesArePercent = fans.Select(f => f.Rpm is null && f.Percent is not null).ToArray();
    }

    private static float? Max(float? a, float? b, bool sum = false)
    {
        if (a is null)
            return sum ? b : b;
        if (b is null)
            return a;
        return sum ? a + b : Math.Max(a.Value, b.Value);
    }

    private void OnTick(object? state)
    {
        if (_disposed || !_gate.Wait(0))
            return;
        try
        {
            if (_source is null)
                return;
            var snapshot = PollCore();
            Updated?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            App.Log("poll: " + ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stops the timer and waits for an in-flight poll before closing the sensor backend: the library can
    /// otherwise be closed underneath <c>hardware.Update()</c>, which is at best swallowed and at worst
    /// crashes on a native handle that was freed mid-call.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer?.Dispose();
        bool entered = _gate.Wait(TimeSpan.FromSeconds(15));
        try
        {
            var source = _source;
            _source = null;
            History.MaybeSave(DateTime.Now, true);
            if (source is not null)
                source.Close();
        }
        catch (Exception ex)
        {
            App.Log("close sensors: " + ex.Message);
        }
        finally
        {
            if (entered)
                _gate.Release();
        }
    }
}
