namespace Fanito.Core;

/// <summary>
/// 全部落盘位置的唯一来源。设置走 XDG_CONFIG_HOME，历史/日志走 XDG_STATE_HOME，
/// 单实例 socket 走 XDG_RUNTIME_DIR；变量缺失时按 XDG 规范回退。
/// 演示模式不落盘，直接传 null 给历史存储。
/// </summary>
public sealed record AppPaths(string ConfigDir, string StateDir, string RuntimeDir)
{
    public string SettingsFile => Path.Combine(ConfigDir, "settings.json");
    public string HistoryFile => Path.Combine(StateDir, "thermal-history.json");
    public string LogFile => Path.Combine(StateDir, "fanito.log");
    public string SocketFile => Path.Combine(RuntimeDir, "fanito.sock");
    public string AutoStartFile => Path.Combine(ConfigDir, "autostart", "fanito.desktop");

    public static AppPaths ForCurrentUser()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var config = Variable("XDG_CONFIG_HOME") ?? Path.Combine(home, ".config");
        var state = Variable("XDG_STATE_HOME") ?? Path.Combine(home, ".local", "state");
        var runtime = Variable("XDG_RUNTIME_DIR") ?? Path.Combine(state, "fanito");

        return new AppPaths(
            Path.Combine(config, "fanito"),
            Path.Combine(state, "fanito"),
            runtime);
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(StateDir);
    }

    private static string? Variable(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}