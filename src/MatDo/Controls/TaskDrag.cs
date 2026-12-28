using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Controls;

/// <summary>
/// A task in the hand (the drags of <see cref="TaskList"/>, <see cref="TaskBoard"/> and <see cref="TaskCalendar"/>): a card of it follows the pointer above
/// everything (the window's overlay layer, with a shadow) and says where it would go („→ Heute“, „→ Arbeit“); the place it left stays
/// faded; a line shows where it would land in a list or column. Over the menu the task can go onto Eingang, Heute or a project (<see cref="TaskSidebar"/>
/// marks the item): the drag does that move itself (<see cref="DropOnMenuAsync"/>). Esc puts the task back. Colours only from MatDesktop.
/// </summary>
internal sealed class TaskDrag
{
    /// <summary>How far the pointer goes before a press becomes a drag.</summary>
    public const double Threshold = 6;

    private const double GhostMaxWidth = 340;

    private static readonly Point GhostOffset = new(16, 14);

    private readonly Control _source;
    private readonly OverlayLayer? _layer;
    private readonly TopLevel? _topLevel;
    private readonly Border _ghost;
    private readonly StackPanel _hintRow;
    private readonly TextBlock _hintText;
    private readonly Border _line;
    private readonly TaskSidebar? _menu;
    private readonly Cursor? _cursor;
    private readonly double _opacity;
    private bool _ended;

    private TaskDrag(Control source, TaskItem task, int children)
    {
        Task = task;
        _source = source;
        _topLevel = TopLevel.GetTopLevel(source);
        _layer = OverlayLayer.GetOverlayLayer(source);
        _menu = _topLevel?.GetVisualDescendants().OfType<TaskSidebar>().FirstOrDefault();
        _cursor = source.Cursor;
        _opacity = source.Opacity;

        var title = new TextBlock { Text = task.Content, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold };
        var body = new StackPanel { Spacing = 4, Children = { title } };
        if (children > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = children == 1 ? T("mit 1 Unteraufgabe", "with 1 sub-task") : F("mit {0} Unteraufgaben", "with {0} sub-tasks", children.ToString(CultureInfo.InvariantCulture)),
                FontSize = MatTokens.Type.FsXs,
            }.Themed("MatText.Muted"));
        }

        _hintText = new TextBlock { FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        _hintText.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        var arrow = new MatIcon { Icon = "arrow-right", Size = 12, VerticalAlignment = VerticalAlignment.Center };
        arrow.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        _hintRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, IsVisible = false, Children = { arrow, _hintText } };
        body.Children.Add(_hintRow);

        var check = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 8, 0) };
        check.Use(Border.BorderBrushProperty, TaskCells.PriorityColor(task.Priority));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { check, Ui.Cell(body, 0, 1) } };

        _ghost = new Border
        {
            Child = grid,
            Width = Math.Clamp(source.Bounds.Width, 200, GhostMaxWidth),
            Padding = new Thickness(12, 10, 12, 10),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(MatTokens.Size.Radius),
            IsHitTestVisible = false,
            Opacity = 0.96,
        };
        _ghost.Use(Border.BackgroundProperty, "Mat.Surface");
        _ghost.Use(Border.BorderBrushProperty, "Mat.Accent");
        if (Overlay(source) is { } shadow)
        {
            _ghost.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 28, Color = Color.FromArgb((byte)(shadow.A * 0.7), shadow.R, shadow.G, shadow.B) });
        }

        _line = new Border { Height = 3, CornerRadius = new CornerRadius(2), IsHitTestVisible = false, IsVisible = false };
        _line.Use(Border.BackgroundProperty, "Mat.Accent");
    }

    /// <summary>The task in the hand.</summary>
    public TaskItem Task { get; }

    /// <summary>Esc was pressed: the task goes back, nothing moves.</summary>
    public bool IsCancelled { get; private set; }

    /// <summary>The item of the menu the task is over (<see cref="TaskSidebar.InboxKey"/>, <see cref="TaskSidebar.TodayKey"/>, <c>project:&lt;id&gt;</c>), or null.</summary>
    public string? MenuTarget { get; private set; }

    /// <summary>The drag that runs now (one at a time), for the tests.</summary>
    public static TaskDrag? Current { get; private set; }

    /// <summary>The card that follows the pointer (for the tests).</summary>
    public Control Ghost => _ghost;

    /// <summary>What the card says about the target, or null.</summary>
    public string? Hint => _hintRow.IsVisible ? _hintText.Text : null;

    /// <summary>The line where the task would land, if shown.</summary>
    public bool IsLineShown => _line.IsVisible;

    /// <summary>
    /// Takes a task into the hand: <paramref name="source"/> is its row, card or chip (it fades),
    /// <paramref name="children"/> the sub-tasks that go along.
    /// </summary>
    public static TaskDrag Begin(Control source, TaskItem task, PointerEventArgs e, int children = 0)
    {
        Current?.End();
        var drag = new TaskDrag(source, task, children);
        Current = drag;
        source.Opacity = 0.35;
        source.Cursor = new Cursor(StandardCursorType.DragMove);
        e.Pointer.Capture(source);
        if (drag._layer is { } layer)
        {
            layer.Children.Add(drag._line);
            layer.Children.Add(drag._ghost);
        }

        drag._topLevel?.AddHandler(InputElement.KeyDownEvent, drag.OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        drag.Move(e);
        return drag;
    }

    /// <summary>The pointer moved: the card follows it; true while it is over an item of the menu (the control then shows no place of its own).</summary>
    public bool Move(PointerEventArgs e)
    {
        if (_ended || IsCancelled)
        {
            return false;
        }

        if (_layer is { } layer)
        {
            var at = e.GetPosition(layer);
            // down right of the pointer (like a drag image of the system): what lies under the pointer – a menu item, the line – stays to be seen
            Canvas.SetLeft(_ghost, at.X + GhostOffset.X);
            Canvas.SetTop(_ghost, at.Y + GhostOffset.Y);
        }

        var target = _menu is { } menu ? menu.DropKeyAt(e.GetPosition(menu)) : null;
        if (target is not null && TaskDrops.Describe(Task, target) is null)
        {
            target = null;
        }

        MenuTarget = target;
        _menu?.ShowDrop(target);
        if (target is not null)
        {
            SetHint(TaskDrops.Describe(Task, target));
            HideLine();
            return true;
        }

        return false;
    }

    /// <summary>What the card says about where the task would go (null: nothing).</summary>
    public void SetHint(string? text)
    {
        _hintText.Text = text ?? "";
        _hintRow.IsVisible = text is { Length: > 0 };
    }

    /// <summary>Shows the line where the task would land: from <paramref name="start"/> (in <paramref name="relativeTo"/>) <paramref name="width"/> wide.</summary>
    public void ShowLine(Visual relativeTo, Point start, double width)
    {
        if (_layer is not { } layer || relativeTo.TranslatePoint(start, layer) is not { } at)
        {
            return;
        }

        Canvas.SetLeft(_line, at.X);
        Canvas.SetTop(_line, at.Y - _line.Height / 2);
        _line.Width = Math.Max(width, 24);
        _line.IsVisible = true;
    }

    public void HideLine() => _line.IsVisible = false;

    /// <summary>Drops the task on the item of the menu it is over (if any): the move runs through <paramref name="run"/>; true when it was dropped there.</summary>
    public async Task<bool> DropOnMenuAsync(Func<Func<Task>, Task<bool>> run, InfoBar? message)
    {
        var target = MenuTarget;
        if (IsCancelled || target is null || TaskDrops.Describe(Task, target) is not { } where)
        {
            return false;
        }

        var task = Task;
        if (await run(() => TaskDrops.DropAsync(task, target)) && message is not null)
        {
            message.Show(target == TaskSidebar.TodayKey ? F("„{0}“ ist jetzt für heute geplant.", "“{0}” is now planned for today.", task.Content) : F("„{0}“ ist jetzt in „{1}“.", "“{0}” is now in “{1}”.", task.Content, where), InfoSeverity.Success);
        }

        return true;
    }

    /// <summary>Lets go: the card and the line go, the source is itself again, the pointer free.</summary>
    public void End(PointerEventArgs? e = null)
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        _source.Opacity = _opacity;
        _source.Cursor = _cursor;
        e?.Pointer.Capture(null);
        _layer?.Children.Remove(_ghost);
        _layer?.Children.Remove(_line);
        _menu?.ShowDrop(null);
        _topLevel?.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        if (Current == this)
        {
            Current = null;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _ended)
        {
            return;
        }

        e.Handled = true;
        IsCancelled = true;
        MenuTarget = null;
        _source.Opacity = _opacity;
        _layer?.Children.Remove(_ghost);
        _layer?.Children.Remove(_line);
        _menu?.ShowDrop(null);
        Cancelled?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Esc was pressed (the control takes away its own marks).</summary>
    public event EventHandler? Cancelled;

    /// <summary>The colour of MatDesktop's overlay (the shadow's colour), from the theme of the source.</summary>
    private static Color? Overlay(Control source)
        => source.TryFindResource("Mat.Overlay", source.ActualThemeVariant, out var value) && value is ISolidColorBrush brush ? brush.Color : null;
}

/// <summary>What a task dropped on an item of the menu does: Eingang or a project = into it (<see cref="TaskService.MoveToProjectAsync"/>), Heute = today
/// (<see cref="TaskService.ScheduleOnAsync"/>, time and rule stay).</summary>
internal static class TaskDrops
{
    /// <summary>The name of the target as the card shows it, or null when the drop would change nothing (its own project, already today).</summary>
    public static string? Describe(TaskItem task, string key)
    {
        if (key == TaskSidebar.TodayKey)
        {
            return task.DueDate == AppClock.Today ? null : T("Heute", "Today");
        }

        var project = key == TaskSidebar.InboxKey ? ProjectService.Inbox() : TaskSidebar.ProjectIdOf(key) is { } id ? ProjectService.Find(id) : null;
        return project is null || project.Id == task.ProjectId ? null : ProjectService.NameOf(project);
    }

    public static async Task DropAsync(TaskItem task, string key)
    {
        if (key == TaskSidebar.TodayKey)
        {
            await TaskService.ScheduleOnAsync(task, AppClock.Today);
            return;
        }

        var project = key == TaskSidebar.InboxKey ? ProjectService.Inbox() : TaskSidebar.ProjectIdOf(key) is { } id ? ProjectService.Find(id) : null;
        if (project is null)
        {
            throw new BusinessException(T("Dieses Projekt gibt es nicht mehr.", "This project no longer exists."));
        }

        await TaskService.MoveToProjectAsync(task, project.Id);
    }

    /// <summary>A day as the card names it („Heute“, „Morgen“, „Fr. 11.12.“).</summary>
    public static string Day(DateOnly day)
    {
        var today = AppClock.Today;
        return day == today ? T("Heute", "Today") : day == today.AddDays(1) ? T("Morgen", "Tomorrow") : Dates.Short(day);
    }
}
