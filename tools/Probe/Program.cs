// Lists everything LibreHardwareMonitor can see on this machine. Throwaway diagnostic tool.
using System.Security.Principal;
using Fanito.Core;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.KernelDriver;
using BlackSharp.Driver.Devices;

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Contains("--fan-test"))
{
    RunFanTest();
    return;
}

if (args.Contains("--fan-exp"))
{
    RunFanExperiment();
    return;
}
Console.WriteLine($"Probe start {DateTime.Now:O} 64bit={Environment.Is64BitProcess} admin={IsAdmin()}");
Console.WriteLine("===== hardware drivers =====");
foreach (HardwareDriverKind kind in Enum.GetValues<HardwareDriverKind>())
    Console.WriteLine($"driver option: {kind}");
// Hawk is the portable driver that ships with the library; PawnIO would have to be installed first.
HardwareDriver.Kind = HardwareDriverKind.Hawk;
Console.WriteLine($"selected driver: {HardwareDriver.Kind}");
// Ask the portable driver directly, so an open failure comes with a reason instead of silent null sensors.
if (DriverDevice.TryOpen(out var hawk, out var hawkFailure))
{
    Console.WriteLine(hawk.TryGetVersion(out var hawkVersion, out var versionFailure)
        ? $"HAWK driver opened, version {hawkVersion.Major}.{hawkVersion.Minor}.{hawkVersion.Patch}"
        : $"HAWK driver opened but version failed: {versionFailure}");
    hawk.Dispose();
}
else
{
    Console.WriteLine($"HAWK driver open failed: {hawkFailure} {DriverDevice.LastOpenDiagnostic}");
}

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

// Writes two moderate fan levels through HP's BIOS mailbox, reads the speeds back, hands the fans
// back to the firmware and reads again. Levels are RPM / 100; the firmware also drops the state after 120 s.
static void RunFanTest()
{
    Console.WriteLine($"fan test start {DateTime.Now:O} admin={IsAdmin()} board={HpBios.BoardProduct} writable={HpBios.IsWritableBoard}");
    using var bios = new HpBios();
    if (!bios.IsAvailable || !HpBios.IsWritableBoard)
    {
        Console.WriteLine($"mailbox unavailable (available={bios.IsAvailable}) or board not writable: {bios.LastError}");
        return;
    }

    var table = bios.ReadFanTable();
    int max = table?.MaxLevel ?? 59;
    Console.WriteLine($"fan table: {(table is null ? "null" : $"fans={table.FanCount} min={table.MinLevel} max={table.MaxLevel}")}; software fan control={bios.ReadSoftwareFanControl()}");
    Show(bios, "baseline");
    foreach (byte level in new byte[] { 30, 45 })
    {
        if (level >= max)
            continue;
        bool ok = bios.WriteLevels(level, level);
        Console.WriteLine($"write {level}/{level} (about {level * 100} rpm): {(ok ? "ok" : "FAILED " + bios.LastError)}");
        for (int i = 1; i <= 3; i++)
        {
            Thread.Sleep(1500);
            Show(bios, $"  after write {level} +{i * 1.5:N1}s");
        }
    }

    bool released = bios.WriteLevels(0, 0);
    Console.WriteLine($"release (0/0): {(released ? "ok" : "FAILED " + bios.LastError)}");
    for (int i = 1; i <= 4; i++)
    {
        Thread.Sleep(1500);
        Show(bios, $"  after release +{i * 1.5:N1}s");
    }

    Console.WriteLine("fan test done");
}

// Steps through the mailbox commands one at a time while the user-defined fan state is active, to learn
// which command changes or ends it. Levels stay between 30 and 50 (about 3000-5000 rpm).
static void RunFanExperiment()
{
    Console.WriteLine($"fan experiment start {DateTime.Now:O} admin={IsAdmin()} board={HpBios.BoardProduct}");
    using var bios = new HpBios();
    if (!bios.IsAvailable || !HpBios.IsWritableBoard)
    {
        Console.WriteLine("mailbox unavailable: " + bios.LastError);
        return;
    }

    var table = bios.ReadFanTable();
    Console.WriteLine($"fan table: {(table is null ? "null" : $"min={table.MinLevel} max={table.MaxLevel}")}");
    Show(bios, "baseline");
    Step(bios, "full sequence 30/30", () => bios.WriteLevels(30, 30));
    Step(bios, "bare 0x2E 35/35", () => Raw(bios, 0x2E, new byte[] { 35, 35 }));
    Step(bios, "0x10 alone", () => Raw(bios, 0x10, new byte[] { 0, 0, 0, 0 }, 4));
    Step(bios, "bare 0x2E 40/40", () => Raw(bios, 0x2E, new byte[] { 40, 40 }));
    Step(bios, "0x27 {0} alone", () => Raw(bios, 0x27, new byte[] { 0, 0, 0, 0 }));
    Step(bios, "bare 0x2E 42/42", () => Raw(bios, 0x2E, new byte[] { 42, 42 }));
    Step(bios, "full sequence 45/45", () => bios.WriteLevels(45, 45));
    Step(bios, "full sequence 50/50", () => bios.WriteLevels(50, 50));
    Step(bios, "release 0/0", () => bios.WriteLevels(0, 0), extra: 2);
    Console.WriteLine("fan experiment done");
}

static bool Raw(HpBios bios, uint commandType, byte[] payload, int outputSize = 0)
    => bios.Query(commandType, payload, outputSize) is not null;

static void Step(HpBios bios, string label, Func<bool> action, int extra = 0)
{
    bool ok = action();
    Console.WriteLine($"{label,-22} {(ok ? "ok" : "FAILED " + bios.LastError)}");
    for (int i = 1; i <= 2 + extra; i++)
    {
        Thread.Sleep(2000);
        Show(bios, $"  +{i * 2}s");
    }
}

static void Show(HpBios bios, string label)
{
    var speed = bios.ReadFanSpeeds();
    string cpu = speed is null ? "?" : (speed[0] * 100).ToString();
    string gpu = speed is null ? "?" : (speed[1] * 100).ToString();
    Console.WriteLine($"{label,-28} cpu={cpu} rpm  gpu={gpu} rpm  maxFan={bios.ReadMaxFan()}");
}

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
