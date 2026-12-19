namespace Fanito.UI.Settings;

/// <summary>一个正在管风扇的外部程序。</summary>
public sealed record ExternalFanManager(string Name, int ProcessId, string Evidence);

/// <summary>
/// 只读扫描 /proc，找出可能在管风扇的其它程序（Omen 系工具、nbfc、fancontrol、thinkfan 等）。
///
/// Core 里没有「外部风扇管理程序」这个接口，这一层也不碰 sysfs：
/// 只看进程名与命令行，命中就返回一个名字给设置页和仲裁循环用。
/// 进程名匹配是启发式的——命中只作为「建议让位」的依据，不会因为没命中就强行接管。
/// 读不到 /proc（hidepid、容器、非 Linux）时安静地返回 null。
/// </summary>
public static class ExternalFanManagerProbe
{
    /// <summary>小写子串匹配。顺序即优先级：Omen 相关排最前。</summary>
    private static readonly string[] KnownManagers =
    {
        "omenmon",
        "omen",
        "nbfc",
        "coolercontrold",
        "coolercontrol",
        "fancontrol",
        "thinkfan",
        "asusctl",
        "rog-control",
        "tuxedo",
    };

    public static ExternalFanManager? Scan()
    {
        if (!OperatingSystem.IsLinux())
            return null;

        int self = Environment.ProcessId;
        var parents = ParentProcessIds(self);

        try
        {
            foreach (var directory in Directory.EnumerateDirectories("/proc"))
            {
                var name = Path.GetFileName(directory);
                if (!int.TryParse(name, out var pid) || pid == self || parents.Contains(pid))
                    continue;

                var comm = ReadFirstLine(Path.Combine(directory, "comm"));
                if (comm is null)
                    continue;

                if (Match(comm) is { } byComm)
                    return new ExternalFanManager(comm, pid, "comm");

                var cmdline = ReadCommandLine(Path.Combine(directory, "cmdline"));
                if (cmdline is null)
                    continue;

                // 命令行里常出现自己的路径或参数，先按可执行文件名匹配，再退回整串包含。
                var executable = Path.GetFileName(cmdline.Split('\0', 2)[0]);
                if (Match(executable) is { } byExec)
                    return new ExternalFanManager(executable, pid, "cmdline");

                if (Match(cmdline) is { } byCmd)
                    return new ExternalFanManager(byCmd, pid, "cmdline");
            }
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or System.Security.SecurityException
                                      or NotSupportedException)
        {
        }

        return null;
    }

    /// <summary>把匹配到的原始名字还原成可读名字，便于设置页直接显示。</summary>
    private static string? Match(string text)
    {
        var lower = text.ToLowerInvariant();
        foreach (var manager in KnownManagers)
        {
            if (lower.Contains(manager, StringComparison.Ordinal))
                return DisplayName(manager);
        }

        return null;
    }

    private static string DisplayName(string key) => key switch
    {
        "omenmon" or "omen" => "OMEN 风扇工具",
        "nbfc" => "nbfc",
        "coolercontrold" or "coolercontrol" => "CoolerControl",
        "fancontrol" => "fancontrol",
        "thinkfan" => "thinkfan",
        "asusctl" => "asusctl",
        "rog-control" => "ROG Control Center",
        "tuxedo" => "TUXEDO 风扇控制",
        _ => key,
    };

    private static HashSet<int> ParentProcessIds(int pid)
    {
        var result = new HashSet<int>();
        try
        {
            var status = File.ReadAllLines(Path.Combine("/proc", pid.ToString(), "status"));
            foreach (var line in status)
            {
                if (!line.StartsWith("PPid:", StringComparison.Ordinal))
                    continue;
                if (int.TryParse(line.AsSpan(5).Trim(), out var ppid) && ppid > 1)
                    result.Add(ppid);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return result;
    }

    private static string? ReadFirstLine(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            return reader.ReadLine()?.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 只读 cmdline 的前 8KB。Linux 允许单个进程把 cmdline 堆到 2MB（SC_ARG_MAX），
    /// 每 10 秒对每个 pid 无上限读一次，任何人都能用一批超长 argv 的进程把界面拖住。
    /// 进程名/可执行路径都在开头，截断不影响匹配。
    /// </summary>
    private static string? ReadCommandLine(string path)
    {
        const int MaxBytes = 8 * 1024;

        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None);
            var bytes = new byte[MaxBytes];
            int read = stream.Read(bytes, 0, bytes.Length);
            if (read <= 0)
                return null;

            var text = System.Text.Encoding.UTF8.GetString(bytes, 0, read).TrimEnd('\0');
            return text.Length == 0 ? null : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}