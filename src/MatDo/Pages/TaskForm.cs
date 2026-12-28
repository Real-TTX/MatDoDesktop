using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using MatDesktop;
using MatDo.Controls;
using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Pages;

/// <summary>
/// The page of a task in tabs: Aufgabe (title, description, the date panel with time and repetition, deadline, priority, labels, project, section, parent,
/// the assignee of a team project), Unteraufgaben (with their own quick add), Kommentare, Anhänge (the files of the task: open, save, remove, attach by choosing, dropping or pasting), Verlauf (check-offs and the journal of the list). Speichern,
/// Zurück, Erledigen / Wieder öffnen, „In MatDo öffnen“, apart Löschen.
/// </summary>
public sealed class TaskForm : UserControl
{
    private readonly PageFrame _frame = new(T("Neue Aufgabe", "New task"));
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _taskTab = new() { Header = T("Aufgabe", "Task") };
    private readonly TabItem _childrenTab = new() { Header = T("Unteraufgaben", "Sub-tasks") };
    private readonly TabItem _commentsTab = new() { Header = T("Kommentare", "Comments") };
    private readonly TabItem _attachmentsTab = new() { Header = T("Anhänge", "Attachments") };
    private readonly TabItem _historyTab = new() { Header = T("Verlauf", "History") };
    private readonly AttachmentPanel _attachments = new();
    private readonly TextBox _content = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 };
    private readonly DuePanel _due = new();
    private readonly CalendarDatePicker _deadline = new() { Watermark = T("Keine Frist", "No deadline"), SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern, MinWidth = 160 };
    private readonly ComboBox _priority = new() { MinWidth = 200 };
    private readonly WrapPanel _labels = new() { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 4 };
    private readonly ComboBox _project = new() { MinWidth = 260 };
    private readonly ComboBox _section = new() { MinWidth = 260 };
    private readonly ComboBox _parent = new() { MinWidth = 260 };
    private readonly ComboBox _assignee = new() { MinWidth = 260 };
    private readonly MatFormField _assigneeField;
    private readonly TaskList _children = new();
    private readonly QuickAddBox _addChild = new();
    private readonly StackPanel _comments = new() { Spacing = 10 };
    private readonly TextBox _comment = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, Watermark = T("Kommentar schreiben …", "Write a comment …") };
    private readonly Button _addComment = Ui.Button("comment", T("Kommentar hinzufügen", "Add comment"));
    private readonly StackPanel _history = new() { Spacing = 6 };
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _complete = Ui.Button("check", T("Erledigen", "Complete"));
    private readonly Button _openInMatDo = Ui.Button("external", T("In MatDo öffnen", "Open in MatDo"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private TaskItem _task = new();
    private TaskItem? _original;
    private bool _loading;

    public TaskForm()
    {
        foreach (var (control, name) in new (Control, string)[] { (_content, T("Titel", "Title")), (_description, T("Beschreibung", "Description")), (_deadline, T("Frist", "Deadline")), (_priority, T("Priorität", "Priority")),
                     (_project, T("Projekt", "Project")), (_section, T("Abschnitt", "Section")), (_parent, T("Übergeordnete Aufgabe", "Parent task")), (_assignee, T("Zuständig", "Assignee")), (_comment, T("Kommentar", "Comment")) })
        {
            AutomationProperties.SetName(control, name);
        }

        _priority.ItemsSource = Enumerable.Range(1, 4).Select(level => new ComboBoxItem { Content = TaskFormat.Priority(level), Tag = level }).ToList();
        _project.SelectionChanged += (_, _) =>
        {
            if (!_loading)
            {
                FillSections(null);
                FillParents(null);
                _ = FillAssigneesAsync(null);
            }
        };
        var clearDeadline = Ui.Button("x", T("Keine Frist", "No deadline"));
        clearDeadline.Click += (_, _) => _deadline.SelectedDate = null;
        _assigneeField = _fields.Add(nameof(TaskItem.AssigneeId), T("Zuständig", "Assignee"), _assignee, T("Nur in Team-Projekten von MatDo.", "Only in MatDo team projects."), _taskTab);
        _taskTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(TaskItem.Content), T("Titel", "Title"), _content, tab: _taskTab),
                _fields.Add(nameof(TaskItem.Description), T("Beschreibung", "Description"), _description, tab: _taskTab),
                _fields.Add(nameof(TaskItem.DueDate), T("Datum", "Date"), _due, tab: _taskTab),
                FormFields.Pair(
                    _fields.Add(nameof(TaskItem.DeadlineDate), T("Frist", "Deadline"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _deadline, clearDeadline } }, tab: _taskTab),
                    _fields.Add(nameof(TaskItem.Priority), T("Priorität", "Priority"), _priority, tab: _taskTab)),
                _fields.Add(nameof(TaskItem.Labels), "Labels", _labels, tab: _taskTab),
                FormFields.Pair(_fields.Add(nameof(TaskItem.ProjectId), T("Projekt", "Project"), _project, tab: _taskTab), _fields.Add(nameof(TaskItem.SectionId), T("Abschnitt", "Section"), _section, tab: _taskTab)),
                FormFields.Pair(_fields.Add(nameof(TaskItem.ParentId), T("Unteraufgabe von", "Sub-task of"), _parent, tab: _taskTab), _assigneeField),
            },
        }, 820);
        _fields.Register("DueTime", _fields.Find(nameof(TaskItem.DueDate))!, _taskTab);
        _fields.Register(nameof(TaskItem.Recurrence), _fields.Find(nameof(TaskItem.DueDate))!, _taskTab);

        _children.Message = _frame.Message;
        _children.Opened += (_, task) => Ui.MainOf(this)?.ShowTaskForm(task.Id);
        _children.Changed += (_, _) => FillChildren();
        _addChild.Message = _frame.Message;
        _addChild.Box.Watermark = T("Unteraufgabe hinzufügen …", "Add sub-task …");
        _addChild.Added += (_, _) => FillChildren();
        _childrenTab.Content = new DockPanel { Children = { Ui.Docked(_addChild, Dock.Top), _children } };
        _children.Margin = new Thickness(0, 12, 0, 0);

        _addComment.Click += async (_, _) => await AddCommentAsync();
        _commentsTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 12,
            Children = { _comments, _fields.Add("Comment", T("Neuer Kommentar", "New comment"), _comment, tab: _commentsTab), _addComment },
        });
        _attachments.Message = _frame.Message;
        _attachments.CountChanged += (_, count) => _attachmentsTab.Header = count == 0 ? T("Anhänge", "Attachments") : F("Anhänge ({0})", "Attachments ({0})", count);
        _attachmentsTab.Content = PageFrame.FormBody(_attachments);
        _historyTab.Content = PageFrame.FormBody(_history);

        _tabs.Items.Add(_taskTab);
        _tabs.Items.Add(_childrenTab);
        _tabs.Items.Add(_commentsTab);
        _tabs.Items.Add(_attachmentsTab);
        _tabs.Items.Add(_historyTab);
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _complete.Click += async (_, _) => await ToggleAsync();
        _openInMatDo.Click += (_, _) =>
        {
            if (LibraryService.WebUrlOf(_task) is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _delete.Click += async (_, _) => await DeleteAsync();
        _frame.Body = _tabs;
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete, _complete, _openInMatDo));
        Content = _frame;

        // files dropped anywhere on the page, or pasted outside a text field, attach to the task (docs/ATTACHMENTS.md)
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        KeyDown += OnKeyDown;
        Ui.WhileShown(this, () => LibraryService.Changed += OnLibraryChanged, () => LibraryService.Changed -= OnLibraryChanged, () => { });
    }

    private void OnLibraryChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        // an attachment added or removed (here or by another computer): the tab and the history show it
        if (_task.Id.Length > 0)
        {
            _ = _attachments.RefreshAsync();
            FillHistory();
        }
    });

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var files = AttachmentPanel.FilesOf(e.DataTransfer).Count > 0;
        e.DragEffects = files && _attachments.CanAttach ? DragDropEffects.Copy : DragDropEffects.None;
        if (files && _task.Id.Length > 0)
        {
            _tabs.SelectedItem = _attachmentsTab;
        }

        e.Handled = files;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = AttachmentPanel.FilesOf(e.DataTransfer);
        if (files.Count == 0)
        {
            return;
        }

        e.Handled = true;
        await DropFilesAsync(files);
    }

    /// <summary>What a drop of files does: attaches them to the task (a new task: first save it – the page says so).</summary>
    internal async Task DropFilesAsync(IReadOnlyList<string> files)
    {
        if (_task.Id.Length > 0)
        {
            _tabs.SelectedItem = _attachmentsTab;
        }

        await _attachments.AddFilesAsync(files);
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.V || e.KeyModifiers != Ui.CommandKey.Modifier || e.Source is TextBox || _task.Id.Length == 0)
        {
            return;
        }

        e.Handled = true;
        _tabs.SelectedItem = _attachmentsTab;
        await _attachments.PasteAsync();
    }

    /// <summary>The form is done: the task as saved, or null when it was deleted.</summary>
    public Action<TaskItem?>? Closed { get; set; }

    internal TextBox ContentBox => _content;

    internal TextBox DescriptionBox => _description;

    internal DuePanel Due => _due;

    internal ComboBox PriorityBox => _priority;

    internal ComboBox ProjectBox => _project;

    internal Button SaveButton => _save;

    internal Button CompleteButton => _complete;

    internal Button DeleteButton => _delete;

    internal Button OpenInMatDoButton => _openInMatDo;

    internal TabControl Tabs => _tabs;

    internal AttachmentPanel Attachments => _attachments;

    internal TabItem AttachmentsTab => _attachmentsTab;

    internal TextBox CommentBox => _comment;

    internal Button AddCommentButton => _addComment;

    internal TaskItem Current => _task;

    /// <summary>A task of the list, or a new one where the page stood (<paramref name="defaults"/>).</summary>
    public void Load(string? id, QuickAddDefaults? defaults = null)
    {
        _loading = true;
        _fields.Clear();
        _frame.Message.Hide();
        _original = id is null ? null : TaskService.Find(id);
        _task = _original ?? TaskService.New(defaults);
        var isNew = _original is null;
        _frame.TitleText.Text = isNew ? T("Neue Aufgabe", "New task") : _task.Content;
        _frame.Subtitle = isNew ? "" : Subtitle(_task);
        _content.Text = _task.Content;
        _description.Text = _task.Description ?? "";
        _due.Load(_task.DueDate, _task.DueTime, _task.Recurrence, _task.DurationMinutes, _task.Time == _task.DueTime ? null : _task.Time);
        _deadline.SelectedDate = _task.DeadlineDate?.ToDateTime(TimeOnly.MinValue);
        _priority.SelectedIndex = Math.Clamp(_task.Priority, 1, 4) - 1;
        _labels.Children.Clear();
        foreach (var label in LabelService.List())
        {
            var box = new CheckBox { Content = TaskCells.DataChip("tag", label.Name, label.Color), Tag = label.Id, IsChecked = _task.Labels.Contains(label.Id) };
            AutomationProperties.SetName(box, label.Name);
            _labels.Children.Add(box);
        }

        if (_labels.Children.Count == 0)
        {
            _labels.Children.Add(Ui.Text(T("Noch kein Label – lege eines unter Filter & Labels an, oder schreib @label in die Schnelleingabe.", "No label yet – create one under Filters & labels, or type @label in quick add."), "MatText.Muted"));
        }

        var projects = ProjectService.Targets().Concat(ProjectService.List(archived: true)).ToList();
        _project.ItemsSource = projects.Select(project => new ComboBoxItem { Content = TaskCells.DataChip(null, ProjectService.NameOf(project), project.Color), Tag = project.Id }).ToList();
        _project.SelectedItem = ((IEnumerable<ComboBoxItem>)_project.ItemsSource).FirstOrDefault(item => (string)item.Tag! == _task.ProjectId);
        FillSections(_task.SectionId);
        FillParents(_task.ParentId);
        _ = FillAssigneesAsync(_task.AssigneeId);
        _loading = false;

        _childrenTab.IsVisible = _commentsTab.IsVisible = _attachmentsTab.IsVisible = _historyTab.IsVisible = !isNew;
        if (!isNew)
        {
            FillChildren();
            FillComments();
            FillHistory();
        }

        _ = _attachments.LoadAsync(_task);

        var writable = LibraryService.CanWrite && _task.FormatVersion is null or <= LibraryLayout.FormatVersion;
        _save.IsEnabled = _complete.IsEnabled = _addComment.IsEnabled = writable;
        _delete.IsEnabled = writable && !AccessPolicy.IsDeleteDisabled;
        _delete.IsVisible = _complete.IsVisible = !isNew;
        SetCompleteLabel();
        _openInMatDo.IsVisible = LibraryService.WebUrlOf(_task) is not null;
        _addChild.Defaults = new QuickAddDefaults(ParentId: _task.Id.Length > 0 ? _task.Id : null);
        _tabs.SelectedIndex = 0;
        if (!writable && LibraryService.ReadOnlyReason is { } reason)
        {
            _frame.Message.Show(reason, InfoSeverity.Warning);
        }
        else if (_task.FormatVersion > LibraryLayout.FormatVersion)
        {
            _frame.Message.Show(T("Diese Aufgabe stammt von einer neueren MatDo-Version und wird nur gelesen.", "This task comes from a newer MatDo version and is read only."), InfoSeverity.Warning);
        }
    }

    private static string Subtitle(TaskItem task)
    {
        var parts = new List<string>();
        if (ProjectService.Find(task.ProjectId) is { } project)
        {
            parts.Add(ProjectService.NameOf(project));
        }

        if (task.IsCompleted && task.CompletedAt is { } done)
        {
            parts.Add(F("erledigt {0}", "completed {0}", Formats.When(done)));
        }
        else if (task.DueDate is not null)
        {
            parts.Add(TaskFormat.Due(task, AppClock.Today));
        }

        parts.Add(F("angelegt {0}", "created {0}", Formats.When(task.CreatedAt)));
        return string.Join(" · ", parts);
    }

    private void SetCompleteLabel()
    {
        var text = _task.IsCompleted ? T("Wieder öffnen", "Reopen") : T("Erledigen", "Complete");
        _complete.Content = new IconLabel { Icon = _task.IsCompleted ? "undo" : "check", Text = text };
        AutomationProperties.SetName(_complete, text);
    }

    private string? SelectedProject => _project.SelectedItem is ComboBoxItem { Tag: string id } ? id : null;

    private void FillSections(string? selected)
    {
        var project = ProjectService.Find(SelectedProject);
        var items = new List<ComboBoxItem> { new() { Content = T("Ohne Abschnitt", "No section"), Tag = "" } };
        items.AddRange(project?.Sections.OrderBy(section => section.SortOrder).Select(section => new ComboBoxItem { Content = section.Name, Tag = section.Id }) ?? []);
        _section.ItemsSource = items;
        _section.SelectedItem = items.FirstOrDefault(item => (string)item.Tag! == (selected ?? "")) ?? items[0];
    }

    private void FillParents(string? selected)
    {
        var projectId = SelectedProject;
        var excluded = _task.Id.Length == 0 ? new HashSet<string>() : TaskRules.DescendantsOf(_task.Id, TaskService.All()).Select(task => task.Id).Append(_task.Id).ToHashSet(StringComparer.Ordinal);
        var items = new List<ComboBoxItem> { new() { Content = T("Keine (oberste Ebene)", "None (top level)"), Tag = "" } };
        items.AddRange(TaskService.Open().Where(task => task.ProjectId == projectId && !excluded.Contains(task.Id))
            .OrderBy(task => task.Content, StringComparer.CurrentCultureIgnoreCase).Select(task => new ComboBoxItem { Content = task.Content, Tag = task.Id }));
        _parent.ItemsSource = items;
        _parent.SelectedItem = items.FirstOrDefault(item => (string)item.Tag! == (selected ?? "")) ?? items[0];
    }

    private async Task FillAssigneesAsync(string? selected)
    {
        var project = ProjectService.Find(SelectedProject);
        _assigneeField.IsVisible = project?.TeamId is not null;
        if (project?.TeamId is null)
        {
            _assignee.ItemsSource = null;
            return;
        }

        var members = await TaskService.MembersAsync(project.Id);
        var items = new List<ComboBoxItem> { new() { Content = T("Niemand", "Nobody"), Tag = "" } };
        items.AddRange(members.Select(member => new ComboBoxItem { Content = member.Name, Tag = member.Id }));
        _assignee.ItemsSource = items;
        _assignee.SelectedItem = items.FirstOrDefault(item => (string)item.Tag! == (selected ?? "")) ?? items[0];
    }

    private void FillChildren()
    {
        if (_task.Id.Length == 0)
        {
            return;
        }

        var children = TaskService.All().Where(task => task.ParentId == _task.Id).ToList();
        var nested = TaskService.Tree(TaskRules.DescendantsOf(_task.Id, TaskService.All()).ToList());
        _children.Show(nested);
        _childrenTab.Header = children.Count == 0 ? T("Unteraufgaben", "Sub-tasks") : F("Unteraufgaben ({0}/{1})", "Sub-tasks ({0}/{1})", children.Count(task => !task.IsCompleted), children.Count);
    }

    private void FillComments()
    {
        _comments.Children.Clear();
        var task = TaskService.Find(_task.Id) ?? _task;
        foreach (var comment in task.Comments.OrderBy(comment => comment.CreatedAt))
        {
            var remove = new Button { Content = new MatIcon { Icon = "trash", Size = 14 }, Padding = new Thickness(4), IsEnabled = LibraryService.CanWrite }.Themed("MatButton.Icon");
            AutomationProperties.SetName(remove, T("Kommentar löschen", "Delete comment"));
            var id = comment.Id;
            remove.Click += async (_, _) =>
            {
                if (await PageActions.RunAsync(_frame.Message, () => TaskService.DeleteCommentAsync(TaskService.Find(_task.Id) ?? _task, id)))
                {
                    FillComments();
                }
            };
            var head = new DockPanel { Children = { Ui.Docked(remove, Dock.Right), Ui.Text($"{comment.Author} · {Formats.When(comment.CreatedAt)}", "MatText.Muted", MatTokens.Type.FsXs) } };
            _comments.Children.Add(Ui.Card(new StackPanel { Spacing = 4, Children = { head, new TextBlock { Text = comment.Text, TextWrapping = TextWrapping.Wrap } } }, new Thickness(14, 10)));
        }

        if (task.Comments.Count == 0)
        {
            _comments.Children.Add(Ui.Text(T("Noch kein Kommentar.", "No comment yet."), "MatText.Muted"));
        }

        _commentsTab.Header = task.Comments.Count == 0 ? T("Kommentare", "Comments") : F("Kommentare ({0})", "Comments ({0})", task.Comments.Count);
    }

    private void FillHistory()
    {
        _history.Children.Clear();
        var task = TaskService.Find(_task.Id) ?? _task;
        _history.Children.Add(FormFields.Section(T("Erledigt", "Completed"), isFirst: true));
        foreach (var completion in task.Completions)
        {
            var line = F("{0} von {1}", "{0} by {1}", Formats.When(completion.At), completion.By)
                       + (completion.DueDate is { } due ? F(" · fällig {0}", " · due {0}", due.ToString("d", CultureInfo.CurrentCulture)) : "")
                       + (completion.NextDue is { } next ? F(" → nächster Termin {0}", " → next date {0}", next.ToString("d", CultureInfo.CurrentCulture)) : "");
            _history.Children.Add(Ui.Text(line));
        }

        if (task.Completions.Count == 0)
        {
            _history.Children.Add(Ui.Text(T("Noch nie erledigt.", "Never completed yet."), "MatText.Muted"));
        }

        var journal = TaskService.HistoryOf(task);
        if (journal.Count > 0)
        {
            _history.Children.Add(FormFields.Section(T("Änderungen", "Changes")));
            foreach (var entry in journal.OrderByDescending(entry => entry.Time).Take(100))
            {
                var what = entry.Summary is { } summary ? TaskService.SummaryText(summary) : entry.Change switch
                {
                    JournalChange.Moved => F("Verschoben nach {0}", "Moved to {0}", entry.Path),
                    JournalChange.Deleted => T("Gelöscht", "Deleted"),
                    JournalChange.Completed => T("Erledigt", "Completed"),
                    JournalChange.Reopened => T("Wieder geöffnet", "Reopened"),
                    _ => T("Gespeichert", "Saved"),
                };
                var file = LibraryLayout.IsAttachmentPath(entry.Path) ? $" · {LibraryLayout.NameOf(entry.Path!)}" : "";
                _history.Children.Add(Ui.Text($"{Formats.When(entry.Time)} · {entry.Device} · {what}{file}"));
            }
        }
    }

    // ---- Actions -----------------------------------------------------------------------------------------------------

    /// <summary>The task as the form shows it now (null when a field has a mistake; it is shown there).</summary>
    internal TaskItem? Read()
    {
        _fields.Clear();
        var (date, time, rule, errorField, error) = _due.Read();
        if (error is not null)
        {
            _fields.ShowError(errorField, error);
            return null;
        }

        var keepText = rule is not null && rule == _task.Recurrence;
        return _task with
        {
            Content = _content.Text ?? "",
            Description = _description.Text,
            DueDate = date,
            DueTime = time,
            DurationMinutes = _due.Minutes,
            Recurrence = rule,
            RecurrenceText = keepText ? _task.RecurrenceText : null,
            DeadlineDate = _deadline.SelectedDate is { } deadline ? DateOnly.FromDateTime(deadline) : null,
            Priority = _priority.SelectedItem is ComboBoxItem { Tag: int level } ? level : 4,
            Labels = [.. _labels.Children.OfType<CheckBox>().Where(box => box.IsChecked == true).Select(box => (string)box.Tag!)],
            ProjectId = SelectedProject ?? _task.ProjectId,
            SectionId = _section.SelectedItem is ComboBoxItem { Tag: string section } && section.Length > 0 ? section : null,
            ParentId = _parent.SelectedItem is ComboBoxItem { Tag: string parent } && parent.Length > 0 ? parent : null,
            AssigneeId = _assignee.SelectedItem is ComboBoxItem { Tag: string member } && member.Length > 0 ? member : null,
            AssigneeName = _assignee.SelectedItem is ComboBoxItem { Tag: string chosen, Content: string name } && chosen.Length > 0 ? name : null,
        };
    }

    private async Task SaveAsync()
    {
        if (Read() is not { } changed)
        {
            return;
        }

        TaskItem? saved = null;
        if (await PageActions.RunAsync(_frame.Message, async () => saved = await TaskService.SaveAsync(changed, _original), fields: _fields) && saved is not null)
        {
            Closed?.Invoke(saved);
        }
    }

    private async Task ToggleAsync()
    {
        var task = TaskService.Find(_task.Id) ?? _task;
        TaskItem? result = null;
        if (await PageActions.RunAsync(_frame.Message, async () => result = task.IsCompleted ? await TaskService.ReopenAsync(task) : await TaskService.CompleteAsync(task)) && result is not null)
        {
            if (!task.IsCompleted && !result.IsCompleted)
            {
                // a repeating task stays: the page shows its next date
                Load(result.Id);
                _frame.Message.Show(F("Erledigt – nächster Termin {0}.", "Completed – next date {0}.", TaskFormat.Due(result, AppClock.Today)), InfoSeverity.Success);
                return;
            }

            Closed?.Invoke(result);
        }
    }

    private async Task DeleteAsync()
    {
        var children = TaskRules.DescendantsOf(_task.Id, TaskService.All()).Count;
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ löschen?", "Delete “{0}”?", _task.Content),
                children > 0 ? F("Die Aufgabe und ihre {0} Unteraufgaben kommen in den Papierkorb der Liste.", "The task and its {0} sub-tasks go to the list’s trash.", children) : T("Die Aufgabe kommt in den Papierkorb der Liste.", "The task goes to the list’s trash."), T("Löschen", "Delete"), isDestructive: true)
            && await PageActions.RunAsync(_frame.Message, () => TaskService.DeleteAsync(_task)))
        {
            Closed?.Invoke(null);
        }
    }

    private async Task AddCommentAsync()
    {
        _fields.Clear();
        var task = TaskService.Find(_task.Id) ?? _task;
        if (await PageActions.RunAsync(_frame.Message, () => TaskService.AddCommentAsync(task, _comment.Text ?? ""), fields: _fields))
        {
            _comment.Text = "";
            FillComments();
        }
    }
}
