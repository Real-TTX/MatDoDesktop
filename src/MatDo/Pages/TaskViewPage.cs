using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using MatDo.Controls;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Pages;

/// <summary>The views of tasks: the inbox, today (with the overdue ones), the next 14 days, a project with its sections, a label.</summary>
public enum TaskView
{
    Inbox,
    Today,
    Upcoming,
    Project,
    Label,
}

/// <summary>
/// One page for every view of tasks: the title with what it holds, the quick add at the top (its defaults from the page: the project and its first section,
/// today, the label – MatDo's QuickAddContext), the tasks in their groups. A project page has its sections (add, rename, move, delete) and „Bearbeiten“;
/// a label page „Label bearbeiten“, Heute the switch between the list and the timeline of the day (<see cref="TaskDay"/>).
/// </summary>
public sealed class TaskViewPage : UserControl
{
    private readonly PageFrame _frame = new(T("Eingang", "Inbox"));
    private readonly QuickAddBox _quickAdd = new();
    private readonly TaskList _list = new();
    private readonly Button _addSection = Ui.Button("plus", T("Abschnitt", "Section"));
    private readonly Button _editProject = Ui.Button("edit", T("Projekt bearbeiten", "Edit project"));
    private readonly Button _editLabel = Ui.Button("edit", T("Label bearbeiten", "Edit label"));
    private readonly EmptyState _empty = new("check-circle", T("Alles erledigt", "All done"), T("Hier ist nichts offen. Schreib oben, was zu tun ist.", "Nothing open here. Type above what needs doing."));
    private readonly Button _newList = Ui.Button("plus", T("Neue Liste", "New list"), "MatButton.Primary");
    private readonly EmptyState _noList;
    private readonly TaskBoard _board = new();
    private readonly TaskCalendar _calendar = new();
    private readonly ToggleButton _asList = ViewToggle("list", T("Liste", "List"));
    private readonly ToggleButton _asBoard = ViewToggle("columns", T("Kanban", "Board"));
    private readonly ToggleButton _asCalendar = ViewToggle("calendar", T("Kalender", "Calendar"));
    private readonly StackPanel _viewSwitch;
    private readonly TaskDay _day = new();
    private readonly ToggleButton _todayList = ViewToggle("list", T("Liste", "List"));
    private readonly ToggleButton _todayTimeline = ViewToggle("clock", T("Zeitleiste", "Timeline"));
    private readonly StackPanel _todaySwitch;
    private string? _calendarProject;

    public TaskViewPage()
    {
        _noList = new EmptyState("database", T("Noch keine Liste", "No list yet"), T("Lege eine Liste an – einen Ordner, eine Freigabe der NAS, die MatCloud oder MatDo.", "Create a list – a folder, a share on the NAS, the MatCloud or MatDo."), _newList);
        _newList.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(null);
        _quickAdd.Message = _frame.Message;
        _quickAdd.Added += (_, task) =>
        {
            Refresh();
            _frame.Message.Show(F("„{0}“ ist hinzugefügt{1}.", "“{0}” added{1}.", task.Content, Where(task)), InfoSeverity.Success);
        };
        _list.Message = _frame.Message;
        _list.Empty = _empty;
        _list.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _list.Changed += (_, _) => Refresh();
        _list.Sections = new SectionActions(RenameSectionAsync, MoveSectionAsync, DeleteSectionAsync);
        _addSection.Click += async (_, _) => await AddSectionAsync();
        _editProject.Click += (_, _) =>
        {
            if (Id is { } id)
            {
                Ui.MainOf(this)?.ShowProjectForm(id);
            }
        };
        _editLabel.Click += (_, _) =>
        {
            if (Id is { } id)
            {
                Ui.MainOf(this)?.ShowLabelForm(id);
            }
        };
        _board.Message = _calendar.Message = _day.Message = _frame.Message;
        _day.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _day.Changed += (_, _) => Refresh();
        _todayList.Click += (_, _) => SetTimeline(false);
        _todayTimeline.Click += (_, _) => SetTimeline(true);
        _todaySwitch = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2, IsVisible = false, Children = { _todayList, _todayTimeline } };
        Avalonia.Automation.AutomationProperties.SetName(_todaySwitch, T("Ansicht", "View"));
        _frame.AddHeaderButton(_todaySwitch);
        _board.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _calendar.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _board.Changed += (_, _) => Refresh();
        _calendar.Changed += (_, _) => Refresh();
        _board.Sections = _list.Sections;
        _board.AddColumn += async (_, _) => await AddSectionAsync();
        _asList.Click += async (_, _) => await SetViewAsync(ProjectViews.List);
        _asBoard.Click += async (_, _) => await SetViewAsync(ProjectViews.Board);
        _asCalendar.Click += async (_, _) => await SetViewAsync(ProjectViews.Calendar);
        _viewSwitch = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, 8, 0), Children = { _asList, _asBoard, _asCalendar } };
        Avalonia.Automation.AutomationProperties.SetName(_viewSwitch, T("Ansicht des Projekts", "Project view"));
        _frame.AddHeaderButton(_viewSwitch);
        _frame.AddHeaderButton(_addSection);
        _frame.AddHeaderButton(_editProject);
        _frame.AddHeaderButton(_editLabel);
        _frame.SetToolbar(_quickAdd);
        _frame.Body = _list;
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    public TaskView View { get; private set; } = TaskView.Inbox;

    /// <summary>The project or label of the page.</summary>
    public string? Id { get; private set; }

    internal QuickAddBox QuickAdd => _quickAdd;

    internal TaskList List => _list;

    internal PageFrame Frame => _frame;

    internal TaskBoard Board => _board;

    internal TaskCalendar Calendar => _calendar;

    /// <summary>The timeline of Heute.</summary>
    internal TaskDay Day => _day;

    /// <summary>Heute shows the timeline (the choice of this computer; a list that keeps no length has none).</summary>
    internal bool IsTimeline => View == TaskView.Today && LibraryService.PlansDays && SettingsService.Get().TodayTimeline;

    /// <summary>The view the page shows now (list, board, calendar: the project's).</summary>
    internal string ShownView { get; private set; } = ProjectViews.List;

    internal ToggleButton ViewButton(string view) => view switch { ProjectViews.Board => _asBoard, ProjectViews.Calendar => _asCalendar, _ => _asList };

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Show(TaskView view, string? id = null)
    {
        var changed = View != view || Id != id;
        View = view;
        Id = id;
        if (changed)
        {
            _frame.Message.Hide();
        }

        Refresh();
    }

    public void Refresh()
    {
        var today = AppClock.Today;
        var inbox = ProjectService.Inbox();
        var writable = LibraryService.CanWrite;
        var hasList = LibraryService.Current is not null;
        _frame.ShowTools(hasList);
        _list.Empty = hasList ? _empty : _noList;
        _addSection.IsVisible = _editProject.IsVisible = View == TaskView.Project;
        _viewSwitch.IsVisible = View is TaskView.Project or TaskView.Inbox && hasList;
        _todaySwitch.IsVisible = View == TaskView.Today && LibraryService.PlansDays;
        _todayTimeline.IsChecked = IsTimeline;
        _todayList.IsChecked = !IsTimeline;
        _editLabel.IsVisible = View == TaskView.Label;
        _addSection.IsEnabled = writable;
        _quickAdd.IsEnabled = writable;
        _list.ShowProject = View is TaskView.Today or TaskView.Upcoming or TaskView.Label;
        _list.CanReorder = View is TaskView.Inbox or TaskView.Project && writable;
        _list.CanDrag = writable && hasList;
        switch (View)
        {
            case TaskView.Today:
            {
                var rows = TaskService.Today();
                _frame.TitleText.Text = T("Heute", "Today");
                _frame.Subtitle = $"{Dates.Long(today)} · {Count(rows.Count)}";
                _quickAdd.Defaults = new QuickAddDefaults(DueDate: today);
                if (IsTimeline)
                {
                    _day.Show(today, rows);
                    ShowBody(_day);
                    Warn();
                    return;
                }

                var overdue = rows.Where(row => row.Task.DueDate < today).ToList();
                var groups = new List<TaskGroup>();
                if (overdue.Count > 0)
                {
                    groups.Add(new TaskGroup(T("Überfällig", "Overdue"), null, overdue));
                    groups.Add(new TaskGroup(F("Heute · {0}", "Today · {0}", Dates.Short(today)), null, [.. rows.Where(row => row.Task.DueDate == today)], today));
                }
                else
                {
                    groups.Add(new TaskGroup("", null, rows));
                }

                _list.Show(groups);
                break;
            }

            case TaskView.Upcoming:
            {
                var groups = TaskService.Upcoming();
                _frame.TitleText.Text = T("Demnächst", "Upcoming");
                _frame.Subtitle = F("Die nächsten {0} Tage · {1}", "Next {0} days · {1}", TaskService.UpcomingDays, Count(groups.Sum(group => group.Rows.Count)));
                _quickAdd.Defaults = new QuickAddDefaults(DueDate: today);
                _list.Show(groups);
                break;
            }

            case TaskView.Label:
            {
                var label = LabelService.Find(Id);
                var rows = label is null ? [] : TaskService.OfLabel(label.Id);
                _frame.TitleText.Text = label is null ? "Label" : "@" + label.Name;
                _frame.Subtitle = Count(rows.Count);
                _quickAdd.Defaults = new QuickAddDefaults(LabelId: label?.Id);
                _list.Show(rows);
                break;
            }

            default:
            {
                var project = View == TaskView.Inbox ? inbox : ProjectService.Find(Id);
                var groups = project is null ? [] : TaskService.OfProject(project.Id);
                _frame.TitleText.Text = project is null ? View == TaskView.Inbox ? T("Eingang", "Inbox") : T("Projekt", "Project") : ProjectService.NameOf(project);
                var detail = project?.TeamName is { } team ? $" · Team {team}" : project?.IsArchived == true ? T(" · archiviert", " · archived") : "";
                _frame.Subtitle = Count(groups.Sum(group => group.Rows.Count)) + detail;
                _quickAdd.Defaults = new QuickAddDefaults(ProjectId: project?.Id);
                ShowProject(project, groups);
                return;
            }
        }

        ShowBody(ProjectViews.List);
        Warn();
    }

    /// <summary>A project (or the inbox) in its view: the list, the board or the calendar.</summary>
    private void ShowProject(TaskProject? project, IReadOnlyList<TaskGroup> groups)
    {
        var view = project is null ? ProjectViews.List : ProjectViews.Of(project.View);
        _asList.IsChecked = view == ProjectViews.List;
        _asBoard.IsChecked = view == ProjectViews.Board;
        _asCalendar.IsChecked = view == ProjectViews.Calendar;
        _asList.IsEnabled = _asBoard.IsEnabled = _asCalendar.IsEnabled = project is not null && LibraryService.CanWrite;
        if (view == ProjectViews.Board && project is not null)
        {
            _board.Show(project, TaskService.BoardOf(project.Id));
        }
        else if (view == ProjectViews.Calendar && project is not null)
        {
            if (_calendarProject != project.Id)
            {
                // another project starts at today; the same one keeps the month it shows
                _calendar.Anchor = AppClock.Today;
                _calendarProject = project.Id;
            }

            _calendar.Show(project);
        }
        else
        {
            _list.Show(groups);
        }

        ShowBody(view);
        Warn();
    }

    private void ShowBody(string view)
    {
        ShownView = view;
        ShowBody(view == ProjectViews.Board ? _board : view == ProjectViews.Calendar ? _calendar : _list);
    }

    private void ShowBody(Control body)
    {
        if (!ReferenceEquals(_frame.Body, body))
        {
            _frame.Body = body;
        }
    }

    /// <summary>Heute as the timeline or as the list (this computer remembers it).</summary>
    internal void SetTimeline(bool timeline)
    {
        SettingsService.Remember(settings => settings with { TodayTimeline = timeline });
        Refresh();
    }

    /// <summary>Switches the project's view (saved with the project, so every device shows it).</summary>
    internal async Task SetViewAsync(string view)
    {
        var project = View == TaskView.Inbox ? ProjectService.Inbox() : ProjectService.Find(Id);
        if (project is not null)
        {
            await PageActions.RunAsync(_frame.Message, () => ProjectService.SetViewAsync(project, view));
        }

        Refresh();
    }

    private static ToggleButton ViewToggle(string icon, string text)
    {
        var toggle = new ToggleButton
        {
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { new MatIcon { Icon = icon, Size = 16 }, new TextBlock { Text = text } } },
        };
        Avalonia.Automation.AutomationProperties.SetName(toggle, text);
        return toggle;
    }

    private void Warn()
    {
        if (LibraryService.ReadOnlyReason is { } reason && LibraryService.Current is not null && !_frame.Message.IsVisible)
        {
            _frame.Message.Show(reason, InfoSeverity.Warning);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private static string Count(int count) => count == 1 ? T("1 Aufgabe", "1 task") : F("{0} Aufgaben", "{0} tasks", count);

    private static string Where(TaskItem task)
    {
        var parts = new List<string>();
        if (ProjectService.Find(task.ProjectId) is { } project)
        {
            parts.Add(F("in {0}", "in {0}", ProjectService.NameOf(project)));
        }

        if (task.DueDate is not null)
        {
            parts.Add(TaskFormat.Due(task, AppClock.Today).ToLower(CultureInfo.CurrentCulture) is var due && due.Length > 0 && char.IsDigit(due[0]) ? F("am {0}", "on {0}", due) : TaskFormat.Due(task, AppClock.Today));
        }

        return parts.Count == 0 ? "" : " – " + string.Join(", ", parts);
    }

    // ---- Sections ----------------------------------------------------------------------------------------------------

    private async Task AddSectionAsync()
    {
        if (ProjectService.Find(Id) is not { } project
            || await AskTextDialog.AskAsync(Ui.WindowOf(this), T("Neuer Abschnitt", "New section"), F("Ein Abschnitt in „{0}“ gruppiert seine Aufgaben.", "A section in “{0}” groups its tasks.", project.Name), "Name", T("Hinzufügen", "Add")) is not { } name)
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, () => ProjectService.AddSectionAsync(project, name), F("Abschnitt „{0}“ ist angelegt.", "Section “{0}” is created.", name.Trim()));
        Refresh();
    }

    private async Task RenameSectionAsync(ProjectSection section)
    {
        if (ProjectService.Find(Id) is not { } project
            || await AskTextDialog.AskAsync(Ui.WindowOf(this), T("Abschnitt umbenennen", "Rename section"), F("Der Abschnitt „{0}“ heißt künftig:", "New name for the section “{0}”:", section.Name), "Name", T("Umbenennen", "Rename")) is not { } name)
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, () => ProjectService.RenameSectionAsync(project, section.Id, name));
        Refresh();
    }

    private async Task MoveSectionAsync(ProjectSection section, int step)
    {
        if (ProjectService.Find(Id) is { } project)
        {
            await PageActions.RunAsync(_frame.Message, () => ProjectService.MoveSectionAsync(project, section.Id, step));
            Refresh();
        }
    }

    private async Task DeleteSectionAsync(ProjectSection section)
    {
        if (ProjectService.Find(Id) is not { } project
            || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("Abschnitt „{0}“ löschen?", "Delete section “{0}”?", section.Name), T("Seine Aufgaben bleiben im Projekt, nur ohne Abschnitt.", "Its tasks stay in the project, just without a section."), T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, () => ProjectService.DeleteSectionAsync(project, section.Id), F("Abschnitt „{0}“ ist gelöscht.", "Section “{0}” is deleted.", section.Name));
        Refresh();
    }
}
