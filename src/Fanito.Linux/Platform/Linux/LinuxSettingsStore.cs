using System.Text.Json;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 设置落盘：$XDG_CONFIG_HOME/fanito/settings.json，没有该变量时退回 ~/.config/fanito/settings.json。
/// JSON 结构与枚举写法沿用 <see cref="AppSettings.JsonOptions"/>，和 Windows 版可以互读。
///
/// 写入走「同目录临时文件 → fsync → rename(overwrite)」：
/// 磁盘上的 settings.json 要么是旧的完整内容，要么是新的完整内容，
/// 进程被 kill、磁盘写满、序列化半途失败都不会留下半个 JSON。
/// 读取失败（损坏、没有权限、未知枚举值）退回默认值并补齐曲线，下次保存时自我修复。
/// </summary>
public sealed class LinuxSettingsStore : ISettingsStore
{
    public LinuxSettingsStore(AppPaths paths)
        : this(paths.SettingsFile)
    {
    }

    public LinuxSettingsStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("设置文件路径不能为空。", nameof(path));
        Path = path;
    }

    /// <summary>settings.json 的完整路径。</summary>
    public string Path { get; }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(Path))
                return CreateDefault();

            var json = File.ReadAllBytes(Path);
            if (json.Length == 0)
                return CreateDefault();

            var settings = JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions);
            if (settings is null)
                return CreateDefault();

            settings.Normalize();
            return settings;
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            return CreateDefault();
        }
    }

    /// <summary>
    /// 原子保存。接口要求 void，所以失败不抛；需要知道结果的调用方用 <see cref="TrySave"/>。
    /// </summary>
    public void Save(AppSettings settings) => TrySave(settings, out _);

    /// <summary>原子保存并回报失败原因（磁盘满、目录只读等）。</summary>
    public bool TrySave(AppSettings settings, out string? error)
    {
        if (settings is null)
        {
            error = "设置对象为空。";
            return false;
        }

        settings.Normalize();

        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(settings, AppSettings.JsonOptions);
            WriteAtomic(Path, payload);
            error = null;
            return true;
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            error = e.Message;
            return false;
        }
    }

    private static AppSettings CreateDefault()
    {
        var settings = new AppSettings();
        settings.Normalize();
        return settings;
    }

    private static void WriteAtomic(string path, byte[] payload)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        var directory = System.IO.Path.GetDirectoryName(fullPath)
                        ?? throw new IOException($"设置路径没有父目录：{path}");
        Directory.CreateDirectory(directory);

        // 临时文件必须和目标同目录：rename 只在同一个文件系统内保证原子性。
        var temp = System.IO.Path.Combine(
            directory,
            $".{System.IO.Path.GetFileName(fullPath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload, 0, payload.Length);
                stream.WriteByte((byte)'\n');
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                // 设置不含密钥，但也没必要让同机其他用户改；0644 与绝大多数桌面应用一致。
                File.SetUnixFileMode(
                    temp,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            File.Move(temp, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static bool IsRecoverable(Exception e)
        => e is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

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
}