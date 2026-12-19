using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>设置落在 $XDG_CONFIG_HOME/fanito/settings.json，JSON 结构与 Windows 版一致。</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    public JsonSettingsStore(AppPaths paths) => Path = paths.SettingsFile;

    public JsonSettingsStore(string path) => Path = path;

    public string Path { get; }

    public AppSettings Load() => AppSettings.Load(Path);

    public void Save(AppSettings settings) => settings.Save(Path);
}