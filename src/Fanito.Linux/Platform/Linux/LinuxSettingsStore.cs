using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 设置落盘：$XDG_CONFIG_HOME/fanito/settings.json，没有该变量时退回 ~/.config/fanito/settings.json。
/// JSON 结构与枚举写法沿用 <see cref="AppSettings.JsonOptions"/>，和 Windows 版可以互读。
///
/// 写入统一交给 <see cref="AtomicFile"/>：同目录临时文件（pid + Guid）→ Flush(flushToDisk) →
/// rename(overwrite) → fsync 目录，权限 0600。磁盘上的 settings.json 要么是旧的完整内容、
/// 要么是新的完整内容；进程被 kill、磁盘写满、序列化半途失败都不会留下半个 JSON，
/// rename 也不会跟随目标位置的符号链接。
///
/// 读取失败（损坏、没有权限、未知枚举值）会把原文件改名成 settings.json.corrupt-*，再退回默认值，
/// 失败原因放在 <see cref="LastError"/>，不再出现「设置静默丢失」。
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

    public string? LastError { get; private set; }

    public AppSettings Load()
    {
        var settings = AppSettings.Load(Path);
        LastError = AppSettings.LastLoadError;
        return settings;
    }

    /// <summary>接口要求 void；失败时抛出，让调用方按「保存设置失败」处理。</summary>
    public void Save(AppSettings settings)
    {
        if (!TrySave(settings, out string? error))
        {
            LastError = error;
            throw new IOException(error ?? "保存设置失败。");
        }
    }

    /// <summary>原子保存并回报失败原因（磁盘满、目录只读等）。</summary>
    public bool TrySave(AppSettings settings, out string? error)
    {
        if (settings is null)
        {
            error = "设置对象为空。";
            LastError = error;
            return false;
        }

        if (!settings.TrySave(Path, out error))
        {
            LastError = error;
            return false;
        }

        LastError = null;
        return true;
    }
}