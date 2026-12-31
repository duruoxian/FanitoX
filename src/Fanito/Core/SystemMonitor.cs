using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Fanito.Models;

namespace Fanito.Core;

/// <summary>Readings that need no kernel driver: CPU load, memory, network, disk space, power, per-process CPU.</summary>
public sealed class SystemMonitor
{
    // Memory and disk are reported in binary units: the panel labels these values GiB (2^30), while the
    // network rate is decimal (GB/s, 1e9), so the two do not contradict each other any more.
    private const double BytesPerGb = 1073741824.0;

    // Tunnel / virtual adapters carry the same bytes as the physical adapter behind them; skip them so
    // traffic behind a VPN or proxy is not counted twice.
    private static readonly string[] VirtualAdapterMarks =
    {
        "loopback", "tailscale", "mihomo", "clash", "vmware", "virtual", "hyper-v", "vethernet", "tap-", "npcap",
        "bluetooth", "wintun", "tunnel", "vpn", "zerotier", "docker", "virtualbox", "host-only",
    };

    private Dictionary<int, (string Name, double Ms)> _lastProc = new();
    private Dictionary<int, (string Name, double Ms)> _currentProc = new();
    private readonly Dictionary<string, double> _processTotals = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastProcAt = DateTime.Now;
    private bool _cpuInit;
    private bool _netInit;
    private long _lastIdle;
    private long _lastTotal;
    private long _lastRx;
    private long _lastTx;
    private DateTime _lastNetAt;

    public double MemTotalGb { get; private set; }
    public double DiskTotalGb { get; private set; }
    public double DiskFreeGb { get; private set; }
    public string SystemDrive { get; } = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";

    public void Read(Sample s, DateTime now)
    {
        // CPU load = 1 - delta(idle) / delta(total)
        if (Native.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long idleTotal = Native.ToInt64(idle);
            long total = Native.ToInt64(kernel) + Native.ToInt64(user);
            if (_cpuInit && total > _lastTotal)
            {
                double load = 100 * (1 - (idleTotal - _lastIdle) / (double)(total - _lastTotal));
                s.CpuLoad = (float)Math.Clamp(load, 0, 100);
            }

            _lastIdle = idleTotal;
            _lastTotal = total;
            _cpuInit = true;
        }

        var mem = new Native.MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref mem))
        {
            s.MemLoad = mem.MemoryLoad;
            MemTotalGb = mem.TotalPhys / BytesPerGb;
            s.MemUsedGb = (mem.TotalPhys - mem.AvailPhys) / BytesPerGb;
        }

        try
        {
            ReadNetworkBytes(out long rx, out long tx);
            if (_netInit)
            {
                double dt = (now - _lastNetAt).TotalSeconds;
                if (dt > 0)
                {
                    s.NetDownBps = Math.Max(0, (rx - _lastRx) / dt);
                    s.NetUpBps = Math.Max(0, (tx - _lastTx) / dt);
                }
            }

            _lastRx = rx;
            _lastTx = tx;
            _lastNetAt = now;
            _netInit = true;
        }
        catch
        {
        }

        try
        {
            var drive = new DriveInfo(SystemDrive);
            long total = drive.TotalSize;
            long free = drive.AvailableFreeSpace;
            DiskTotalGb = total / BytesPerGb;
            DiskFreeGb = free / BytesPerGb;
            s.DiskUsedPercent = total > 0 ? (float)(100.0 * (total - free) / total) : null;
        }
        catch
        {
        }

        try
        {
            var power = System.Windows.Forms.SystemInformation.PowerStatus;
            s.OnAc = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            if (power.BatteryLifePercent is >= 0 and <= 1)
                s.BatteryLevel = (int)Math.Round(power.BatteryLifePercent * 100);
            s.BatteryCharging = (power.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.Charging) != 0;
        }
        catch
        {
        }
    }

    private static void ReadNetworkBytes(out long received, out long sent)
    {
        long physicalRx = 0, physicalTx = 0, allRx = 0, allTx = 0;
        bool anyPhysical = false;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                var stats = nic.GetIPStatistics();
                allRx += stats.BytesReceived;
                allTx += stats.BytesSent;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel || IsVirtual(nic.Name) || IsVirtual(nic.Description))
                    continue;
                physicalRx += stats.BytesReceived;
                physicalTx += stats.BytesSent;
                anyPhysical = true;
            }
            catch
            {
            }
        }

        received = anyPhysical ? physicalRx : allRx;
        sent = anyPhysical ? physicalTx : allTx;
    }

    private static bool IsVirtual(string name) => VirtualAdapterMarks.Any(mark => name.Contains(mark, StringComparison.OrdinalIgnoreCase));

    /// <summary>Top processes by CPU time used since the previous call, grouped by process name.</summary>
    public List<ProcInfo> TopProcesses(DateTime now, int count)
    {
        double elapsedMs = Math.Max(1, (now - _lastProcAt).TotalMilliseconds);
        var current = _currentProc;
        var byName = _processTotals;
        current.Clear();
        byName.Clear();

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    double ms = process.TotalProcessorTime.TotalMilliseconds;
                    string name = process.ProcessName;
                    current[process.Id] = (name, ms);
                    if (_lastProc.TryGetValue(process.Id, out var prev) &&
                        string.Equals(prev.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        ms >= prev.Ms)
                    {
                        byName[name] = byName.GetValueOrDefault(name) + (ms - prev.Ms);
                    }
                }
                catch
                {
                    // Protected processes refuse TotalProcessorTime; skip them.
                }
            }
        }

        _currentProc = _lastProc;
        _lastProc = current;
        _lastProcAt = now;

        double fullMachine = elapsedMs * Environment.ProcessorCount;
        return byName
            .Select(kv => new ProcInfo(kv.Key, (float)Math.Clamp(100 * kv.Value / fullMachine, 0, 100)))
            .OrderByDescending(p => p.Percent)
            .Take(count)
            .ToList();
    }

    public void ResetProcessBaseline()
    {
        _lastProc.Clear();
        _currentProc.Clear();
        _processTotals.Clear();
        _lastProcAt = DateTime.Now;
    }
}
