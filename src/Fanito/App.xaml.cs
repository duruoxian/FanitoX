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
    private DemoSessionOptions? _demoSession;

    /// <summary>
    /// Settings file of this instance. Demo and render runs get their own file: they share the data
    /// directory with the real app and used to overwrite the user's settings when they exited.
    /// </summary>
    public string SettingsPath => _demoSession is not null
        ? Path.Combine(_demoSession.DirectoryPath, "settings.json") : IsDemo
        ? Path.Combine(Fanito.Core.Settings.DefaultDir, "settings.demo.json")
        : Fanito.Core.Settings.DefaultPath;

    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _showReg;
    private RegisteredWaitHandle? _exitReg;
    private SettingsWindow? _settingsWindow;
    private bool _exited;
    private bool _sensorErrorNotified;
    private int _settingsTab;

    private static string? _sessionLogDirectory;
    public static string LogPath => Path.Combine(_sessionLogDirectory ?? Settings.DefaultDir, "log.txt");

    private const long MaxLogBytes = 512 * 1024;
    private const int MaxQueuedLines = 512;
    private static readonly object LogSync = new();
    private static readonly Queue<string> LogQueue = new();
    private static Thread? _logThread;
    private static bool _logClosing;

    /// <summary>
    /// Queues one log line for the single writer thread. The UI, the poll timer and the fan writer all call
    /// this; writing from each of them directly made one lose its line whenever another held the file.
    /// The queue is bounded so logging can never stall the caller.
    /// </summary>
    public static void Log(string message)
    {
        lock (LogSync)
        {
            if (_logClosing || LogQueue.Count >= MaxQueuedLines)
                return;
            LogQueue.Enqueue($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}");
            if (_logThread is null)
            {
                _logThread = new Thread(LogLoop) { IsBackground = true, Name = "log-writer" };
                _logThread.Start();
            }
            else
            {
                System.Threading.Monitor.Pulse(LogSync);
            }
        }
    }

    private static void LogLoop()
    {
        while (true)
        {
            string line;
            lock (LogSync)
            {
                while (LogQueue.Count == 0 && !_logClosing)
                    System.Threading.Monitor.Wait(LogSync, 500);
                if (LogQueue.Count == 0)
                    return;
                line = LogQueue.Dequeue();
            }

            AppendLogLine(line);
        }
    }

    private static void AppendLogLine(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            // Rotate instead of growing forever: log.2.txt is the oldest kept file.
            var file = new FileInfo(LogPath);
            if (file.Exists && file.Length > MaxLogBytes)
                RotateLog();

            using var stream = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream);
            writer.WriteLine(line);
        }
        catch
        {
        }
    }

    private static void RotateLog()
    {
        string path = LogPath;
        try
        {
            if (File.Exists(path + ".2.txt"))
                File.Delete(path + ".2.txt");
            if (File.Exists(path + ".1.txt"))
                File.Move(path + ".1.txt", path + ".2.txt");
            if (File.Exists(path))
                File.Move(path, path + ".1.txt");
        }
        catch
        {
        }
    }

    /// <summary>Lets the writer drain the queue before the process goes away.</summary>
    private static void FlushLog(int timeoutMs)
    {
        var deadline = DateTime.Now.AddMilliseconds(timeoutMs);
        while (DateTime.Now < deadline)
        {
            lock (LogSync)
            {
                if (LogQueue.Count == 0)
                {
                    _logClosing = true;
                    System.Threading.Monitor.Pulse(LogSync);
                    return;
                }
            }

            Thread.Sleep(20);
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
        try
        {
            _demoSession = DemoSessionOptions.Parse(e.Args);
        }
        catch (ArgumentException ex)
        {
            Log(ex.Message);
            FlushLog(500);
            Shutdown(2);
            return;
        }
        if (_demoSession is not null)
            _sessionLogDirectory = _demoSession.DirectoryPath;
        // One instance name per data set, not per privilege: a normal and a --no-elevate copy share the
        // same settings.json and thermal-history.json, so they must not run side by side writing both.
        string prefix = _demoSession?.EventPrefix ?? (IsDemo ? "Fanito.Demo." : "Fanito.");
        // A render run is a tool, not an app instance: several may run at once and none should summon a running copy.
        if (e.Args.Any(arg => arg.StartsWith("--render-dir=", StringComparison.OrdinalIgnoreCase)))
            prefix += $"Render{Environment.ProcessId}.";
        Log($"start: args=[{string.Join(" ", e.Args)}] admin={Elevation.IsAdmin()}");

        if (e.Args.Contains("--exit"))
        {
            // Works without elevation while the running instance allowed it (see CreateSharedEvent).
            // Every mode is signalled: an older build used a separate name per privilege level.
            TrySignal("Fanito.Exit");
            TrySignal("Fanito.Demo.Exit");
            TrySignal("Fanito.NoElevate.Exit");
            // Give the target a moment to act before this process disappears.
            Thread.Sleep(200);
            FlushLog(500);
            Shutdown();
            return;
        }

        // Already running? Just ask it to show the panel; no second elevation needed.
        if (TrySignal(prefix + "Show"))
        {
            Log("another instance is running: asked it to show the panel");
            FlushLog(500);
            Shutdown();
            return;
        }

        // Hardware sensors need the kernel driver, so run elevated. The user gets one UAC prompt.
        // --no-elevate keeps normal rights (CPU temperature/power are then unavailable).
        if (!IsDemo && !NoElevate && !Elevation.IsAdmin())
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, QuoteArguments(e.Args))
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
        Settings = Settings.Load(SettingsPath, out string? settingsWarning);
        if (_demoSession is { } session)
        {
            Settings.PanelStyle = session.Style;
            Settings.PanelPlacement = session.Placement;
            Settings.KeepPanelOpen = session.ShowPanel;
        }
        if (settingsWarning is not null)
            Log("settings: " + settingsWarning);
        ThemeManager.Apply(Settings.Theme);

        Monitor = new MonitorService(Settings, IsDemo);
        Fans = new FanController(Settings, Monitor);
        Alerts = new AlertEngine(Settings);
        // The tray menu reaches into the panel, so the panel has to exist first.
        Panel = new PanelWindow();
        Tray = new TrayIcon(this);
        MainWindow = Panel;
        if (settingsWarning is not null)
            Tray.Notify("设置没有完整读取", settingsWarning, true);

        Monitor.Updated += snapshot => Dispatcher.InvokeAsync(() => OnUpdated(snapshot), DispatcherPriority.Background);
        Monitor.Start(Settings.RefreshIntervalMs);
        Fans.Start();
        ThemeManager.StartWatching();

        // Opening the sensor backend can spend seconds in the portable-driver cleanup. The panel is already
        // on screen and shows the initializing note until the first real snapshot arrives.
        Task.Run(() =>
        {
            try
            {
                Monitor.Initialize();
            }
            catch (Exception ex)
            {
                Log("sensor init failed: " + ex);
                Monitor.FailInitialization("传感器初始化失败：" + ex.Message);
            }
        });

        foreach (string arg in e.Args)
        {
            // Convenience / test hooks: open a specific settings tab, and in demo only preselect a fan mode.
            if (arg.StartsWith("--tab=", StringComparison.OrdinalIgnoreCase) && int.TryParse(arg[6..], out int tab))
                _settingsTab = tab;
            else if (arg.StartsWith("--mode=", StringComparison.OrdinalIgnoreCase) && Enum.TryParse<FanMode>(arg[7..], true, out FanMode mode))
                Dispatcher.InvokeAsync(async () =>
                {
                    // The sensor open runs in the background now, so the fan table may not exist yet.
                    for (int i = 0; i < 200 && !Monitor.IsInitialized; i++)
                        await Task.Delay(100);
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
                PanelStyle originalStyle = Settings.PanelStyle;
                bool renderFailed = false;
                try
                {
                    // Wait for the background sensor open, then let a few ticks land so the charts have a live tail.
                    for (int i = 0; i < 200 && !Monitor.IsInitialized; i++)
                        await Task.Delay(100);
                    await Task.Delay(3000);
                    Panel.VerifyDisplayRegression();
                    Panel.RenderToPng(Path.Combine(renderDir, "panel.png"));
                    // The other ways the panel can be laid out on shorter screens, and the scrollbar fallback.
                    for (int layout = 1; layout < PanelWindow.LayoutCount; layout++)
                        Panel.RenderToPng(Path.Combine(renderDir, $"panel-layout{layout}.png"), layout);
                    // README links this file by name, so the render writes it directly: the two-column layout is
                    // always the last entry in Layouts (Layouts[3] today) and goes through the same path as
                    // panel-layout{N}.png, which keeps the two images byte-for-byte identical.
                    Panel.RenderToPng(Path.Combine(renderDir, "panel-two-columns.png"), PanelWindow.LayoutCount - 1);
                    Panel.RenderOverflowToPng(Path.Combine(renderDir, "panel-scroll.png"), 420);
                    Panel.ProbeLayouts();
                    string[] names = { "general", "tray", "fans", "alerts" };
                    Settings.PanelStyle = PanelStyle.Compact;
                    for (int tab = 0; tab < names.Length; tab++)
                        new SettingsWindow(tab).RenderToPng(Path.Combine(renderDir, $"settings-{names[tab]}.png"), new Size(604, 568));
                    Panel.RenderStyleToPng(Path.Combine(renderDir, "panel-compact.png"), PanelStyle.Compact);
                    Panel.RenderStyleToPng(Path.Combine(renderDir, "panel-strip.png"), PanelStyle.Strip);
                    var unavailable = new Snapshot
                    {
                        Sample = new Sample { Time = DateTime.Now },
                        SensorError = "传感器不可用，当前读数缺失",
                        FanError = "风扇控制失败，已请求交还固件",
                        FanNote = "保护状态：等待可靠温度读数",
                    };
                    Panel.RenderStyleToPng(Path.Combine(renderDir, "panel-compact-warning.png"), PanelStyle.Compact, unavailable);
                    Panel.RenderStyleToPng(Path.Combine(renderDir, "panel-strip-warning.png"), PanelStyle.Strip, unavailable);
                    ThemeManager.Apply(Fanito.Core.ThemeMode.Dark);
                    Panel.RenderToPng(Path.Combine(renderDir, "panel-dark.png"));
                    Panel.RenderOverflowToPng(Path.Combine(renderDir, "panel-scroll-dark.png"), 420);
                    new SettingsWindow(2).RenderToPng(Path.Combine(renderDir, "settings-fans-dark.png"), new Size(604, 568));
                    Panel.RenderStyleToPng(Path.Combine(renderDir, "panel-compact-dark.png"), PanelStyle.Compact);
                    Panel.RenderStyleToPng(Path.Combine(renderDir, "panel-strip-dark.png"), PanelStyle.Strip);
                    ThemeManager.Apply(Fanito.Core.ThemeMode.Light);
                }
                catch (Exception ex)
                {
                    renderFailed = true;
                    Log("render failed: " + ex);
                }
                finally
                {
                    Settings.PanelStyle = originalStyle;
                    // Whatever happened — including a failure in the delay — a render run must never stay alive.
                    FlushLog(1000);
                    Shutdown(renderFailed ? 1 : 0);
                }
            }, DispatcherPriority.ApplicationIdle);
        }

        if (e.Args.Contains("--settings"))
            Dispatcher.InvokeAsync(ShowSettings, DispatcherPriority.ApplicationIdle);
        else if ((_demoSession is null && e.Args.Contains("--panel")) || Settings.KeepPanelOpen && renderArg is null)
            Dispatcher.InvokeAsync(() => Panel.ShowNearTray(), DispatcherPriority.ApplicationIdle);
        if (_demoSession is not null)
            Dispatcher.InvokeAsync(WriteDemoSessionState, DispatcherPriority.ApplicationIdle);
    }

    private void WriteDemoSessionState()
    {
        if (_demoSession is null)
            return;
        Directory.CreateDirectory(_demoSession.DirectoryPath);
        File.WriteAllText(Path.Combine(_demoSession.DirectoryPath, "session.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                processId = Environment.ProcessId,
                session = _demoSession.Id,
                demo = IsDemo,
                style = Settings.PanelStyle.ToString(),
                visible = Panel.IsVisible,
                detailedViewCreated = Panel.IsDetailedViewCreated,
                placement = Settings.PanelPlacement.ToString(),
                settingsPath = SettingsPath,
                logPath = LogPath,
                startedUtc = DateTime.UtcNow,
            }));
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
        // A hidden tray popover has no visual work to do. ShowNearTray refreshes
        // from Monitor.Latest before it appears; sampling and protection stay live.
        if (Panel.IsVisible)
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
            _settingsWindow.DisplaySettingsChanged += Panel.ApplyDisplaySettings;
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

    /// <summary>
    /// Signals a named instance event if one exists. The event can exist under another integrity level or
    /// account, where opening it throws UnauthorizedAccessException; that is reported as "not running here"
    /// instead of crashing the start-up (or the --exit run).
    /// </summary>
    private static bool TrySignal(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var handle))
                return false;
            using (handle)
                handle.Set();
            return true;
        }
        catch (Exception ex)
        {
            Log("instance signal " + name + " failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Joins arguments for StartInfo.Arguments with the Windows quoting rules, so a --render-dir with a
    /// space in it survives the UAC restart as one argument.
    /// </summary>
    private static string QuoteArguments(IEnumerable<string> args)
        => string.Join(' ', args.Select(QuoteArgument));

    private static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => c == ' ' || c == '\t' || c == '"'))
            return arg;

        var builder = new System.Text.StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
                builder.Append('\\', backslashes * 2 + 1);
            else
                builder.Append('\\', backslashes);
            builder.Append(c);
            backslashes = 0;
        }

        builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }

    public void ExitApp()
    {
        if (_exited)
            return;

        _exited = true;
        Log("exit: releasing fans");
        try
        {
            // Dispose stops the 2 s fan timer before releasing: ReleaseAll alone left it free to write the
            // manual levels again a couple of seconds later.
            Fans?.Dispose();
        }
        catch (Exception ex)
        {
            Log("fan dispose: " + ex.Message);
        }

        try
        {
            Monitor?.Dispose();
        }
        catch (Exception ex)
        {
            Log("monitor dispose: " + ex.Message);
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
        _showEvent?.Dispose();
        _exitEvent?.Dispose();
        if (Settings is not null && !Settings.Save(SettingsPath))
            Log("settings save failed on exit");
        FlushLog(1000);
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exited)
        {
            _exited = true;
            try
            {
                Fans?.Dispose();
            }
            catch (Exception ex)
            {
                Log("fan dispose: " + ex.Message);
            }

            try
            {
                Monitor?.Dispose();
            }
            catch (Exception ex)
            {
                Log("monitor dispose: " + ex.Message);
            }

            try
            {
                Tray?.Dispose();
            }
            catch
            {
            }

            if (Settings is not null && !Settings.Save(SettingsPath))
                Log("settings save failed on exit");
        }

        FlushLog(1000);
        base.OnExit(e);
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("ui: " + e.Exception);
        e.Handled = true;
    }
}
