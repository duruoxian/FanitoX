using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Fanito.Core;

public static class AutoStart
{
    private const string TaskName = "Fanito";

    /// <summary>Uses a scheduled task because the app needs to start elevated without a UAC prompt.</summary>
    public static bool IsEnabled() => Run($"/Query /TN {TaskName}") == 0;

    public static bool Set(bool enable)
        => Run(enable
            ? $"/Create /TN {TaskName} /TR \"{Environment.ProcessPath}\" /SC ONLOGON /RL HIGHEST /F"
            : $"/Delete /TN {TaskName} /F") == 0;

    private static int Run(string args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
                return -1;
            process.WaitForExit(15000);
            return process.ExitCode;
        }
        catch
        {
            return -1;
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
