using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Controls;

/// <summary>
/// The board of a project (its view „Kanban“, like Todoist's and MatDo's): a column for the tasks without a section („Ohne Abschnitt“), then one per section,
/// side by side. A card is a task of its own (check, title, date, priority, labels; its sub-tasks counted). A card is dragged into another column (= another
/// section, <see cref="TaskService.MoveToSectionAsync"/>), to another place in its column (= the order) or onto Eingang, Heute or a project of the menu
/// (<see cref="TaskDrag"/>: the card follows the pointer, a line shows its place); with the keyboard Alt+←/→ moves it to the next
/// column and Alt+↑/↓ within its column. „Aufgabe hinzufügen“ under a column opens the quick add with the project and that section; „Spalte hinzufügen“ makes a
/// section. Colours only from MatDesktop (the labels' own colours as data). The board of all tasks (<see cref="ShowProjects"/>, Filter &amp; Labels) has a column per
/// project instead: a card dropped there moves to that project, its place is the one of the order of the page.
/// </summary>
internal sealed class TaskBoard : UserControl
{
    public const double ColumnWidth = 288;

    private readonly StackPanel _columns = new() { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 12) };
    private readonly List<Column> _shown = [];
    private Card? _dragging;
    private Point _dragStart;
    private TaskDrag? _drag;
    private Column? _over;

    public TaskBoard()
    {
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _columns,
        };
    }

    public InfoBar? Message { get; set; }

    /// <summary>The sections' menu (rename, move, delete): the page's.</summary>
    public SectionActions? Sections { get; set; }

    public event EventHandler<TaskItem>? Opened;

    public event EventHandler? Changed;

    /// <summary>A column asks for a new section („Spalte hinzufügen“).</summary>
    public event EventHandler? AddColumn;

    private sealed record Card(TaskRow Row, Border Border, Button Check);

    private sealed record Column(ProjectSection? Section, TaskProject Project, bool IsProject, Border Frame, StackPanel Cards, List<Card> Items)
    {
        public string Name => IsProject ? ProjectService.NameOf(Project) : Section?.Name ?? NoSection;

        public bool Holds(TaskItem task) => IsProject ? task.ProjectId == Project.Id : task.SectionId == Section?.Id;
    }

    // ---- For tests -----------------------------------------------------------------------------------------------------

    public IReadOnlyList<string> ColumnNames => [.. _shown.Select(column => column.Name)];

    public IReadOnlyList<string> CardsOf(string column) => [.. _shown.First(c => c.Name == column).Items.Select(card => card.Row.Task.Content)];

    public Control? CardOf(string taskId) => _shown.SelectMany(column => column.Items).FirstOrDefault(card => card.Row.Task.Id == taskId)?.Border;

    public Button? AddButtonOf(string column) => _shown.FirstOrDefault(c => c.Name == column)?.Frame.GetVisualDescendants().OfType<Button>().LastOrDefault(b => b.Tag is "add");

    public static string NoSection => T("Ohne Abschnitt", "No section");

    // ---- Showing -------------------------------------------------------------------------------------------------------

    public void Show(TaskProject project, IReadOnlyList<TaskGroup> groups)
    {
        var today = AppClock.Today;
        var writable = LibraryService.CanWrite;
        _columns.Children.Clear();
        _shown.Clear();
        foreach (var group in groups)
        {
            Add(BuildColumn(project, group.Section, isProject: false, group.Rows, today, writable));
        }

        var addColumn = Ui.Button("plus", T("Spalte hinzufügen", "Add column")).Themed("MatButton.Ghost");
        addColumn.IsEnabled = writable;
        addColumn.VerticalAlignment = VerticalAlignment.Top;
        addColumn.Click += (_, _) => AddColumn?.Invoke(this, EventArgs.Empty);
        _columns.Children.Add(new Border { Width = ColumnWidth * 0.7, Child = addColumn });
    }

    /// <summary>The board of all tasks: a column per project.</summary>
    public void ShowProjects(IReadOnlyList<ProjectTasks> projects)
    {
        var today = AppClock.Today;
        var writable = LibraryService.CanWrite;
        _columns.Children.Clear();
        _shown.Clear();
        foreach (var (project, rows) in projects)
        {
            Add(BuildColumn(project, null, isProject: true, rows, today, writable));
        }
    }

    private void Add(Column column)
    {
        _shown.Add(column);
        _columns.Children.Add(column.Frame);
    }

    private Column BuildColumn(TaskProject project, ProjectSection? of, bool isProject, IReadOnlyList<TaskRow> rows, DateOnly today, bool writable)
    {
        var cards = new StackPanel { Spacing = 8, MinHeight = 48 };
        var column = new Column(of, project, isProject, null!, cards, []);
        var name = column.Name;
        var title = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsMd, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var count = new TextBlock { Text = rows.Count.ToString(CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) }.Themed("MatText.Muted");
        var head = new DockPanel { Margin = new Thickness(4, 0, 0, 8), LastChildFill = true };
        if (of is { } section && Sections is { } actions)
        {
            var more = new Button { Content = new MatIcon { Icon = "more-horizontal", Size = 16 }, Padding = new Thickness(4), IsEnabled = writable }.Themed("MatButton.Icon");
            AutomationProperties.SetName(more, F("Abschnitt „{0}“", "Section “{0}”", section.Name));
            var menu = new MenuFlyout();
            menu.Items.Add(Item(T("Umbenennen …", "Rename …"), "edit", () => actions.Rename(section)));
            menu.Items.Add(Item(T("Nach links", "Move left"), "chevron-left", () => actions.Move(section, -1)));
            menu.Items.Add(Item(T("Nach rechts", "Move right"), "chevron-right", () => actions.Move(section, 1)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(T("Löschen …", "Delete …"), "trash", () => actions.Delete(section), !AccessPolicy.IsDeleteDisabled));
            more.Flyout = menu;
            head.Children.Add(Ui.Docked(more, Dock.Right));
        }

        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { title, count } });

        foreach (var row in rows)
        {
            var card = BuildCard(row, today, writable);
            column.Items.Add(card);
            cards.Children.Add(card.Border);
        }

        var add = Ui.Button("plus", T("Aufgabe hinzufügen", "Add task")).Themed("MatButton.Ghost");
        add.Tag = "add";
        add.IsEnabled = writable;
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 6, 0, 0);
        add.Flyout = QuickAddFlyout(new QuickAddDefaults(ProjectId: project.Id, SectionId: of?.Id), F("in „{0}“", "in “{0}”", name));

        var frame = new Border
        {
            Width = ColumnWidth,
            Padding = new Thickness(8, 10, 8, 10),
            CornerRadius = new CornerRadius(MatTokens.Size.RadiusLg),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new DockPanel { Children = { Ui.Docked(head, Dock.Top), Ui.Docked(add, Dock.Bottom), cards } },
        };
        frame.Use(Border.BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(frame, name);
        return column with { Frame = frame };
    }

    private Card BuildCard(TaskRow row, DateOnly today, bool writable)
    {
        var task = row.Task;
        var check = TaskCells.CheckButton(task);
        check.IsEnabled = writable;
        check.Click += async (_, _) => await ToggleAsync(task);
        var title = new TextBlock { Text = task.Content, TextWrapping = TextWrapping.Wrap };
        var text = new StackPanel { Spacing = 4, Margin = new Thickness(8, 1, 0, 0), Children = { title } };
        var chips = TaskCells.Chips(row, showProject: false, today);
        if (task.Priority < 4)
        {
            chips.Children.Insert(0, TaskCells.Chip("alert", $"P{task.Priority.ToString(CultureInfo.InvariantCulture)}", TaskCells.PriorityColor(task.Priority)));
        }

        if (chips.Children.Count > 0)
        {
            text.Children.Add(chips);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(Ui.Cell(check, 0, 0));
        grid.Children.Add(Ui.Cell(text, 0, 1));
        var border = new Border
        {
            Child = grid,
            Padding = new Thickness(10, 10, 10, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(MatTokens.Size.Radius),
            Focusable = true,
            Cursor = writable ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
        };
        border.Use(Border.BackgroundProperty, "Mat.Surface");
        border.Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(border, task.Content);
        var card = new Card(row, border, check);
        border.GotFocus += (_, _) => border.Use(Border.BorderBrushProperty, "Mat.Accent");
        border.LostFocus += (_, _) => border.Use(Border.BorderBrushProperty, "Mat.Border");
        border.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            Opened?.Invoke(this, task);
        };
        border.KeyDown += async (_, e) => await OnCardKeyAsync(card, e);
        border.ContextFlyout = TaskMenu.For(task, () => Opened?.Invoke(this, task), RunAsync, this, Targets(task));
        if (writable)
        {
            border.PointerPressed += (_, e) => StartDrag(card, e);
            border.PointerMoved += (_, e) => MoveDrag(e);
            border.PointerReleased += async (_, e) => await EndDragAsync(e);
        }
        else
        {
            border.PointerPressed += (_, _) => border.Focus();
        }

        return card;
    }

    /// <summary>The columns a card can be moved to from its menu.</summary>
    private Func<IReadOnlyList<(string Name, Func<Task> Move)>> Targets(TaskItem task) => () =>
        [.. _shown.Where(column => !column.Holds(task)).Select(column => (column.Name, (Func<Task>)(() => MoveCardAsync(task.Id, column, null))))];

    private static MenuItem Item(string header, string icon, Func<Task> action, bool isEnabled = true) => new()
    {
        Header = header,
        Icon = new MatIcon { Icon = icon, Size = 16 },
        IsEnabled = isEnabled,
        Command = new TaskMenu.Command(action),
    };

    /// <summary>A flyout with the quick add of the page's list, its defaults those of the column or day (<see cref="TaskCalendar"/> uses it too).</summary>
    internal Flyout QuickAddFlyout(QuickAddDefaults defaults, string where) => QuickAddFlyouts.Make(defaults, where, Message, () => Changed?.Invoke(this, EventArgs.Empty));

    // ---- Moving --------------------------------------------------------------------------------------------------------

    private async Task OnCardKeyAsync(Card card, KeyEventArgs e)
    {
        var task = card.Row.Task;
        var column = _shown.First(c => c.Items.Contains(card));
        var index = column.Items.IndexOf(card);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                Opened?.Invoke(this, task);
                break;
            case Key.Space when LibraryService.CanWrite:
                e.Handled = true;
                await ToggleAsync(task);
                break;
            case Key.Left or Key.Right when alt && LibraryService.CanWrite:
            {
                e.Handled = true;
                var target = _shown.IndexOf(column) + (e.Key == Key.Left ? -1 : 1);
                if (target >= 0 && target < _shown.Count)
                {
                    await MoveCardAsync(task.Id, _shown[target], Math.Min(index, _shown[target].Items.Count));
                }

                break;
            }

            case Key.Up or Key.Down when alt && LibraryService.CanWrite:
            {
                e.Handled = true;
                var target = index + (e.Key == Key.Up ? -1 : 1);
                if (target >= 0 && target < column.Items.Count)
                {
                    await MoveCardAsync(task.Id, column, target);
                }

                break;
            }

            case Key.Up or Key.Down:
            {
                e.Handled = true;
                var next = index + (e.Key == Key.Up ? -1 : 1);
                if (next >= 0 && next < column.Items.Count)
                {
                    column.Items[next].Border.Focus();
                }

                break;
            }

            case Key.Left or Key.Right:
            {
                e.Handled = true;
                var next = _shown.IndexOf(column) + (e.Key == Key.Left ? -1 : 1);
                if (next >= 0 && next < _shown.Count && _shown[next].Items.Count > 0)
                {
                    _shown[next].Items[Math.Min(index, _shown[next].Items.Count - 1)].Border.Focus();
                }

                break;
            }
        }
    }

    /// <summary>A card into a column at a place (null: at its end): the section when it changes, then the order of that column.</summary>
    public async Task MoveCardAsync(string taskId, string? column, int? place)
    {
        if (_shown.FirstOrDefault(c => c.Name == column) is { } target)
        {
            await MoveCardAsync(taskId, target, place);
        }
    }

    private async Task MoveCardAsync(string taskId, Column target, int? place)
    {
        if (TaskService.Find(taskId) is not { } task)
        {
            return;
        }

        var order = target.Items.Select(card => card.Row.Task.Id).Where(id => id != taskId).ToList();
        order.Insert(Math.Clamp(place ?? order.Count, 0, order.Count), taskId);
        if (target.IsProject && target.Holds(task))
        {
            // in its own project a card has the place of the order of the page
            return;
        }

        var moved = await RunAsync(() => target.IsProject ? TaskService.MoveToProjectAsync(task, target.Project.Id) : TaskService.MoveToSectionAsync(task, target.Section?.Id, order));
        if (moved && Message is not null && !target.Holds(task))
        {
            Message.Show(F("„{0}“ ist jetzt in „{1}“.", "“{0}” is now in “{1}”.", task.Content, target.Name), InfoSeverity.Success);
        }

        Ui.Post(() => (CardOf(taskId) as InputElement)?.Focus());
    }

    private void StartDrag(Card card, PointerPressedEventArgs e)
    {
        card.Border.Focus();
        if (!e.GetCurrentPoint(card.Border).Properties.IsLeftButtonPressed || e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        _dragging = card;
        _dragStart = e.GetPosition(_columns);
    }

    private void MoveDrag(PointerEventArgs e)
    {
        if (_dragging is not { } card)
        {
            return;
        }

        var position = e.GetPosition(_columns);
        if (_drag is null && (Math.Abs(position.Y - _dragStart.Y) > TaskDrag.Threshold || Math.Abs(position.X - _dragStart.X) > TaskDrag.Threshold))
        {
            _drag = TaskDrag.Begin(card.Border, card.Row.Task, e, card.Row.Children);
            _drag.Cancelled += (_, _) => Highlight(null);
        }

        if (_drag is not { IsCancelled: false } drag)
        {
            return;
        }

        if (drag.Move(e))
        {
            Highlight(null);
            return;
        }

        var target = ColumnAt(position);
        Highlight(target);
        if (target is null)
        {
            drag.SetHint(null);
            drag.HideLine();
            return;
        }

        var place = PlaceIn(target, card, position);
        var from = _shown.First(c => c.Items.Contains(card));
        drag.SetHint(target == from ? null : target.Name);
        if (target.IsProject || target == from && place == from.Items.IndexOf(card))
        {
            drag.HideLine();
            return;
        }

        var others = target.Items.Where(other => other != card).ToList();
        var left = target.Cards.TranslatePoint(default, _columns) ?? default;
        var y = others.Count == 0 ? left.Y + 4
            : place < others.Count ? (others[place].Border.TranslatePoint(default, _columns)?.Y ?? 0) - target.Cards.Spacing / 2
            : (others[^1].Border.TranslatePoint(new Point(0, others[^1].Border.Bounds.Height), _columns)?.Y ?? 0) + target.Cards.Spacing / 2;
        drag.ShowLine(_columns, new Point(left.X, y), target.Cards.Bounds.Width);
    }

    private async Task EndDragAsync(PointerReleasedEventArgs e)
    {
        var card = _dragging;
        var drag = _drag;
        _dragging = null;
        _drag = null;
        if (card is null || drag is null)
        {
            return;
        }

        drag.End(e);
        Highlight(null);
        if (drag.IsCancelled || await drag.DropOnMenuAsync(RunAsync, Message))
        {
            return;
        }

        var position = e.GetPosition(_columns);
        if (ColumnAt(position) is not { } target)
        {
            return;
        }

        var place = PlaceIn(target, card, position);
        var from = _shown.First(c => c.Items.Contains(card));
        if (target == from && place == from.Items.IndexOf(card))
        {
            return;
        }

        await MoveCardAsync(card.Row.Task.Id, target, place);
    }

    /// <summary>The place a card would take in a column at <paramref name="position"/>: the number of the other cards whose middle is above it.</summary>
    private int PlaceIn(Column target, Card card, Point position)
        => target.Items.Where(other => other != card)
            .Count(other => other.Border.TranslatePoint(new Point(0, other.Border.Bounds.Height / 2), _columns) is { } middle && middle.Y < position.Y);

    private Column? ColumnAt(Point position)
        => _shown.FirstOrDefault(column => column.Frame.TranslatePoint(default, _columns) is { } origin
                                           && position.X >= origin.X && position.X <= origin.X + column.Frame.Bounds.Width);

    private void Highlight(Column? column)
    {
        if (_over == column)
        {
            return;
        }

        _over?.Frame.Use(Border.BackgroundProperty, "Mat.Surface2");
        _over = column;
        _over?.Frame.Use(Border.BackgroundProperty, "Mat.AccentSoft");
    }

    // ---- Changes -------------------------------------------------------------------------------------------------------

    private async Task ToggleAsync(TaskItem task)
    {
        TaskItem? result = null;
        if (await RunAsync(async () => result = await TaskService.CompleteAsync(task)) && result is not null && Message is not null)
        {
            Message.Show(result.IsCompleted ? F("„{0}“ ist erledigt.", "“{0}” is completed.", task.Content) : F("„{0}“ ist erledigt – nächster Termin {1}.", "“{0}” is completed – next date {1}.", task.Content, TaskFormat.Due(result, AppClock.Today)), InfoSeverity.Success);
        }
    }

    private async Task<bool> RunAsync(Func<Task> action)
    {
        var done = await TaskMenu.RunAsync(Message, action);
        if (done)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return done;
    }
}
