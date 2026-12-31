using System.Globalization;
using System.Text;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 一个 hwmon 风扇通道的 sysfs 读写。Linux 上 pwmn 与 fann_input 位于同一个
/// /sys/class/hwmon/hwmonX/ 目录，pwm1_enable 由整个驱动共享（两路风扇共用）。
///
/// 这里只做文件层的事：探测是否可写、读值、写值。探测策略与权限降级由
/// <see cref="LinuxFanController"/> 决定。
/// </summary>
internal interface IPwmChannel
{
    string Directory { get; }
    string Id { get; }
    string DisplayName { get; }
    string EnablePath { get; }
    bool CanControl { get; }
    void ProbeWritable();
    PwmReading Read();
    int? ReadEnable();
    bool TryWriteEnable(int value, out string? error);
    bool TryWritePwm(int value, out string? error);
}

public sealed class PwmChannel : IPwmChannel
{
    /// <summary>pwmN 的满量程。</summary>
    public const int Maximum = 255;

    public const int EnableFullSpeed = 0;
    public const int EnableManual = 1;
    public const int EnableAutomatic = 2;

    public PwmChannel(string directory, string hwmonName, int index)
    {
        Directory = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        HwmonName = hwmonName;
        Index = index;
        PwmPath = Path.Combine(Directory, $"pwm{index}");
        // 多通道驱动可能给每一路独立的 pwmN_enable；没有就沿用共享的 pwm1_enable。
        EnablePath = ChooseEnablePath(Directory, index);
        FanInputPath = Path.Combine(Directory, $"fan{index}_input");

        var hwmon = Path.GetFileName(Directory);
        Id = $"{hwmon}:fan{index}";
        DisplayName = index switch
        {
            1 => "CPU 风扇",
            2 => "GPU 风扇",
            _ => $"风扇 {index}",
        };
    }

    public string Directory { get; }
    public string HwmonName { get; }
    public int Index { get; }
    public string Id { get; }
    public string DisplayName { get; }
    public string PwmPath { get; }
    public string EnablePath { get; }
    public string FanInputPath { get; }

    /// <summary>pwmN 这个文件本身是否允许当前进程写入。</summary>
    public bool PwmWritable { get; private set; }

    /// <summary>pwm1_enable 是否允许写入。两路共用一个 enable 文件。</summary>
    public bool EnableWritable { get; private set; }

    public bool CanControl => PwmWritable && EnableWritable;

    private static string ChooseEnablePath(string directory, int index)
    {
        var perChannel = Path.Combine(directory, $"pwm{index}_enable");
        return File.Exists(perChannel) ? perChannel : Path.Combine(directory, "pwm1_enable");
    }

    /// <summary>只打开一次写句柄来判断权限，不写入任何内容，也不产生日志。</summary>
    public void ProbeWritable()
    {
        PwmWritable = IsWritableFile(PwmPath);
        EnableWritable = IsWritableFile(EnablePath);
    }

    public PwmReading Read()
    {
        int? raw = TryReadInt(PwmPath);
        int? enable = TryReadInt(EnablePath);
        float? rpm = TryReadFloat(FanInputPath);
        float? percent = raw is int value
            ? Math.Clamp(value, 0, Maximum) * 100f / Maximum
            : null;

        return new PwmReading(raw, percent, enable, rpm);
    }

    public int? ReadEnable() => TryReadInt(EnablePath);

    public bool TryWriteEnable(int value, out string? error)
        => TryWriteInt(EnablePath, value, out error);

    public bool TryWritePwm(int value, out string? error)
        => TryWriteInt(PwmPath, value, out error);

    /// <summary>0~100 映射到 0~255，四舍五入。</summary>
    public static int ScalePercent(int percent)
        => (int)Math.Round(
            Math.Clamp(percent, 0, 100) * (double)Maximum / 100d,
            MidpointRounding.AwayFromZero);

    public static string? ReadHwmonName(string directory)
        => TryReadText(Path.Combine(directory, "name"))?.Trim();

    public static bool IsWritableFile(string path)
    {
        try
        {
            // 只碰 sysfs：把 FANITO_HWMON_PATH 指向 /tmp 下的 FIFO 会让「打开写句柄」永久阻塞。
            if (OperatingSystem.IsLinux() && !UnixIdentity.IsSysfsPath(path))
                return false;

            if (UnixIdentity.IsSymbolicLink(path))
                return false;

            if (!File.Exists(path))
                return false;

            // 打开写句柄只检查权限；sysfs 的 store 回调不会被触发。
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static int? TryReadInt(string path)
    {
        var text = TryReadText(path);
        if (text is null)
            return null;
        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;
    }

    public static float? TryReadFloat(string path)
    {
        var text = TryReadText(path);
        if (text is null)
            return null;
        return float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value
            : null;
    }

    public static string? TryReadText(string path, int maxBytes = 512)
    {
        try
        {
            // FIFO、设备节点等非普通文件在 sysfs 之外：直接拒绝，避免读不到结尾而永久阻塞。
            if (OperatingSystem.IsLinux() && !UnixIdentity.IsSysfsPath(path))
                return null;
            if (UnixIdentity.IsSymbolicLink(path) || !File.Exists(path))
                return null;

            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None);
            var buffer = new byte[Math.Clamp(maxBytes, 16, 4096)];
            int read = stream.Read(buffer, 0, buffer.Length);
            return read <= 0 ? null : Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool TryWriteInt(string path, int value, out string? error)
        => TryWriteText(path, value.ToString(CultureInfo.InvariantCulture), out error);

    private static bool TryWriteText(string path, string value, out string? error)
    {
        error = null;
        if (OperatingSystem.IsLinux() && !UnixIdentity.IsSysfsPath(path))
        {
            error = "路径不在 /sys 下，拒绝写入";
            return false;
        }

        if (UnixIdentity.IsSymbolicLink(path))
        {
            error = "路径是符号链接，拒绝写入";
            return false;
        }

        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            var bytes = Encoding.ASCII.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary>一次读取的原始值。Enable 为 0/1/2 时分别表示全速/手动/自动。</summary>
public readonly record struct PwmReading(int? Raw, float? Percent, int? Enable, float? Rpm);

/// <summary>
/// 只有 platform_profile 的机器（没有 hwmon pwm）的兜底写入口。
/// 固件通常只接受 quiet / balanced / performance 三种档位，不能给出任意占空比。
/// </summary>
internal interface IProfileChannel
{
    bool CanWrite { get; }
    string? CurrentProfile { get; }
    void ProbeWritable();
    string? Pick(params string[] candidates);
    string? PreferredReleaseProfile();
    bool TryWrite(string? profile, out string? error);
}

public sealed class PlatformProfileChannel : IProfileChannel
{
    public const string ProfilePath = "/sys/firmware/acpi/platform_profile";
    public const string ChoicesPath = "/sys/firmware/acpi/platform_profile_choices";

    public PlatformProfileChannel()
    {
        Choices = ReadChoices();
        OriginalProfile = TryReadText(ProfilePath)?.Trim();
        ProbeWritable();
    }

    public static bool Exists => File.Exists(ProfilePath);

    public bool CanWrite { get; private set; }
    public IReadOnlyList<string> Choices { get; }
    public string? OriginalProfile { get; }
    public string? CurrentProfile => TryReadText(ProfilePath)?.Trim();

    public void ProbeWritable()
        => CanWrite = PwmChannel.IsWritableFile(ProfilePath);

    /// <summary>在 choices 里挑第一个可用项；choices 读不到时接受内核的标准名字。</summary>
    public string? Pick(params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (Choices.Count == 0)
                return candidate;
            foreach (var choice in Choices)
            {
                if (string.Equals(choice, candidate, StringComparison.OrdinalIgnoreCase))
                    return choice;
            }
        }

        return Choices.Count > 0 ? Choices[0] : null;
    }

    /// <summary>
    /// 交还时优先恢复进程启动时读到的档位（用户原本可能是 performance / quiet），
    /// 只有那个档位已经不在 choices 里才退回内核标准档。
    /// </summary>
    public string? PreferredReleaseProfile()
    {
        if (!string.IsNullOrWhiteSpace(OriginalProfile))
        {
            if (Choices.Count == 0)
                return OriginalProfile;

            foreach (var choice in Choices)
            {
                if (string.Equals(choice, OriginalProfile, StringComparison.OrdinalIgnoreCase))
                    return choice;
            }
        }

        return Pick("balanced", "quiet", "performance");
    }

    public bool TryWrite(string? profile, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(profile))
        {
            error = "platform_profile 没有可用档位";
            return false;
        }

        if (OperatingSystem.IsLinux() && !UnixIdentity.IsSysfsPath(ProfilePath))
        {
            error = "platform_profile 不在 /sys 下，拒绝写入";
            return false;
        }

        if (UnixIdentity.IsSymbolicLink(ProfilePath))
        {
            error = "platform_profile 是符号链接，拒绝写入";
            return false;
        }

        try
        {
            using var stream = new FileStream(
                ProfilePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            var bytes = Encoding.ASCII.GetBytes(profile);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static IReadOnlyList<string> ReadChoices()
    {
        var text = TryReadText(ChoicesPath);
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<string>();

        return text
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
    }

    private static string? TryReadText(string path)
        => PwmChannel.TryReadText(path);
}