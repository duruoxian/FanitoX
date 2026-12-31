using Fanito.Models;
using LibreHardwareMonitor.Hardware;

namespace Fanito.Core;

/// <summary>One fan the controller can drive. Percent is relative to the fan's full range.</summary>
public interface IFanControl
{
    string Id { get; }
    float MinPercent { get; }
    float MaxPercent { get; }
    // Some controls need a periodic check even for an unchanged target.
    bool RequiresRefresh => false;

    /// <summary>Applies a percent. Only called outside Auto mode; called again with the same value as a keep-alive.</summary>
    void Set(float percent);

    /// <summary>Hands the fan back to the firmware.</summary>
    void Release();
}

public sealed class LhmFanControl : IFanControl
{
    private readonly IControl _control;
    private float? _last;

    public LhmFanControl(string id, IControl control)
    {
        Id = id;
        _control = control;
    }

    public string Id { get; }
    /// <summary>The sensor's control object; lets the owner detect a replaced sensor without rebuilding all controls.</summary>
    internal IControl Control => _control;
    public float MinPercent => _control.MinSoftwareValue;
    public float MaxPercent => Math.Max(_control.MinSoftwareValue, _control.MaxSoftwareValue);

    public void Set(float percent)
    {
        // The library has no state to keep alive, so a repeated value needs no write.
        if (percent == _last)
            return;
        _control.SetSoftware(percent);
        _last = percent;
    }

    public void Release()
    {
        _last = null;
        if (_control.ControlMode == ControlMode.Software)
            _control.SetDefault();
    }
}

/// <summary>
/// Fan access through HP's BIOS mailbox. Both Victus fans are written together, so the two controls share
/// the latest desired levels and the hub coalesces their writes.
///
/// Write strategy, measured on a Victus 16-r0xxx: the full sequence (0x10, max-fan off, levels) enters the
/// firmware's "user defined" fan state, a bare level write changes the speed while that state is ours,
/// and 0x10 re-arms it (the firmware drops the state after 120 s). Sending the full sequence twice within
/// a few seconds once made the firmware drop the state, so it is only used to enter and to release.
/// </summary>
public sealed class HpFanHub : IDisposable
{
    /// <summary>Lowest manual target ever sent (about 1800 rpm). Level 0 means automatic and is only used to release.</summary>
    public const int FloorLevel = 18;
    private const int DefaultMaxLevel = 58;
    private const int FallingRpm = 150;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan MaintainInterval = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly IHpMailbox _bios;
    private readonly TimeProvider _clock;
    private readonly Action<string> _log;
    private long _lastRenewal;
    private bool _disposed;
    private readonly object _sync = new();
    private byte _desiredCpu, _desiredGpu, _writtenCpu, _writtenGpu;
    private int _maxLevel = DefaultMaxLevel;
    private int _minLevel;
    private bool _softwareFanControl;
    private bool _alive;
    private bool _active;
    private int _offTargetReads;
    private int _seenMaxCpu, _seenMaxGpu, _prevCpu = -1, _prevGpu = -1;
    private long? _lastWrite;
    private Timer? _pending;
    private byte[]? _lastSpeeds;
    private string? _readError;
    private string? _writeError;

    public HpFanHub() : this(new HpBios(), TimeProvider.System, App.Log) { }

    internal HpFanHub(IHpMailbox bios, TimeProvider clock, Action<string> log)
    {
        _bios = bios;
        _clock = clock;
        _log = log;
        Cpu = new Level(this, isCpu: true);
        Gpu = new Level(this, isCpu: false);
    }

    public IFanControl Cpu { get; }
    public IFanControl Gpu { get; }
    /// <summary>Last read or write failure of the mailbox; cleared only when the matching call succeeds again.</summary>
    public string? Error => _maxLevel < FloorLevel
        ? $"固件风扇最高档 {_maxLevel} 低于安全下限 {FloorLevel}，仅监测转速。"
        : _writeError ?? _readError;
    public FanTable? Table { get; private set; }
    public bool SoftwareFanControl => _softwareFanControl && _maxLevel >= FloorLevel;
    private TimeSpan SinceWrite => _lastWrite is long timestamp
        ? _clock.GetElapsedTime(timestamp) : TimeSpan.MaxValue;

    /// <summary>Reads the static fan information once. True when the mailbox answered.</summary>
    public bool Initialize()
    {
        lock (_sync)
        {
            try
            {
                _softwareFanControl = _bios.ReadSoftwareFanControl();
                Table = _bios.ReadFanTable();
                if (Table is not null)
                {
                    _maxLevel = Math.Max(1, Table.MaxLevel);
                    _minLevel = Math.Clamp(Table.MinLevel, 0, _maxLevel);
                }

                _alive = _bios.ReadFanSpeeds() is not null || Table is not null;
            }
            catch (Exception ex)
            {
                _log("hp init: " + ex.Message);
                _alive = false;
            }
        }

        if (!_alive)
            _log("hp mailbox unavailable: " + _bios.LastError);
        return _alive;
    }

    /// <summary>
    /// Adds the two fans with their current speeds. A failed read keeps the last known speeds in the list
    /// (and reports the failure through <see cref="Error"/>) instead of making both fan rows disappear.
    /// </summary>
    public bool ReadFans(List<FanInfo> fans, bool writable)
    {
        byte[]? speeds = _bios.ReadFanSpeeds();
        bool ok = speeds is not null;
        if (speeds is not null)
        {
            _lastSpeeds = speeds;
            Verify(speeds);
            _readError = null;
        }
        else
        {
            _readError = "读不到风扇转速：" + (_bios.LastError ?? "BIOS 信箱没有响应");
            speeds = _lastSpeeds;
        }

        if (speeds is not { Length: >= 2 })
            return false;

        bool controllable = SoftwareFanControl && writable;
        float minRpm = _minLevel * 100f, maxRpm = _maxLevel * 100f;
        fans.Add(new FanInfo(Cpu.Id, "CPU 风扇", speeds[0] * 100f, minRpm, maxRpm, null, controllable));
        fans.Add(new FanInfo(Gpu.Id, "GPU 风扇", speeds[1] * 100f, minRpm, maxRpm, null, controllable));
        return ok;
    }

    /// <summary>
    /// Re-reads the firmware's "software fan control" bit. The first read after boot can fail while the
    /// mailbox is still waking up; without this the session would stay read-only.
    /// </summary>
    public void RefreshSoftwareFanControl()
    {
        lock (_sync)
        {
            if (_softwareFanControl || !_alive)
                return;
            if (_bios.ReadSoftwareFanControl())
            {
                _softwareFanControl = true;
            }
        }
    }

    /// <summary>
    /// While we hold the fans their speed should settle near what we asked for. A fan may legitimately sit
    /// below its target (it is still ramping up, or the target is past what the hardware can do), so what
    /// counts is a fan that has dropped away from the speed it had already reached: that means the
    /// firmware dropped our state. Stop assuming it is ours and enter again.
    /// </summary>
    private void Verify(byte[] speeds)
    {
        lock (_sync)
        {
            int cpu = speeds[0] * 100, gpu = speeds.Length > 1 ? speeds[1] * 100 : 0;
            if (!_active || SinceWrite < SettleTime)
            {
                _seenMaxCpu = _seenMaxGpu = 0;
                _prevCpu = _prevGpu = -1;
                _offTargetReads = 0;
                return;
            }

            _seenMaxCpu = Math.Max(_seenMaxCpu, cpu);
            _seenMaxGpu = Math.Max(_seenMaxGpu, gpu);
            bool cpuFalling = _prevCpu >= 0 && _prevCpu - cpu > FallingRpm;
            bool gpuFalling = _prevGpu >= 0 && _prevGpu - gpu > FallingRpm;
            _prevCpu = cpu;
            _prevGpu = gpu;

            // The tolerance follows the level we asked for: at the 18 % floor (-600 rpm) the old fixed
            // 600 rpm window already covered a fifth of the range and misread slow fans as lost.
            int cpuTarget = _writtenCpu * 100, gpuTarget = _writtenGpu * 100;
            int cpuLimit = Math.Max(FallingRpm, cpuTarget / 4), gpuLimit = Math.Max(FallingRpm, gpuTarget / 4);
            bool lostCpu = _writtenCpu > 0 && cpu < cpuTarget - cpuLimit && (cpuFalling || cpu < _seenMaxCpu * 0.9);
            bool lostGpu = _writtenGpu > 0 && gpu < gpuTarget - gpuLimit && (gpuFalling || gpu < _seenMaxGpu * 0.9);
            _offTargetReads = lostCpu || lostGpu ? _offTargetReads + 1 : 0;
            if (_offTargetReads < 3)
                return;

            _log($"fans below target (cpu {cpu} vs {cpuTarget}, gpu {gpu} vs {gpuTarget}); re-entering user-defined state");
            _offTargetReads = 0;
            _active = false;
            // The next writer tick checks permissions before re-entering, even at a constant target.
        }
    }

    internal void Request(bool cpu, float percent)
    {
        lock (_sync)
        {
            if (!SoftwareFanControl || _disposed)
                return;
            byte level = (byte)Math.Clamp(Math.Round(percent / 100f * _maxLevel), FloorLevel, _maxLevel);
            if (cpu)
                _desiredCpu = level;
            else
                _desiredGpu = level;
            Flush(force: percent >= 100);
        }
    }

    internal void Release(bool cpu)
    {
        lock (_sync)
        {
            if (cpu)
                _desiredCpu = 0;
            else
                _desiredGpu = 0;
            Flush(force: true);
        }
    }

    private void Flush(bool force)
    {
        if (_disposed || !SoftwareFanControl)
            return;
        bool changed = _desiredCpu != _writtenCpu || _desiredGpu != _writtenGpu;
        bool bothAuto = _desiredCpu == 0 && _desiredGpu == 0;
        // A bare level change does not renew the 120 s firmware lease.
        TimeSpan elapsed = _clock.GetElapsedTime(_lastRenewal);
        if (elapsed >= TimeSpan.FromSeconds(120))
            _active = false; // e.g. resumed after the mailbox timed out
        bool renew = _active && !bothAuto && elapsed >= MaintainInterval;
        if (!changed && !renew && (_active || bothAuto) && _writeError is null)
            return;
        if (changed && !renew && !force && SinceWrite < Debounce)
        {
            // A slider drag arrives as a burst; don't hammer the mailbox for every pixel.
            _pending?.Dispose();
            _pending = new Timer(_ => { lock (_sync) Flush(force: true); }, null, Debounce, Timeout.InfiniteTimeSpan);
            return;
        }

        _pending?.Dispose();
        _pending = null;
        bool entering = !_active && !bothAuto;
        bool applied = Write(bothAuto, renew);
        if (applied)
        {
            _writtenCpu = _desiredCpu;
            _writtenGpu = _desiredGpu;
            _lastWrite = _clock.GetTimestamp();
            if (entering || renew)
                _lastRenewal = _lastWrite.Value;
            _active = !bothAuto;
            _writeError = null;
        }
        else
        {
            _writeError = "风扇档位写入失败：" + (_bios.LastError ?? "BIOS 信箱没有响应");
        }
    }

    /// <summary>Writes the levels with a small, bounded number of retries; a mailbox write can fail transiently.</summary>
    private bool Write(bool bothAuto, bool renew)
    {
        // The full sequence (0x10 + max-fan off + levels) is only used to enter the state, and repeating it
        // too often makes the firmware drop that state, so it gets a single retry.
        int attempts = !_active || bothAuto ? 2 : 3;
        for (int attempt = 1; ; attempt++)
        {
            bool ok = !_active || bothAuto
                ? _bios.WriteLevels(_desiredCpu, _desiredGpu)
                : renew
                    ? _bios.MaintainLevels(_desiredCpu, _desiredGpu)
                    : _bios.WriteFanLevels(_desiredCpu, _desiredGpu);
            if (ok)
                return true;
            if (attempt >= attempts)
            {
                _log("hp fan write failed: " + _bios.LastError);
                return false;
            }

            Thread.Sleep(150);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            _pending?.Dispose();
            _pending = null;
            _bios.Dispose();
        }
    }

    private sealed class Level : IFanControl
    {
        private readonly HpFanHub _hub;
        private readonly bool _cpu;

        public Level(HpFanHub hub, bool isCpu)
        {
            _hub = hub;
            _cpu = isCpu;
        }

        public string Id => _cpu ? "hp:cpu" : "hp:gpu";
        // A firmware table whose MaxLevel is below FloorLevel would otherwise give min > max and make
        // Math.Clamp throw for every write.
        public float MinPercent => Math.Min(100f, 100f * FloorLevel / Math.Max(1, _hub._maxLevel));
        public float MaxPercent => 100f;
        public bool RequiresRefresh => true;

        public void Set(float percent) => _hub.Request(_cpu, percent);

        public void Release() => _hub.Release(_cpu);
    }
}
