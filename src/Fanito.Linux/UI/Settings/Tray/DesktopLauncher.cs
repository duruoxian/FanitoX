using System.Reflection;
using System.Text;

namespace Fanito.UI.Settings.Tray;

/// <summary>
/// 托盘不可用时的替身：往应用菜单里放一个 fanito.desktop。
/// 点它等于再启动一次 fanito，第二次启动会把 show 转发给第一个实例，
/// 第一个实例把面板显示在光标附近——和托盘左键的行为一致。
///
/// 路径按 XDG 规范：$XDG_DATA_HOME/applications，没有该变量时用 ~/.local/share。
/// </summary>
public static class DesktopLauncher
{
    private const string FileName = "fanito.desktop";

    public static string ApplicationsDirectory
    {
        get
        {
            var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(dataHome) || !Path.IsPathRooted(dataHome))
                dataHome = Path.Combine(HomeDirectory(), ".local", "share");
            return Path.Combine(dataHome, "applications");
        }
    }

    public static string DefaultPath => Path.Combine(ApplicationsDirectory, FileName);

    public static bool IsPresent => File.Exists(DefaultPath);

    /// <summary>写入（或覆盖）启动器。失败不抛，错误通过 out 参数交给设置页显示。</summary>
    public static bool Ensure(out string path, out string? error)
    {
        path = DefaultPath;
        error = null;
        try
        {
            WriteAtomic(path, BuildEntry());
            if (!File.Exists(path))
            {
                error = "写入后启动器不存在。";
                return false;
            }

            return true;
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or NotSupportedException
                                      or ArgumentException
                                      or System.Security.SecurityException)
        {
            error = e.Message;
            return false;
        }
    }

    public static string BuildEntry()
        => string.Join('\n', new[]
        {
            "[Desktop Entry]",
            "Type=Application",
            "Version=1.0",
            "Name=Fanito",
            "GenericName=Fan Monitor",
            "Comment=Open the Fanito panel",
            "Exec=" + ExecLine(),
            "Icon=fanito",
            "Terminal=false",
            "StartupNotify=false",
            "Categories=System;Monitor;",
            "X-Fanito-Purpose=launcher",
        }) + "\n";

    /// <summary>
    /// Desktop Entry 的 Exec 引用规则：参数整体加双引号，引号、反引号、$、\ 反斜杠转义，
    /// 字面 % 写成 %%。用 dotnet 宿主启动时把入口 dll 一并写进去，否则只会拉起空宿主。
    /// </summary>
    private static string ExecLine()
    {
        var processPath = Environment.ProcessPath;
        var entry = Assembly.GetEntryAssembly()?.Location;

        if (string.IsNullOrWhiteSpace(processPath))
            processPath = string.IsNullOrWhiteSpace(entry) ? "fanito" : entry;

        var arguments = new List<string> { Quote(processPath) };
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(entry))
            arguments.Add(Quote(entry));

        return string.Join(' ', arguments);
    }

    private static string Quote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"':
                case '`':
                case '$':
                case '\\':
                    builder.Append('\\');
                    break;
                case '%':
                    builder.Append("%%");
                    continue;
            }

            builder.Append(ch);
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path)
                        ?? throw new IOException($"启动器没有父目录：{path}");
        Directory.CreateDirectory(directory);

        var temp = Path.Combine(
            directory,
            $".{Path.GetFileName(path)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temp,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static string HomeDirectory()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home;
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
}