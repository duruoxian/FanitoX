using System.Management;
using Microsoft.Win32;

namespace Fanito.Core;

public sealed record FanTable(int FanCount, int MinLevel, int MaxLevel);

/// <summary>
/// HP's BIOS WMI mailbox (root\wmi, class hpqBIntM): the interface Omen Gaming Hub uses for fans on Omen / Victus.
/// Command numbers and layouts follow the Linux hp-wmi driver. Reads have no side effects; only
/// <see cref="WriteLevels"/> changes fan state. Needs an elevated process to see the WMI instances.
/// </summary>
public sealed class HpBios : IDisposable
{
    private const string Scope = @"root\wmi";
    private const string MethodClass = "hpqBIntM";
    private const string InputClass = "hpqBDataIn";
    private const uint Command = 0x20008;
    private static readonly byte[] Sign = { 0x53, 0x45, 0x43, 0x55 };
    private static readonly byte[] Zero4 = { 0, 0, 0, 0 };

    private const uint CmdFanCount = 0x10;
    private const uint CmdMaxFanGet = 0x26;
    private const uint CmdMaxFanSet = 0x27;
    private const uint CmdSystemData = 0x28;
    private const uint CmdFanSpeed = 0x2D;
    private const uint CmdFanLevels = 0x2E;
    private const uint CmdFanTable = 0x2F;

    // Boards whose fan write path owners have verified on Windows. Every other HP board stays read-only.
    private static readonly HashSet<string> WritableBoards = new(StringComparer.OrdinalIgnoreCase) { "8BBE" };

    private readonly object _sync = new();
    private ManagementObject? _instance;
    private ManagementClass? _inputClass;

    public string? LastError { get; private set; }

    public static string BoardProduct
    {
        get
        {
            try
            {
                return Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", "") as string ?? "";
            }
            catch
            {
                return "";
            }
        }
    }

    public static string BoardVendor
    {
        get
        {
            try
            {
                return Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardManufacturer", "") as string ?? "";
            }
            catch
            {
                return "";
            }
        }
    }

    public static bool IsHpBoard => BoardVendor.Contains("HP", StringComparison.OrdinalIgnoreCase);

    public static bool IsWritableBoard => WritableBoards.Contains(BoardProduct);

    /// <summary>True once the mailbox answered a read.</summary>
    public bool IsAvailable => Instance() is not null;

    private ManagementObject? Instance()
    {
        lock (_sync)
        {
            if (_instance is not null)
                return _instance;
            try
            {
                _inputClass ??= new ManagementClass(Scope, InputClass, null);
                using var searcher = new ManagementObjectSearcher(Scope, "SELECT * FROM " + MethodClass);
                using var collection = searcher.Get();
                foreach (ManagementObject item in collection)
                {
                    _instance = item;
                    break;
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _instance = null;
            }

            return _instance;
        }
    }

    /// <summary>One mailbox round trip. Returns null when WMI fails or the BIOS reports a non-zero return code.</summary>
    public byte[]? Query(uint commandType, byte[] payload, int outputSize)
    {
        lock (_sync)
        {
            var instance = Instance();
            if (instance is null || _inputClass is null)
                return null;
            try
            {
                using var input = _inputClass.CreateInstance();
                input["Command"] = Command;
                input["CommandType"] = commandType;
                input["Sign"] = Sign;
                input["Size"] = (uint)payload.Length;
                input["hpqBData"] = payload;
                string method = "hpqBIOSInt" + outputSize;
                using var inParams = instance.GetMethodParameters(method);
                inParams["InData"] = input;
                using var result = instance.InvokeMethod(method, inParams, null);
                if (result?["OutData"] is not ManagementBaseObject outData)
                {
                    LastError = "no OutData (commandType 0x" + commandType.ToString("X2") + ")";
                    return null;
                }

                object? code = outData["rwReturnCode"];
                if (code is null || Convert.ToUInt32(code) != 0)
                {
                    LastError = "rwReturnCode=" + code + " (commandType 0x" + commandType.ToString("X2") + ")";
                    return null;
                }

                LastError = null;
                return outputSize == 0 ? Array.Empty<byte>() : outData["Data"] as byte[];
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                try
                {
                    _instance?.Dispose();
                }
                catch
                {
                }

                _instance = null;
                return null;
            }
        }
    }

    /// <summary>Firmware-reported speed per fan in units of 100 RPM (byte 0 = CPU, byte 1 = GPU).</summary>
    public byte[]? ReadFanSpeeds()
    {
        var data = Query(CmdFanSpeed, Zero4, 128);
        return data is { Length: >= 2 } ? data : null;
    }

    /// <summary>Level range the firmware's own curve uses (header: fan count, then cpu / gpu / noise triples).</summary>
    public FanTable? ReadFanTable()
    {
        var data = Query(CmdFanTable, Zero4, 128);
        if (data is null || data.Length < 3 || data[0] == 0)
            return null;
        int min = byte.MaxValue, max = 0;
        int entries = (data.Length - 2) / 3;
        for (int i = 0; i < entries; i++)
        {
            int cpu = data[2 + i * 3], gpu = data[3 + i * 3], noise = data[4 + i * 3];
            if (cpu == 0 && gpu == 0 && noise == 0)
                break;
            min = Math.Min(min, cpu);
            max = Math.Max(max, cpu);
        }

        return min == byte.MaxValue || max == 0 ? null : new FanTable(data[0], min, max);
    }

    public bool ReadSoftwareFanControl()
    {
        var data = Query(CmdSystemData, Zero4, 128);
        return data is { Length: > 4 } && (data[4] & 0x01) != 0;
    }

    public bool ReadMaxFan()
    {
        var data = Query(CmdMaxFanGet, Zero4, 4);
        return data is { Length: >= 1 } && data[0] != 0;
    }

    public bool ReadChassisTemperature(out int celsius)
    {
        var data = Query(0x23, new byte[] { 1, 0, 0, 0 }, 4);
        celsius = data is { Length: >= 1 } ? data[0] : 0;
        return data is { Length: >= 1 };
    }

    /// <summary>
    /// Writes both fan levels (0 = firmware automatic). Order matters and is taken from the kernel driver:
    /// 0x10 enters the user-defined fan state (the firmware drops back after 120 s), then max-fan off, then the levels.
    /// </summary>
    public bool WriteLevels(byte cpuLevel, byte gpuLevel)
        => Query(CmdFanCount, Zero4, 4) is not null
        && Query(CmdMaxFanSet, Zero4, 0) is not null
        && WriteFanLevels(cpuLevel, gpuLevel);

    /// <summary>Changes the levels while the user-defined fan state is already active.</summary>
    public bool WriteFanLevels(byte cpuLevel, byte gpuLevel)
        => Query(CmdFanLevels, new byte[] { cpuLevel, gpuLevel }, 0) is not null;

    /// <summary>Re-arms the user-defined state before its 120 s timeout and restates the levels.</summary>
    public bool MaintainLevels(byte cpuLevel, byte gpuLevel)
        => Query(CmdFanCount, Zero4, 4) is not null && WriteFanLevels(cpuLevel, gpuLevel);

    public void Dispose()
    {
        lock (_sync)
        {
            try
            {
                _instance?.Dispose();
                _inputClass?.Dispose();
            }
            catch
            {
            }

            _instance = null;
            _inputClass = null;
        }
    }
}
