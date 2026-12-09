using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixDo.Controls;
using ThixDo.Core.Business;
using ThixDo.Core.Models;

namespace ThixDo.Pages;

/// <summary>
/// Filter &amp; Labels: the search over every task (words of the title and description) with the filters of MatDo's filter dialog – priority, due, project,
/// completed ones too – and the labels as chips to filter by (a label's own page from „Aufgaben zeigen“); „Labels verwalten“ opens the list of labels.
/// </summary>
public sealed class FiltersPage : UserControl
{
    private readonly PageFrame _frame = new("Filter & Labels", "Alle Aufgaben der Liste durchsuchen und filtern.");
    private readonly ListToolbar _toolbar = new("Aufgaben suchen");
    private readonly ComboBox _priority;
    private readonly ComboBox _due;
    private readonly ComboBox _project;
    private readonly CheckBox _completed;
    private readonly WrapPanel _labels = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TaskList _list = new();
    private readonly Button _manageLabels = Ui.Button("tag", "Labels verwalten");
    private readonly EmptyState _empty = new("search", "Nichts gefunden", "Keine Aufgabe passt zu Suche und Filter.");
    private string? _label;
    private bool _filling;

    public FiltersPage()
    {
        _priority = _toolbar.AddChoice("Priorität", ["Jede Priorität", "Priorität 1", "Priorität 2", "Priorität 3", "Keine Priorität"], 160);
        _due = _toolbar.AddChoice("Fällig", ["Jedes Datum", "Überfällig", "Bis heute", "Nächste 7 Tage", "Ohne Datum"], 160);
        _project = _toolbar.AddChoice("Projekt", ["Alle Projekte"], 200);
        _completed = _toolbar.AddSwitch("Erledigte zeigen");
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
        _manageLabels.Click += (_, _) => Ui.MainOf(this)?.ShowLabels();
        _frame.AddHeaderButton(_manageLabels);
        _frame.SetToolbar(new StackPanel { Children = { _toolbar, _labels } });
        _frame.Body = _list;
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal ListToolbar Toolbar => _toolbar;

    internal TaskList List => _list;

    internal ComboBox DueBox => _due;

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
        _project.ItemsSource = new[] { "Alle Projekte" }.Concat(projects.Select(ProjectService.NameOf)).ToList();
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
        var rows = TaskService.Search(filter);
        _frame.Subtitle = rows.Count == 1 ? "1 Aufgabe" : $"{rows.Count.ToString(CultureInfo.InvariantCulture)} Aufgaben";
        _list.Show(rows);
    }

    private void FillLabels()
    {
        _labels.Children.Clear();
        var all = new Controls.ToggleButton { Content = "Alle Labels", IsChecked = _label is null };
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
    private readonly PageFrame _frame = new("Erledigt", "Was abgehakt wurde – eine Zeile je Mal.");
    private readonly EntryList<CompletedEntry> _list;
    private readonly Button _open = Ui.Button("edit", "Öffnen");
    private readonly Button _undo = Ui.Button("undo", "Zurücknehmen");

    public CompletedPage()
    {
        _list = new EntryList<CompletedEntry>("Erledigte suchen", "Erledigt", () => TaskService.Completed(),
            (entry, search) => EntryList<CompletedEntry>.Has(entry.Task.Content, search) || EntryList<CompletedEntry>.Has(entry.Project?.Name, search),
            entry => entry.Completion.Id);
        _list.Table
            .AddColumn("Aufgabe", "3*", entry => DataTable<CompletedEntry>.TextCell(entry.Task.Content, isStrong: true))
            .AddColumn("Projekt", "2*", entry => entry.Project is { } project ? TaskCells.DataChip(null, ProjectService.NameOf(project), project.Color) : DataTable<CompletedEntry>.TextCell(""))
            .AddColumn("Erledigt", "150", entry => DataTable<CompletedEntry>.TextCell(Formats.When(entry.Completion.At), "Mat.TextMuted"))
            .AddColumn("Von", "130", entry => DataTable<CompletedEntry>.TextCell(entry.Completion.By, "Mat.TextMuted"))
            .AddColumn("Fällig war", "110", entry => DataTable<CompletedEntry>.TextCell(entry.Completion.DueDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "", "Mat.TextMuted"))
            .AddColumn("Nächster Termin", "130", entry => DataTable<CompletedEntry>.TextCell(entry.Completion.NextDue?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "", "Mat.TextMuted"));
        _list.Table.EmptyText = "Noch nichts erledigt.";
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
                await PageActions.RunAsync(_frame.Message, () => TaskService.ReopenAsync(task), $"„{task.Content}“ ist wieder offen.");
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
