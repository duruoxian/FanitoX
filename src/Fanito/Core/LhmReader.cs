using Fanito.Models;
using LibreHardwareMonitor.Hardware;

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
    private int _gpuRank;

    public bool IsOpen { get; private set; }
    public string? Error { get; private set; }
    public string CpuName { get; private set; } = "";
    public string GpuName { get; private set; } = "";
    public IReadOnlyDictionary<string, IControl> Controls => _controls;

    public void Open()
    {
        try
        {
            _computer.Open();
            IsOpen = true;
        }
        catch (Exception ex)
        {
            Error = "传感器库初始化失败：" + ex.Message;
        }
    }

    public void Read(Sample sample, List<FanInfo> fans)
    {
        if (!IsOpen)
            return;

        foreach (var hardware in _computer.Hardware)
        {
            ReadHardware(hardware, sample, fans);
            foreach (var sub in hardware.SubHardware)
                ReadHardware(sub, sample, fans);
        }
    }

    private void ReadHardware(IHardware hardware, Sample sample, List<FanInfo> fans)
    {
        try
        {
            hardware.Update();
        }
        catch
        {
        }

        var type = hardware.HardwareType;
        bool isCpu = type == HardwareType.Cpu;
        bool isGpu = type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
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
                    case SensorType.Temperature:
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
            sample.CpuTemp ??= pkgTemp ?? coreMax ?? perCoreMax;
            sample.CpuClockMhz ??= coreClock;
            // Without the kernel driver MSR reads come back as 0 rather than failing; don't report that as a reading.
            if (pkgPower is > 0)
                sample.CpuPowerW ??= pkgPower;
        }
        else if (isGpu)
        {
            // Hybrid graphics expose the iGPU too; keep the discrete GPU's readings.
            int rank = type == HardwareType.GpuNvidia ? 3 : type == HardwareType.GpuAmd ? 2 : 1;
            bool prefer = rank > _gpuRank;
            _gpuRank = Math.Max(_gpuRank, rank);
            if (string.IsNullOrEmpty(GpuName) || prefer)
                GpuName = hardware.Name ?? "";
            if (prefer)
            {
                sample.GpuTemp = gpuTempCore ?? gpuTemp;
                sample.GpuLoad = gpuLoadCore ?? gpuLoad;
                sample.GpuPowerW = gpuPower;
                sample.GpuClockMhz = gpuClock;
            }
        }
        else if (isBattery && designedCapacity.GetValueOrDefault() > 0 && fullCapacity.GetValueOrDefault() > 0)
        {
            sample.BatteryHealthPercent = Math.Clamp(fullCapacity.GetValueOrDefault() / designedCapacity.GetValueOrDefault() * 100f, 0, 100);
        }
    }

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
