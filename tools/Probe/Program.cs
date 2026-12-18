// Lists everything LibreHardwareMonitor can see on this machine. Throwaway diagnostic tool.
using System.Security.Principal;
using Fanito.Core;
using LibreHardwareMonitor.Hardware;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"Probe start {DateTime.Now:O} 64bit={Environment.Is64BitProcess} admin={IsAdmin()}");

var computer = new Computer
{
    IsCpuEnabled = true,
    IsGpuEnabled = true,
    IsMemoryEnabled = true,
    IsMotherboardEnabled = true,
    IsStorageEnabled = true,
    IsNetworkEnabled = true,
    IsBatteryEnabled = true,
    IsControllerEnabled = true,
    IsPsuEnabled = true,
};

try
{
    computer.Open();
    Console.WriteLine("Open OK");
}
catch (Exception ex)
{
    Console.WriteLine("Open FAILED: " + ex);
}

for (int round = 1; round <= 3; round++)
{
    Console.WriteLine($"===== round {round} =====");
    foreach (var hardware in computer.Hardware)
    {
        Dump(hardware, 0);
        foreach (var sub in hardware.SubHardware)
            Dump(sub, 1);
    }

    Thread.Sleep(1500);
}

try
{
    computer.Close();
    Console.WriteLine("Close OK");
}
catch (Exception ex)
{
    Console.WriteLine("Close: " + ex.Message);
}

// HP BIOS mailbox, read-only commands only (the write path is left to the app after the user consents).
Console.WriteLine("===== HP BIOS WMI mailbox =====");
Console.WriteLine($"board vendor={HpBios.BoardVendor} product={HpBios.BoardProduct} writableBoard={HpBios.IsWritableBoard}");
using (var bios = new HpBios())
{
    Console.WriteLine($"available={bios.IsAvailable} error={bios.LastError ?? "-"}");
    if (bios.IsAvailable)
    {
        Console.WriteLine($"system data: softwareFanControl={bios.ReadSoftwareFanControl()} error={bios.LastError ?? "-"}");
        var table = bios.ReadFanTable();
        Console.WriteLine($"fan table: {(table is null ? "null" : $"fans={table.FanCount} minLevel={table.MinLevel} maxLevel={table.MaxLevel}")} error={bios.LastError ?? "-"}");
        var speeds = bios.ReadFanSpeeds();
        Console.WriteLine($"fan speeds: {(speeds is null ? "null" : $"cpu={speeds[0] * 100} rpm gpu={(speeds.Length > 1 ? speeds[1] * 100 : 0)} rpm")} error={bios.LastError ?? "-"}");
        Console.WriteLine($"max fan: {bios.ReadMaxFan()} error={bios.LastError ?? "-"}");
        Console.WriteLine($"chassis temp: ok={bios.ReadChassisTemperature(out int chassis)} value={chassis} error={bios.LastError ?? "-"}");
    }
}

Console.WriteLine("done");

static bool IsAdmin()
{
    using var identity = WindowsIdentity.GetCurrent();
    return identity.Owner is not null && identity.Owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
}

static void Dump(IHardware hardware, int depth)
{
    string pad = new(' ', depth * 2);
    try
    {
        hardware.Update();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"{pad}! update {hardware.Name}: {ex.Message}");
    }

    Console.WriteLine($"{pad}[{hardware.HardwareType}] {hardware.Name} ({hardware.Identifier})");
    foreach (var sensor in hardware.Sensors)
    {
        string value = sensor.Value is float v && float.IsNaN(v) ? "NaN" : sensor.Value?.ToString() ?? "null";
        string extra = string.Empty;
        var control = sensor.Control;
        if (control is not null)
        {
            extra = $"  CONTROL mode={control.ControlMode} sw={control.SoftwareValue} range={control.MinSoftwareValue}..{control.MaxSoftwareValue}";
        }

        Console.WriteLine($"{pad}  - {sensor.SensorType,-11} {sensor.Name,-30} = {value,-10} min={sensor.Min} max={sensor.Max} idx={sensor.Index}{extra}");
    }
}
