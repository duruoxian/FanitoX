using System.Globalization;

namespace Fanito.Platform.Linux;

/// <summary>
/// 进程身份与文件类型的小工具。sysfs/运行期目录的检查都集中在这里，避免每处各写一份判断。
/// 全部失败都返回保守值（不能确认是私有目录就当不安全）。
/// </summary>
internal static class UnixIdentity
{
    private static int _userId = -1;

    /// <summary>有效用户 id；读 /proc/self/status 的 Uid 行（第二列）。非 Linux 或读不到时返回 -1。</summary>
    public static int EffectiveUserId
    {
        get
        {
            if (_userId >= 0)
                return _userId;

            try
            {
                foreach (var line in File.ReadLines("/proc/self/status"))
                {
                    if (!line.StartsWith("Uid:", StringComparison.Ordinal))
                        continue;

                    var parts = line[4..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2
                        && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int euid))
                    {
                        _userId = euid;
                        return _userId;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }

            return -1;
        }
    }

    /// <summary>路径本身是符号链接（不跟随）。</summary>
    public static bool IsSymbolicLink(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
                return true;

            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>真实路径是否以 /sys/ 开头。sysfs 属性只能来自这里，阻止把 FANITO_HWMON_PATH 指向自制 FIFO/设备。</summary>
    public static bool IsSysfsPath(string path)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            return full.StartsWith("/sys/", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}