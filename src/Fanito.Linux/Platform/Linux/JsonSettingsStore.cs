using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 设置落在 $XDG_CONFIG_HOME/fanito/settings.json，JSON 结构与 Windows 版一致。
/// 与 <see cref="LinuxSettingsStore"/> 共用 AppSettings 的原子写；保留这个类是为了兼容旧调用点。
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    public JsonSettingsStore(AppPaths paths) => Path = paths.SettingsFile;

    public JsonSettingsStore(string path) => Path = path;

    public string Path { get; }

    public string? LastError { get; private set; }

    public AppSettings Load()
    {
        var settings = AppSettings.Load(Path);
        LastError = AppSettings.LastLoadError;
        return settings;
    }

    public void Save(AppSettings settings) => settings.Save(Path);

    public bool TrySave(AppSettings settings, out string? error)
    {
        if (settings is null)
        {
            error = "设置对象为空。";
            LastError = error;
            return false;
        }

        bool ok = settings.TrySave(Path, out error);
        LastError = ok ? null : error;
        return ok;
    }
}