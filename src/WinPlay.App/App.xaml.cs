// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using WinPlay.App.Localization;
using WinPlay.App.Services;
using WinPlay.App.Settings;
using WinPlay.App.Shell;
using WinPlay.App.Theme;
using WinPlay.App.Tray;
using WinPlay.App.ViewModels;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App;

/// <summary>
/// Panel-only tray app: an icon next to the clock and one Apple-style panel above it. There
/// is no main window; pairing, settings and logs all live in the panel.
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\AirPlayWindows.SingleInstance";
    private const string ShowEventName = @"Local\AirPlayWindows.ShowWindow";

    private TrayIcon? _tray;
    private PanelWindow? _panel;
    private MainViewModel? _vm;
    private Mutex? _mutex;
    private EventWaitHandle? _showSignal;
    private RegisteredWaitHandle? _showWait;
    private EventWaitHandle? _quitSignal; // never disposed: see QuitSignal
    private AppSettings _applied = new();
    private string? _trayIconPath;
    private bool _exiting;

    /// <summary>The running app (for pages that need the tray or want to quit).</summary>
    public static App Instance => (App)Current;

    /// <summary>Tray icon: <see cref="TrayIcon.HotkeyRegistered"/> and <see cref="TrayIcon.HotkeyRegistrationChanged"/> for the settings page.</summary>
    public TrayIcon? Tray => _tray;

    public PanelWindow? Panel => _panel;

    public MainViewModel? ViewModel => _vm;

    /// <summary>App version shown in About and logs, e.g. "0.1.0".</summary>
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    protected override void OnStartup(StartupEventArgs e)
    {
        var clock = Stopwatch.StartNew();
        base.OnStartup(e);
        HookUnhandledExceptions();

        // "--quit" (Setup, before an upgrade or uninstall): ask the running copy of this exe to
        // quit like the tray's Quit, wait up to 5 s, and exit. Exit code 0 = gone or was not
        // running, 1 = still running after 5 s (Setup then force-closes it).
        if (QuitSignal.IsRequested(e.Args))
        {
            var result = QuitSignal.Send(Environment.ProcessPath ?? "", TimeSpan.FromSeconds(5));
            Shutdown(result == QuitSignal.Result.TimedOut ? 1 : 0);
            return;
        }

        // "--hdr-match" (Setup, silently): check the display, save to settings.json, exit. No window,
        // no single-instance signal, no Run key.
        if (HdrMatchCommand.TryRun(e.Args) is int exitCode)
        {
            Shutdown(exitCode);
            return;
        }

        _mutex = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            // Already running in the tray: ask that copy to open its panel, then quit.
            try
            {
                AllowSetForegroundWindow(-1 /*ASFW_ANY*/);
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch (Exception) { }
            _mutex.Dispose();
            _mutex = null;
            Shutdown(0);
            return;
        }

        var settings = SettingsStore.Load();
        _applied = settings.Clone();
        ApplyLogSettings(settings);
        bool background = StartupManager.LaunchedInBackground;
        Log.Info("app", $"AirPlay Windows {Version} starting (pid {Environment.ProcessId}, {RuntimeInformation.FrameworkDescription}, "
            + $"{Environment.OSVersion.VersionString}{(background ? ", background" : "")})");

        ThemeManager.Apply(settings.Theme);
        Loc.Apply(settings.Language);

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (_, _) => Dispatcher.BeginInvoke(() =>
            {
                Log.Info("app", "another launch asked for the panel");
                ShowPanel();
            }), null, Timeout.Infinite, executeOnlyOnce: false);

        // "WinPlay.App.exe --quit" from this same exe (Setup) quits the app like the tray's Quit.
        // The handle stays open until the process ends: its disappearance tells --quit we are gone.
        try
        {
            _quitSignal = QuitSignal.Listen(Environment.ProcessPath ?? "");
            ThreadPool.RegisterWaitForSingleObject(_quitSignal,
                (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    Log.Info("app", "quit requested from the command line (--quit)");
                    Quit();
                }), null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception ex) { Log.Warn("app", "--quit listener unavailable", ex); }

        _vm = new MainViewModel(Dispatcher);
        _vm.ApplySettings(settings);
        _vm.StreamingChanged += _ => UpdateTray();

        try
        {
            _tray = new TrayIcon(TooltipText(), TrayIconPath());
            _trayIconPath = TrayIconPath();
            _tray.LeftClicked += () => _panel?.Toggle();
            _tray.HotkeyPressed += () => _panel?.Toggle();
            _tray.SystemSettingsChanged += OnSystemSettingsChanged;
            _tray.MenuBuilder = BuildTrayMenu;
            _tray.SetHotkeyEnabled(settings.HotkeyEnabled);
        }
        catch (Exception ex)
        {
            Log.Error("tray", "tray icon unavailable; the panel opens on launch only", ex);
        }

        _panel = new PanelWindow(_vm);
        SettingsStore.Changed += OnSettingsChanged;

        FirstRunSetup();
        StartupManager.RefreshIfEnabled();

        Log.Info("app", $"started in {clock.ElapsedMilliseconds} ms");
        if (!background || _tray is null) _panel.ShowPanel();
        else MemoryTrimmer.Schedule(() => _panel?.IsPanelVisible != true, TimeSpan.FromSeconds(8));
    }

    /// <summary>Opens the panel (on <paramref name="page"/>).</summary>
    public void ShowPanel(PanelPage page = PanelPage.Home)
    {
        if (_exiting) return;
        _panel?.ShowPanel(page);
    }

    /// <summary>Stops every stream, removes the tray icon and exits.</summary>
    public void Quit() => _ = QuitAsync();

    private async Task QuitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("app", "quitting");
        SettingsStore.Changed -= OnSettingsChanged;
        _showWait?.Unregister(null);
        _panel?.AllowClose();
        _panel?.Hide();
        _tray?.Dispose();
        _tray = null;
        if (_vm is not null)
        {
            _vm.RestoreSpeakers(); // first: the teardown below may run out of time
            try { await _vm.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception ex) { Log.Warn("app", "streams did not stop cleanly", ex); }
        }
        _panel?.Close();
        Log.Info("app", "exit");
        Log.Shutdown();
        try { _mutex?.ReleaseMutex(); } catch (Exception) { }
        _mutex?.Dispose();
        _mutex = null;
        Shutdown(0);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Sign-out / shutdown: restore the speakers and close sessions without waiting on the UI thread.
        Log.Info("app", $"Windows session ending ({e.ReasonSessionEnding})");
        _exiting = true;
        var vm = _vm;
        _vm = null;
        if (vm is not null)
        {
            try { vm.RestoreSpeakers(); } catch (Exception ex) { Log.Warn("app", "could not restore the speakers", ex); }
            try { Task.Run(() => vm.DisposeAsync().AsTask()).Wait(3000); }
            catch (Exception ex) { Log.Warn("app", "streams did not stop before sign-out", ex); }
        }
        _tray?.Dispose();
        _tray = null;
        Log.Info("app", "exit");
        Log.Shutdown();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Shutdown();
        base.OnExit(e);
    }

    // ------------------------------------------------------------ settings

    private static void ApplyLogSettings(AppSettings s)
    {
        Log.MinimumLevel = s.LogLevel;
        Log.ConfigureFile(SettingsStore.DataDirectory, s.WriteLogFile, s.MaxLogFileMB * 1_000_000L, 5);
    }

    private void OnSettingsChanged(AppSettings s)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnSettingsChanged(s));
            return;
        }
        if (_exiting) return;
        var old = _applied;
        _applied = s.Clone();

        if (old.LogLevel != s.LogLevel || old.WriteLogFile != s.WriteLogFile || old.MaxLogFileMB != s.MaxLogFileMB)
        {
            ApplyLogSettings(s);
            Log.Info("app", $"logging: level {s.LogLevel}, file {(s.WriteLogFile ? $"on ({s.MaxLogFileMB} MB x 5)" : "off")}");
        }
        if (old.HotkeyEnabled != s.HotkeyEnabled) _tray?.SetHotkeyEnabled(s.HotkeyEnabled);
        if (old.Theme != s.Theme) ThemeManager.Apply(s.Theme);
        if (old.Language != s.Language)
        {
            Loc.Apply(s.Language);
            _vm?.RefreshTexts();
            UpdateTray();
        }
        _vm?.ApplySettings(s);
        Log.Debug("app", "settings applied");
    }

    private void OnSystemSettingsChanged()
    {
        ThemeManager.OnSystemSettingsChanged();
        UpdateTray();
    }

    // ------------------------------------------------------------ tray

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        var items = new List<TrayMenuItem>
        {
            new() { Text = Loc.T("AirPlay panel"), IsDefault = true, Clicked = () => Post(() => ShowPanel()) },
            new() { Text = Loc.T("Settings…"), Clicked = () => Post(() => ShowPanel(PanelPage.Settings)) },
            new() { Text = Loc.T("View logs…"), Clicked = () => Post(() => ShowPanel(PanelPage.Logs)) },
            TrayMenuItem.Separator,
        };
        if (_vm?.IsStreaming == true)
            items.Add(new() { Text = Loc.T("Stop casting"), Clicked = () => Post(() => _vm?.StopAll()) });
        items.Add(new()
        {
            Text = Loc.T("Start with Windows"),
            IsChecked = StartupManager.IsEnabled(),
            Clicked = () => Post(() => { if (_vm is not null) _vm.StartWithWindows = !_vm.StartWithWindows; }),
        });
        items.Add(TrayMenuItem.Separator);
        items.Add(new() { Text = Loc.T("Quit"), Clicked = () => Post(Quit) });
        return items;
    }

    private void Post(Action action) => Dispatcher.BeginInvoke(action, DispatcherPriority.Normal);

    private void UpdateTray()
    {
        if (_tray is null) return;
        string path = TrayIconPath();
        if (path != _trayIconPath)
        {
            _trayIconPath = path;
            _tray.SetIcon(path);
            Log.Debug("tray", $"icon {Path.GetFileName(path)}");
        }
        _tray.SetTooltip(TooltipText());
    }

    private string TooltipText() => _vm?.IsStreaming == true ? Loc.T("AirPlay - casting") : "AirPlay";

    private string TrayIconPath()
    {
        string name = _vm?.IsStreaming == true ? "tray-casting.ico"
            : ThemeManager.SystemUsesLightTaskbar() ? "tray-light.ico" : "tray-dark.ico";
        return Path.Combine(AppContext.BaseDirectory, "Assets", name);
    }

    // ------------------------------------------------------------ first run

    /// <summary>Written into the install folder by Setup (installer\AirPlayForWindows.iss).</summary>
    private const string SetupMarkerFile = "installed-by-setup.txt";

    /// <summary>
    /// Once per user: turn on "Start with Windows" and pin the tray icon next to the clock
    /// (the app is meant to be always available, like the system Cast button). Both can be
    /// changed afterwards and are never forced again.
    /// </summary>
    private static void FirstRunSetup()
    {
        string dir = SettingsStore.DataDirectory;
        string marker = Path.Combine(dir, "first-run-done");
        if (File.Exists(marker)) return;
        try
        {
            Directory.CreateDirectory(dir);
            // Setup asks "Start when I sign in" itself and leaves this file next to the exe;
            // then its answer stands and the first run does not turn the switch back on.
            bool setupChose = File.Exists(Path.Combine(AppContext.BaseDirectory, SetupMarkerFile));
            if (!setupChose) StartupManager.SetEnabled(true);
            File.WriteAllText(marker, DateTime.Now.ToString("O"));
            Log.Info("app", setupChose
                ? "first run: start with Windows left as Setup set it, pinning the tray icon"
                : "first run: start with Windows on, pinning the tray icon");
        }
        catch (Exception ex)
        {
            Log.Warn("app", "first-run setup failed", ex);
            return;
        }
        // Windows registers the icon in NotifyIconSettings shortly after it first appears.
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 10; i++)
            {
                if (TrayPromotion.Promote(Environment.ProcessPath))
                {
                    Log.Info("tray", "tray icon pinned next to the clock");
                    return;
                }
                await Task.Delay(1000);
            }
            Log.Debug("tray", "tray icon entry not found; left in the overflow");
        });
    }

    // ------------------------------------------------------------ crashes

    private void HookUnhandledExceptions()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            Log.Error("app", "unhandled UI exception", e.Exception);
            e.Handled = true; // keep the tray app alive
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("app", $"unhandled exception (terminating: {e.IsTerminating})", e.ExceptionObject as Exception);
            Log.Flush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("app", "unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
