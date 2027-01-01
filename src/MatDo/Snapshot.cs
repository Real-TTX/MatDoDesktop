using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Pages;

namespace MatDo;

/// <summary>
/// "MatDo --snapshot &lt;folder&gt;": draws the windows of MatDo into PNG files without a screen (Avalonia headless with Skia, the
/// real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures of docs/images and of
/// MatLauncher's store, in MatDesktop's look. It works in a temporary data folder (Program sets it) with the sample list of
/// <see cref="SampleLibrary"/> ("Privat": projects with sections, labels, tasks overdue, today and in the next days, sub-tasks, check-offs) and two more
/// lists that are not opened (a share of the NAS, MatDo), with a pinned clock, version 1.0.0 on the release channel and a fixed computer name. No real drive, tray icon,
/// registry value, network or update check is touched.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en" draws the pictures in English (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Wednesday, 9 December 2026, 08:15.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 12, 9, 8, 15, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\MatDo";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\MatDo";
    private const string CloudAddress = "https://cloud.example.com";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] SettingsTabs = [SettingsPage.GeneralTab, SettingsPage.LibraryTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-today", "main-day", "main-day-drag", "main-inbox", "main-upcoming", "main-project", "main-board", "main-board-drag", "main-board-drag-menu", "main-calendar", "main-calendar-week", "main-task", "main-task-comments", "main-task-attachments", "main-task-history", "main-quick-add", "main-filters", "main-filters-board", "main-filters-calendar",
        "main-label", "main-completed", "main-projects", "main-project-form", "main-labels", "main-label-form",
        "main-libraries", "main-library-form", "main-library-connection", "main-library-matdo", "quick-add-window",
        .. SettingsTabs.Select(tab => $"main-settings-{tab}"),
        "main-about", "main-folded", "toast",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-windows-running.png", "tray-icon-macos.png", "tray-icon-macos-running.png",
    ];

    /// <summary>True while the pictures are drawn.</summary>
    public static bool IsDrawing { get; private set; }

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: MatDo {Argument} <folder> [{LanguageArgument} de|en]");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatLanguage.Normalize(args[at + 1]) ?? MatLanguage.German : MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        Database.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            CreateSamples();
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderToast(folder, theme, report);
            }

            RenderTrayIcons(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, MatDoSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.MatDoSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport($"Installiere MatDo nach {ProgramFolder}", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Programmdatei kopiert", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Startmenü-Eintrag angelegt", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Autostart bei der Windows-Anmeldung eingerichtet", MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    /// <summary>The sample list "Privat" (opened, read) and two lists that stay closed.</summary>
    private static void CreateSamples()
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "Privat");
        // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
        SettingsService.Update(settings => settings with { Language = MatLanguage.Setting });
        Wait(SampleLibrary.CreateAsync(folder));
        LibraryService.Save(new LibraryInput { Name = T("Familie auf der NAS", "Family on the NAS"), Kind = LibraryKind.NetworkShare, ShareAddress = T(@"\\nas\familie\Aufgaben", @"\\nas\family\tasks"), UserName = "anna" });
        LibraryService.Save(new LibraryInput { Name = T("Firma", "Company"), Kind = LibraryKind.MatDo, ServerUrl = "https://do.example.com", Token = "mdo_snapshot", AccountName = "Anna Berger" });

        // three attachments of the task whose page is drawn (docs/ATTACHMENTS.md)
        var quote = TaskService.All().First(item => item.Content == T("Angebot für Becker schreiben", "Write the quote for Becker"));
        var files = Path.Combine(AppPaths.DataDirectory, "Beispiel");
        Directory.CreateDirectory(files);
        var attachments = new[] { (T("Angebot Becker.pdf", "Quote Becker.pdf"), 188_416), (T("Aufmaß Werkstatt.jpg", "Workshop measurements.jpg"), 1_342_177), (T("Preisliste 2027.xlsx", "Price list 2027.xlsx"), 45_312) }
            .Select(file =>
            {
                var path = Path.Combine(files, file.Item1);
                File.WriteAllBytes(path, new byte[file.Item2]);
                return path;
            }).ToList();
        Wait(AttachmentService.AddFilesAsync(quote, attachments));
    }

    /// <summary>Heute as the timeline: a full day (its tasks are of these two pictures only), then a task without a time in the hand over a free hour.</summary>
    private static void ShotDay(MainWindow window, Action<string, bool> shot)
    {
        var day = new List<TaskItem>();
        void Add(string content, TimeOnly? time, int? minutes, int priority = 4)
        {
            var task = TaskService.New(new QuickAddDefaults(ProjectId: ProjectService.List().First(project => project.Name == T("Arbeit", "Work")).Id)) with { Content = content, DueDate = AppClock.Today, DueTime = time, DurationMinutes = minutes, Priority = priority };
            day.Add(Wait(TaskService.SaveAsync(task, null)));
        }

        Add(T("Besprechung mit Jana", "Meeting with Jana"), new TimeOnly(9, 0), 60, 2);
        Add(T("Post und Rechnungen", "Mail and invoices"), new TimeOnly(10, 0), 30);
        Add(T("Mittag mit Paul", "Lunch with Paul"), new TimeOnly(12, 30), 45);
        Add(T("Musterfliesen abholen", "Pick up the sample tiles"), new TimeOnly(15, 0), 60, 3);
        Add(T("Lieferschein prüfen", "Check the delivery note"), null, 20);
        window.TasksPage.SetTimeline(true);
        shot("main-day", true);

        var card = window.TasksPage.Day.CardOf(day[^1].Id)!;
        var grab = card.TranslatePoint(new Point(70, 14), window)!.Value;
        var free = window.TasksPage.Day.PointOf(new TimeOnly(11, 15), window)!.Value;
        window.MouseDown(grab, Avalonia.Input.MouseButton.Left);
        window.MouseMove(new Point(grab.X + 20, grab.Y + 12));
        window.MouseMove(new Point(free.X + 120, free.Y + 12));
        shot("main-day-drag", false);
        window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
        window.MouseUp(free, Avalonia.Input.MouseButton.Left);
        window.MouseMove(new Point(-40, -40));
        foreach (var task in day)
        {
            Wait(TaskService.DeleteAsync(task));
        }

        window.TasksPage.SetTimeline(false);
        Settle(window);
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;

        void Shot(string name, bool waitLonger = false)
        {
            Settle(window, waitLonger);
            Save(window, folder, $"{name}-{theme}.png", report);
        }

        window.ShowToday();
        Shot("main-today", waitLonger: true);
        ShotDay(window, Shot);
        window.ShowInbox();
        Shot("main-inbox");
        window.ShowUpcoming();
        Shot("main-upcoming");
        var haus = ProjectService.List().First(project => project.Name == T("Haus und Garten", "Home and garden"));
        window.ShowProject(haus.Id);
        Shot("main-project");

        // the other views of a project: Haus und Garten as a board, Arbeit as a calendar (month, week); then back to the list
        Wait(ProjectService.SetViewAsync(ProjectService.Find(haus.Id)!, ProjectViews.Board));
        window.ShowProject(haus.Id);
        Shot("main-board");

        // a card in the hand: over another column (the line shows its place), then over a project of the menu
        var board = window.TasksPage.Board;
        var column = TaskService.BoardOf(haus.Id).First(group => group.Rows.Count > 0);
        var first = column.Section?.Name ?? Controls.TaskBoard.NoSection;
        var card = board.CardOf(column.Rows[0].Task.Id)!;
        var grab = card.TranslatePoint(new Point(60, 14), window)!.Value;
        var other = board.ColumnNames.Last(name => name != first);
        var into = board.AddButtonOf(other)!.TranslatePoint(new Point(40, -24), window)!.Value;
        window.MouseDown(grab, Avalonia.Input.MouseButton.Left);
        window.MouseMove(new Point(grab.X + 20, grab.Y + 12));
        window.MouseMove(into);
        Shot("main-board-drag");
        var arbeitItem = window.Menu.ItemOf(Controls.TaskSidebar.ProjectKey(ProjectService.List().First(project => project.Name == T("Arbeit", "Work")).Id))!;
        window.MouseMove(arbeitItem.TranslatePoint(new Point(60, 12), window)!.Value);
        Shot("main-board-drag-menu");
        window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
        window.MouseUp(into, Avalonia.Input.MouseButton.Left);
        window.MouseMove(new Point(-40, -40));
        Settle(window);
        Wait(ProjectService.SetViewAsync(ProjectService.Find(haus.Id)!, ProjectViews.Calendar));
        SettingsService.Remember(s => s with { CalendarWeek = false });
        window.ShowProject(haus.Id);
        Shot("main-calendar");
        window.TasksPage.Calendar.SetWeek(true);
        Shot("main-calendar-week");
        window.TasksPage.Calendar.SetWeek(false);
        Wait(ProjectService.SetViewAsync(ProjectService.Find(haus.Id)!, ProjectViews.List));

        var task = TaskService.All().First(item => item.Content == T("Angebot für Becker schreiben", "Write the quote for Becker"));
        window.ShowTaskForm(task.Id);
        Shot("main-task", waitLonger: true);
        window.TaskForm.Tabs.SelectedIndex = 2;
        Shot("main-task-comments");
        window.TaskForm.Tabs.SelectedIndex = 3;
        Shot("main-task-attachments", waitLonger: true);
        window.TaskForm.Tabs.SelectedIndex = 4;
        Shot("main-task-history");
        window.GoBack();

        window.ShowToday();
        window.TasksPage.QuickAdd.Box.Text = T("Blumen gießen morgen 18 Uhr #Haus und Garten @wichtig p2 jeden Freitag", "Water the plants tomorrow 6 pm #Home and garden @important p2 every friday");
        Wait(window.TasksPage.QuickAdd.RefreshMarksAsync());
        Shot("main-quick-add");
        window.TasksPage.QuickAdd.Box.Text = "";

        window.ShowFilters();
        Shot("main-filters");
        window.FiltersPage.SetView(ProjectViews.Board);
        Shot("main-filters-board");
        window.FiltersPage.SetView(ProjectViews.Calendar);
        Shot("main-filters-calendar");
        window.FiltersPage.SetView(ProjectViews.List);
        window.ShowLabel(LabelService.List().First(label => label.Name == T("wichtig", "important")).Id);
        Shot("main-label");
        window.ShowCompleted();
        Shot("main-completed");
        window.ShowProjects();
        Shot("main-projects");
        window.ShowProjectForm(haus.Id);
        Shot("main-project-form");
        window.ShowLabels();
        Shot("main-labels");
        window.ShowLabelForm(LabelService.List()[0].Id);
        Shot("main-label-form");

        window.ShowLibraries();
        Shot("main-libraries");
        window.ShowLibraryForm(LibraryService.List().First(library => library.Kind == LibraryKind.NetworkShare).Id);
        Shot("main-library-form");
        window.LibraryForm.Tabs.SelectedIndex = 1;
        Shot("main-library-connection");
        window.ShowLibraryForm(LibraryService.List().First(library => library.Kind == LibraryKind.MatDo).Id);
        window.LibraryForm.Tabs.SelectedIndex = 1;
        Shot("main-library-matdo");

        // Einstellungen, every tab: Cloud with the address typed
        var settingsPage = window.SettingsPage;
        settingsPage.ServerUrlBox.Text = CloudAddress;
        foreach (var tab in SettingsTabs)
        {
            window.ShowSettings(tab);

            // the data folder of a typical installation, not the temporary one of the pictures
            settingsPage.DataFolderRow.Description = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/MatDo" : DataFolder;
            Shot($"main-settings-{tab}");
        }

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/MatDo" : DataFolder;
        Shot("main-about");

        window.ShowToday();
        window.ToggleSidebar();
        Shot("main-folded", waitLonger: true);
        window.ToggleSidebar();
        Settle(window);

        var quick = Dialogs.QuickAddWindow.Open();
        quick.Box.Box.Text = T("Zahnarzttermin vereinbaren übermorgen 10 Uhr @telefon", "Book a dentist appointment the day after tomorrow 10 am @phone");
        Wait(quick.Box.RefreshMarksAsync());
        Settle(quick, waitLonger: true);
        Save(quick, folder, $"quick-add-window-{theme}.png", report);
        quick.Close();

        window.IsExiting = true;
        window.Close();
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show("Angebot für Becker schreiben", "Jetzt, 14:00 · Arbeit");
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>
    /// The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the dot of the state – ready green,
    /// running in the accent – and on macOS the template image.
    /// </summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            foreach (var running in new[] { false, true })
            {
                var name = running ? $"tray-icon-{platform}-running.png" : $"tray-icon-{platform}.png";
                var state = running ? MatState.Custom("Liest „Privat“ ein …", "--mat-accent", MatStateMark.Dot) : MatState.Running;
                using var mark = Tray.TrayIcon.Mark(template);
                File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, state, template));
                report.Written.Add(name);
            }
        }
    }

    /// <summary>Runs the dispatcher until the task is done (the business layer continues on the UI thread).</summary>
    private static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.GetAwaiter().GetResult();
    }

    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        IsDrawing = true;
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        return new Restore(() =>
        {
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
            IsDrawing = false;
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "MatDo --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
