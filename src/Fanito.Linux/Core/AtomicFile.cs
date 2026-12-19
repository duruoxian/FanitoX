using System.Runtime.InteropServices;

namespace Fanito.Core;

/// <summary>
/// 原子落盘的唯一实现：同目录临时文件（pid + Guid 命名）→ 写满 → Flush(flushToDisk) → rename 覆盖 → fsync 目录。
/// 目标文件要么是旧的完整内容，要么是新的完整内容；进程被杀、磁盘写满、序列化半途失败都不会留下半个 JSON。
/// rename 会替换路径本身，因此目标位置的符号链接不会被跟随（写穿到链接目标）。
/// </summary>
internal static class AtomicFile
{
    private const int O_RDONLY = 0;
    private const int O_DIRECTORY = 0x10000; // Linux 上 0o200000

    public static void Write(string path, ReadOnlySpan<byte> payload, UnixFileMode mode, bool trailingNewline = false)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
                        ?? throw new IOException($"路径没有父目录：{path}");

        Directory.CreateDirectory(directory);

        var temp = Path.Combine(
            directory,
            $".{Path.GetFileName(fullPath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload);
                if (trailingNewline)
                    stream.WriteByte((byte)'\n');
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(temp, mode);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    // 权限收紧失败不影响内容；文件仍然只在本用户可写的目录里。
                }
            }

            File.Move(temp, fullPath, overwrite: true);
            SyncDirectory(directory);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>rename 只保证目录项可见，落盘还需要对父目录 fsync；失败只当尽力而为。</summary>
    private static void SyncDirectory(string directory)
    {
        if (!OperatingSystem.IsLinux())
            return;

        int fd = -1;
        try
        {
            fd = NativeOpen(directory, O_RDONLY | O_DIRECTORY);
            if (fd >= 0)
                _ = NativeFsync(fd);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        finally
        {
            if (fd >= 0)
            {
                try
                {
                    _ = NativeClose(fd);
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
                {
                }
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int NativeOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int NativeFsync(int fd);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int NativeClose(int fd);
}