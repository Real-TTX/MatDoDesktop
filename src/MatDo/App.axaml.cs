using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using TrayIcon = MatDo.Tray.TrayIcon;

namespace MatDo;

/// <summary>
/// Start-up and end of MatDo.
///  - Windows: the published MatDo.exe is also its setup (RunSetupIfRequested).
///  - The look is MatDesktop's theme with MatDo's accent (DESK-02).
///  - One instance per user and data folder (MatSingleInstance, DESK-05): a second start opens the window of the first one.
///  - "--autostart" (sign-in) and "--tray" (after an update) start hidden in the tray / menu bar; the list is kept up to date there.
///  - Start: the list of last time (read in the background), the cloud sync, the reminders (a notification at the time of a task) and the global shortcut
///    of the quick add; the end closes them.
/// </summary>
public partial class App : Application
{
    public const string TrayArgument = "--tray";

    /// <summary>MatDo's accent (IDENT-01): MatDesktop derives every accent token of light and dark from it.</summary>
    public const string Accent = "#D03D33";

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MatSingleInstance? _instance;
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    /// <summary>The program file; the autostart entry points to it.</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MatDo");

    public static App Instance => (App)Current!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // German or English (the system, or the setting Language): MatDesktop's texts, the windows, the core library and the domain's dates and repetitions follow this one choice.
        ApplyLanguage(LanguageForTests ?? SettingsService.Get().Language);
        // the icon of every window (MatWindow.DefaultIcon): the main window, the dialogs, the setup
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        // the menu of the program on macOS (instead of "About Avalonia"): Über MatDo = the About page, Einstellungen … = the settings page, MatDo beenden = the tray's Beenden (the window only hides on closing)
        MatAppMenu.Install(this, "MatDo",
            about: () => ShowMainWindow(window => window.ShowAbout()),
            settings: () => ShowMainWindow(window => window.ShowSettings()),
            quit: ExitApplication);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        _desktop = desktop;
        var args = desktop.Args ?? [];

        var selfTest = Array.IndexOf(args, SelfTest.Argument);
        if (selfTest >= 0)
        {
            var report = selfTest + 1 < args.Length ? args[selfTest + 1] : Path.Combine(AppPaths.DataDirectory, "self-test.txt");
            Dispatcher.UIThread.Post(async () => EndProcess(await SelfTest.RunAsync(report)));
            return;
        }

        if (RunSetupIfRequested(args))
        {
            return;
        }

        if (!TakeSingleInstance())
        {
            EndProcess(0);
            return;
        }

        // the program of the old name (Thix*) leaves its data, autostart and installation: taken over before anything reads the data folder
        if (!LegacyInstallation.TakeOver(ExecutablePath))
        {
            EndProcess(0);
            return;
        }

        Start(args);
    }

    /// <summary>The main window (null during setup).</summary>
    public MainWindow? MainWindow => _mainWindow;

    /// <summary>
    /// Ends the process through the main loop. Shutting down straight from OnFrameworkInitializationCompleted (update,
    /// quiet uninstall, second instance) throws "Dispatcher shut down" because the loop has not started yet.
    /// </summary>
    private void EndProcess(int exitCode) => Dispatcher.UIThread.Post(() => _desktop?.Shutdown(exitCode));

    /// <summary>Installed by MatLauncher: its sign-in at MatCloud goes along (in the background; a cloud that does not answer changes nothing).</summary>
    private async Task ConnectFromLauncherAsync()
    {
        if (await Task.Run(() => CloudSyncService.ConnectFromLauncherAsync()) is { } account)
        {
            Ui.Post(() => _trayIcon?.ShowNotification(T("Mit der MatCloud verbunden", "Connected to MatCloud"),
                F("MatDo gleicht deine Listen jetzt mit der MatCloud ab (Konto {0}, angemeldet von MatLauncher).",
                    "MatDo now syncs your lists with MatCloud (account {0}, signed in by MatLauncher).", account)));
        }
    }

    private void Start(string[] args)
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        ReleaseAtExitOf(_desktop!);
        UiWatchdog.Start();
        Log.Info($"MatDo {AppInfo.Version} starting on {UpdateService.PlatformKey} ({string.Join(' ', args)})");

        // records of the cloud list that came from another device: the index reads them
        CloudRecordMirror.RecordsArrived += (_, _) => _ = Task.Run(async () =>
        {
            try
            {
                await LibraryService.ScanAsync();
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Scan after cloud records: {exception.Message}");
            }
        });

        if (!SettingsService.Get().FirstStartDone)
        {
            SettingsService.Remember(settings => settings with { FirstStartDone = true });
        }

        ApplyTheme(SettingsService.Get().Theme);
        SettingsService.Changed += (_, settings) => Ui.Post(() => ApplyTheme(settings.Theme));

        _mainWindow = new MainWindow();
        _trayIcon = new TrayIcon(this);

        CloudSyncService.Start();
        _ = OpenLibraryAsync();
        StartReminders();
        ApplyHotkey();
        SettingsService.Changed += (_, _) => Ui.Post(ApplyHotkey);
        _ = ConnectFromLauncherAsync();

        var startHidden = args.Contains(TrayArgument) || args.Contains(AutostartService.StartupArgument);
        if (!startHidden)
        {
            _mainWindow.ShowFromTray();
        }

        // Crashed or hung last time: say so, with the report.
        Dispatcher.UIThread.Post(() => Dialogs.ProblemReportDialog.ShowUnseen(), DispatcherPriority.Background);

        // macOS: opening the app again (Finder, Spotlight, Dock) shows the window.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, activation) =>
            {
                if (activation.Kind == ActivationKind.Reopen)
                {
                    ShowMainWindow();
                }
            };
        }

        UpdateCoordinator.Checked += (_, result) =>
        {
            _trayIcon?.SetUpdateAvailable(result.IsUpdateAvailable);
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && (!SettingsService.Get().InstallUpdatesAutomatically || !UpdateService.MayInstallAutomatically(manifest)))
            {
                _trayIcon?.ShowNotification(T("Update verfügbar", "Update available"),
                    F("{0} {1} kann installiert werden (Einstellungen › Updates).", "{0} {1} can be installed (Settings › Updates).", AppInfo.DisplayName, manifest.Version));
            }
        };
        UpdateCoordinator.Start();

        // A library that cannot be reached (NAS off) is said once; it opens again by itself when it is back.
        LibraryService.StatusChanged += (_, status) =>
        {
            if (status.State == LibraryState.Offline && _mainWindow is not { IsVisible: true, IsActive: true })
            {
                Ui.Post(() => _trayIcon?.ShowNotification(T("Liste nicht erreichbar", "List unreachable"), status.Message, isWarning: true));
            }
        };

        // After sleep, a network change or a new Wi-Fi the cloud is asked at once.
        NetworkChange.NetworkAvailabilityChanged += (_, availability) =>
        {
            if (availability.IsAvailable)
            {
                CloudSyncService.Kick();
            }
        };
        NetworkChange.NetworkAddressChanged += (_, _) => CloudSyncService.Kick();

        CloudSyncService.StatusChanged += (_, status) =>
        {
            if (status.State == CloudState.SignedOut)
            {
                Ui.Post(() => _trayIcon?.ShowNotification("MatCloud", status.Message, isWarning: true));
            }
        };
    }

    // ---- Reminders and the quick add from anywhere ------------------------------------------------------------------

    private readonly DispatcherTimer _reminders = new() { Interval = TimeSpan.FromSeconds(20) };
    private DateTime _remindedUntil = DateTime.Now;
    private string? _hotkey;

    /// <summary>Every 20 seconds: the open tasks whose time came since the last look get a notification (once; a click opens the task).</summary>
    private void StartReminders()
    {
        _remindedUntil = AppClock.Now.DateTime;
        _reminders.Tick += (_, _) => CheckReminders();
        _reminders.Start();
    }

    /// <summary>Shows the reminders due between the last look and now (the tests call it with their clock).</summary>
    internal IReadOnlyList<TaskItem> CheckReminders()
    {
        var now = AppClock.Now.DateTime;
        var due = ReminderService.DueBetween(_remindedUntil, now);
        _remindedUntil = now;
        if (!SettingsService.Get().NotifyReminders)
        {
            return [];
        }

        foreach (var task in due.Take(5))
        {
            var id = task.Id;
            var project = ProjectService.Find(task.ProjectId) is { } found ? $" · {ProjectService.NameOf(found)}" : "";
            _trayIcon?.ShowNotification(task.Content, F("Jetzt, {0:t}{1}", "Now, {0:t}{1}", task.Time, project), navigate: window => window.ShowTaskForm(id));
        }

        return due;
    }

    /// <summary>The window of the quick add from anywhere (the shortcut, the tray).</summary>
    public void ShowQuickAdd()
    {
        if (!_isExiting)
        {
            Dialogs.QuickAddWindow.Open();
        }
    }

    /// <summary>Registers the shortcut of the settings (empty: none).</summary>
    private void ApplyHotkey()
    {
        var text = SettingsService.Get().QuickAddHotkey;
        if (text == _hotkey)
        {
            return;
        }

        _hotkey = text;
        try
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                HotkeyService.Unregister();
                return;
            }

            HotkeyService.Apply(text, () => Ui.Post(ShowQuickAdd));
        }
        catch (Exception exception) when (exception is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"The shortcut {text} could not be registered: {exception.Message}");
        }
    }

    /// <summary>Opens the library of last time; its scan runs in the background (a NAS that is off does not hold up the start).</summary>
    private static async Task OpenLibraryAsync()
    {
        try
        {
            await LibraryService.OpenAsync();
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            Log.Warning($"The library could not be opened: {exception.Message}");
        }
    }

    /// <summary>Opens the main window (tray, second start, Dock) and optionally navigates.</summary>
    public void ShowMainWindow(Action<MainWindow>? navigate = null)
    {
        if (_mainWindow is null || _isExiting)
        {
            return;
        }

        _mainWindow.ShowFromTray();
        navigate?.Invoke(_mainWindow);
    }

    /// <summary>The setting "Erscheinungsbild": Wie das System, Hell, Dunkel (DESK-02).</summary>
    public static void ApplyTheme(ThemeChoice theme) => MatTheme.SetAppearance(theme switch
    {
        ThemeChoice.Light => MatAppearance.Light,
        ThemeChoice.Dark => MatAppearance.Dark,
        _ => MatAppearance.System,
    });

    /// <summary>The language the tests run in, whatever the system and the settings say (set before the test app starts; else an English runner of CI starts the app in English).</summary>
    internal static string? LanguageForTests { get; set; }

    /// <summary>Sets the language of the process (null = the system) and of the domain; at the start, and in the tests and the snapshots.</summary>
    public static string ApplyLanguage(string? setting)
    {
        var language = MatLanguage.Apply(setting);
        Languages.Current = language;
        return language;
    }

    /// <summary>"Jetzt neu starten" of the setting Language: a new process waits for this one, which ends as Beenden does.</summary>
    public void Restart()
    {
        if (MatRestart.Start())
        {
            ExitApplication();
        }
    }

    /// <summary>"Beenden": ends the application.</summary>
    public void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        Release();
        _desktop?.Shutdown(0);
    }

    /// <summary>Logging off, a restart of the computer and "Beenden" in the Dock end MatDo without <see cref="ExitApplication"/>: what it holds goes there too.</summary>
    internal void ReleaseAtExitOf(IControlledApplicationLifetime lifetime) => lifetime.Exit += (_, _) => Release();

    private void Release()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        UiWatchdog.Stop();
        Log.Info("MatDo exiting");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Step(string name, Action action)
        {
            var started = watch.ElapsedMilliseconds;
            action();
            if (watch.ElapsedMilliseconds - started > 300)
            {
                Log.Warning($"Exit step {name} took {watch.ElapsedMilliseconds - started} ms");
            }
        }

        Step("cloud sync", CloudSyncService.Stop);
        Step("shortcut", HotkeyService.Unregister);
        _reminders.Stop();
        Step("tray icon", () => _trayIcon?.Dispose());
        if (_mainWindow is not null)
        {
            _mainWindow.IsExiting = true;
            Step("main window", _mainWindow.Close);
        }

        Step("library", Database.Close);
        _instance?.Dispose();
        Log.Info($"MatDo ended after {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// The command line of SETUP-05 with the install options of SETUP-08 (InstallerOptions; a wrong value: exit code 2).
    /// Windows: the published MatDo.exe is its own setup (InstallService):
    ///  - "--uninstall" (from "Installierte Apps"): the uninstall assistant, or silently with "--quiet".
    ///  - "--quiet [options]" (MatLauncher, ThixInstall, an administrator): installs without a window; "--start" starts it in the tray.
    ///  - "--update [options]" (downloaded by the update check): installs itself silently and starts the installed MatDo in the tray.
    ///  - started anywhere else than the program folder (e.g. from Downloads): the setup assistant.
    /// Both systems: "--configure [options]" applies the options to the installed MatDo and ends (macOS: MatLauncher calls
    /// it after it copied the bundle). A development build (not single-file) runs as the application otherwise.
    /// </summary>
    private bool RunSetupIfRequested(string[] args)
    {
        SetupRequest request;
        try
        {
            request = InstallerOptions.Parse(args);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Setup arguments refused: {exception.Message}");
            Console.Error.WriteLine(exception.Message);
            EndProcess(2);
            return true;
        }

        if (request.Action == SetupAction.Configure)
        {
            var executable = OperatingSystem.IsWindows() && File.Exists(InstallService.InstalledExecutable) ? InstallService.InstalledExecutable : ExecutablePath;
            InstallerOptions.Apply(request.Choices, executable, Log.Info);
            EndProcess(0);
            return true;
        }

        return OperatingSystem.IsWindows() && RunWindowsSetup(request);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool RunWindowsSetup(SetupRequest request)
    {
        if (request.Action == SetupAction.Uninstall)
        {
            if (request.Quiet)
            {
                if (InstallService.Uninstall(deleteUserData: false, Log.Info))
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
                return true;
            }

            Setup.MatDoSetup.Run(isUninstall: true, removeProgramFolder =>
            {
                if (removeProgramFolder)
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
            });
            return true;
        }

        if (request.Action is SetupAction.Install or SetupAction.Update)
        {
            LegacyInstallation.AdoptBeforeFirstInstall();
            var exitCode = 0;
            try
            {
                InstallService.Install(ExecutablePath, LegacyInstallation.ChoicesForFirstInstall(request.Choices), Log.Info);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(request.Action == SetupAction.Update ? "Update failed" : "Quiet install failed", exception);
                Console.Error.WriteLine(exception.Message);
                exitCode = 1;
            }

            // an update starts MatDo again in the tray; a quiet install only with "--start"
            if ((request.Action == SetupAction.Update || request.Start) && File.Exists(InstallService.InstalledExecutable))
            {
                InstallService.StartInstalled(TrayArgument);
            }

            EndProcess(exitCode);
            return true;
        }

#if SINGLE_FILE
        const bool isPublishedBuild = true;
#else
        const bool isPublishedBuild = false;
#endif
        if (isPublishedBuild && !InstallService.IsInstalledExecutable(ExecutablePath))
        {
            LegacyInstallation.AdoptBeforeFirstInstall();
            Setup.MatDoSetup.Run(isUninstall: false, _ => EndProcess(0));
            return true;
        }

        return false;
    }

    /// <summary>
    /// One instance per user and data folder (MatSingleInstance, DESK-05: a named mutex and a pipe, on macOS a lock file
    /// and a socket): a second start hands its arguments to the first one, which shows its window, and ends. A development
    /// run with its own MATDO_DATA_DIR does not meet the installed one. On Windows the setup may also ask the running
    /// instance to end (ListenForExitSignal).
    /// </summary>
    private bool TakeSingleInstance()
    {
        _instance = new MatSingleInstance(AppInfo.ProductName, AppPaths.HasOverride ? AppPaths.DataDirectory : null);
        _instance.SecondStart += (_, _) => Ui.Post(() => ShowMainWindow());
        if (!_instance.TryClaim(_desktop?.Args ?? []))
        {
            Log.Info("MatDo runs already: its window was asked to show");
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            ListenForExitSignal();
        }

        return true;
    }

    /// <summary>The setup asks a running MatDo to end (update, uninstall).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void ListenForExitSignal()
    {
        if (AppPaths.HasOverride)
        {
            return; // a development run with its own data folder is none of the setup's business
        }

        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstallService.ExitSignalName);
        var listener = new Thread(() =>
        {
            exitSignal.WaitOne();
            Ui.Post(() =>
            {
                Log.Info("Setup asked MatDo to end");
                ExitApplication();
            });
        })
        {
            IsBackground = true,
            Name = "MatDo exit signal listener",
        };
        listener.Start();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error", e.Exception);
        e.Handled = true;
        if (e.Exception is BusinessException business)
        {
            _trayIcon?.ShowNotification(AppInfo.DisplayName, business.Message, isWarning: true);
            return;
        }

        _trayIcon?.ShowNotification(T("Unerwarteter Fehler", "Unexpected error"),
            F("{0} – Details im Protokoll ({1}).", "{0} – details in the log ({1}).", e.Exception.Message, AppPaths.LogDirectory), isWarning: true);
    }
}
