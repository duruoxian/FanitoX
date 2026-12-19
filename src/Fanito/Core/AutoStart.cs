using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Fanito.Core;

public static class AutoStart
{
    private const string TaskName = "Fanito";

    /// <summary>
    /// schtasks writes its messages (and its XML) with the system OEM code page, not UTF-8. Decoding them as
    /// UTF-8 turned the Chinese "找不到" into mojibake, which made the missing-task check see a generic
    /// failure. The XML declaration says UTF-16 but the redirected bytes are OEM, so both pipes are decoded
    /// with GetOEMCP().
    /// </summary>
    private static readonly Encoding ConsoleEncoding = ResolveConsoleEncoding();

    private static Encoding ResolveConsoleEncoding()
    {
        try
        {
            // Code pages other than UTF-8 need the provider registered on .NET Core.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetOEMCP());
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    /// <summary>Why the last <see cref="Set"/> call failed, for the message the user gets.</summary>
    public static string? LastFailure { get; private set; }

    /// <summary>
    /// True when the task exists, is enabled, and still points at this executable. Only the exit code was
    /// checked before, so a copy of the app run from a different folder reported "enabled" for the old one.
    /// </summary>
    public static bool IsEnabled()
    {
        var (ok, output) = Run($"/Query /TN {TaskName} /XML");
        if (!ok)
            return false;
        try
        {
            var xml = XDocument.Parse(output);
            string? command = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "Command")?.Value?.Trim().Trim('"');
            string? enabled = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "Enabled")?.Value;
            if (enabled is not null && !string.Equals(enabled.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                return false;
            string? exe = Environment.ProcessPath;
            return exe is not null && command is not null && string.Equals(Path.GetFullPath(command), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            App.Log("autostart: cannot parse the task: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Creates or removes the scheduled task. Removing a task that is already gone is success, not a failure:
    /// schtasks exits non-zero for "the file cannot be found" exactly like it does for "access denied".
    /// </summary>
    public static bool Set(bool enable)
    {
        LastFailure = null;
        if (enable)
        {
            string exe = Environment.ProcessPath ?? "";
            var (ok, output) = Run($"/Create /TN {TaskName} /TR \"{exe}\" /SC ONLOGON /RL HIGHEST /F");
            if (!ok)
                LastFailure = FirstLine(output) ?? "创建计划任务失败。";
            return ok;
        }

        var query = Run($"/Query /TN {TaskName}");
        if (!query.Ok)
        {
            // "Not found" and "access denied" both exit non-zero, and timeouts / a missing schtasks.exe
            // reach here as a failure too. Only the explicit "task does not exist" case counts as success.
            if (LooksLikeAccessDenied(query.Output))
            {
                LastFailure = FirstLine(query.Output) ?? "没有权限删除计划任务。";
                return false;
            }

            if (LooksLikeMissingTask(query.Output))
                return true;

            LastFailure = FirstLine(query.Output) ?? "查询计划任务失败。";
            return false;
        }

        var (deleted, deleteOutput) = Run($"/Delete /TN {TaskName} /F");
        if (!deleted)
            LastFailure = FirstLine(deleteOutput) ?? "删除计划任务失败。";
        return deleted;
    }

    private static string? FirstLine(string output)
    {
        string? line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0);
        return line is null ? null : line.Length > 160 ? line[..160] : line;
    }

    /// <summary>schtasks reports a missing task and a denied one with the same exit code; the text still differs.</summary>
    private static bool LooksLikeAccessDenied(string output)
        => output.Contains("denied", StringComparison.OrdinalIgnoreCase)
            || output.Contains("拒绝访问", StringComparison.Ordinal)
            || output.Contains("Access is denied", StringComparison.OrdinalIgnoreCase);

    /// <summary>"No such task" in the locales schtasks ships: the one failure that is success for a delete.</summary>
    private static bool LooksLikeMissingTask(string output)
        => output.Contains("cannot find", StringComparison.OrdinalIgnoreCase)
            || output.Contains("找不到", StringComparison.Ordinal)
            || output.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
            || output.Contains("不存在", StringComparison.Ordinal)
            || output.Contains("No such", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs schtasks with both output pipes drained and a hard timeout: neither a full pipe buffer nor a
    /// hung task can block the caller forever, and a timeout is reported as a failure instead of throwing
    /// from ExitCode.
    /// </summary>
    private static (bool Ok, string Output) Run(string args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ConsoleEncoding,
                StandardErrorEncoding = ConsoleEncoding,
            });
            if (process is null)
                return (false, "");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }

                return (false, "schtasks 超时");
            }

            return (process.ExitCode == 0, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}

/// <summary>Light/dark resource dictionaries plus the taskbar theme the tray text has to match.</summary>
public static class ThemeManager
{
    private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private static ThemeMode _mode;
    private static bool _lastSystemLight;
    private static bool _lastTaskbarDark;
    private static bool _watching;

    public static event Action? ThemeChanged;
    public static event Action? TaskbarThemeChanged;

    public static T Get<T>(string key) => (T)Application.Current.FindResource(key);

    public static bool IsSystemLight() => ReadFlag("AppsUseLightTheme", defaultValue: 1) != 0;

    public static bool IsTaskbarDark() => ReadFlag("SystemUsesLightTheme", defaultValue: 1) == 0;

    private static int ReadFlag(string name, int defaultValue)
    {
        try
        {
            object? value = Registry.GetValue(PersonalizeKey, name, defaultValue);
            return value switch
            {
                int i => i,
                long l => (int)l,
                string s when int.TryParse(s, out var parsed) => parsed,
                _ => defaultValue,
            };
        }
        catch
        {
            return defaultValue;
        }
    }

    public static void Apply(ThemeMode mode)
    {
        _mode = mode;
        _lastSystemLight = IsSystemLight();
        bool light = mode == ThemeMode.Light || (mode == ThemeMode.System && _lastSystemLight);
        var dict = new ResourceDictionary
        {
            Source = new Uri(light ? "pack://application:,,,/Theme/Light.xaml" : "pack://application:,,,/Theme/Dark.xaml", UriKind.Absolute),
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        // Take the theme's slot instead of emptying the list, so whatever else App.xaml merges stays in reach.
        int index = -1;
        for (int i = 0; i < merged.Count; i++)
        {
            if (merged[i].Source is Uri source && source.ToString().Contains("Theme/", StringComparison.Ordinal))
                index = i;
        }
        if (index < 0)
            merged.Add(dict);
        else
            merged[index] = dict;
        ThemeChanged?.Invoke();
    }

    public static void StartWatching()
    {
        if (_watching)
            return;

        _watching = true;
        _lastTaskbarDark = IsTaskbarDark();
        Timer.Tick += (_, _) =>
        {
            bool systemLight = IsSystemLight();
            if (systemLight != _lastSystemLight)
            {
                if (_mode == ThemeMode.System)
                    Apply(ThemeMode.System);
                else
                    _lastSystemLight = systemLight;
            }

            bool taskbarDark = IsTaskbarDark();
            if (taskbarDark != _lastTaskbarDark)
            {
                _lastTaskbarDark = taskbarDark;
                TaskbarThemeChanged?.Invoke();
            }
        };
        Timer.Start();
    }
}
