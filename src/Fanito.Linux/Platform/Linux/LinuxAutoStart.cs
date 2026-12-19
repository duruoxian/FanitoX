using System.Reflection;
using System.Text;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// XDG 自启项：$XDG_CONFIG_HOME/autostart/fanito.desktop，
/// 没有 XDG_CONFIG_HOME 时退回 ~/.config/autostart/fanito.desktop。
/// 内容里的 Exec 指向当前可执行文件并带 --tray，登录后直接进托盘、不弹面板。
///
/// 路径说明：桌面环境只扫描 $XDG_CONFIG_HOME/autostart 这一层，
/// 所以这里按规范重新解析，而不是用 AppPaths.AutoStartFile
/// （后者落在 $XDG_CONFIG_HOME/fanito/autostart，GNOME/KDE 都不会读）。
///
/// 自启本身不能提权：读传感器、写 pwm 依赖事先配好的 udev 规则，
/// 提权失败由设置页按 LastError 原样提示，这里只负责文件。
/// </summary>
public sealed class LinuxAutoStart : IAutoStart
{
    public const string FileName = "fanito.desktop";
    public const string TrayArgument = "--tray";

    private readonly string _desktopFile;

    public LinuxAutoStart(AppPaths paths)
        : this(DefaultDesktopFile())
    {
    }

    public LinuxAutoStart(string desktopFile)
    {
        if (string.IsNullOrWhiteSpace(desktopFile))
            throw new ArgumentException("自启文件路径不能为空。", nameof(desktopFile));
        _desktopFile = System.IO.Path.GetFullPath(desktopFile);
    }

    /// <summary>fanito.desktop 的完整路径。</summary>
    public string DesktopFile => _desktopFile;

    /// <summary>最近一次 Enable/Disable 的错误；成功时为 null。供设置页显示，不抛异常到 UI 线程。</summary>
    public string? LastError { get; private set; }

    public bool IsEnabled => File.Exists(_desktopFile);

    /// <summary>已存在的自启项是否仍指向当前可执行文件；程序换目录后设置页据此提示重写。</summary>
    public bool PointsToCurrentExecutable
    {
        get
        {
            try
            {
                return File.Exists(_desktopFile)
                       && File.ReadAllText(_desktopFile).Contains(BuildExecLine(), StringComparison.Ordinal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>按 XDG 规范算出 ~/.config/autostart/fanito.desktop。</summary>
    public static string DefaultDesktopFile()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!IsAbsolute(config))
            config = System.IO.Path.Combine(HomeDirectory(), ".config");

        return System.IO.Path.Combine(config!, "autostart", FileName);
    }

    public void Enable()
    {
        LastError = null;
        try
        {
            WriteAtomic(_desktopFile, BuildDesktopEntry());
            if (!File.Exists(_desktopFile))
                LastError = "写入后自启文件不存在。";
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            LastError = e.Message;
        }
    }

    public void Disable()
    {
        LastError = null;
        try
        {
            if (File.Exists(_desktopFile))
                File.Delete(_desktopFile);
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            LastError = e.Message;
        }
    }

    /// <summary>生成的 .desktop 文本；单独拆出来便于诊断和测试。</summary>
    public string BuildDesktopEntry()
        => string.Join('\n', new[]
        {
            "[Desktop Entry]",
            "Type=Application",
            "Version=1.0",
            "Name=Fanito",
            "GenericName=Fan Monitor",
            "Comment=Fan control and temperature monitor, tray only",
            BuildExecLine(),
            "Icon=fanito",
            "Terminal=false",
            "StartupNotify=false",
            "Categories=System;Monitor;",
            "X-GNOME-Autostart-enabled=true",
        }) + "\n";

    /// <summary>
    /// Exec 键：当前可执行文件 + --tray。用 dotnet fanito.dll 启动时，
    /// ProcessPath 是 dotnet 宿主，需要把入口 dll 一起写进去，否则登录后只会拉起一个空宿主。
    /// </summary>
    private static string BuildExecLine()
    {
        var processPath = Environment.ProcessPath;
        var entry = Assembly.GetEntryAssembly()?.Location;

        if (string.IsNullOrWhiteSpace(processPath))
            processPath = string.IsNullOrWhiteSpace(entry) ? "fanito" : entry;

        var args = new List<string> { Quote(processPath) };
        if (IsDotnetHost(processPath) && !string.IsNullOrWhiteSpace(entry))
            args.Add(Quote(entry));
        args.Add(TrayArgument);

        return "Exec=" + string.Join(' ', args);
    }

    private static bool IsDotnetHost(string processPath)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(processPath);
        return name.Equals("dotnet", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Desktop Entry 规范的 Exec 引用规则：带空格的参数整体加双引号，
    /// 引号、反引号、$、\ 用反斜杠转义，字面 % 写成 %%（否则会被当成字段码）。
    /// </summary>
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
        var fullPath = System.IO.Path.GetFullPath(path);
        var directory = System.IO.Path.GetDirectoryName(fullPath)
                        ?? throw new IOException($"自启文件没有父目录：{path}");
        Directory.CreateDirectory(directory);

        var temp = System.IO.Path.Combine(
            directory,
            $".{System.IO.Path.GetFileName(fullPath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (!OperatingSystem.IsWindows())
            {
                // 桌面会话读取，0644 即可，不要给执行位。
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

    private static string HomeDirectory()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home;
    }

    private static bool IsAbsolute(string? path)
        => !string.IsNullOrWhiteSpace(path) && System.IO.Path.IsPathRooted(path);

    private static bool IsRecoverable(Exception e)
        => e is IOException
            or UnauthorizedAccessException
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