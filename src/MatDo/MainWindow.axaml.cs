using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MatDesktop;
using MatDo.Controls;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Platform;
using MatDo.Pages;

namespace MatDo;

/// <summary>
/// The main window: Eingang, Heute, Demnächst, Filter &amp; Labels, Erledigt, the projects, the lists, the settings and About in one window. Forms open on top
/// of a page and "Zurück" (or Esc) returns to it. Closing the window only hides it: MatDo keeps the list up to date and tells the reminders in the tray /
/// menu bar. Keys: Ctrl/Cmd+1 Eingang, +2 Heute, +3 Demnächst, +4 Filter &amp; Labels, +5 Erledigt, Q or Ctrl/Cmd+N the quick add of the page,
/// +, Einstellungen, +B fold the menu, F5 read the list again, Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly TaskViewPage _tasks = new();
    private readonly Lazy<TaskForm> _taskForm = new(() => new TaskForm());
    private readonly Lazy<FiltersPage> _filters = new(() => new FiltersPage());
    private readonly Lazy<CompletedPage> _completed = new(() => new CompletedPage());
    private readonly Lazy<ProjectsPage> _projects = new(() => new ProjectsPage());
    private readonly Lazy<ProjectForm> _projectForm = new(() => new ProjectForm());
    private readonly Lazy<LabelsPage> _labels = new(() => new LabelsPage());
    private readonly Lazy<LabelForm> _labelForm = new(() => new LabelForm());
    private readonly Lazy<LibrariesPage> _libraries = new(() => new LibrariesPage());
    private readonly Lazy<LibraryForm> _libraryForm = new(() => new LibraryForm());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly Stack<(Control Page, string? NavKey, TaskView View, string? Id)> _history = new();
    private readonly Avalonia.Threading.DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _sidebarRefreshPosted;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            Hide();
        };

        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.FoldShortcut = $"{Ui.CommandKey.Name}+B";
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.Navigate += (_, key) => Navigate(key);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Sidebar.AddProjectRequested += (_, _) => ShowProjectForm(null);
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();
        LibraryButton.Click += (_, _) => ShowLibraryMenu();
        Sidebar.Current = TaskSidebar.TodayKey;
        _tasks.Show(TaskView.Today);
        PageHost.Content = _tasks;

        _sizeTimer.Tick += (_, _) =>
        {
            _sizeTimer.Stop();
            if (WindowState == WindowState.Normal)
            {
                SettingsService.Remember(current => current with { WindowWidth = Width, WindowHeight = Height });
            }
        };
        Resized += (_, _) =>
        {
            _sizeTimer.Stop();
            _sizeTimer.Start();
        };

        WireForms();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        LibraryService.CurrentChanged += OnLibrary;
        LibraryService.Changed += OnLibrary;
        LibraryService.ListChanged += OnLibrary;
        LibraryService.StatusChanged += OnStatus;
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        CloudSyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        SettingsService.Changed += (_, _) => Ui.Post(RefreshCloudStatus);
        Closed += (_, _) =>
        {
            LibraryService.CurrentChanged -= OnLibrary;
            LibraryService.Changed -= OnLibrary;
            LibraryService.ListChanged -= OnLibrary;
            LibraryService.StatusChanged -= OnStatus;
        };
        ApplySidebar();
        RefreshSidebar();
        RefreshStatus();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    internal TaskSidebar Menu => Sidebar;

    public TextBlock CloudText { get; private set; } = null!;

    public TextBlock LibraryStateText { get; private set; } = null!;

    public string LibraryTitle => LibraryText.Text ?? "";

    public TaskViewPage TasksPage => _tasks;

    public TaskForm TaskForm => _taskForm.Value;

    public FiltersPage FiltersPage => _filters.Value;

    public CompletedPage CompletedPage => _completed.Value;

    public ProjectsPage ProjectsPage => _projects.Value;

    public ProjectForm ProjectForm => _projectForm.Value;

    public LabelsPage LabelsPage => _labels.Value;

    public LabelForm LabelForm => _labelForm.Value;

    public LibrariesPage LibrariesPage => _libraries.Value;

    public LibraryForm LibraryForm => _libraryForm.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    private Ellipse LibraryStateDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Opens another list (the title bar, the tray, the lists, the form of a new one); true when it changed.</summary>
    public async Task<bool> OpenLibraryAsync(Guid id)
    {
        var changes = LibraryService.Current is not { } open || open != LibraryService.Find(id);
        await LibraryService.OpenAsync(id);
        if (changes)
        {
            // a form or a project of the list before has nothing to say about this one
            _history.Clear();
            if (PageHost.Content is Pages.TaskForm or Pages.ProjectForm or Pages.LabelForm || PageHost.Content is TaskViewPage { View: TaskView.Project or TaskView.Label })
            {
                ShowToday();
            }
        }

        return changes;
    }

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------------- sections

    public void ShowInbox() => ShowTasks(TaskSidebar.InboxKey, TaskView.Inbox);

    public void ShowToday() => ShowTasks(TaskSidebar.TodayKey, TaskView.Today);

    public void ShowUpcoming() => ShowTasks(TaskSidebar.UpcomingKey, TaskView.Upcoming);

    public void ShowProject(string id) => ShowTasks(TaskSidebar.ProjectKey(id), TaskView.Project, id);

    public void ShowLabel(string id) => ShowTasks(TaskSidebar.FiltersKey, TaskView.Label, id);

    public void ShowFilters() => ShowSection(TaskSidebar.FiltersKey, _filters.Value);

    public void ShowCompleted() => ShowSection(TaskSidebar.CompletedKey, _completed.Value);

    public void ShowProjects() => ShowSection(TaskSidebar.ProjectsKey, _projects.Value);

    public void ShowLabels() => ShowSection(TaskSidebar.FiltersKey, _labels.Value);

    public void ShowLibraries() => ShowSection(TaskSidebar.LibrariesKey, _libraries.Value);

    public void ShowSettings(string? tab = null)
    {
        ShowSection(TaskSidebar.SettingsKey, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowSection(null, _about.Value);

    private void ShowTasks(string key, TaskView view, string? id = null)
    {
        ShowSection(key, _tasks);
        _tasks.Show(view, id);
    }

    // ---------------------------------------------------------------------------------------------------------------- pages on top

    /// <summary>A task (null: a new one where the page stands).</summary>
    public void ShowTaskForm(string? id, QuickAddDefaults? defaults = null)
    {
        _taskForm.Value.Load(id, defaults ?? (id is null ? _tasks.QuickAdd.Defaults : null));
        Push(_taskForm.Value);
    }

    public void ShowProjectForm(string? id)
    {
        _projectForm.Value.Load(id);
        Push(_projectForm.Value);
    }

    public void ShowLabelForm(string? id)
    {
        _labelForm.Value.Load(id);
        Push(_labelForm.Value);
    }

    public void ShowLibraryForm(Guid? id)
    {
        _libraryForm.Value.Load(id);
        Push(_libraryForm.Value);
    }

    /// <summary>Back to the page a form was opened from (Heute when there is none).</summary>
    public void GoBack()
    {
        if (_history.Count == 0)
        {
            ShowToday();
            return;
        }

        var (page, key, view, id) = _history.Pop();
        Sidebar.Current = key;
        PageHost.Content = page;
        switch (page)
        {
            case TaskViewPage tasks:
                tasks.Show(view, id);
                break;
            case FiltersPage filters:
                filters.Refresh();
                break;
            case CompletedPage completed:
                completed.Refresh();
                break;
            case ProjectsPage projects:
                projects.Refresh();
                break;
            case LabelsPage labels:
                labels.Refresh();
                break;
            case LibrariesPage libraries:
                libraries.Refresh();
                break;
        }
    }

    private void Navigate(string key)
    {
        switch (key)
        {
            case TaskSidebar.InboxKey:
                ShowInbox();
                break;
            case TaskSidebar.TodayKey:
                ShowToday();
                break;
            case TaskSidebar.UpcomingKey:
                ShowUpcoming();
                break;
            case TaskSidebar.FiltersKey:
                ShowFilters();
                break;
            case TaskSidebar.CompletedKey:
                ShowCompleted();
                break;
            case TaskSidebar.ProjectsKey:
                ShowProjects();
                break;
            case TaskSidebar.LibrariesKey:
                ShowLibraries();
                break;
            case TaskSidebar.SettingsKey:
                ShowSettings();
                break;
            default:
                if (TaskSidebar.ProjectIdOf(key) is { } project)
                {
                    ShowProject(project);
                }
                else
                {
                    ShowToday();
                }

                break;
        }
    }

    private void ShowSection(string? key, Control page)
    {
        _history.Clear();
        Sidebar.Current = key;
        PageHost.Content = page;
    }

    private void Push(Control page)
    {
        if (PageHost.Content is Control current && current != page)
        {
            _history.Push((current, Sidebar.Current, _tasks.View, _tasks.Id));
        }

        PageHost.Content = page;
    }

    /// <summary>What a form does when it is done: back to where it came from, with a message there.</summary>
    private void WireForms()
    {
        _taskForm.Value.Closed = task =>
        {
            GoBack();
            ShowInfo(task is null
                ? T("Die Aufgabe liegt im Papierkorb der Liste.", "The task is in the list’s trash.")
                : task.IsCompleted ? F("„{0}“ ist erledigt.", "“{0}” is completed.", task.Content) : F("„{0}“ ist gespeichert.", "“{0}” is saved.", task.Content), InfoSeverity.Success);
        };
        _projectForm.Value.Closed = project =>
        {
            if (project is null)
            {
                ShowProjects();
                ShowInfo(T("Das Projekt liegt mit seinen Aufgaben im Papierkorb der Liste.", "The project and its tasks are in the list’s trash."), InfoSeverity.Success);
                return;
            }

            GoBack();
            if (PageHost.Content is ProjectsPage projects)
            {
                projects.Choose(project.Id);
            }

            ShowInfo(F("„{0}“ ist gespeichert.", "“{0}” is saved.", ProjectService.NameOf(project)), InfoSeverity.Success);
        };
        _labelForm.Value.Closed = label =>
        {
            GoBack();
            if (label is not null && PageHost.Content is LabelsPage labels)
            {
                labels.Choose(label.Id);
            }

            ShowInfo(label is null ? T("Das Label ist gelöscht.", "The label is deleted.") : F("„{0}“ ist gespeichert.", "“{0}” is saved.", label.Name), InfoSeverity.Success);
        };
        _libraryForm.Value.Closed = library =>
        {
            GoBack();
            if (PageHost.Content is LibrariesPage libraries)
            {
                libraries.ShowMessage(library is null
                    ? T("Die Liste ist entfernt – ihre Dateien sind unberührt.", "The list is removed – its files are untouched.")
                    : F("„{0}“ ist gespeichert.", "“{0}” is saved.", library.Name), InfoSeverity.Success);
            }
        };
    }

    /// <summary>
    /// A short message about what the person just did on the page shown (its message bar) – never as a notification of the desktop, which is only for what the
    /// person did not cause (TRAY-04).
    /// </summary>
    internal void ShowInfo(string message, InfoSeverity severity)
    {
        switch (PageHost.Content)
        {
            case SettingsPage settings:
                settings.ShowMessage(message, severity);
                break;
            case AboutPage about:
                about.ShowMessage(message, severity);
                break;
            case Control page when page.GetLogicalDescendants().OfType<PageFrame>().FirstOrDefault() is { } frame:
                frame.Message.Show(message, severity);
                break;
            default:
                Log.Warning($"Window: no place for a message on {PageHost.Content?.GetType().Name ?? "no page"}");
                break;
        }
    }

    /// <summary>The person closes the window. Not so when MatDo ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: MatDo keeps running in the tray / menu bar.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var typing = FocusManager?.GetFocusedElement() is TextBox;
        switch (e.Key)
        {
            case Key.D1 when withCommand:
                e.Handled = true;
                ShowInbox();
                break;
            case Key.D2 when withCommand:
                e.Handled = true;
                ShowToday();
                break;
            case Key.D3 when withCommand:
                e.Handled = true;
                ShowUpcoming();
                break;
            case Key.D4 when withCommand:
                e.Handled = true;
                ShowFilters();
                break;
            case Key.D5 when withCommand:
                e.Handled = true;
                ShowCompleted();
                break;
            case Key.N when withCommand && LibraryService.CanWrite:
            case Key.Q when !withCommand && e.KeyModifiers == KeyModifiers.None && !typing && LibraryService.CanWrite:
                e.Handled = true;
                FocusQuickAdd();
                break;
            case Key.OemComma when withCommand:
                e.Handled = true;
                ShowSettings();
                break;
            case Key.B when withCommand:
                e.Handled = true;
                ToggleSidebar();
                break;
            case Key.F5:
                e.Handled = true;
                _ = RescanAsync();
                break;
            case Key.Escape when OwnedWindows.Count == 0 && _history.Count > 0:
                e.Handled = true;
                GoBack();
                break;
        }
    }

    /// <summary>The quick add of the page shown (a page without one: Heute's).</summary>
    public void FocusQuickAdd()
    {
        if (PageHost.Content is not TaskViewPage)
        {
            ShowToday();
        }

        _tasks.QuickAdd.FocusBox();
    }

    private static async Task RescanAsync()
    {
        try
        {
            if (LibraryService.Current is not null)
            {
                await LibraryService.ScanAsync();
            }
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Rescan: {exception.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- list and state

    private void OnLibrary(object? sender, EventArgs e)
    {
        if (_sidebarRefreshPosted)
        {
            return;
        }

        _sidebarRefreshPosted = true;
        Ui.Post(() =>
        {
            _sidebarRefreshPosted = false;
            RefreshSidebar();
            RefreshStatus();
        });
    }

    private void OnStatus(object? sender, LibraryStatus status) => Ui.Post(RefreshStatus);

    private void RefreshSidebar()
    {
        var inbox = ProjectService.Inbox();
        var projects = ProjectService.List().Select(project => new ProjectEntry(project.Id, project.Name, project.Color, TaskService.CountOpen(project.Id), project.IsFavorite)).ToList();
        Sidebar.Show(inbox is null ? 0 : TaskService.CountOpen(inbox.Id), TaskService.CountToday(), projects);
    }

    /// <summary>The open list in the title bar and at the foot of the menu, with what it does.</summary>
    private void RefreshStatus()
    {
        var library = LibraryService.Current;
        var status = LibraryService.Status;
        LibraryText.Text = library?.Name ?? T("Keine Liste", "No list");
        var (dot, text) = status.State switch
        {
            LibraryState.Ready when LibraryService.ReadOnlyReason is not null => ("Mat.Warning", T("Nur lesen", "Read only")),
            LibraryState.Ready => ("Mat.Success", status.Message),
            LibraryState.Scanning => ("Mat.Accent", status.Message),
            LibraryState.Opening => ("Mat.Accent", T("Öffnet …", "Opening …")),
            LibraryState.Offline => ("Mat.Warning", status.Message),
            _ => ("Mat.TextFaint", T("Keine Liste geöffnet", "No list open")),
        };
        LibraryDot.Use(Shape.FillProperty, dot);
        LibraryStateDot.Use(Shape.FillProperty, dot);
        ToolTip.SetTip(LibraryButton, library is null ? T("Liste anlegen", "Add a list") : $"{library.Name} · {library.Address}\n{text}");
        ScanStatus.IsVisible = status.State is LibraryState.Scanning or LibraryState.Opening;
        ScanText.Text = status.Progress is { Total: > 0 } progress ? $"{status.Message} {Formats.Percent(progress.Fraction)}" : status.Message;
        LibraryStateText.Text = library is null ? T("Keine Liste", "No list") : text;
        AutomationProperties.SetName(LibraryButton, F("Liste {0} – wechseln", "List {0} – switch", LibraryText.Text));
    }

    private void ShowLibraryMenu()
    {
        var menu = new MenuFlyout();
        foreach (var library in LibraryService.List().OrderBy(library => library.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = library.Id;
            var item = new MenuItem
            {
                Header = library.Name,
                Icon = new MatIcon { Icon = LibraryService.Current?.Id == id ? "check" : LibraryForm.IconOf(library.Kind), Size = 16 },
            };
            item.Click += async (_, _) =>
            {
                if (await OpenLibraryAsync(id))
                {
                    ShowToday();
                }
            };
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var manage = new MenuItem { Header = T("Listen verwalten …", "Manage lists …"), Icon = new MatIcon { Icon = "database", Size = 16 } };
        manage.Click += (_, _) => ShowLibraries();
        var add = new MenuItem { Header = T("Neue Liste …", "New list …"), Icon = new MatIcon { Icon = "plus", Size = 16 } };
        add.Click += (_, _) => ShowLibraryForm(null);
        menu.Items.Add(manage);
        menu.Items.Add(add);
        menu.ShowAt(LibraryButton);
    }

    /// <summary>The state of the list and of the cloud at the foot of the menu (above the version).</summary>
    private void AddToMenuFoot()
    {
        LibraryStateDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        LibraryStateText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        var libraryState = FootButton("database", LibraryStateDot, LibraryStateText);
        libraryState.Click += (_, _) => ShowLibraries();
        AutomationProperties.SetName(libraryState, T("Zustand der Liste", "State of the list"));

        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = FootButton("cloud", CloudDot, CloudText);
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 2, Margin = new Thickness(0, 10, 0, 8), Children = { libraryState, CloudStatus } };
    }

    private static Button FootButton(string icon, Ellipse dot, TextBlock text) => new Button
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Padding = new Thickness(8, 0),
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            Children = { new Panel { Children = { new MatIcon { Icon = icon, Size = 18 }, dot } }, text },
        },
    }.Themed("MatButton.Ghost");

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = LibraryStateText.IsVisible = !folded;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudSyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Abgeglichen · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Gleiche ab …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("Cloud nicht erreichbar", "Cloud unreachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("Cloud verbunden", "Cloud connected"), "Mat.Success") : (T("Mit MatCloud verbinden", "Connect to MatCloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1:T})", "{0} (last {1:T})", status.Message, last.ToLocalTime()) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}
