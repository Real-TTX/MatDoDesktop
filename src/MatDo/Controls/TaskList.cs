using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Controls;

/// <summary>What a section heading of a project offers (the project page: rename, move, delete).</summary>
internal sealed record SectionActions(Func<ProjectSection, Task> Rename, Func<ProjectSection, int, Task> Move, Func<ProjectSection, Task> Delete);

/// <summary>
/// The tasks of a view in groups (a project's sections, the days of Demnächst): each row has the check circle in the colour of its priority, the title,
/// the chips; sub-tasks lie indented under their task and fold; a row is dragged (<see cref="TaskDrag"/>) to another place of its group (or moved with
/// Alt+↑/↓), under another section or day, or onto Eingang, Heute or a project of the menu; the context menu
/// (right click, the menu key, Shift+F10) sets the date (Heute, Morgen, Nächste Woche, Kein Datum), the priority, moves it into another project or deletes it;
/// a double click or Enter opens the task page. Built again on every refresh; one control per page.
/// </summary>
internal sealed class TaskList : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly HashSet<string> _folded = new(StringComparer.Ordinal);
    private readonly List<RowView> _views = [];
    private IReadOnlyList<TaskGroup> _groups = [];
    private readonly Dictionary<TaskGroup, Border> _headings = new(ReferenceEqualityComparer.Instance);
    private RowView? _dragging;
    private Point _dragStart;
    private TaskDrag? _drag;
    private Border? _overHeading;

    public TaskList()
    {
        _scroll.Content = _rows;
        Content = _scroll;
        AutomationProperties.SetName(this, T("Aufgaben", "Tasks"));
    }

    /// <summary>Where errors and confirmations go.</summary>
    public InfoBar? Message { get; set; }

    /// <summary>Show the project of each task (views that mix projects).</summary>
    public bool ShowProject { get; set; }

    /// <summary>Rows may be dragged into another order and into another section (a project or the inbox).</summary>
    public bool CanReorder { get; set; }

    /// <summary>Rows may be taken into the hand at all (the list can be written): onto a day of Demnächst, onto Eingang, Heute or a project of the menu.</summary>
    public bool CanDrag { get; set; }

    /// <summary>The heading of a section offers its menu.</summary>
    public SectionActions? Sections { get; set; }

    /// <summary>What shows when a view has no task.</summary>
    public Control? Empty { get; set; }

    /// <summary>A task is to be opened (double click, Enter, „Öffnen“).</summary>
    public event EventHandler<TaskItem>? Opened;

    /// <summary>Something of a task changed here (the page reads its view again).</summary>
    public event EventHandler? Changed;

    /// <summary>The rows shown, in their order (for the tests).</summary>
    public IReadOnlyList<TaskRow> Rows => [.. _views.Where(view => view.Border.IsVisible).Select(view => view.Row)];

    public IReadOnlyList<string> Headings => [.. _rows.Children.OfType<Control>().Where(control => control.Tag is "heading").Select(control => AutomationProperties.GetName(control) ?? "")];

    /// <summary>The check button of a task shown (for the tests).</summary>
    public Button? CheckOf(string taskId) => _views.FirstOrDefault(view => view.Row.Task.Id == taskId)?.Check;

    public Control? RowOf(string taskId) => _views.FirstOrDefault(view => view.Row.Task.Id == taskId)?.Border;

    public void Show(IReadOnlyList<TaskGroup> groups)
    {
        _groups = groups;
        _rows.Children.Clear();
        _views.Clear();
        _headings.Clear();
        _overHeading = null;
        var today = AppClock.Today;
        var any = false;
        foreach (var group in groups)
        {
            if (group.Title.Length > 0)
            {
                var heading = Heading(group);
                _headings[group] = heading;
                _rows.Children.Add(heading);
            }

            foreach (var row in group.Rows)
            {
                var view = Row(row, group, today);
                _views.Add(view);
                _rows.Children.Add(view.Border);
                any = true;
            }
        }

        ApplyFolds();
        if (!any && Empty is not null && groups.All(group => group.Section is null && group.Day is null))
        {
            _rows.Children.Add(Empty);
        }
    }

    public void Show(IReadOnlyList<TaskRow> rows) => Show([new TaskGroup("", null, rows)]);

    // ---- Rows --------------------------------------------------------------------------------------------------------

    private sealed record RowView(TaskRow Row, TaskGroup Group, Border Border, Button Check, Button? Fold);

    private RowView Row(TaskRow row, TaskGroup group, DateOnly today)
    {
        var task = row.Task;
        var check = TaskCells.CheckButton(task);
        check.Click += async (_, _) => await ToggleAsync(task);

        Button? fold = null;
        if (row.Children > 0)
        {
            fold = new Button { Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) }.Themed("MatButton.Icon");
            fold.Click += (_, _) =>
            {
                if (!_folded.Remove(task.Id))
                {
                    _folded.Add(task.Id);
                }

                ApplyFolds();
            };
        }

        var title = new TextBlock { Text = task.Content, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.Normal };
        if (task.IsCompleted)
        {
            title.TextDecorations = TextDecorations.Strikethrough;
            title.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        }

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { title } };
        if (task.Description is { Length: > 0 } description)
        {
            text.Children.Add(new TextBlock { Text = description.Split('\n')[0], FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"));
        }

        var chips = TaskCells.Chips(row, ShowProject, today);
        if (chips.Children.Count > 0)
        {
            text.Children.Add(chips);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(row.Depth * 28, 0, 0, 0) };
        grid.Children.Add(Ui.Cell(new Border { Width = 22, Child = fold }, 0, 0));
        grid.Children.Add(Ui.Cell(check, 0, 1));
        text.Margin = new Thickness(8, 1, 0, 0);
        grid.Children.Add(Ui.Cell(text, 0, 2));

        var border = new Border
        {
            Child = grid,
            Padding = new Thickness(4, 8, 8, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Brushes.Transparent,
            Focusable = true,
            Cursor = CanDrag ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
        };
        border.Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(border, task.Content);
        border.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            Opened?.Invoke(this, task);
        };
        border.KeyDown += async (_, e) => await OnRowKeyAsync(task, group, e);
        border.GotFocus += (_, _) => border.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        border.LostFocus += (_, _) => border.Background = Brushes.Transparent;
        border.PointerPressed += (_, e) => border.Focus();
        border.ContextFlyout = Menu(task);
        var view = new RowView(row, group, border, check, fold);
        if (CanDrag)
        {
            border.PointerPressed += (_, e) => StartDrag(view, e);
            border.PointerMoved += (_, e) => MoveDrag(e);
            border.PointerReleased += async (_, e) => await EndDragAsync(e);
        }

        return view;
    }

    private Border Heading(TaskGroup group)
    {
        var text = new TextBlock { Text = group.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var count = new TextBlock { Text = group.Rows.Count > 0 ? group.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
        var line = new DockPanel { Margin = new Thickness(0, 18, 0, 4), Tag = "heading" };
        if (group.Title == T("Überfällig", "Overdue"))
        {
            text.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
        }

        if (group.Section is { } section && Sections is { } actions)
        {
            var more = new Button { Content = new MatIcon { Icon = "more-horizontal", Size = 16 }, Padding = new Thickness(4) }.Themed("MatButton.Icon");
            AutomationProperties.SetName(more, F("Abschnitt „{0}“", "Section “{0}”", section.Name));
            var menu = new MenuFlyout();
            menu.Items.Add(MenuItem(T("Umbenennen …", "Rename …"), "edit", () => actions.Rename(section)));
            menu.Items.Add(MenuItem(T("Nach oben", "Move up"), "arrow-up", () => actions.Move(section, -1)));
            menu.Items.Add(MenuItem(T("Nach unten", "Move down"), "arrow-down", () => actions.Move(section, 1)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(T("Abschnitt löschen …", "Delete section …"), "trash", () => actions.Delete(section)));
            more.Flyout = menu;
            line.Children.Add(Ui.Docked(more, Dock.Right));
        }

        line.Children.Add(Ui.Docked(text, Dock.Left));
        line.Children.Add(count);
        var heading = new Border { Child = line, BorderThickness = new Thickness(0, 0, 0, 1), Tag = "heading", Padding = new Thickness(0, 0, 0, 4) };
        heading.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        AutomationProperties.SetName(heading, group.Title);
        return heading;
    }

    private void ApplyFolds()
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var view in _views)
        {
            var task = view.Row.Task;
            var isHidden = task.ParentId is { } parent && hidden.Contains(parent);
            view.Border.IsVisible = !isHidden;
            if (isHidden || _folded.Contains(task.Id))
            {
                hidden.Add(task.Id);
            }

            if (view.Fold is { } fold)
            {
                var isFolded = _folded.Contains(task.Id);
                fold.Content = new MatIcon { Icon = isFolded ? "chevron-right" : "chevron-down", Size = 14 };
                AutomationProperties.SetName(fold, isFolded ? F("Unteraufgaben von „{0}“ zeigen", "Show sub-tasks of “{0}”", task.Content) : F("Unteraufgaben von „{0}“ einklappen", "Collapse sub-tasks of “{0}”", task.Content));
            }
        }
    }

    /// <summary>Folds or unfolds the sub-tasks of a task (the fold button).</summary>
    public void ToggleFold(string taskId)
    {
        if (!_folded.Remove(taskId))
        {
            _folded.Add(taskId);
        }

        ApplyFolds();
    }

    // ---- Actions -----------------------------------------------------------------------------------------------------

    private MenuFlyout Menu(TaskItem task)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var today = AppClock.Today;
            var writable = LibraryService.CanWrite;
            menu.Items.Add(MenuItem(T("Öffnen", "Open"), "edit", () =>
            {
                Opened?.Invoke(this, task);
                return Task.CompletedTask;
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(T("Heute", "Today"), "calendar", () => RunAsync(() => TaskService.SetDueAsync(task, today)), writable));
            menu.Items.Add(MenuItem(T("Morgen", "Tomorrow"), "sun", () => RunAsync(() => TaskService.SetDueAsync(task, today.AddDays(1))), writable));
            menu.Items.Add(MenuItem(T("Nächste Woche", "Next week"), "arrow-right", () => RunAsync(() => TaskService.SetDueAsync(task, NextMonday(today))), writable));
            menu.Items.Add(MenuItem(T("Kein Datum", "No date"), "x", () => RunAsync(() => TaskService.SetDueAsync(task, null)), writable));
            var priority = new MenuItem { Header = T("Priorität", "Priority"), Icon = new MatIcon { Icon = "alert", Size = 16 }, IsEnabled = writable };
            for (var level = 1; level <= 4; level++)
            {
                var chosen = level;
                var item = MenuItem(TaskFormat.Priority(level), task.Priority == level ? "check" : "circle", () => RunAsync(() => TaskService.SetPriorityAsync(task, chosen)));
                ((MatIcon)item.Icon!).Use(MatIcon.ForegroundProperty, TaskCells.PriorityColor(level));
                priority.Items.Add(item);
            }

            menu.Items.Add(priority);
            var move = new MenuItem { Header = T("Verschieben nach", "Move to"), Icon = new MatIcon { Icon = "folder", Size = 16 }, IsEnabled = writable };
            foreach (var project in ProjectService.Targets())
            {
                var target = project;
                move.Items.Add(new MenuItem
                {
                    Header = ProjectService.NameOf(project),
                    Icon = TaskCells.Dot(project.Color),
                    IsEnabled = project.Id != task.ProjectId,
                    Command = new Command(() => RunAsync(() => TaskService.MoveToProjectAsync(task, target.Id))),
                });
            }

            menu.Items.Add(move);
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(T("Löschen …", "Delete …"), "trash", () => DeleteAsync(task), writable && !AccessPolicy.IsDeleteDisabled));
        };
        menu.Items.Add(new MenuItem { Header = "…" });
        return menu;
    }

    private static MenuItem MenuItem(string header, string icon, Func<Task> action, bool isEnabled = true) => new()
    {
        Header = header,
        Icon = new MatIcon { Icon = icon, Size = 16 },
        IsEnabled = isEnabled,
        Command = new Command(action),
    };

    private async Task OnRowKeyAsync(TaskItem task, TaskGroup group, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                Opened?.Invoke(this, task);
                break;
            case Key.Space:
                e.Handled = true;
                await ToggleAsync(task);
                break;
            case Key.Delete when LibraryService.CanWrite:
                e.Handled = true;
                await DeleteAsync(task);
                break;
            case Key.Up or Key.Down when e.KeyModifiers.HasFlag(KeyModifiers.Alt) && CanReorder:
                e.Handled = true;
                await MoveAsync(task.Id, e.Key == Key.Up ? -1 : 1);
                break;
            case Key.Up or Key.Down:
                e.Handled = true;
                var shown = _views.Where(view => view.Border.IsVisible).ToList();
                var index = shown.FindIndex(view => view.Row.Task.Id == task.Id) + (e.Key == Key.Up ? -1 : 1);
                if (index >= 0 && index < shown.Count)
                {
                    shown[index].Border.Focus();
                }

                break;
        }
    }

    /// <summary>Checks a task off – or opens it again when it is completed.</summary>
    public async Task ToggleAsync(TaskItem task)
    {
        var done = task.IsCompleted;
        TaskItem? result = null;
        if (await RunAsync(async () => result = done ? await TaskService.ReopenAsync(task) : await TaskService.CompleteAsync(task)) && result is not null && Message is not null)
        {
            Message.Show(done ? F("„{0}“ ist wieder offen.", "“{0}” is open again.", task.Content)
                : result.IsCompleted ? F("„{0}“ ist erledigt.", "“{0}” is completed.", task.Content)
                : F("„{0}“ ist erledigt – nächster Termin {1}.", "“{0}” is completed – next date {1}.", task.Content, TaskFormat.Due(result, AppClock.Today)), InfoSeverity.Success);
        }
    }

    private async Task DeleteAsync(TaskItem task)
    {
        var children = TaskRules.DescendantsOf(task.Id, TaskService.All()).Count;
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ löschen?", "Delete “{0}”?", task.Content),
                children > 0 ? F("Die Aufgabe und ihre {0} Unteraufgaben kommen in den Papierkorb der Liste.", "The task and its {0} sub-tasks go to the list’s trash.", children) : T("Die Aufgabe kommt in den Papierkorb der Liste.", "The task goes to the list’s trash."), T("Löschen", "Delete"), isDestructive: true))
        {
            await RunAsync(() => TaskService.DeleteAsync(task));
        }
    }

    /// <summary>Moves a task one place up or down among the tasks of its group with the same parent.</summary>
    public async Task MoveAsync(string taskId, int step)
    {
        if (_views.FirstOrDefault(view => view.Row.Task.Id == taskId) is not { } view)
        {
            return;
        }

        var siblings = view.Group.Rows.Where(row => row.Task.ParentId == view.Row.Task.ParentId).Select(row => row.Task.Id).ToList();
        var index = siblings.IndexOf(taskId);
        var target = index + step;
        if (index < 0 || target < 0 || target >= siblings.Count)
        {
            return;
        }

        siblings.RemoveAt(index);
        siblings.Insert(target, taskId);
        await RunAsync(() => TaskService.ReorderAsync(siblings));
        RowOf(taskId)?.Focus();
    }

    private async Task<bool> RunAsync(Func<Task> action)
    {
        var done = Message is null ? await Quietly(action) : await PageActions.RunAsync(Message, action);
        if (done)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return done;
    }

    private static async Task<bool> Quietly(Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Task list: {exception.Message}");
            return false;
        }
    }

    private static DateOnly NextMonday(DateOnly today) => today.AddDays(((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7 is var days && days == 0 ? 7 : days);

    // ---- Drag --------------------------------------------------------------------------------------------------------

    private void StartDrag(RowView view, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(view.Border).Properties.IsLeftButtonPressed || e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        _dragging = view;
        _dragStart = e.GetPosition(_rows);
    }

    private void MoveDrag(PointerEventArgs e)
    {
        if (_dragging is not { } view)
        {
            return;
        }

        var position = e.GetPosition(_rows);
        if (_drag is null && (Math.Abs(position.Y - _dragStart.Y) > TaskDrag.Threshold || Math.Abs(position.X - _dragStart.X) > TaskDrag.Threshold))
        {
            _drag = TaskDrag.Begin(view.Border, view.Row.Task, e, view.Row.Children);
            _drag.Cancelled += (_, _) => MarkHeading(null);
        }

        if (_drag is not { IsCancelled: false } drag)
        {
            return;
        }

        if (drag.Move(e))
        {
            MarkHeading(null);
            return;
        }

        var place = PlaceAt(view, position.Y);
        MarkHeading(place is { SameGroup: false } ? _headings.GetValueOrDefault(place.Group) : null);
        drag.SetHint(place?.Hint);
        if (place is null || !CanReorder || place.IsUnchanged)
        {
            drag.HideLine();
            return;
        }

        var others = place.Siblings.Where(other => other != view).ToList();
        var y = place.Place < others.Count ? others[place.Place].Border.Bounds.Y
            : others.Count > 0 ? others[^1].Border.Bounds.Bottom
            : _headings.GetValueOrDefault(place.Group)?.Bounds.Bottom ?? 0;
        var x = (others.FirstOrDefault()?.Row.Depth ?? (place.SameGroup ? view.Row.Depth : 0)) * 28 + 4;
        drag.ShowLine(_rows, new Point(x, y), _rows.Bounds.Width - x);
    }

    private async Task EndDragAsync(PointerReleasedEventArgs e)
    {
        var view = _dragging;
        var drag = _drag;
        _dragging = null;
        _drag = null;
        if (view is null || drag is null)
        {
            return;
        }

        drag.End(e);
        MarkHeading(null);
        if (drag.IsCancelled || await drag.DropOnMenuAsync(RunAsync, Message))
        {
            return;
        }

        if (PlaceAt(view, e.GetPosition(_rows).Y) is not { IsUnchanged: false } place)
        {
            return;
        }

        var task = view.Row.Task;
        var ids = place.Siblings.Where(other => other != view).Select(other => other.Row.Task.Id).ToList();
        ids.Insert(Math.Clamp(place.Place, 0, ids.Count), task.Id);
        if (place.SameGroup)
        {
            await RunAsync(() => TaskService.ReorderAsync(ids));
        }
        else if (place.Group.Day is { } day)
        {
            if (await RunAsync(() => TaskService.ScheduleOnAsync(task, day)))
            {
                Message?.Show(F("„{0}“ ist jetzt am {1}.", "“{0}” is now on {1}.", task.Content, Dates.Short(day)), InfoSeverity.Success);
            }
        }
        else if (await RunAsync(() => TaskService.MoveToSectionAsync(task, place.Group.Section?.Id, ids)))
        {
            Message?.Show(F("„{0}“ ist jetzt in „{1}“.", "“{0}” is now in “{1}”.", task.Content, place.Hint), InfoSeverity.Success);
        }

        Ui.Post(() => RowOf(task.Id)?.Focus());
    }

    /// <summary>Where a dragged row would go: the group (the last whose heading – from its middle – or first row lies above <paramref name="y"/>, so an empty
    /// day of Demnächst takes what lies under its heading), the rows it would
    /// lie among (in its own group those with its parent, in another the tasks of their own) and its place among them.</summary>
    private sealed record DropPlace(TaskGroup Group, IReadOnlyList<RowView> Siblings, int Place, bool SameGroup, bool IsUnchanged, string? Hint);

    private DropPlace? PlaceAt(RowView view, double y)
    {
        TaskGroup? group = null;
        foreach (var candidate in _groups)
        {
            Control? start = _headings.GetValueOrDefault(candidate) ?? (Control?)_views.FirstOrDefault(other => ReferenceEquals(other.Group, candidate) && other.Border.IsVisible)?.Border;
            if (start is null)
            {
                // the first group without a heading and without rows (a project's tasks without a section): what lies above the first heading
                group ??= ReferenceEquals(candidate, _groups[0]) ? candidate : null;
                continue;
            }

            if (group is not null && start.Bounds.Y + (start.Tag is "heading" ? start.Bounds.Height / 2 : 0) > y)
            {
                break;
            }

            group = candidate;
        }

        if (group is null)
        {
            return null;
        }

        var same = ReferenceEquals(group, view.Group);
        var siblings = _views.Where(other => ReferenceEquals(other.Group, group) && other.Border.IsVisible
                                             && (same ? other.Row.Task.ParentId == view.Row.Task.ParentId : other.Row.Depth == 0)).ToList();
        var place = siblings.Where(other => other != view).Count(other => other.Border.Bounds.Y + other.Border.Bounds.Height / 2 < y);
        if (same)
        {
            // in its own group only a project (or the inbox) has an order of its own; Heute and Demnächst sort by time and priority
            return new DropPlace(group, siblings, place, true, !CanReorder || place == siblings.IndexOf(view), null);
        }

        // into another group: a day of Demnächst (or Heute) = that date; a section of a project = that section; nothing else
        string? hint = group.Day is { } day ? TaskDrops.Day(day) : CanReorder ? group.Section?.Name ?? TaskBoard.NoSection : null;
        return new DropPlace(group, siblings, place, false, hint is null, hint);
    }

    private void MarkHeading(Border? heading)
    {
        if (_overHeading == heading)
        {
            return;
        }

        if (_overHeading is not null)
        {
            _overHeading.Background = null;
        }

        _overHeading = heading;
        _overHeading?.Use(Border.BackgroundProperty, "Mat.AccentSoft");
    }

    /// <summary>A command of a menu item that runs an action.</summary>
    private sealed class Command(Func<Task> action) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public async void Execute(object? parameter) => await action();
    }
}
