using System.Diagnostics;
using System.Globalization;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 纯用户态的 Linux 采集：/proc/stat、/proc/meminfo、cpufreq、hwmon、powercap RAPL、power_supply。
/// 全部读取都包在 try/catch 里，文件缺失/权限不足时对应字段留 null，ReadAsync 本身不会抛。
///
/// 单位约定：hwmon 温度是毫摄氏度（/1000），hwmon 功率是微瓦（/1e6），RAPL 是微焦耳（差分 /1e6 / 秒），
/// cpufreq 是千赫兹（/1000），BAT 温度是十分之一度（/10）。
/// </summary>
public sealed class LinuxSensorSource : ISensorSource
{
    private const string HwmonRoot = "/sys/class/hwmon";
    private const string ProcStat = "/proc/stat";
    private const string ProcMemInfo = "/proc/meminfo";
    private const string ProcCpuInfo = "/proc/cpuinfo";
    private const string CpufreqRoot = "/sys/devices/system/cpu/cpu0/cpufreq";
    private const string RaplRoot = "/sys/class/powercap/intel-rapl:0";
    private const string PowerSupplyRoot = "/sys/class/power_supply";
    private const string ProcNetDev = "/proc/net/dev";
    private const string ProcDiskStats = "/proc/diskstats";
    private const string DrmRoot = "/sys/class/drm";
    private const string BlockRoot = "/sys/block";

    private const double Micro = 1_000_000.0;
    private const double SectorBytes = 512.0;
    private static readonly string[] CpuFrequencyFiles = { "scaling_cur_freq", "cpuinfo_cur_freq" };
    private static readonly string[] GpuFrequencyFiles = { "gt_cur_freq_mhz", "gt0/gt_cur_freq_mhz", "gt/gt0/rps/cur_freq_mhz" };
    private static readonly string[] PowerFiles = { "power1_input", "power1_average" };

    // /proc/stat 差分状态。构造时先取一次基线，第一次 ReadAsync 就能给出负载。
    private long _lastIdleTicks;
    private long _lastTotalTicks;
    private bool _cpuPrimed;

    // /proc/net/dev 差分状态（所有非 lo 接口求和）。
    private long _lastNetRx;
    private long _lastNetTx;
    private long _lastNetTick;
    private bool _netPrimed;

    // /proc/diskstats 差分状态（只统计 /sys/block 里的整盘，不含分区）。
    private long _lastDiskReadSectors;
    private long _lastDiskWriteSectors;
    private long _lastDiskTick;
    private bool _diskPrimed;

    // RAPL 差分状态。Stopwatch 是单调时钟，不受系统时间调整影响。
    private long? _lastEnergyUj;
    private long _lastEnergyTick;
    private long? _raplRangeUj;
    private bool _raplPrimed;

    public LinuxSensorSource()
    {
        try
        {
            Prime();
        }
        catch
        {
        }
    }

    public string Name => "linux-sysfs";

    /// <summary>/proc/meminfo 的 MemTotal（GB）。SensorSnapshot 只带已用量，总量由这里暴露给组合根。</summary>
    public double MemTotalGb { get; private set; }

    /// <summary>根文件系统总量/可用量（GB）。面板的存储卡用它，不单独再读一遍。</summary>
    public double DiskTotalGb { get; private set; }

    public double DiskFreeGb { get; private set; }

    /// <summary>根文件系统设备名；读不到时为 null。</summary>
    public string? RootDevice { get; private set; }

    public Task<SensorSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = new SensorSnapshot { Time = DateTime.Now };
        var hwmon = SafeHwmon();

        try
        {
            FillCpuLoad(snapshot);
        }
        catch
        {
        }

        try
        {
            snapshot.CpuClockMhz = ReadCpuFrequencyMhz();
        }
        catch
        {
        }

        try
        {
            snapshot.CpuTemp = ReadCpuTemperature(hwmon);
        }
        catch
        {
        }

        try
        {
            var gpu = ReadGpu(hwmon);
            snapshot.GpuTemp = gpu.Temp;
            snapshot.GpuPowerW = gpu.Power;
            var cards = DrmCards();
            snapshot.GpuLoad = ReadGpuLoad(cards);
            snapshot.GpuClockMhz = ReadGpuClockMhz(cards);
        }
        catch
        {
        }

        try
        {
            snapshot.CpuPowerW = ReadCpuPowerW(hwmon);
        }
        catch
        {
        }

        try
        {
            FillMemory(snapshot);
        }
        catch
        {
        }

        try
        {
            snapshot.SsdTemp = ReadDiskTemperature(hwmon);
        }
        catch
        {
        }

        try
        {
            FillPowerSupply(snapshot);
        }
        catch
        {
        }

        try
        {
            var fanValues = ReadFanValues(hwmon);
            snapshot.FanIds = fanValues.Ids;
            snapshot.FanValues = fanValues.Values;
            snapshot.FanValuesArePercent = fanValues.ArePercent;
        }
        catch
        {
        }

        try
        {
            FillNetwork(snapshot);
        }
        catch
        {
        }

        try
        {
            FillDiskIo(snapshot);
            FillDiskUsage(snapshot);
        }
        catch
        {
        }

        try
        {
            snapshot.ChipTemp = Max(snapshot.CpuTemp, snapshot.GpuTemp);
            snapshot.TotalPowerW = TotalPower(snapshot);
        }
        catch
        {
        }

        return Task.FromResult(snapshot);
    }

    private void Prime()
    {
        try
        {
            if (TryReadCpuTimes(out var idle, out var total))
            {
                _lastIdleTicks = idle;
                _lastTotalTicks = total;
                _cpuPrimed = true;
            }
        }
        catch
        {
        }

        try
        {
            ReadRaplWatts();
        }
        catch
        {
        }

        try
        {
            FillNetwork(new SensorSnapshot());
        }
        catch
        {
        }

        try
        {
            FillDiskIo(new SensorSnapshot());
        }
        catch
        {
        }
    }

    private static IReadOnlyList<(string Path, string Name)> SafeHwmon()
    {
        try
        {
            return HwmonProbe.EnumerateNames(HwmonRoot);
        }
        catch
        {
            return Array.Empty<(string, string)>();
        }
    }

    // ---- CPU 占用 -------------------------------------------------------

    private void FillCpuLoad(SensorSnapshot snapshot)
    {
        if (!TryReadCpuTimes(out var idle, out var total))
            return;

        if (_cpuPrimed && total > _lastTotalTicks && idle >= _lastIdleTicks)
        {
            double deltaTotal = total - _lastTotalTicks;
            if (deltaTotal > 0)
            {
                double deltaIdle = idle - _lastIdleTicks;
                double load = 100.0 * (1.0 - deltaIdle / deltaTotal);
                snapshot.CpuLoad = (float)Math.Round(Math.Clamp(load, 0.0, 100.0), 1);
            }
        }

        _lastIdleTicks = idle;
        _lastTotalTicks = total;
        _cpuPrimed = true;
    }

    /// <summary>解析 /proc/stat 的 "cpu " 聚合行；user nice system idle iowait irq softirq steal。</summary>
    private static bool TryReadCpuTimes(out long idle, out long total)
    {
        idle = 0;
        total = 0;
        try
        {
            foreach (var line in File.ReadLines(ProcStat))
            {
                if (!line.StartsWith("cpu ", StringComparison.Ordinal))
                    continue;

                return TryParseCpuTimes(line, out idle, out total);
            }
        }
        catch
        {
        }

        return false;
    }

    internal static bool TryParseCpuTimes(ReadOnlySpan<char> line, out long idle, out long total)
    {
        idle = total = 0;
        if (!line.StartsWith("cpu ", StringComparison.Ordinal))
            return false;

        var fields = new ProcFieldReader(line[4..]);
        int count = 0;
        while (count < 8 && fields.TryRead(out var field))
        {
            if (!long.TryParse(field, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
                return false;
            if (count is 3 or 4)
                idle += value;
            total += value;
            count++;
        }
        // guest/guest_nice (columns 9+) are already included in user/nice.
        return count >= 4;
    }

    // ---- CPU 频率 -------------------------------------------------------

    private static float? ReadCpuFrequencyMhz()
    {
        foreach (var file in CpuFrequencyFiles)
        {
            var khz = Sysfs.Integer(System.IO.Path.Combine(CpufreqRoot, file));
            if (khz is long value && value > 0)
                return (float)Math.Round(value / 1000.0, 0);
        }

        try
        {
            foreach (var line in File.ReadLines(ProcCpuInfo))
            {
                if (!line.StartsWith("cpu MHz", StringComparison.Ordinal))
                    continue;
                int colon = line.IndexOf(':');
                if (colon < 0)
                    continue;
                var text = line[(colon + 1)..].Trim();
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var mhz) && mhz > 0)
                    return (float)Math.Round(mhz, 0);
            }
        }
        catch
        {
        }

        return null;
    }

    // ---- 温度 -----------------------------------------------------------

    private static float? ReadCpuTemperature(IReadOnlyList<(string Path, string Name)> hwmon)
    {
        foreach (var (dir, name) in hwmon)
        {
            if (!Contains(name, "coretemp") && !Contains(name, "k10temp") && !Contains(name, "zenpower"))
                continue;

            var temp = ReadTempFile(System.IO.Path.Combine(dir, "temp1_input"));
            temp ??= ReadMaxTemp(dir);
            if (temp is not null)
                return temp;
        }

        return null;
    }

    internal static (float? Temp, float? Power) ReadGpu(IReadOnlyList<(string Path, string Name)> hwmon)
    {
        float? hottest = null;
        float? power = null;
        foreach (var (dir, name) in hwmon)
        {
            // Intel 核显（i915 / xe）与 Arc 也走 hwmon；只认独显会把它们当成「独显休眠」。
            if (!Contains(name, "amdgpu") && !Contains(name, "radeon") && !Contains(name, "nouveau")
                && !Contains(name, "i915") && !Contains(name, "xe") && !Contains(name, "intel"))
                continue;

            var temp = ReadTempFile(System.IO.Path.Combine(dir, "temp1_input"));
            // 所有显卡都参与高温保护，功耗优先取最热显卡的读数。
            if (temp is float value && (hottest is null || value > hottest))
            {
                hottest = value;
                power = ReadPowerFile(dir) ?? power;
            }
            else
                power ??= ReadPowerFile(dir);
        }

        return (hottest, power);
    }

    /// <summary>GPU 占用：amdgpu/intel 都可能在 /sys/class/drm/cardN/device/gpu_busy_percent。</summary>
    private static string[] DrmCards()
    {
        string[] cards;
        try
        {
            cards = Directory.GetDirectories(DrmRoot, "card*");
        }
        catch
        {
            return Array.Empty<string>();
        }

        Array.Sort(cards, StringComparer.Ordinal);
        return cards;
    }

    private static float? ReadGpuLoad(string[] cards)
    {
        foreach (var card in cards)
        {
            var busy = Sysfs.Number(System.IO.Path.Combine(card, "device", "gpu_busy_percent"));
            if (busy is double value && value >= 0)
                return (float)Math.Round(Math.Clamp(value, 0, 100), 1);
        }

        return null;
    }

    /// <summary>Intel i915/xe 的实际频率（MHz）；AMD 的 pp_dpm_sclk 是文本表格，这里不解析。</summary>
    private static float? ReadGpuClockMhz(string[] cards)
    {
        foreach (var card in cards)
        {
            foreach (var file in GpuFrequencyFiles)
            {
                var mhz = Sysfs.Number(System.IO.Path.Combine(card, "device", file));
                if (mhz is double value && value > 0)
                    return (float)Math.Round(value, 0);
            }
        }

        return null;
    }

    private static float? ReadDiskTemperature(IReadOnlyList<(string Path, string Name)> hwmon)
    {
        float? peak = null;
        foreach (var (dir, name) in hwmon)
        {
            if (!Contains(name, "nvme") && !Contains(name, "drivetemp"))
                continue;

            var temp = ReadTempFile(System.IO.Path.Combine(dir, "temp1_input"));
            if (temp is float value && (peak is null || value > peak))
                peak = value;
        }

        return peak;
    }

    private static float? ReadTempFile(string path)
    {
        var milli = Sysfs.Number(path);
        return milli is double value && double.IsFinite(value) ? (float)Math.Round(value / 1000.0, 1) : null;
    }

    private static float? ReadMaxTemp(string dir)
    {
        float? peak = null;
        string[] files;
        try
        {
            files = Directory.GetFiles(dir);
        }
        catch
        {
            return null;
        }

        foreach (var file in files)
        {
            var fileName = System.IO.Path.GetFileName(file);
            if (!fileName.StartsWith("temp", StringComparison.Ordinal) || !fileName.EndsWith("_input", StringComparison.Ordinal))
                continue;
            var value = ReadTempFile(file);
            if (value is float temp && (peak is null || temp > peak))
                peak = temp;
        }

        return peak;
    }

    // ---- 功耗 -----------------------------------------------------------

    private float? ReadCpuPowerW(IReadOnlyList<(string Path, string Name)> hwmon)
    {
        try
        {
            var rapl = ReadRaplWatts();
            if (rapl is not null)
                return rapl;
        }
        catch
        {
        }

        foreach (var (dir, name) in hwmon)
        {
            if (!IsCpuHwmon(name))
                continue;
            var power = ReadPowerFile(dir);
            if (power is not null)
                return power;
        }

        foreach (var (dir, name) in hwmon)
        {
            if (Contains(name, "amdgpu") || Contains(name, "radeon") || Contains(name, "nouveau"))
                continue;
            if (IsBatteryHwmon(name))
                continue;
            var power = ReadPowerFile(dir);
            if (power is not null)
                return power;
        }

        return null;
    }

    /// <summary>power_supply 也会挂出 hwmon（BAT1/AC1），它的 power1_input 不是 CPU 功耗，回落时要跳过。</summary>
    private static bool IsBatteryHwmon(string name)
    {
        return name.StartsWith("bat", StringComparison.OrdinalIgnoreCase)
               || (name.StartsWith("ac", StringComparison.OrdinalIgnoreCase)
                   && (name.Length == 2 || char.IsAsciiDigit(name[2])));
    }

    private static bool IsCpuHwmon(string name)
    {
        return Contains(name, "coretemp") || Contains(name, "k10temp") || Contains(name, "zenpower")
               || Contains(name, "amd_energy") || Contains(name, "cpu");
    }

    private static bool Contains(string name, string value)
        => name.Contains(value, StringComparison.OrdinalIgnoreCase);

    /// <summary>hwmon 的 power1_input（微瓦）→ W；没有 power1_input 时退回 power1_average。</summary>
    private static float? ReadPowerFile(string dir)
    {
        foreach (var file in PowerFiles)
        {
            var micro = Sysfs.Number(System.IO.Path.Combine(dir, file));
            if (micro is double value && value >= 0)
                return (float)Math.Round(value / Micro, 1);
        }

        return null;
    }

    /// <summary>
    /// intel-rapl:0/energy_uj 差分。energy_uj 会在 max_energy_range_uj 处回绕，回绕时补上量程。
    /// 第一次调用只建基线；没有文件或读不到时返回 null，交给 hwmon 回落。
    /// </summary>
    private float? ReadRaplWatts()
    {
        var energy = Sysfs.Integer(System.IO.Path.Combine(RaplRoot, "energy_uj"));
        if (energy is not long current || current < 0)
            return null;

        long tick = Stopwatch.GetTimestamp();
        float? watts = null;

        if (_raplPrimed && _lastEnergyUj is long last && tick > _lastEnergyTick)
        {
            double seconds = (tick - _lastEnergyTick) / (double)Stopwatch.Frequency;
            double delta = current - last;
            if (delta < 0)
            {
                _raplRangeUj ??= Sysfs.Integer(System.IO.Path.Combine(RaplRoot, "max_energy_range_uj")) is long range && range > 0
                    ? range
                    : null;
                if (_raplRangeUj is long wrap)
                    delta += wrap;
            }

            if (delta >= 0 && seconds > 0.0005)
            {
                double value = delta / Micro / seconds;
                if (value is >= 0 and < 10_000)
                    watts = (float)Math.Round(value, 1);
            }
        }

        _lastEnergyUj = current;
        _lastEnergyTick = tick;
        _raplPrimed = true;
        return watts;
    }

    // ---- 内存 -----------------------------------------------------------

    private void FillMemory(SensorSnapshot snapshot)
    {
        long? total = null;
        long? available = null;
        long? free = null;
        long? buffers = null;
        long? cached = null;
        long? reclaimable = null;

        try
        {
            foreach (var line in File.ReadLines(ProcMemInfo))
            {
                int colon = line.IndexOf(':');
                if (colon < 0)
                    continue;
                var key = line.AsSpan(0, colon);
                var valueText = line.AsSpan(colon + 1).Trim();
                int space = valueText.IndexOf(' ');
                if (space > 0)
                    valueText = valueText[..space];
                if (!long.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    continue;

                switch (key)
                {
                    case "MemTotal":
                        total = value;
                        break;
                    case "MemAvailable":
                        available = value;
                        break;
                    case "MemFree":
                        free = value;
                        break;
                    case "Buffers":
                        buffers = value;
                        break;
                    case "Cached":
                        cached = value;
                        break;
                    case "SReclaimable":
                        reclaimable = value;
                        break;
                }
                // Modern kernels provide both near the top of meminfo. Older kernels still
                // walk the complete file to collect the fallback accounting fields below.
                if (total is not null && available is not null)
                    break;
            }
        }
        catch
        {
            return;
        }

        if (total is not long totalKb || totalKb <= 0)
            return;

        long availableKb = available ?? ((free ?? 0) + (buffers ?? 0) + (cached ?? 0) + (reclaimable ?? 0));
        long usedKb = Math.Max(0, totalKb - availableKb);

        MemTotalGb = Math.Round(totalKb / 1048576.0, 1);
        snapshot.MemUsedGb = Math.Round(usedKb / 1048576.0, 1);
        snapshot.MemLoad = (float)Math.Round(100.0 * usedKb / totalKb, 1);
    }

    // ---- 电池 / 供电 ----------------------------------------------------

    private static void FillPowerSupply(SensorSnapshot snapshot)
    {
        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(PowerSupplyRoot);
            Array.Sort(dirs, StringComparer.Ordinal);
        }
        catch
        {
            return;
        }

        bool onAc = false;
        bool batteryStatusKnown = false;

        foreach (var dir in dirs)
        {
            try
            {
                var name = System.IO.Path.GetFileName(dir);
                var online = Sysfs.Integer(System.IO.Path.Combine(dir, "online"));
                if (online == 1)
                    onAc = true;

                if (!name.StartsWith("BAT", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (snapshot.BatteryLevel is not null)
                    continue;

                var capacity = Sysfs.Integer(System.IO.Path.Combine(dir, "capacity"));
                if (capacity is long level)
                    snapshot.BatteryLevel = (int)Math.Clamp(level, 0, 100);

                var status = Sysfs.Text(System.IO.Path.Combine(dir, "status")) ?? "";
                batteryStatusKnown = status.Length > 0;
                snapshot.BatteryCharging = status.Equals("Charging", StringComparison.OrdinalIgnoreCase);
                if (snapshot.BatteryCharging || status.Equals("Full", StringComparison.OrdinalIgnoreCase)
                    || status.Equals("Not charging", StringComparison.OrdinalIgnoreCase))
                    onAc = true;

                var temp = Sysfs.Number(System.IO.Path.Combine(dir, "temp"));
                if (temp is double tenths)
                    snapshot.BatteryTemp = (float)Math.Round(tenths / 10.0, 1);

                snapshot.BatteryPowerW = ReadBatteryPowerW(dir);

                var full = Sysfs.Number(System.IO.Path.Combine(dir, "energy_full"));
                var design = Sysfs.Number(System.IO.Path.Combine(dir, "energy_full_design"));
                if (full is not double fullValue || design is not double designValue || designValue <= 0)
                {
                    fullValue = Sysfs.Number(System.IO.Path.Combine(dir, "charge_full")) ?? 0;
                    designValue = Sysfs.Number(System.IO.Path.Combine(dir, "charge_full_design")) ?? 0;
                }

                if (fullValue > 0 && designValue > 0)
                    snapshot.BatteryHealthPercent = (float)Math.Round(100.0 * fullValue / designValue, 1);
            }
            catch
            {
            }
        }

        snapshot.OnAc = onAc;
        if (!batteryStatusKnown)
            snapshot.BatteryCharging = false;
        else if (snapshot.BatteryCharging)
            snapshot.OnAc = true;
    }

    private static float? ReadBatteryPowerW(string dir)
    {
        var powerUw = Sysfs.Number(System.IO.Path.Combine(dir, "power_now"));
        if (powerUw is double uw && uw >= 0)
            return (float)Math.Round(uw / Micro, 1);

        var currentUa = Sysfs.Number(System.IO.Path.Combine(dir, "current_now"));
        var voltageUv = Sysfs.Number(System.IO.Path.Combine(dir, "voltage_now"));
        if (currentUa is double ua && voltageUv is double uv)
            return (float)Math.Round(ua * uv / 1_000_000_000_000.0, 1);

        return null;
    }

    // ---- 网络 / 磁盘 -----------------------------------------------------

    private void FillNetwork(SensorSnapshot snapshot)
    {
        if (!TryReadNetCounters(out long rx, out long tx))
            return;

        long tick = Stopwatch.GetTimestamp();
        if (_netPrimed && tick > _lastNetTick && rx >= _lastNetRx && tx >= _lastNetTx)
        {
            double seconds = (tick - _lastNetTick) / (double)Stopwatch.Frequency;
            if (seconds > 0.0005)
            {
                snapshot.NetDownBps = Math.Max(0.0, (rx - _lastNetRx) / seconds);
                snapshot.NetUpBps = Math.Max(0.0, (tx - _lastNetTx) / seconds);
            }
        }

        _lastNetRx = rx;
        _lastNetTx = tx;
        _lastNetTick = tick;
        _netPrimed = true;
    }

    /// <summary>所有非 lo 接口的累计字节数（rx, tx）。</summary>
    private static bool TryReadNetCounters(out long rx, out long tx)
    {
        rx = 0;
        tx = 0;
        bool any = false;
        try
        {
            foreach (var line in File.ReadLines(ProcNetDev))
            {
                if (!TryParseNetCounters(line, out long inBytes, out long outBytes))
                    continue;

                rx += inBytes;
                tx += outBytes;
                any = true;
            }
        }
        catch
        {
            return false;
        }

        return any;
    }

    internal static bool TryParseNetCounters(ReadOnlySpan<char> line, out long rx, out long tx)
    {
        rx = tx = 0;
        int colon = line.IndexOf(':');
        if (colon < 0)
            return false;
        var iface = line[..colon].Trim();
        if (iface.IsEmpty || iface.SequenceEqual("lo"))
            return false;

        var fields = new ProcFieldReader(line[(colon + 1)..]);
        return fields.TryReadInt64(out rx) && fields.Skip(7) && fields.TryReadInt64(out tx);
    }

    private void FillDiskIo(SensorSnapshot snapshot)
    {
        if (!TryReadDiskSectors(out long readSectors, out long writtenSectors))
            return;

        long tick = Stopwatch.GetTimestamp();
        if (_diskPrimed && tick > _lastDiskTick
            && readSectors >= _lastDiskReadSectors && writtenSectors >= _lastDiskWriteSectors)
        {
            double seconds = (tick - _lastDiskTick) / (double)Stopwatch.Frequency;
            if (seconds > 0.0005)
            {
                snapshot.DiskReadBps = Math.Max(0.0, (readSectors - _lastDiskReadSectors) * SectorBytes / seconds);
                snapshot.DiskWriteBps = Math.Max(0.0, (writtenSectors - _lastDiskWriteSectors) * SectorBytes / seconds);
            }
        }

        _lastDiskReadSectors = readSectors;
        _lastDiskWriteSectors = writtenSectors;
        _lastDiskTick = tick;
        _diskPrimed = true;
    }

    /// <summary>整盘（/sys/block 下的设备）累计读写扇区数，不含分区与 loop/ram。</summary>
    private static bool TryReadDiskSectors(out long readSectors, out long writtenSectors)
    {
        readSectors = 0;
        writtenSectors = 0;

        var whole = WholeBlockDevices();
        bool any = false;

        try
        {
            foreach (var line in File.ReadLines(ProcDiskStats))
            {
                if (!TryParseDiskSectors(line, whole, out long read, out long written))
                    continue;

                readSectors += read;
                writtenSectors += written;
                any = true;
            }
        }
        catch
        {
            return false;
        }

        return any;
    }

    internal static bool TryParseDiskSectors(ReadOnlySpan<char> line, HashSet<string> whole, out long read, out long written)
    {
        read = written = 0;
        var fields = new ProcFieldReader(line);
        if (!fields.Skip(2) || !fields.TryRead(out var name))
            return false;
        if (name.StartsWith("loop", StringComparison.Ordinal)
            || name.StartsWith("ram", StringComparison.Ordinal)
            || name.StartsWith("zram", StringComparison.Ordinal))
            return false;

        // Avoid allocating a device name just to check set membership. The ordinal
        // comparer provides the span alternate lookup on .NET 10.
        if (whole.Count > 0 ? !whole.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name) : char.IsAsciiDigit(name[^1]))
            return false;

        return fields.Skip(2) && fields.TryReadInt64(out read)
               && fields.Skip(3) && fields.TryReadInt64(out written);
    }

    private static HashSet<string> WholeBlockDevices()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var directory in Directory.GetDirectories(BlockRoot))
                result.Add(System.IO.Path.GetFileName(directory));
        }
        catch
        {
        }

        return result;
    }

    private void FillDiskUsage(SensorSnapshot snapshot)
    {
        try
        {
            var drive = new DriveInfo("/");
            if (!drive.IsReady)
                return;

            long total = drive.TotalSize;
            if (total <= 0)
                return;

            long free = drive.AvailableFreeSpace;
            DiskTotalGb = Math.Round(total / 1073741824.0, 1);
            DiskFreeGb = Math.Round(free / 1073741824.0, 1);
            RootDevice = drive.Name;
            snapshot.DiskUsedPercent = (float)Math.Round(100.0 * (total - free) / total, 1);
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or ArgumentException
                                      or NotSupportedException
                                      or PlatformNotSupportedException)
        {
        }
    }

    // ---- 风扇 -----------------------------------------------------------

    /// <summary>
    /// 收集每路风扇的读数。历史里的 FanValues 与 Windows 版同一约定：有 fanN_input 就存 rpm；
    /// 只有 pwmN 的通道退回百分比（FanValuesArePercent 对应项为 true），风扇图在没有任何 rpm
    /// 数据时才按 0–100 画。两者都没有写 NaN 占位，保持序号对齐，由下游跳过。
    /// HP 的 hwmon（name=hp）排在最前，图表用 PwmChannel.Id 匹配。
    /// </summary>
    internal static (string[] Ids, float[] Values, bool[] ArePercent) ReadFanValues(
        IReadOnlyList<(string Path, string Name)> hwmon)
    {
        var ids = new List<string>();
        var values = new List<float>();
        var arePercent = new List<bool>();
        foreach (var (dir, _) in hwmon.OrderByDescending(x => IsHp(x.Name)))
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            // 以设备和通道号合并 fanN_input / pwmN；跳号和只读通道都不挤占别路的历史。
            foreach (int index in files.Select(FanNumber).Where(i => i > 0).Distinct().Order())
            {
                ids.Add($"{Path.GetFileName(dir)}:fan{index}");
                if (Sysfs.Integer(Path.Combine(dir, $"fan{index}_input")) is long rpm && rpm >= 0)
                {
                    values.Add(rpm);
                    arePercent.Add(false);
                    continue;
                }

                var raw = Sysfs.Integer(Path.Combine(dir, $"pwm{index}"));
                bool valid = raw is >= 0 and <= PwmChannel.Maximum;
                values.Add(valid ? (float)Math.Round(raw.GetValueOrDefault() * 100.0 / PwmChannel.Maximum, 1) : float.NaN);
                arePercent.Add(valid);
            }
        }

        return (ids.ToArray(), values.ToArray(), arePercent.ToArray());
    }

    private static bool IsHp(string name)
        => name.Equals("hp", StringComparison.OrdinalIgnoreCase) || name.Contains("hp-", StringComparison.OrdinalIgnoreCase);

    private static int FanNumber(string path)
    {
        var name = Path.GetFileName(path);
        ReadOnlySpan<char> number;
        if (name.StartsWith("pwm", StringComparison.Ordinal))
            number = name.AsSpan(3);
        else if (name.StartsWith("fan", StringComparison.Ordinal) && name.EndsWith("_input", StringComparison.Ordinal))
            number = name.AsSpan(3, name.Length - 9);
        else
            return -1;
        return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : -1;
    }

    // ---- 派生字段 -------------------------------------------------------

    private static float? Max(float? a, float? b)
        => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    private static float? TotalPower(SensorSnapshot snapshot)
    {
        if (!snapshot.OnAc && snapshot.BatteryPowerW is float battery)
            return battery;

        float? sum = null;
        if (snapshot.CpuPowerW is float cpu)
            sum = cpu;
        if (snapshot.GpuPowerW is float gpu)
            sum = (sum ?? 0) + gpu;
        return sum;
    }
}
