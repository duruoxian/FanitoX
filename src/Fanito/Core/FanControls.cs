using Fanito.Models;
using LibreHardwareMonitor.Hardware;

namespace Fanito.Core;

/// <summary>One fan the controller can drive. Percent is relative to the fan's full range.</summary>
public interface IFanControl
{
    string Id { get; }
    float MinPercent { get; }
    float MaxPercent { get; }

    /// <summary>Applies a percent. Only called outside Auto mode.</summary>
    void Set(float percent);

    /// <summary>Hands the fan back to the firmware.</summary>
    void Release();
}

public sealed class LhmFanControl : IFanControl
{
    private readonly IControl _control;

    public LhmFanControl(string id, IControl control)
    {
        Id = id;
        _control = control;
    }

    public string Id { get; }
    public float MinPercent => _control.MinSoftwareValue;
    public float MaxPercent => Math.Max(_control.MinSoftwareValue, _control.MaxSoftwareValue);

    public void Set(float percent) => _control.SetSoftware(percent);

    public void Release()
    {
        if (_control.ControlMode == ControlMode.Software)
            _control.SetDefault();
    }
}

/// <summary>
/// Fan access through HP's BIOS mailbox. Both Victus fans are written together, so the two controls share
/// the latest desired levels and the hub coalesces their writes.
/// </summary>
public sealed class HpFanHub : IDisposable
{
    /// <summary>Lowest manual target ever sent (about 1800 rpm). Level 0 means automatic and is only used to release.</summary>
    public const int FloorLevel = 18;
    private const int DefaultMaxLevel = 59;
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(30);

    private readonly HpBios _bios = new();
    private readonly object _sync = new();
    private byte _desiredCpu, _desiredGpu, _writtenCpu, _writtenGpu;
    private int _maxLevel = DefaultMaxLevel;
    private int _minLevel;
    private bool _softwareFanControl;
    private bool _alive;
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
        bool controllable = _softwareFanControl && writable;
        float minRpm = _minLevel * 100f, maxRpm = _maxLevel * 100f;
        fans.Add(new FanInfo(Cpu.Id, "CPU 风扇", speeds[0] * 100f, minRpm, maxRpm, null, controllable));
        fans.Add(new FanInfo(Gpu.Id, "GPU 风扇", speeds[1] * 100f, minRpm, maxRpm, null, controllable));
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

    /// <summary>Re-sends the current levels so the firmware's 120 s timeout never ends our state.</summary>
    public void KeepAlive()
    {
        lock (_sync)
        {
            if (_desiredCpu != 0 || _desiredGpu != 0)
                Flush(force: true);
        }
    }

    private void Flush(bool force)
    {
        if (_desiredCpu == _writtenCpu && _desiredGpu == _writtenGpu)
        {
            if (!force || DateTime.Now - _lastWrite < KeepAliveInterval)
                return;
        }
        else if (!force && DateTime.Now - _lastWrite < TimeSpan.FromMilliseconds(300))
        {
            // A slider drag arrives as a burst; don't hammer the mailbox for every pixel.
            _pending?.Dispose();
            _pending = new Timer(_ => { lock (_sync) Flush(force: true); }, null, TimeSpan.FromMilliseconds(320), Timeout.InfiniteTimeSpan);
            return;
        }

        _pending?.Dispose();
        _pending = null;
        if (_bios.WriteLevels(_desiredCpu, _desiredGpu))
        {
            _writtenCpu = _desiredCpu;
            _writtenGpu = _desiredGpu;
            _lastWrite = DateTime.Now;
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
