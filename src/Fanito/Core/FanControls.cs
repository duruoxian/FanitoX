using Fanito.Models;
using LibreHardwareMonitor.Hardware;

namespace Fanito.Core;

/// <summary>One fan the controller can drive. Percent is relative to the fan's full range.</summary>
public interface IFanControl
{
    string Id { get; }
    float MinPercent { get; }
    float MaxPercent { get; }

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
    private const int OffTargetRpm = 600;
    private const int FallingRpm = 150;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan MaintainInterval = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly HpBios _bios = new();
    private readonly object _sync = new();
    private byte _desiredCpu, _desiredGpu, _writtenCpu, _writtenGpu;
    private int _maxLevel = DefaultMaxLevel;
    private int _minLevel;
    private bool _softwareFanControl;
    private bool _alive;
    private bool _active;
    private int _offTargetReads;
    private int _seenMaxCpu, _seenMaxGpu, _prevCpu = -1, _prevGpu = -1;
    private DateTime _lastWrite = DateTime.MinValue;
    private Timer? _pending;

    public HpFanHub()
    {
        Cpu = new Level(this, isCpu: true);
        Gpu = new Level(this, isCpu: false);
    }

    public IFanControl Cpu { get; }
    public IFanControl Gpu { get; }
    public string? Error => _bios.LastError;
    public FanTable? Table { get; private set; }
    public bool SoftwareFanControl => _softwareFanControl;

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
                App.Log("hp init: " + ex.Message);
                _alive = false;
            }
        }

        if (!_alive)
            App.Log("hp mailbox unavailable: " + _bios.LastError);
        return _alive;
    }

    /// <summary>Adds the two fans with their current speeds. Read-only, no side effects.</summary>
    public void ReadFans(List<FanInfo> fans, bool writable)
    {
        var speeds = _bios.ReadFanSpeeds();
        if (speeds is null)
            return;
        Verify(speeds);
        bool controllable = _softwareFanControl && writable;
        float minRpm = _minLevel * 100f, maxRpm = _maxLevel * 100f;
        fans.Add(new FanInfo(Cpu.Id, "CPU 风扇", speeds[0] * 100f, minRpm, maxRpm, null, controllable));
        fans.Add(new FanInfo(Gpu.Id, "GPU 风扇", speeds[1] * 100f, minRpm, maxRpm, null, controllable));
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
            if (!_active || DateTime.Now - _lastWrite < SettleTime)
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

            bool lostCpu = _writtenCpu > 0 && cpu < _writtenCpu * 100 - OffTargetRpm && (cpuFalling || cpu < _seenMaxCpu * 0.9);
            bool lostGpu = _writtenGpu > 0 && gpu < _writtenGpu * 100 - OffTargetRpm && (gpuFalling || gpu < _seenMaxGpu * 0.9);
            _offTargetReads = lostCpu || lostGpu ? _offTargetReads + 1 : 0;
            if (_offTargetReads < 3)
                return;

            App.Log($"fans below target (cpu {speeds[0] * 100} vs {_writtenCpu * 100}, gpu {(speeds.Length > 1 ? speeds[1] * 100 : 0)} vs {_writtenGpu * 100}); re-entering user-defined state");
            _offTargetReads = 0;
            _active = false;
            Flush(force: true);
        }
    }

    internal void Request(bool cpu, float percent)
    {
        lock (_sync)
        {
            byte level = percent <= 0
                ? (byte)0
                : (byte)Math.Clamp(Math.Round(percent / 100f * _maxLevel), FloorLevel, _maxLevel);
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
        bool changed = _desiredCpu != _writtenCpu || _desiredGpu != _writtenGpu;
        TimeSpan sinceWrite = DateTime.Now - _lastWrite;
        if (!changed)
        {
            // Nothing new to apply: only the periodic keep-alive is worth a mailbox write.
            if (!_active || sinceWrite < MaintainInterval)
                return;
        }
        else if (!force && sinceWrite < Debounce)
        {
            // A slider drag arrives as a burst; don't hammer the mailbox for every pixel.
            _pending?.Dispose();
            _pending = new Timer(_ => { lock (_sync) Flush(force: true); }, null, Debounce, Timeout.InfiniteTimeSpan);
            return;
        }

        _pending?.Dispose();
        _pending = null;
        bool bothAuto = _desiredCpu == 0 && _desiredGpu == 0;
        bool ok = !_active || bothAuto
            ? _bios.WriteLevels(_desiredCpu, _desiredGpu)
            : changed
                ? _bios.WriteFanLevels(_desiredCpu, _desiredGpu)
                : _bios.MaintainLevels(_desiredCpu, _desiredGpu);
        if (ok)
        {
            _writtenCpu = _desiredCpu;
            _writtenGpu = _desiredGpu;
            _lastWrite = DateTime.Now;
            _active = !bothAuto;
        }
        else
        {
            App.Log("hp fan write failed: " + _bios.LastError);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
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
        public float MinPercent => 100f * FloorLevel / Math.Max(1, _hub._maxLevel);
        public float MaxPercent => 100f;

        public void Set(float percent) => _hub.Request(_cpu, percent);

        public void Release() => _hub.Release(_cpu);
    }
}
