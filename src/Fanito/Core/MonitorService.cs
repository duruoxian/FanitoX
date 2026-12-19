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
    private readonly LhmReader _lhm = new();
    private readonly SystemMonitor _sys = new();
    private readonly HpFanHub? _hp;
    private readonly Settings _settings;
    private readonly Dictionary<string, IFanControl> _controls = new();
    private readonly List<ProcInfo> _top = new();
    private DateTime _lastProcAt = DateTime.MinValue;
    private DateTime _lastHubCheck = DateTime.MinValue;
    private bool _hubRunning;
    private bool _cpuTempEverSeen;
    private int _reads;

    public RealSource(Settings settings)
    {
        _settings = settings;
        _lhm.Open();
        foreach (var (id, control) in _lhm.Controls)
            _controls[id] = new LhmFanControl(id, control);

        if (Elevation.IsAdmin() && HpBios.IsHpBoard)
        {
            var hub = new HpFanHub();
            if (hub.Initialize())
            {
                _hp = hub;
                if (hub.SoftwareFanControl && HpBios.IsWritableBoard)
                {
                    _controls[hub.Cpu.Id] = hub.Cpu;
                    _controls[hub.Gpu.Id] = hub.Gpu;
                }
            }
            else
            {
                hub.Dispose();
            }
        }
    }

    public IReadOnlyDictionary<string, IFanControl> Controls => _controls;
    public string CpuName => _lhm.CpuName;
    public string GpuName => _lhm.GpuName;
    public string? Error { get; private set; }
    public string? FanNote { get; private set; }
    public double MemTotalGb => _sys.MemTotalGb;
    public double DiskTotalGb => _sys.DiskTotalGb;
    public double DiskFreeGb => _sys.DiskFreeGb;

    public void Read(Sample sample, List<FanInfo> fans, List<ProcInfo> topProcesses, DateTime now)
    {
        if (_lhm.Error is not null)
            Error = _lhm.Error;
        _lhm.Read(sample, fans);
        _sys.Read(sample, now);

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
            FanNote = !_hubRunning
                ? null
                : pause
                    ? "Omen Gaming Hub 正在运行，按设置暂不控制风扇。"
                    // The panel shows the first sentence on one line and puts the rest in a tooltip.
                    : "Omen Gaming Hub 也在运行，它可能改掉这里设的风扇档位。风扇转速来回跳的话，请在设置里打开“检测到它时不控制风扇”，或退出它。";
        }

        if ((now - _lastProcAt).TotalMilliseconds >= 2000)
        {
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

        if (Error is null && _reads == 15 && !_cpuTempEverSeen)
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
            return OmenHubProcesses.Any(name => Process.GetProcessesByName(name).Length > 0);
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
    private readonly IDataSource _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;
    private volatile bool _disposed;

    public HistoryStore History { get; }
    public Snapshot Latest { get; private set; } = new();
    public bool IsDemo { get; }
    public IDataSource Source => _source;
    public event Action<Snapshot>? Updated;

    public MonitorService(Settings settings, bool demo)
    {
        IsDemo = demo;
        _source = demo ? new DemoSource() : new RealSource(settings);
        // Demo history is regenerated on every run, so it never touches the file on disk.
        History = new HistoryStore(demo ? null : Path.Combine(Settings.DefaultDir, "thermal-history.json"));
        if (demo)
        {
            var fake = new List<Sample>();
            for (int i = 3600; i >= 1; i -= 2)
            {
                var sample = new Sample { Time = DateTime.Now.AddSeconds(-i) };
                var fans = new List<FanInfo>();
                _source.Read(sample, fans, new List<ProcInfo>(), sample.Time);
                sample.ChipTemp = Max(sample.CpuTemp, sample.GpuTemp);
                sample.FanValues = fans.Select(fan => fan.Rpm ?? fan.Percent ?? float.NaN).ToArray();
                fake.Add(sample);
            }

            History.Prefill(fake);
        }

        Latest = Poll();
    }

    public void Start(int intervalMs)
    {
        _timer?.Dispose();
        int ms = Math.Clamp(intervalMs, 300, 5000);
        _timer = new Timer(OnTick, null, ms, ms);
    }

    public void Restart(int intervalMs) => Start(intervalMs);

    public Snapshot Poll()
    {
        var now = DateTime.Now;
        var sample = new Sample { Time = now };
        var fans = new List<FanInfo>();
        var top = new List<ProcInfo>();
        _source.Read(sample, fans, top, now);

        sample.ChipTemp = Max(sample.CpuTemp, sample.GpuTemp);
        sample.TotalPowerW = !sample.OnAc ? sample.BatteryPowerW : Max(sample.CpuPowerW, sample.GpuPowerW, sum: true);
        sample.FanValues = fans.Select(f => f.Rpm ?? f.Percent ?? float.NaN).ToArray();

        var snapshot = new Snapshot
        {
            Sample = sample,
            Fans = fans,
            TopProcesses = top,
            MemTotalGb = _source.MemTotalGb,
            DiskTotalGb = _source.DiskTotalGb,
            DiskFreeGb = _source.DiskFreeGb,
            CpuName = _source.CpuName,
            GpuName = _source.GpuName,
            SensorError = _source.Error,
            FanNote = (_source as RealSource)?.FanNote,
        };
        History.Add(sample);
        History.MaybeSave(now, false);
        Latest = snapshot;
        return snapshot;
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
            var snapshot = Poll();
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

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer?.Dispose();
        History.MaybeSave(DateTime.Now, true);
        try
        {
            _source.Close();
        }
        catch
        {
        }
    }
}
