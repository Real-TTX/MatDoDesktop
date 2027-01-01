using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using MatDo.Controls;
using MatDo.Core.Business;
using MatDo.Core.Models;

namespace MatDo.Pages;

/// <summary>
/// Filter &amp; Labels: the search over every task (words of the title and description) with the filters of MatDo's filter dialog – priority, due, project,
/// completed ones too – and the labels as chips to filter by (a label's own page from „Aufgaben zeigen“); „Labels verwalten“ opens the list of labels.
/// Shown as the list, the board (a column per project) or the calendar: a choice of this computer (<see cref="AppSettings.AllTasksView"/>).
/// </summary>
public sealed class FiltersPage : UserControl
{
    private readonly PageFrame _frame = new(T("Filter & Labels", "Filters & labels"), T("Alle Aufgaben der Liste durchsuchen und filtern.", "Search and filter all tasks of the list."));
    private readonly ListToolbar _toolbar = new(T("Aufgaben suchen", "Search tasks"));
    private readonly ComboBox _priority;
    private readonly ComboBox _due;
    private readonly ComboBox _project;
    private readonly CheckBox _completed;
    private readonly WrapPanel _labels = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TaskList _list = new();
    private readonly TaskBoard _board = new();
    private readonly TaskCalendar _calendar = new();
    private readonly ViewSwitch _views = new(T("Ansicht", "View"));
    private readonly Button _manageLabels = Ui.Button("tag", T("Labels verwalten", "Manage labels"));
    private readonly EmptyState _empty = new("search", T("Nichts gefunden", "Nothing found"), T("Keine Aufgabe passt zu Suche und Filter.", "No task matches the search and filters."));
    private string? _label;
    private bool _filling;

    public FiltersPage()
    {
        _priority = _toolbar.AddChoice(T("Priorität", "Priority"), [T("Jede Priorität", "Any priority"), T("Priorität 1", "Priority 1"), T("Priorität 2", "Priority 2"), T("Priorität 3", "Priority 3"), T("Keine Priorität", "No priority")], 160);
        _due = _toolbar.AddChoice(T("Fällig", "Due"), [T("Jedes Datum", "Any date"), T("Überfällig", "Overdue"), T("Bis heute", "Until today"), T("Nächste 7 Tage", "Next 7 days"), T("Ohne Datum", "No date")], 160);
        _project = _toolbar.AddChoice(T("Projekt", "Project"), [T("Alle Projekte", "All projects")], 200);
        _completed = _toolbar.AddSwitch(T("Erledigte zeigen", "Show completed"));
        _toolbar.Changed += (_, _) =>
        {
            if (!_filling)
            {
                Refresh();
            }
        };
        _list.Message = _frame.Message;
        _list.ShowProject = true;
        _list.Empty = _empty;
        _list.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _list.Changed += (_, _) => Refresh();
        _board.Message = _calendar.Message = _frame.Message;
        _board.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _calendar.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _board.Changed += (_, _) => Refresh();
        _calendar.Changed += (_, _) => Refresh();
        _views.Chosen += (_, view) => SetView(view);
        _manageLabels.Click += (_, _) => Ui.MainOf(this)?.ShowLabels();
        _frame.AddHeaderButton(_views);
        _frame.AddHeaderButton(_manageLabels);
        _frame.SetToolbar(new StackPanel { Children = { _toolbar, _labels } });
        _frame.Body = _list;
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal ListToolbar Toolbar => _toolbar;

    internal TaskList List => _list;

    internal ComboBox DueBox => _due;

    internal TaskBoard Board => _board;

    internal TaskCalendar Calendar => _calendar;

    internal ViewSwitch Views => _views;

    internal Control? Body => _frame.Body;

    /// <summary>The list, the board or the calendar (this computer remembers it).</summary>
    internal void SetView(string view)
    {
        SettingsService.Remember(settings => settings with { AllTasksView = view });
        Refresh();
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    /// <summary>Shows the tasks of a label (its chip chosen).</summary>
    public void ShowLabel(string? labelId)
    {
        _label = labelId;
        Refresh();
    }

    public void Refresh()
    {
        _filling = true;
        var projects = ProjectService.Targets();
        var chosenProject = _project.SelectedIndex > 0 && _project.SelectedIndex - 1 < (_project.Tag as IReadOnlyList<string>)?.Count ? ((IReadOnlyList<string>)_project.Tag!)[_project.SelectedIndex - 1] : null;
        _project.ItemsSource = new[] { T("Alle Projekte", "All projects") }.Concat(projects.Select(ProjectService.NameOf)).ToList();
        _project.Tag = projects.Select(project => project.Id).ToList();
        _project.SelectedIndex = chosenProject is null ? 0 : Math.Max(0, projects.ToList().FindIndex(project => project.Id == chosenProject) + 1);
        _filling = false;

        FillLabels();
        var filter = new TaskFilter(
            Text: _toolbar.SearchText,
            Priority: _priority.SelectedIndex is > 0 and var index ? index : null,
            LabelId: _label,
            ProjectId: _project.SelectedIndex > 0 ? ((IReadOnlyList<string>)_project.Tag!)[_project.SelectedIndex - 1] : null,
            Due: (DueFilter)Math.Max(0, _due.SelectedIndex),
            IncludeCompleted: _completed.IsChecked == true);
        var view = ProjectViews.Of(SettingsService.Get().AllTasksView);
        _views.View = view;
        // the board and the calendar are of what is open
        _completed.IsVisible = view == ProjectViews.List;
        var rows = TaskService.Search(filter with { IncludeCompleted = filter.IncludeCompleted && view == ProjectViews.List });
        _frame.Subtitle = rows.Count == 1 ? T("1 Aufgabe", "1 task") : F("{0} Aufgaben", "{0} tasks", rows.Count);
        if (view == ProjectViews.Board && rows.Count > 0)
        {
            _board.ShowProjects(TaskService.BoardOf(filter));
            _frame.Body = _board;
        }
        else if (view == ProjectViews.Calendar)
        {
            _calendar.Show(filter);
            _frame.Body = _calendar;
        }
        else
        {
            _list.Show(rows);
            _frame.Body = _list;
        }
    }

    private void FillLabels()
    {
        _labels.Children.Clear();
        var all = new Controls.ToggleButton { Content = T("Alle Labels", "All labels"), IsChecked = _label is null };
        all.Click += (_, _) => ShowLabel(null);
        _labels.Children.Add(all);
        foreach (var label in LabelService.List())
        {
            var id = label.Id;
            var chip = new Controls.ToggleButton
            {
                Content = TaskCells.DataChip("tag", $"{label.Name} ({TaskService.CountOfLabel(label.Id)})", label.Color),
                IsChecked = _label == id,
            };
            AutomationProperties.SetName(chip, label.Name);
            chip.Click += (_, _) => ShowLabel(_label == id ? null : id);
            _labels.Children.Add(chip);
        }

        if (_label is not null && LabelService.Find(_label) is null)
        {
            _label = null;
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);
}

/// <summary>Erledigt: every check-off of the list (a repeating task once per time), newest first; Öffnen and Zurücknehmen (the newest check-off of a task).</summary>
public sealed class CompletedPage : UserControl
{
    private readonly PageFrame _frame = new(T("Erledigt", "Completed"), T("Was abgehakt wurde – eine Zeile je Mal.", "What was checked off – one row each time."));
    private readonly EntryList<CompletedEntry> _list;
    private readonly Button _open = Ui.Button("edit", T("Öffnen", "Open"));
    private readonly Button _undo = Ui.Button("undo", T("Zurücknehmen", "Undo"));

    public CompletedPage()
    {
        _list = new EntryList<CompletedEntry>(T("Erledigte suchen", "Search completed"), T("Erledigt", "Completed"), () => TaskService.Completed(),
            (entry, search) => EntryList<CompletedEntry>.Has(entry.Task.Content, search) || EntryList<CompletedEntry>.Has(entry.Project?.Name, search),
            entry => entry.Completion.Id);
        _list.Table
            .AddColumn(T("Aufgabe", "Task"), "3*", entry => DataTable<CompletedEntry>.TextCell(entry.Task.Content, isStrong: true))
            .AddColumn(T("Projekt", "Project"), "2*", entry => entry.Project is { } project ? TaskCells.DataChip(null, ProjectService.NameOf(project), project.Color) : DataTable<CompletedEntry>.TextCell(""))
            .AddColumn(T("Erledigt", "Completed"), "150", entry => DataTable<CompletedEntry>.TextCell(Formats.When(entry.Completion.At), "Mat.TextMuted"))
            .AddColumn(T("Von", "By"), "130", entry => DataTable<CompletedEntry>.TextCell(entry.Completion.By, "Mat.TextMuted"))
            .AddColumn(T("Fällig war", "Was due"), "110", entry => DataTable<CompletedEntry>.TextCell(entry.Completion.DueDate?.ToString("d", CultureInfo.CurrentCulture) ?? "", "Mat.TextMuted"))
            .AddColumn(T("Nächster Termin", "Next date"), "130", entry => DataTable<CompletedEntry>.TextCell(entry.Completion.NextDue?.ToString("d", CultureInfo.CurrentCulture) ?? "", "Mat.TextMuted"));
        _list.Table.EmptyText = T("Noch nichts erledigt.", "Nothing completed yet.");
        _list.Table.ItemActivated += (_, entry) => Ui.MainOf(this)?.ShowTaskForm(entry.Task.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry)
            {
                Ui.MainOf(this)?.ShowTaskForm(entry.Task.Id);
            }
        };
        _undo.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry && TaskService.Find(entry.Task.Id) is { } task)
            {
                await PageActions.RunAsync(_frame.Message, () => TaskService.ReopenAsync(task), F("„{0}“ ist wieder offen.", "“{0}” is open again.", task.Content));
                Refresh();
            }
        };
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _undo } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<CompletedEntry> Table => _list.Table;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        _open.IsEnabled = chosen is not null;

        // only the newest check-off of a task can be taken back
        _undo.IsEnabled = chosen is not null && LibraryService.CanWrite && TaskService.Find(chosen.Task.Id) is { } task && task.Completions.FirstOrDefault()?.Id == chosen.Completion.Id;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);
}
