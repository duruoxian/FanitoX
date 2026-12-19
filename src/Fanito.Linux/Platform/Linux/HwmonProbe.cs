using System.Globalization;
using System.Text;

namespace Fanito.Platform.Linux;

/// <summary>一个 hwmon 属性的探测结果。Readable/Writable 是“当前用户能否读/写”的实际结果。</summary>
public sealed record HwmonFileInfo(string FileName, string Path, bool Readable, bool Writable);

/// <summary>
/// 一个 /sys/class/hwmon/hwmonN 目录的概况。Temperature/Fan/Power 三个清单就是 --probe 要打印的内容，
/// Fan 里同时含 fanN_input 与 pwmN（后者通常可写，是风扇控制的入口）。
/// </summary>
public sealed record HwmonDirectoryInfo(
    string Path,
    string Name,
    IReadOnlyList<HwmonFileInfo> Temperatures,
    IReadOnlyList<HwmonFileInfo> Fans,
    IReadOnlyList<HwmonFileInfo> Powers);

/// <summary>
/// hwmon 目录扫描。只读 /sys/class/hwmon，不加载模块、不提权；任何读不到的目录跳过而不是抛异常。
/// <see cref="Enumerate"/> 做完整探测（含可读/可写测试），<see cref="EnumerateNames"/> 只取目录与 name，
/// 供每秒都跑的采集路径复用，避免每次采样都打开一遍所有属性文件。
/// </summary>
public static class HwmonProbe
{
    public const string DefaultRoot = "/sys/class/hwmon";

    /// <summary>完整探测：name + 温度/风扇/功耗文件清单 + 可读/可写性。</summary>
    public static IReadOnlyList<HwmonDirectoryInfo> Enumerate(string root = DefaultRoot)
    {
        var result = new List<HwmonDirectoryInfo>();
        foreach (var (dir, name) in EnumerateNames(root))
        {
            var temperatures = new List<HwmonFileInfo>();
            var fans = new List<HwmonFileInfo>();
            var powers = new List<HwmonFileInfo>();

            foreach (var file in ListFiles(dir))
            {
                var fileName = System.IO.Path.GetFileName(file);
                var info = new HwmonFileInfo(fileName, file, CanRead(file), CanWrite(file));
                if (IsTemperature(fileName))
                    temperatures.Add(info);
                else if (IsFan(fileName))
                    fans.Add(info);
                else if (IsPower(fileName))
                    powers.Add(info);
            }

            result.Add(new HwmonDirectoryInfo(dir, name, temperatures, fans, powers));
        }

        return result;
    }

    /// <summary>只取 hwmon 目录与 name，用于高频采集路径。</summary>
    public static IReadOnlyList<(string Path, string Name)> EnumerateNames(string root = DefaultRoot)
    {
        var result = new List<(string Path, string Name)>();
        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(root);
        }
        catch
        {
            return result;
        }

        Array.Sort(dirs, CompareHwmonNames);
        foreach (var dir in dirs)
        {
            try
            {
                result.Add((dir, Sysfs.Text(System.IO.Path.Combine(dir, "name")) ?? ""));
            }
            catch
            {
            }
        }

        return result;
    }

    /// <summary>把探测结果排成给人看的文本，供 --probe 直接 Console.Write。</summary>
    public static string Describe(string root = DefaultRoot)
        => Describe(Enumerate(root), root);

    public static string Describe(IReadOnlyList<HwmonDirectoryInfo> directories, string root = DefaultRoot)
    {
        var sb = new StringBuilder();
        sb.Append("hwmon: ").Append(root).Append(" (").Append(directories.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(" 个)");
        foreach (var dir in directories)
        {
            sb.Append(dir.Path).Append("  name=").AppendLine(string.IsNullOrEmpty(dir.Name) ? "?" : dir.Name);
            AppendGroup(sb, "temp ", dir.Temperatures);
            AppendGroup(sb, "fan  ", dir.Fans);
            AppendGroup(sb, "power", dir.Powers);
        }

        return sb.ToString();
    }

    private static void AppendGroup(StringBuilder sb, string label, IReadOnlyList<HwmonFileInfo> files)
    {
        foreach (var file in files)
        {
            var value = Sysfs.Text(file.Path);
            sb.Append("  ").Append(label).Append(' ').Append(file.FileName);
            if (value is not null)
                sb.Append(" = ").Append(value);
            sb.Append("  [").Append(file.Readable ? "r" : "-").Append(file.Writable ? "w" : "-").AppendLine("]");
        }
    }

    private static string[] ListFiles(string dir)
    {
        try
        {
            var files = Directory.GetFiles(dir);
            Array.Sort(files, StringComparer.Ordinal);
            return files;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static bool IsTemperature(string fileName)
        => fileName.StartsWith("temp", StringComparison.Ordinal) && fileName.EndsWith("_input", StringComparison.Ordinal);

    private static bool IsFan(string fileName)
        => fileName.StartsWith("fan", StringComparison.Ordinal) && fileName.EndsWith("_input", StringComparison.Ordinal)
           || IsPwm(fileName);

    private static bool IsPwm(string fileName)
    {
        if (!fileName.StartsWith("pwm", StringComparison.Ordinal) || fileName.Length <= 3)
            return false;
        for (int i = 3; i < fileName.Length; i++)
        {
            if (!char.IsAsciiDigit(fileName[i]))
                return false;
        }

        return true;
    }

    private static bool IsPower(string fileName)
        => fileName.StartsWith("power", StringComparison.Ordinal)
           && (fileName.EndsWith("_input", StringComparison.Ordinal) || fileName.EndsWith("_average", StringComparison.Ordinal));

    private static bool CanRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool CanWrite(string path)
    {
        if (OperatingSystem.IsWindows())
            return CanOpenForWrite(path);

        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>非 Unix 平台（开发机上的 Windows）用打开方式判定，仅用于 --probe 输出。</summary>
    private static bool CanOpenForWrite(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int CompareHwmonNames(string? a, string? b)
    {
        int cmp = TrailingNumber(a).CompareTo(TrailingNumber(b));
        return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a, b);
    }

    private static long TrailingNumber(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return -1;
        int end = name.Length;
        int start = end;
        while (start > 0 && char.IsAsciiDigit(name[start - 1]))
            start--;
        if (start == end)
            return -1;
        return long.TryParse(name.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : -1;
    }
}

/// <summary>sysfs/procfs 文本读取。所有失败都返回 null，绝不向调用方抛异常。</summary>
internal static class Sysfs
{
    public static string? Text(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path).Trim();
            return text.Length == 0 ? null : text;
        }
        catch
        {
            return null;
        }
    }

    public static long? Integer(string path)
        => ParseInteger(Text(path));

    public static double? Number(string path)
    {
        var text = Text(path);
        return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public static long? ParseInteger(string? text)
        => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}