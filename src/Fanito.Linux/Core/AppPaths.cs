namespace Fanito.Core;

/// <summary>
/// 全部落盘位置的唯一来源。设置走 XDG_CONFIG_HOME，历史/日志走 XDG_STATE_HOME，
/// 单实例 socket 走 XDG_RUNTIME_DIR；变量缺失或不可信时按 XDG 规范回退。
/// 演示模式不落盘，直接传 null 给历史存储。
///
/// 只接受绝对路径：XDG 规范要求变量是绝对路径，相对值（"." / "relcfg"）会让进程的
/// 落盘位置取决于当前工作目录，等于允许启动目录决定读写谁的文件。
/// XDG_RUNTIME_DIR 还要求目录不可被组/其他用户写（/tmp 这种 1777 目录不放 socket）。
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
        var home = HomeDirectory();

        var config = AbsoluteVariable("XDG_CONFIG_HOME") ?? Path.Combine(home, ".config");
        var state = AbsoluteVariable("XDG_STATE_HOME") ?? Path.Combine(home, ".local", "state");
        var runtime = ResolveRuntimeDirectory(home);

        return new AppPaths(
            Path.Combine(config, "fanito"),
            Path.Combine(state, "fanito"),
            runtime);
    }

    /// <summary>
    /// 运行期目录：$XDG_RUNTIME_DIR 只在「绝对路径 + 已存在 + 不是符号链接 + 组/其他不可写」时采用。
    /// 其余情况统一回退 ~/.cache/fanito，避免与 LinuxSingleInstance 出现第二套回退规则。
    /// </summary>
    public static string ResolveRuntimeDirectory()
        => ResolveRuntimeDirectory(HomeDirectory());

    public void EnsureDirectories()
    {
        EnsurePrivateDirectory(ConfigDir);
        EnsurePrivateDirectory(StateDir);
    }

    /// <summary>运行期目录单独创建：权限必须是 0700，socket 与 lock 都放在这里。</summary>
    public string EnsureRuntimeDirectory()
    {
        EnsurePrivateDirectory(RuntimeDir);
        return RuntimeDir;
    }

    private static string ResolveRuntimeDirectory(string home)
    {
        var runtime = AbsoluteVariable("XDG_RUNTIME_DIR");
        if (runtime is not null && IsPrivateDirectory(runtime))
            return runtime;

        return Path.Combine(home, ".cache", "fanito");
    }

    /// <summary>目录已存在时尽量收紧到 0700；失败说明不是自己建的或文件系统只读。</summary>
    internal static void EnsurePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 目录属于别的用户或只读文件系统：留给调用方按不可用处理。
        }
    }

    internal static bool IsPrivateDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return false;

            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return false;

            if (OperatingSystem.IsWindows())
                return true;

            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string HomeDirectory()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home;
    }

    private static string? AbsoluteVariable(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return Path.IsPathRooted(value) ? value : null;
    }
}