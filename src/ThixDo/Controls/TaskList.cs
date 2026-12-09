using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;
using ThixDo.Core.Business;
using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;
using ThixDo.Dialogs;

namespace ThixDo.Controls;

/// <summary>What a section heading of a project offers (the project page: rename, move, delete).</summary>
internal sealed record SectionActions(Func<ProjectSection, Task> Rename, Func<ProjectSection, int, Task> Move, Func<ProjectSection, Task> Delete);

/// <summary>
/// The tasks of a view in groups (a project's sections, the days of Demnächst): each row has the check circle in the colour of its priority, the title,
/// the chips; sub-tasks lie indented under their task and fold; a row is dragged to another place of its group (or moved with Alt+↑/↓); the context menu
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
    private RowView? _dragging;
    private Point _dragStart;
    private bool _isDragging;

    public TaskList()
    {
        _scroll.Content = _rows;
        Content = _scroll;
        AutomationProperties.SetName(this, "Aufgaben");
    }

    /// <summary>Where errors and confirmations go.</summary>
    public InfoBar? Message { get; set; }

    /// <summary>Show the project of each task (views that mix projects).</summary>
    public bool ShowProject { get; set; }

    /// <summary>Rows may be dragged into another order (a project or the inbox).</summary>
    public bool CanReorder { get; set; }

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
        var today = AppClock.Today;
        var any = false;
        foreach (var group in groups)
        {
            if (group.Title.Length > 0)
            {
                _rows.Children.Add(Heading(group));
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
            Cursor = CanReorder ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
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
        if (CanReorder)
        {
            border.PointerPressed += (_, e) => StartDrag(view, e);
            border.PointerMoved += (_, e) => MoveDrag(e);
            border.PointerReleased += async (_, e) => await EndDragAsync(e);
        }

        return view;
    }

    private Control Heading(TaskGroup group)
    {
        var text = new TextBlock { Text = group.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var count = new TextBlock { Text = group.Rows.Count > 0 ? group.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
        var line = new DockPanel { Margin = new Thickness(0, 18, 0, 4), Tag = "heading" };
        if (group.Title == "Überfällig")
        {
            text.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
        }

        if (group.Section is { } section && Sections is { } actions)
        {
            var more = new Button { Content = new MatIcon { Icon = "more-horizontal", Size = 16 }, Padding = new Thickness(4) }.Themed("MatButton.Icon");
            AutomationProperties.SetName(more, $"Abschnitt „{section.Name}“");
            var menu = new MenuFlyout();
            menu.Items.Add(MenuItem("Umbenennen …", "edit", () => actions.Rename(section)));
            menu.Items.Add(MenuItem("Nach oben", "arrow-up", () => actions.Move(section, -1)));
            menu.Items.Add(MenuItem("Nach unten", "arrow-down", () => actions.Move(section, 1)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Abschnitt löschen …", "trash", () => actions.Delete(section)));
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
                AutomationProperties.SetName(fold, isFolded ? $"Unteraufgaben von „{task.Content}“ zeigen" : $"Unteraufgaben von „{task.Content}“ einklappen");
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
            menu.Items.Add(MenuItem("Öffnen", "edit", () =>
            {
                Opened?.Invoke(this, task);
                return Task.CompletedTask;
            }));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Heute", "calendar", () => RunAsync(() => TaskService.SetDueAsync(task, today)), writable));
            menu.Items.Add(MenuItem("Morgen", "sun", () => RunAsync(() => TaskService.SetDueAsync(task, today.AddDays(1))), writable));
            menu.Items.Add(MenuItem("Nächste Woche", "arrow-right", () => RunAsync(() => TaskService.SetDueAsync(task, NextMonday(today))), writable));
            menu.Items.Add(MenuItem("Kein Datum", "x", () => RunAsync(() => TaskService.SetDueAsync(task, null)), writable));
            var priority = new MenuItem { Header = "Priorität", Icon = new MatIcon { Icon = "alert", Size = 16 }, IsEnabled = writable };
            for (var level = 1; level <= 4; level++)
            {
                var chosen = level;
                var item = MenuItem(TaskFormat.Priority(level), task.Priority == level ? "check" : "circle", () => RunAsync(() => TaskService.SetPriorityAsync(task, chosen)));
                ((MatIcon)item.Icon!).Use(MatIcon.ForegroundProperty, TaskCells.PriorityColor(level));
                priority.Items.Add(item);
            }

            menu.Items.Add(priority);
            var move = new MenuItem { Header = "Verschieben nach", Icon = new MatIcon { Icon = "folder", Size = 16 }, IsEnabled = writable };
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
            menu.Items.Add(MenuItem("Löschen …", "trash", () => DeleteAsync(task), writable && !AccessPolicy.IsDeleteDisabled));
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
            Message.Show(done ? $"„{task.Content}“ ist wieder offen."
                : result.IsCompleted ? $"„{task.Content}“ ist erledigt."
                : $"„{task.Content}“ ist erledigt – nächster Termin {TaskFormat.Due(result, AppClock.Today)}.", InfoSeverity.Success);
        }
    }

    private async Task DeleteAsync(TaskItem task)
    {
        var children = TaskRules.DescendantsOf(task.Id, TaskService.All()).Count;
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{task.Content}“ löschen?",
                children > 0 ? $"Die Aufgabe und ihre {children} Unteraufgaben kommen in den Papierkorb der Liste." : "Die Aufgabe kommt in den Papierkorb der Liste.", "Löschen", isDestructive: true))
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
        _isDragging = false;
    }

    private void MoveDrag(PointerEventArgs e)
    {
        if (_dragging is null)
        {
            return;
        }

        var position = e.GetPosition(_rows);
        if (!_isDragging && Math.Abs(position.Y - _dragStart.Y) > 6)
        {
            _isDragging = true;
            _dragging.Border.Opacity = 0.5;
            e.Pointer.Capture(_dragging.Border);
        }
    }

    private async Task EndDragAsync(PointerReleasedEventArgs e)
    {
        var view = _dragging;
        _dragging = null;
        if (view is null || !_isDragging)
        {
            return;
        }

        _isDragging = false;
        view.Border.Opacity = 1;
        e.Pointer.Capture(null);
        var y = e.GetPosition(_rows).Y;
        var siblings = _views.Where(other => other.Group == view.Group && other.Row.Task.ParentId == view.Row.Task.ParentId && other.Border.IsVisible).ToList();
        var target = siblings.FindIndex(other => other.Border.Bounds.Y + other.Border.Bounds.Height / 2 > y);
        target = target < 0 ? siblings.Count - 1 : target;
        var from = siblings.IndexOf(view);
        if (target > from)
        {
            target--;
        }

        if (target == from || from < 0)
        {
            return;
        }

        var ids = siblings.Select(other => other.Row.Task.Id).ToList();
        ids.RemoveAt(from);
        ids.Insert(Math.Clamp(target, 0, ids.Count), view.Row.Task.Id);
        await RunAsync(() => TaskService.ReorderAsync(ids));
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
