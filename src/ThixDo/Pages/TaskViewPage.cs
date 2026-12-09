using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using ThixDo.Controls;
using ThixDo.Core.Business;
using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;
using ThixDo.Core.Parsing;
using ThixDo.Dialogs;

namespace ThixDo.Pages;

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
/// a label page „Label bearbeiten“.
/// </summary>
public sealed class TaskViewPage : UserControl
{
    private readonly PageFrame _frame = new("Eingang");
    private readonly QuickAddBox _quickAdd = new();
    private readonly TaskList _list = new();
    private readonly Button _addSection = Ui.Button("plus", "Abschnitt");
    private readonly Button _editProject = Ui.Button("edit", "Projekt bearbeiten");
    private readonly Button _editLabel = Ui.Button("edit", "Label bearbeiten");
    private readonly EmptyState _empty = new("check-circle", "Alles erledigt", "Hier ist nichts offen. Schreib oben, was zu tun ist.");
    private readonly Button _newList = Ui.Button("plus", "Neue Liste", "MatButton.Primary");
    private readonly EmptyState _noList;

    public TaskViewPage()
    {
        _noList = new EmptyState("database", "Noch keine Liste", "Lege eine Liste an – einen Ordner, eine Freigabe der NAS, die ThixCloud oder MatDo.", _newList);
        _newList.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(null);
        _quickAdd.Message = _frame.Message;
        _quickAdd.Added += (_, task) =>
        {
            Refresh();
            _frame.Message.Show($"„{task.Content}“ ist hinzugefügt{Where(task)}.", InfoSeverity.Success);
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
        _editLabel.IsVisible = View == TaskView.Label;
        _addSection.IsEnabled = writable;
        _quickAdd.IsEnabled = writable;
        _list.ShowProject = View is TaskView.Today or TaskView.Upcoming or TaskView.Label;
        _list.CanReorder = View is TaskView.Inbox or TaskView.Project && writable;
        switch (View)
        {
            case TaskView.Today:
            {
                var rows = TaskService.Today();
                _frame.TitleText.Text = "Heute";
                _frame.Subtitle = $"{Dates.Long(today)} · {Count(rows.Count)}";
                _quickAdd.Defaults = new QuickAddDefaults(DueDate: today);
                var overdue = rows.Where(row => row.Task.DueDate < today).ToList();
                var groups = new List<TaskGroup>();
                if (overdue.Count > 0)
                {
                    groups.Add(new TaskGroup("Überfällig", null, overdue));
                    groups.Add(new TaskGroup($"Heute · {Dates.Short(today)}", null, [.. rows.Where(row => row.Task.DueDate == today)]));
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
                _frame.TitleText.Text = "Demnächst";
                _frame.Subtitle = $"Die nächsten {TaskService.UpcomingDays} Tage · {Count(groups.Sum(group => group.Rows.Count))}";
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
                _frame.TitleText.Text = project is null ? View == TaskView.Inbox ? "Eingang" : "Projekt" : ProjectService.NameOf(project);
                var detail = project?.TeamName is { } team ? $" · Team {team}" : project?.IsArchived == true ? " · archiviert" : "";
                _frame.Subtitle = Count(groups.Sum(group => group.Rows.Count)) + detail;
                _quickAdd.Defaults = new QuickAddDefaults(ProjectId: project?.Id);
                _list.Show(groups);
                break;
            }
        }

        if (LibraryService.ReadOnlyReason is { } reason && LibraryService.Current is not null && !_frame.Message.IsVisible)
        {
            _frame.Message.Show(reason, InfoSeverity.Warning);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private static string Count(int count) => count == 1 ? "1 Aufgabe" : $"{count.ToString(CultureInfo.InvariantCulture)} Aufgaben";

    private static string Where(TaskItem task)
    {
        var parts = new List<string>();
        if (ProjectService.Find(task.ProjectId) is { } project)
        {
            parts.Add($"in {ProjectService.NameOf(project)}");
        }

        if (task.DueDate is not null)
        {
            parts.Add(TaskFormat.Due(task, AppClock.Today).ToLower(CultureInfo.CurrentCulture) is var due && due.Length > 0 && char.IsDigit(due[0]) ? $"am {due}" : TaskFormat.Due(task, AppClock.Today));
        }

        return parts.Count == 0 ? "" : " – " + string.Join(", ", parts);
    }

    // ---- Sections ----------------------------------------------------------------------------------------------------

    private async Task AddSectionAsync()
    {
        if (ProjectService.Find(Id) is not { } project
            || await AskTextDialog.AskAsync(Ui.WindowOf(this), "Neuer Abschnitt", $"Ein Abschnitt in „{project.Name}“ gruppiert seine Aufgaben.", "Name", "Hinzufügen") is not { } name)
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, () => ProjectService.AddSectionAsync(project, name), $"Abschnitt „{name.Trim()}“ ist angelegt.");
        Refresh();
    }

    private async Task RenameSectionAsync(ProjectSection section)
    {
        if (ProjectService.Find(Id) is not { } project
            || await AskTextDialog.AskAsync(Ui.WindowOf(this), "Abschnitt umbenennen", $"Der Abschnitt „{section.Name}“ heißt künftig:", "Name", "Umbenennen") is not { } name)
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
            || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"Abschnitt „{section.Name}“ löschen?", "Seine Aufgaben bleiben im Projekt, nur ohne Abschnitt.", "Löschen", isDestructive: true))
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, () => ProjectService.DeleteSectionAsync(project, section.Id), $"Abschnitt „{section.Name}“ ist gelöscht.");
        Refresh();
    }
}
