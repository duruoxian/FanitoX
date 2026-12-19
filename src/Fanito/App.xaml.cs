using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using Fanito.Core;
using Fanito.Models;
using Fanito.UI;

namespace Fanito;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;

    public Settings Settings { get; private set; } = null!;
    public MonitorService Monitor { get; private set; } = null!;
    public FanController Fans { get; private set; } = null!;
    public AlertEngine Alerts { get; private set; } = null!;
    public TrayIcon Tray { get; private set; } = null!;
    public PanelWindow Panel { get; private set; } = null!;
    public bool IsDemo { get; private set; }
    public bool NoElevate { get; private set; }

    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _showReg;
    private RegisteredWaitHandle? _exitReg;
    private SettingsWindow? _settingsWindow;
    private bool _exited;
    private bool _sensorErrorNotified;
    private int _settingsTab;

    public static string LogPath => Path.Combine(Settings.DefaultDir, "log.txt");

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Settings.DefaultDir);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Test hook: dump the tray icons to a PNG and quit (no window, no elevation).
        string? trayDump = e.Args.FirstOrDefault(arg => arg.StartsWith("--tray-png=", StringComparison.OrdinalIgnoreCase));
        if (trayDump is not null)
        {
            TrayIcon.DumpTestIcons(trayDump["--tray-png=".Length..]);
            Shutdown();
            return;
        }

        IsDemo = e.Args.Contains("--demo");
        NoElevate = e.Args.Contains("--no-elevate");
        string prefix = IsDemo ? "Fanito.Demo." : NoElevate ? "Fanito.NoElevate." : "Fanito.";
        // A render run is a tool, not an app instance: several may run at once and none should summon a running copy.
        if (e.Args.Any(arg => arg.StartsWith("--render-dir=", StringComparison.OrdinalIgnoreCase)))
            prefix += $"Render{Environment.ProcessId}.";
        Log($"start: args=[{string.Join(" ", e.Args)}] admin={Elevation.IsAdmin()}");

        if (e.Args.Contains("--exit"))
        {
            // Works without elevation while the running instance allowed it (see CreateSharedEvent).
            if (EventWaitHandle.TryOpenExisting(prefix + "Exit", out var exit))
            {
                using (exit)
                    exit.Set();
            }

            Shutdown();
            return;
        }

        // Already running? Just ask it to show the panel; no second elevation needed.
        if (!NoElevate && EventWaitHandle.TryOpenExisting(prefix + "Show", out var running))
        {
            using (running)
                running.Set();
            Log("another instance is running: asked it to show the panel");
            Shutdown();
            return;
        }

        // Hardware sensors need the kernel driver, so run elevated. The user gets one UAC prompt.
        // --no-elevate keeps normal rights (CPU temperature/power are then unavailable).
        if (!IsDemo && !NoElevate && !Elevation.IsAdmin())
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', e.Args))
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Environment.CurrentDirectory,
                });
            }
            catch (Exception ex)
            {
                Log("elevation failed: " + ex.Message);
            }

            Shutdown();
            return;
        }

        _showEvent = CreateSharedEvent(prefix + "Show", out bool firstInstance);
        if (!firstInstance)
        {
            // Another copy is already running: just ask it to show the panel.
            _showEvent.Set();
            Log("another instance is running (second elevation path): asked it to show the panel");
            Shutdown();
            return;
        }

        _exitEvent = CreateSharedEvent(prefix + "Exit", out _);
        _showReg = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Dispatcher.InvokeAsync(ShowFromSignal), null, -1, false);
        _exitReg = ThreadPool.RegisterWaitForSingleObject(_exitEvent, (_, _) => Dispatcher.InvokeAsync(ExitApp), null, -1, false);

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log("fatal: " + a.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            Log("task: " + a.Exception);
            a.SetObserved();
        };
        SessionEnding += (_, _) => ExitApp();

        Directory.CreateDirectory(Settings.DefaultDir);
        Settings = Settings.Load(Settings.DefaultPath);
        ThemeManager.Apply(Settings.Theme);

        Monitor = new MonitorService(Settings, IsDemo);
        Fans = new FanController(Settings, Monitor);
        Alerts = new AlertEngine(Settings);
        // The tray menu reaches into the panel, so the panel has to exist first.
        Panel = new PanelWindow();
        Tray = new TrayIcon(this);
        MainWindow = Panel;

        Monitor.Updated += snapshot => Dispatcher.InvokeAsync(() => OnUpdated(snapshot), DispatcherPriority.Background);
        Monitor.Start(Settings.RefreshIntervalMs);
        Fans.Start();
        ThemeManager.StartWatching();

        foreach (string arg in e.Args)
        {
            // Convenience / test hooks: open a specific settings tab, and in demo only preselect a fan mode.
            if (arg.StartsWith("--tab=", StringComparison.OrdinalIgnoreCase) && int.TryParse(arg[6..], out int tab))
                _settingsTab = tab;
            else if (arg.StartsWith("--mode=", StringComparison.OrdinalIgnoreCase) && Enum.TryParse<FanMode>(arg[7..], true, out FanMode mode))
                Dispatcher.InvokeAsync(() =>
                {
                    // Demo fans can always be driven; real ones only when the machine allows it.
                    if (Monitor.Latest.HasControllableFan)
                        Fans.SetMode(mode);
                }, DispatcherPriority.ApplicationIdle);
        }

        // Test hook: render the README screenshots from demo data and quit. No window is ever shown.
        string? renderArg = e.Args.FirstOrDefault(arg => arg.StartsWith("--render-dir=", StringComparison.OrdinalIgnoreCase));
        if (renderArg is not null)
        {
            string renderDir = renderArg["--render-dir=".Length..];
            if (!IsDemo)
            {
                Log("--render-dir only works together with --demo");
                Shutdown();
                return;
            }

            Dispatcher.InvokeAsync(async () =>
            {
                // Let a few real ticks land so the charts have a live tail.
                await Task.Delay(3000);
                try
                {
                    Panel.RenderToPng(Path.Combine(renderDir, "panel.png"));
                    // The other ways the panel can be laid out on shorter screens, and the scrollbar fallback.
                    for (int layout = 1; layout < PanelWindow.LayoutCount; layout++)
                        Panel.RenderToPng(Path.Combine(renderDir, $"panel-layout{layout}.png"), layout);
                    Panel.RenderOverflowToPng(Path.Combine(renderDir, "panel-scroll.png"), 420);
                    Panel.ProbeLayouts();
                    string[] names = { "general", "tray", "fans", "alerts" };
                    for (int tab = 0; tab < names.Length; tab++)
                        new SettingsWindow(tab).RenderToPng(Path.Combine(renderDir, $"settings-{names[tab]}.png"), new Size(604, 568));
                    ThemeManager.Apply(Fanito.Core.ThemeMode.Dark);
                    Panel.RenderToPng(Path.Combine(renderDir, "panel-dark.png"));
                    Panel.RenderOverflowToPng(Path.Combine(renderDir, "panel-scroll-dark.png"), 420);
                    new SettingsWindow(2).RenderToPng(Path.Combine(renderDir, "settings-fans-dark.png"), new Size(604, 568));
                    ThemeManager.Apply(Fanito.Core.ThemeMode.Light);
                }
                catch (Exception ex)
                {
                    Log("render failed: " + ex);
                }

                // Whatever happened, a render run must never stay alive as a hidden process.
                Shutdown();
            }, DispatcherPriority.ApplicationIdle);
        }

        if (e.Args.Contains("--settings"))
            Dispatcher.InvokeAsync(ShowSettings, DispatcherPriority.ApplicationIdle);
        else if (e.Args.Contains("--panel"))
            Dispatcher.InvokeAsync(() => Panel.ShowNearTray(), DispatcherPriority.ApplicationIdle);
    }

    private void OnUpdated(Snapshot snapshot)
    {
        if (_exited)
            return;

        if (snapshot.SensorError is string error && !_sensorErrorNotified)
        {
            _sensorErrorNotified = true;
            Tray.Notify("读不到部分传感器", error, true);
        }

        Tray.Update(snapshot);
        Panel.Update(snapshot);
        Alerts.Evaluate(snapshot, OnAlert);
    }

    private void OnAlert(string title, string body)
    {
        if (Settings.AlertSound)
            System.Media.SystemSounds.Exclamation.Play();
        Tray.Notify(title, body, true);
    }

    private void ShowFromSignal()
    {
        if (Panel.IsVisible)
            Panel.Activate();
        else
            Panel.ShowNearTray();
    }

    public void ShowSettings()
    {
        Panel.HidePanel();
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settingsTab);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>
    /// Named event the current user may signal from a non-elevated copy of this app, so "show the panel"
    /// and "exit" work while the elevated instance runs. Signals only trigger UI actions and a fan release.
    /// </summary>
    private static EventWaitHandle CreateSharedEvent(string name, out bool createdNew)
    {
        try
        {
            var security = new EventWaitHandleSecurity();
            security.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out createdNew, security);
        }
        catch (Exception)
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, name, out createdNew);
        }
    }

    public void ExitApp()
    {
        if (_exited)
            return;

        _exited = true;
        Log("exit: releasing fans");
        try
        {
            Fans?.ReleaseAll();
        }
        catch
        {
        }

        try
        {
            Monitor?.Dispose();
        }
        catch
        {
        }

        try
        {
            Tray?.Dispose();
        }
        catch
        {
        }

        _showReg?.Unregister(null);
        _exitReg?.Unregister(null);
        Settings?.Save(Settings.DefaultPath);
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exited)
        {
            _exited = true;
            try
            {
                Fans?.ReleaseAll();
            }
            catch
            {
            }

            Monitor?.Dispose();
            Tray?.Dispose();
        }

        base.OnExit(e);
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("ui: " + e.Exception);
        e.Handled = true;
    }
}
