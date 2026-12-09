using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixDo.Controls;
using ThixDo.Core.Business;
using ThixDo.Core.Models;
using ThixDo.Dialogs;

namespace ThixDo.Pages;

/// <summary>The projects of the list: search and „Archivierte zeigen“ above, the table (colour, name, sections, open tasks, team), Neu, Öffnen, Bearbeiten and – apart – Löschen below.</summary>
public sealed class ProjectsPage : UserControl
{
    private readonly PageFrame _frame = new("Projekte", "Die Projekte der Liste mit ihren Abschnitten. Favoriten stehen im Menü oben.");
    private readonly EntryList<TaskProject> _list;
    private readonly Button _new = Ui.Button("plus", "Neues Projekt", "MatButton.Primary");
    private readonly Button _open = Ui.Button("folder-open", "Öffnen");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public ProjectsPage()
    {
        _list = new EntryList<TaskProject>("Projekte suchen", "Projekte", () => ProjectService.All(), (project, search) => EntryList<TaskProject>.Has(ProjectService.NameOf(project), search), project => project.Id);
        var archived = _list.Toolbar.AddSwitch("Archivierte zeigen");
        _list.Arrange = entries => entries.Where(project => archived.IsChecked == true || !project.IsArchived)
            .OrderByDescending(project => project.IsInbox).ThenByDescending(project => project.IsFavorite).ThenBy(project => project.SortOrder).ThenBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.Table
            .AddColumn("Projekt", "3*", Cell)
            .AddColumn("Abschnitte", "2*", project => DataTable<TaskProject>.TextCell(string.Join(", ", project.Sections.OrderBy(section => section.SortOrder).Select(section => section.Name)), "Mat.TextMuted"))
            .AddColumn("Team", "140", project => DataTable<TaskProject>.TextCell(project.TeamName ?? "", "Mat.TextMuted"))
            .AddColumn("Offen", "90", project => DataTable<TaskProject>.TextCell(TaskService.CountOpen(project.Id).ToString(System.Globalization.CultureInfo.InvariantCulture)), alignRight: true);
        _list.Table.EmptyText = "Noch kein Projekt – lege eines an.";
        _list.Table.ItemActivated += (_, project) => Ui.MainOf(this)?.ShowProject(project.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowProjectForm(null);
        _open.Click += (_, _) => Chosen(project => Ui.MainOf(this)?.ShowProject(project.Id));
        _edit.Click += (_, _) => Chosen(project => Ui.MainOf(this)?.ShowProjectForm(project.Id));
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } project && await ProjectForm.ConfirmDeleteAsync(this, project))
            {
                await PageActions.RunAsync(_frame.Message, () => ProjectService.DeleteAsync(project), $"„{project.Name}“ liegt mit seinen Aufgaben im Papierkorb der Liste.");
                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _new, _open, _edit, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<TaskProject> Table => _list.Table;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Choose(string id)
    {
        _list.ChosenKey = id;
        Refresh();
    }

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private void Chosen(Action<TaskProject> action)
    {
        if (_list.Table.SelectedItem is { } project)
        {
            action(project);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        var writable = LibraryService.CanWrite;
        _new.IsEnabled = writable;
        _open.IsEnabled = _edit.IsEnabled = chosen is not null;
        _delete.IsEnabled = chosen is { IsInbox: false } && writable && !AccessPolicy.IsDeleteDisabled;
    }

    private static Control Cell(TaskProject project)
    {
        var dot = TaskCells.Dot(project.Color, 12);
        dot.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = ProjectService.NameOf(project), FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (project.IsFavorite)
        {
            marks.Children.Add(new MatIcon { Icon = "star", Size = 13 }.Use(MatIcon.ForegroundProperty, "Mat.Warning"));
        }

        if (project.IsArchived)
        {
            marks.Children.Add(Ui.Text("archiviert", "MatText.Muted", MatTokens.Type.FsXs));
        }

        return new DockPanel { Children = { Ui.Docked(dot, Dock.Left), Ui.Docked(marks, Dock.Right), name } };
    }
}

/// <summary>A project: name, colour (MatDo's palette), Favorit, Archiviert and its sections (add, rename, move, delete).</summary>
public sealed class ProjectForm : UserControl
{
    private readonly PageFrame _frame = new("Neues Projekt");
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly ColorChoice _color = new();
    private readonly ToggleSwitch _favorite = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _archived = new() { OnContent = "", OffContent = "" };
    private readonly StackPanel _sections = new() { Spacing = 6 };
    private readonly TextBox _newSection = new() { Watermark = "Neuer Abschnitt", Width = 260 };
    private readonly Button _addSection = Ui.Button("plus", "Hinzufügen");
    private readonly MatFormField _sectionsField;
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _openTasks = Ui.Button("list", "Aufgaben zeigen");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private TaskProject _project = new();
    private TaskProject? _original;
    private List<ProjectSection> _sectionList = [];

    public ProjectForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_newSection, "Neuer Abschnitt");
        _addSection.Click += (_, _) => AddSection();
        _newSection.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                AddSection();
            }
        };
        _sectionsField = _fields.Add("Section", "Abschnitte", new StackPanel
        {
            Spacing = 8,
            Children = { _sections, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _newSection, _addSection } } },
        }, "Gruppieren die Aufgaben des Projekts; „/Abschnitt“ in der Schnelleingabe.");
        _frame.Body = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(TaskProject.Name), "Name", _name),
                _fields.Add(nameof(TaskProject.Color), "Farbe", _color),
                FormFields.SwitchRow("Favorit", "Steht im Menü oben.", _favorite),
                FormFields.SwitchRow("Archiviert", "Verschwindet aus dem Menü und der Schnelleingabe; die Aufgaben bleiben.", _archived, isLast: true),
                _sectionsField,
            },
        });
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _openTasks.Click += (_, _) => Ui.MainOf(this)?.ShowProject(_project.Id);
        _delete.Click += async (_, _) =>
        {
            if (await ConfirmDeleteAsync(this, _project) && await PageActions.RunAsync(_frame.Message, () => ProjectService.DeleteAsync(_project)))
            {
                Closed?.Invoke(null);
            }
        };
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete, _openTasks));
        Content = _frame;
    }

    public Action<TaskProject?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal ColorChoice Color => _color;

    internal Button SaveButton => _save;

    internal TextBox NewSectionBox => _newSection;

    internal Button AddSectionButton => _addSection;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, TaskProject project) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{project.Name}“ löschen?",
        $"Das Projekt und seine {TaskService.CountOpen(project.Id)} offenen Aufgaben kommen in den Papierkorb der Liste.", "Löschen", isDestructive: true);

    public void Load(string? id)
    {
        _fields.Clear();
        _frame.Message.Hide();
        _original = id is null ? null : ProjectService.Find(id);
        _project = _original ?? ProjectService.New();
        var isNew = _original is null;
        _frame.TitleText.Text = isNew ? "Neues Projekt" : ProjectService.NameOf(_project);
        _frame.Subtitle = isNew ? "" : $"{TaskService.CountOpen(_project.Id)} offene Aufgaben" + (_project.TeamName is { } team ? $" · Team {team}" : "");
        _name.Text = ProjectService.NameOf(_project);
        _name.IsEnabled = !_project.IsInbox;
        _color.Selected = _project.Color;
        _favorite.IsChecked = _project.IsFavorite;
        _archived.IsChecked = _project.IsArchived;
        _archived.IsEnabled = !_project.IsInbox;
        _sectionList = [.. _project.Sections.OrderBy(section => section.SortOrder)];
        _newSection.Text = "";
        FillSections();
        var writable = LibraryService.CanWrite;
        _save.IsEnabled = writable;
        _delete.IsVisible = !isNew && !_project.IsInbox;
        _delete.IsEnabled = writable && !AccessPolicy.IsDeleteDisabled;
        _openTasks.IsVisible = !isNew;
    }

    private void FillSections()
    {
        _sections.Children.Clear();
        for (var index = 0; index < _sectionList.Count; index++)
        {
            var position = index;
            var section = _sectionList[index];
            var name = new TextBox { Text = section.Name, Width = 260 };
            AutomationProperties.SetName(name, $"Abschnitt {index + 1}");
            name.TextChanged += (_, _) => _sectionList[position] = _sectionList[position] with { Name = name.Text ?? "" };
            var up = IconButton("arrow-up", "Nach oben", position > 0, () => Swap(position, position - 1));
            var down = IconButton("arrow-down", "Nach unten", position < _sectionList.Count - 1, () => Swap(position, position + 1));
            var remove = IconButton("trash", "Abschnitt entfernen", true, () =>
            {
                _sectionList.RemoveAt(position);
                FillSections();
            });
            _sections.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { name, up, down, remove } });
        }

        if (_sectionList.Count == 0)
        {
            _sections.Children.Add(Ui.Text("Noch kein Abschnitt.", "MatText.Muted"));
        }
    }

    private void Swap(int a, int b)
    {
        (_sectionList[a], _sectionList[b]) = (_sectionList[b], _sectionList[a]);
        FillSections();
    }

    private static Button IconButton(string icon, string name, bool isEnabled, Action action)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 15 }, Padding = new Thickness(6), IsEnabled = isEnabled }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private void AddSection()
    {
        var name = (_newSection.Text ?? "").Trim();
        if (name.Length == 0)
        {
            return;
        }

        _sectionList.Add(new ProjectSection { Id = "", Name = name });
        _newSection.Text = "";
        FillSections();
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        AddSection();
        var sections = _sectionList.Select((section, position) => section with { Id = section.Id.Length > 0 || LibraryService.IsServer ? section.Id : Guid.NewGuid().ToString("D"), SortOrder = position }).ToList();
        if (sections.Any(section => section.Name.Trim().Length == 0))
        {
            _fields.ShowError("Section", "Gib jedem Abschnitt einen Namen.");
            return;
        }

        if (sections.GroupBy(section => section.Name.Trim(), StringComparer.CurrentCultureIgnoreCase).Any(group => group.Count() > 1))
        {
            _fields.ShowError("Section", "Zwei Abschnitte heißen gleich.");
            return;
        }

        var changed = _project with
        {
            Name = _project.IsInbox ? _project.Name : _name.Text ?? "",
            Color = _color.Selected,
            IsFavorite = _favorite.IsChecked == true,
            IsArchived = _archived.IsChecked == true,
            Sections = [.. sections.Select(section => section with { Name = section.Name.Trim() })],
        };
        TaskProject? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await ProjectService.SaveAsync(changed, _original), fields: _fields) && saved is not null)
        {
            Closed?.Invoke(saved);
        }
    }
}

/// <summary>The labels of the list: search above, the table (colour, name, open tasks), Neu, Aufgaben zeigen, Bearbeiten and – apart – Löschen below.</summary>
public sealed class LabelsPage : UserControl
{
    private readonly PageFrame _frame = new("Labels", "Querbeet über alle Projekte: „@label“ in der Schnelleingabe setzt eines.");
    private readonly EntryList<TaskLabel> _list;
    private readonly Button _new = Ui.Button("plus", "Neues Label", "MatButton.Primary");
    private readonly Button _show = Ui.Button("list", "Aufgaben zeigen");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");

    public LabelsPage()
    {
        _list = new EntryList<TaskLabel>("Labels suchen", "Labels", () => LabelService.List(), (label, search) => EntryList<TaskLabel>.Has(label.Name, search), label => label.Id);
        _list.Table
            .AddColumn("Label", "3*", label => TaskCells.DataChip("tag", label.Name, label.Color).Also(chip => ((TextBlock)chip.Children[1]).FontSize = MatTokens.Type.FsSm))
            .AddColumn("Favorit", "90", label => DataTable<TaskLabel>.TextCell(label.IsFavorite ? "ja" : "", "Mat.TextMuted"))
            .AddColumn("Offen", "90", label => DataTable<TaskLabel>.TextCell(TaskService.CountOfLabel(label.Id).ToString(System.Globalization.CultureInfo.InvariantCulture)), alignRight: true);
        _list.Table.EmptyText = "Noch kein Label – lege eines an oder schreib @label in die Schnelleingabe.";
        _list.Table.ItemActivated += (_, label) => Ui.MainOf(this)?.ShowLabel(label.Id);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowLabelForm(null);
        _show.Click += (_, _) => Chosen(label => Ui.MainOf(this)?.ShowLabel(label.Id));
        _edit.Click += (_, _) => Chosen(label => Ui.MainOf(this)?.ShowLabelForm(label.Id));
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } label && await LabelForm.ConfirmDeleteAsync(this, label))
            {
                await PageActions.RunAsync(_frame.Message, () => LabelService.DeleteAsync(label), $"„{label.Name}“ ist gelöscht.");
                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _new, _show, _edit, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<TaskLabel> Table => _list.Table;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Choose(string id)
    {
        _list.ChosenKey = id;
        Refresh();
    }

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private void Chosen(Action<TaskLabel> action)
    {
        if (_list.Table.SelectedItem is { } label)
        {
            action(label);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem is not null;
        var writable = LibraryService.CanWrite;
        _new.IsEnabled = writable;
        _show.IsEnabled = _edit.IsEnabled = chosen;
        _delete.IsEnabled = chosen && writable && !AccessPolicy.IsDeleteDisabled;
    }
}

/// <summary>A label: name, colour, Favorit.</summary>
public sealed class LabelForm : UserControl
{
    private readonly PageFrame _frame = new("Neues Label");
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly ColorChoice _color = new();
    private readonly ToggleSwitch _favorite = new() { OnContent = "", OffContent = "" };
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private TaskLabel _label = new();
    private TaskLabel? _original;

    public LabelForm()
    {
        AutomationProperties.SetName(_name, "Name");
        _frame.Body = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(TaskLabel.Name), "Name", _name, "Ein Wort, z. B. „telefon“ – in der Schnelleingabe „@telefon“."),
                _fields.Add(nameof(TaskLabel.Color), "Farbe", _color),
                FormFields.SwitchRow("Favorit", "Steht in der Liste der Labels oben.", _favorite, isLast: true),
            },
        });
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (await ConfirmDeleteAsync(this, _label) && await PageActions.RunAsync(_frame.Message, () => LabelService.DeleteAsync(_label)))
            {
                Closed?.Invoke(null);
            }
        };
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    public Action<TaskLabel?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal Button SaveButton => _save;

    internal static Task<bool> ConfirmDeleteAsync(Control owner, TaskLabel label) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{label.Name}“ löschen?",
        $"Das Label verschwindet von seinen {TaskService.CountOfLabel(label.Id)} offenen Aufgaben; die Aufgaben bleiben.", "Löschen", isDestructive: true);

    public void Load(string? id)
    {
        _fields.Clear();
        _frame.Message.Hide();
        _original = id is null ? null : LabelService.Find(id);
        _label = _original ?? LabelService.New();
        _frame.TitleText.Text = _original is null ? "Neues Label" : "@" + _label.Name;
        _name.Text = _label.Name;
        _color.Selected = _label.Color;
        _favorite.IsChecked = _label.IsFavorite;
        _save.IsEnabled = LibraryService.CanWrite;
        _delete.IsVisible = _original is not null;
        _delete.IsEnabled = LibraryService.CanWrite && !AccessPolicy.IsDeleteDisabled;
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        var changed = _label with { Name = _name.Text ?? "", Color = _color.Selected, IsFavorite = _favorite.IsChecked == true };
        TaskLabel? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await LabelService.SaveAsync(changed, _original), fields: _fields) && saved is not null)
        {
            Closed?.Invoke(saved);
        }
    }
}

/// <summary>A small helper to change a control while it is made.</summary>
internal static class ControlExtensions
{
    public static T Also<T>(this T value, Action<T> change)
    {
        change(value);
        return value;
    }
}
