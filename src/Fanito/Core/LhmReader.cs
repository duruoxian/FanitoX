using Fanito.Models;
using System.Diagnostics;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.KernelDriver;
using Microsoft.Win32;

namespace Fanito.Core;

/// <summary>Wraps LibreHardwareMonitor and turns its sensor tree into the flat readings the app uses.</summary>
public sealed class LhmReader
{
    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMotherboardEnabled = true,
        IsStorageEnabled = true,
        IsBatteryEnabled = true,
        IsControllerEnabled = true,
    };
    private readonly Dictionary<string, IControl> _controls = new();
    private bool _triedPawnIo;
    private bool _cpuTempSeen;
    // A different, cooler adapter cannot confirm that the hot one recovered.
    private readonly Dictionary<string, int> _hotGpus = new();

    public bool IsOpen { get; private set; }
    public string? Error { get; private set; }
    public string CpuName { get; private set; } = "";
    public string GpuName { get; private set; } = "";
    public IReadOnlyDictionary<string, IControl> Controls => _controls;

    public void Open()
    {
        // Hawk is the portable driver that ships with the library. PawnIO is the older route and only
        // works when it has been installed separately, so it is the fallback.
        HardwareDriver.Kind = HardwareDriverKind.Hawk;
        if (Elevation.IsAdmin())
            StopLeftoverHawkService();
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                _computer.Open();
                IsOpen = true;
                // A previous failed attempt is not a fact about the current session: clear it as soon as open works.
                Error = null;
                return;
            }
            // The portable driver is a service; right after another copy of the app used it, it can still be stopping.
            catch (Exception ex) when (attempt < 4 && ex.Message.Contains("active or changing state", StringComparison.OrdinalIgnoreCase))
            {
                App.Log($"hardware driver busy, attempt {attempt}: {ex.Message}");
                Thread.Sleep(2000);
            }
            catch (Exception ex)
            {
                Error = "传感器库初始化失败：" + ex.Message;
                return;
            }
        }
    }

    private const string HawkService = "HAWK";

    /// <summary>
    /// The portable driver is a kernel service that the library refuses to open while it is active, and it
    /// leaves the service running when its process exits. So the first program to use it after a boot works
    /// and every later one is rejected. Stop a leftover instance first. This cannot disturb another program:
    /// Windows refuses to stop a driver whose device somebody still has open.
    /// </summary>
    private static void StopLeftoverHawkService()
    {
        try
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var query = RunSc("query", HawkService);
                if (query.ExitCode != 0)
                    return; // not installed: the library will create it
                var state = Regex.Match(query.Output, @"STATE\s*:\s*(\d)");
                if (!state.Success || state.Groups[1].Value == "1")
                    return; // stopped
                RunSc("stop", HawkService);
                Thread.Sleep(700);
            }

            App.Log("hardware driver service is still active after asking it to stop; another program may be using it");
        }
        catch (Exception ex)
        {
            App.Log("hardware driver service check failed: " + ex.Message);
        }
    }

    private static (int ExitCode, string Output) RunSc(string verb, string service)
    {
        using var process = Process.Start(new ProcessStartInfo("sc.exe", $"{verb} {service}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (process is null)
            return (-1, "");
        // Both pipes have to be drained while the process runs: a full buffer would block it forever.
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(5000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            return (-1, "sc.exe 超时");
        }

        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    /// <summary>True once a CPU temperature has been read in this session.</summary>
    public bool CpuTempSeen => _cpuTempSeen;

    /// <summary>PawnIO is a separate install; the library looks for its uninstall entry.</summary>
    public static bool PawnIoInstalled
        => Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO") is not null;

    /// <summary>
    /// Reopens the sensors through PawnIO. Only worth it on machines that have PawnIO and where the
    /// portable driver never produced a reading: a single empty poll is not a reason to drop a working session.
    /// </summary>
    public bool SwitchToPawnIo()
    {
        if (_triedPawnIo || _cpuTempSeen || !Elevation.IsAdmin() || !PawnIoInstalled)
            return false;
        _triedPawnIo = true;
        try
        {
            _computer.Close();
            HardwareDriver.Kind = HardwareDriverKind.PawnIo;
            _computer.Open();
            IsOpen = true;
            // Opening through PawnIO worked: the earlier "initialization failed" message no longer applies.
            Error = null;
            return true;
        }
        catch (Exception ex)
        {
            Error = "传感器驱动切换到 PawnIO 失败：" + ex.Message;
            return false;
        }
    }

    public void Read(Sample sample, List<FanInfo> fans)
    {
        if (!IsOpen)
            return;

        Error = null;
        var gpu = new GpuFrame();
        foreach (var hardware in _computer.Hardware)
        {
            ReadHardware(hardware, sample, fans, ref gpu);
            foreach (var sub in hardware.SubHardware)
                ReadHardware(sub, sample, fans, ref gpu);
        }

        if (gpu.Name is not null)
            GpuName = gpu.Name;
        // The display prefers a discrete GPU. Cooling must also protect a hotter secondary GPU.
        gpu.Finish(sample);
        if (_hotGpus.Count > 0 && sample.ChipTemp is not >= FanController.EmergencyTempC)
            Error ??= "等待高温显卡连续两次确认降温";
        if (sample.CpuTemp is not null)
            _cpuTempSeen = true;
    }

    // One instance per poll. A sleeping adapter must not shadow values from an active adapter.
    internal struct GpuFrame
    {
        private int _temperatureRank, _loadRank, _powerRank, _clockRank, _nameRank;
        public string? Name { get; private set; }
        private float? _peakTemperature;

        public readonly void Finish(Sample sample) => sample.ChipTemp = _peakTemperature;

        public void Add(Sample sample, int rank, string name, float? temperature, float? load, float? power, float? clock)
        {
            if (temperature is float t)
            {
                _peakTemperature = Math.Max(_peakTemperature ?? t, t);
                if (rank > _temperatureRank)
                {
                    _temperatureRank = rank;
                    sample.GpuTemp = t;
                }
            }
            if (load.HasValue && rank > _loadRank)
            {
                _loadRank = rank;
                sample.GpuLoad = load;
            }
            if (power.HasValue && rank > _powerRank)
            {
                _powerRank = rank;
                sample.GpuPowerW = power;
            }
            if (clock.HasValue && rank > _clockRank)
            {
                _clockRank = rank;
                sample.GpuClockMhz = clock;
            }
            // Prefer the adapter which provided the displayed temperature.
            int nameRank = temperature.HasValue ? rank + 10 : rank;
            if (nameRank > _nameRank)
            {
                _nameRank = nameRank;
                Name = name;
            }
        }
    }

    private void ReadHardware(IHardware hardware, Sample sample, List<FanInfo> fans, ref GpuFrame gpu)
    {
        var type = hardware.HardwareType;
        bool isCpu = type == HardwareType.Cpu;
        bool isGpu = type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
        try
        {
            hardware.Update();
        }
        catch (Exception ex)
        {
            if (isCpu || isGpu)
                Error = "芯片传感器读取失败：" + ex.Message;
            return; // Sensor.Value may still hold the previous reading.
        }
        bool isBattery = type == HardwareType.Battery;
        bool isStorage = type == HardwareType.Storage;

        float? pkgTemp = null, coreMax = null, perCoreMax = null, coreClock = null, pkgPower = null;
        float? gpuTemp = null, gpuTempCore = null, gpuLoad = null, gpuLoadCore = null, gpuPower = null, gpuClock = null;
        float? designedCapacity = null, fullCapacity = null;

        foreach (var sensor in hardware.Sensors)
        {
            float? value = sensor.Value;
            if (value.HasValue && float.IsNaN(value.Value))
                value = null;

            if (sensor.SensorType == SensorType.Fan)
            {
                if (value is float fanValue)
                    AddFan(hardware, sensor, fanValue, isGpu, fans);
                continue;
            }

            if (value is not float v)
                continue;
            string name = sensor.Name;

            if (isCpu)
            {
                switch (sensor.SensorType)
                {
                    case SensorType.Temperature when name == "CPU Package":
                        pkgTemp ??= v;
                        break;
                    case SensorType.Temperature when name == "Core Max":
                        coreMax ??= v;
                        break;
                    case SensorType.Temperature when name.StartsWith("P-Core #", StringComparison.Ordinal) || name.StartsWith("E-Core #", StringComparison.Ordinal) || name.StartsWith("CPU Core #", StringComparison.Ordinal):
                        perCoreMax = Math.Max(perCoreMax ?? float.MinValue, v);
                        break;
                    case SensorType.Clock when name.StartsWith("P-Core #", StringComparison.Ordinal) || name.StartsWith("E-Core #", StringComparison.Ordinal) || name.StartsWith("CPU Core #", StringComparison.Ordinal):
                        coreClock = Math.Max(coreClock ?? 0, v);
                        break;
                    case SensorType.Power when name.Contains("Package", StringComparison.Ordinal):
                        pkgPower ??= v;
                        break;
                }
            }
            else if (isGpu)
            {
                switch (sensor.SensorType)
                {
                    case SensorType.Temperature:
                        gpuTemp ??= v;
                        if (name == "GPU Core")
                            gpuTempCore = v;
                        break;
                    case SensorType.Load:
                        gpuLoad ??= v;
                        if (name == "GPU Core")
                            gpuLoadCore = v;
                        break;
                    case SensorType.Power:
                        // "GPU Package" on NVIDIA, "GPU Power" / "GPU Package Power" elsewhere.
                        gpuPower ??= v;
                        break;
                    case SensorType.Clock when name == "GPU Core":
                        gpuClock = v;
                        break;
                }
            }
            else if (isBattery)
            {
                switch (sensor.SensorType)
                {
                    case SensorType.Level when name == "Charge Level":
                        sample.BatteryLevel ??= (int)Math.Round(v);
                        break;
                    case SensorType.Power:
                        sample.BatteryPowerW = Math.Abs(v);
                        break;
                    case SensorType.Temperature:
                        sample.BatteryTemp ??= v;
                        break;
                    case SensorType.Energy when name == "Designed Capacity":
                        designedCapacity = v;
                        break;
                    case SensorType.Energy when name == "Fully-Charged Capacity":
                        fullCapacity = v;
                        break;
                }
            }
            else if (isStorage)
            {
                switch (sensor.SensorType)
                {
                    case SensorType.Temperature when !name.Contains("Warning", StringComparison.Ordinal) && !name.Contains("Critical", StringComparison.Ordinal):
                        sample.SsdTemp ??= v;
                        break;
                    // Only Throughput sensors are rates; Data sensors are lifetime byte totals.
                    case SensorType.Throughput when name.Contains("Read", StringComparison.Ordinal):
                        sample.DiskReadBps ??= v;
                        break;
                    case SensorType.Throughput when name.Contains("Write", StringComparison.Ordinal):
                        sample.DiskWriteBps ??= v;
                        break;
                }
            }
        }

        if (isCpu)
        {
            if (string.IsNullOrEmpty(CpuName))
                CpuName = hardware.Name ?? "";
            // 0 is "the driver did not answer", not a reading: an absent MSR must not turn into "0 °C".
            sample.CpuTemp ??= Positive(pkgTemp) ?? Positive(coreMax) ?? Positive(perCoreMax);
            if (coreClock is > 0)
                sample.CpuClockMhz ??= coreClock;
            if (pkgPower is > 0)
                sample.CpuPowerW ??= pkgPower;
        }
        else if (isGpu)
        {
            // Hybrid graphics expose the iGPU too; keep the discrete GPU's readings.
            int rank = type == HardwareType.GpuNvidia ? 3 : type == HardwareType.GpuAmd ? 2 : 1;
            float? temperature = Positive(gpuTempCore) ?? Positive(gpuTemp);
            float? load = Finite(gpuLoadCore) ?? Finite(gpuLoad);
            float? power = Positive(gpuPower);
            float? clock = Positive(gpuClock);
            string id = hardware.Identifier.ToString();
            if (temperature >= FanController.EmergencyTempC)
                _hotGpus[id] = 0;
            else if (_hotGpus.ContainsKey(id))
            {
                if (temperature is not < 90)
                    _hotGpus[id] = 0;
                else if (++_hotGpus[id] >= 2)
                    _hotGpus.Remove(id);
            }
            gpu.Add(sample, rank, hardware.Name ?? "", temperature, load, power, clock);
        }
        else if (isBattery && designedCapacity.GetValueOrDefault() > 0 && fullCapacity.GetValueOrDefault() > 0)
        {
            sample.BatteryHealthPercent = Math.Clamp(fullCapacity.GetValueOrDefault() / designedCapacity.GetValueOrDefault() * 100f, 0, 100);
        }
    }

    /// <summary>A reading that is only meaningful when it is above zero (temperature, clock, power).</summary>
    private static float? Positive(float? value) => value is float v && float.IsFinite(v) && v > 0 ? v : null;

    /// <summary>A reading where zero is legitimate (GPU load), but NaN / infinity are not.</summary>
    private static float? Finite(float? value) => value is float v && float.IsFinite(v) ? v : null;

    private void AddFan(IHardware hardware, ISensor sensor, float value, bool isGpu, List<FanInfo> fans)
    {
        var control = sensor.Control;
        string id = sensor.Identifier?.ToString() ?? "fan:" + (sensor.Name ?? "");
        // Undefined means the chip's control registers are not known, so writing would do nothing.
        bool controllable = control is not null && control.ControlMode != ControlMode.Undefined;
        if (controllable && control is not null)
            _controls[id] = control;

        float? rpm = null, percent = null, min = null, max = null;
        if (isGpu)
        {
            // The dGPU reports its fan in percent, not RPM.
            percent = value;
        }
        else
        {
            rpm = value;
            min = sensor.Min;
            max = sensor.Max;
            if (min is float mn && mn > value)
                min = value;
        }

        fans.Add(new FanInfo(id, FanName(hardware, sensor.Name ?? "", isGpu), rpm, min, max, percent, controllable));
    }

    private static string FanName(IHardware hardware, string name, bool isGpu)
    {
        if (isGpu)
            return "GPU 风扇";
        if (name.StartsWith("Fan #", StringComparison.Ordinal))
            return "风扇 " + name[5..];
        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase))
            return "CPU 风扇";
        return string.IsNullOrEmpty(name) ? "风扇" : name;
    }

    public void Dispose()
    {
        if (!IsOpen)
            return;
        try
        {
            _computer.Close();
        }
        catch
        {
        }

        IsOpen = false;
    }
}
