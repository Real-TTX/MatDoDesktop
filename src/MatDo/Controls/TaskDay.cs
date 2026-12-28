using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;

namespace MatDo.Controls;

/// <summary>
/// The timeline of Heute (as MatDo's page and the iPhone, laid out by the domain's <see cref="DayPlan"/>): at the left what has no time yet (the overdue tasks,
/// „Ohne Uhrzeit“), at the right the day – every task at its time, as high as it takes, tasks at the same time side by side, free time named between them, a line
/// at the time it is. A task dragged into the day gets that time (<see cref="TaskService.PlanAsync"/>: a repeating one only this once, one of a team that nobody
/// has becomes the person's), one dragged back to the left loses it; the lower edge of a task changes how long it takes. Keys: Alt+↑/↓ moves a task a quarter of
/// an hour, Alt+Shift+↑/↓ changes its length, Alt+→ puts one without a time at the next quarter from now, Alt+← takes one out of the day.
/// </summary>
internal sealed class TaskDay : UserControl
{
    private const double HoursWidth = 48;

    /// <summary>A little air between one task and the next.</summary>
    private const double Air = 2;

    /// <summary>Near the upper and lower edge a held task scrolls the day.</summary>
    private const double ScrollEdge = 36;

    private readonly StackPanel _tray = new() { Spacing = 8, Margin = new Thickness(10) };
    private readonly Border _trayFrame;
    private readonly Canvas _track = new() { ClipToBounds = false, Margin = new Thickness(HoursWidth, 10, 14, 10), Background = Brushes.Transparent };
    private readonly ScrollViewer _scroll;
    private readonly Border _place;
    private readonly TextBlock _placeText = new() { FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 4) };
    private readonly Canvas _now = new() { Height = 8, IsHitTestVisible = false };
    private readonly Border _nowLine = new() { Height = 1.5 };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _scroller = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly List<Entry> _entries = [];
    private readonly List<(Control Control, double Top, double Height)> _lines = [];
    private IReadOnlyList<TaskRow> _rows = [];
    private DayLayout<TaskRow> _layout = new(DayPlan.FirstMinute, DayPlan.LastMinute, 0, [], [], []);
    private DateOnly _day;
    private bool _scrolled;
    private Entry? _held;
    private Point _heldAt;
    private double _grip;
    private TaskDrag? _drag;
    private PointerEventArgs? _pointer;
    private Entry? _stretched;
    private int _length;

    public TaskDay()
    {
        _trayFrame = new Border { Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _tray }, CornerRadius = new CornerRadius(MatTokens.Size.RadiusLg), BorderThickness = new Thickness(1), Background = Brushes.Transparent };
        _trayFrame.Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(_trayFrame, T("Ohne Uhrzeit", "No time"));

        // the soft accent lets through what lies under it: a surface in between, so the time stays readable over free time and other tasks
        var tint = new Border { Child = _placeText, CornerRadius = new CornerRadius(MatTokens.Size.Radius - 1.5) }.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        _place = new Border { Child = tint, CornerRadius = new CornerRadius(MatTokens.Size.Radius), BorderThickness = new Thickness(1.5), IsHitTestVisible = false, IsVisible = false, ZIndex = 20 };
        _place.Use(Border.BackgroundProperty, "Mat.Surface");
        _place.Use(Border.BorderBrushProperty, "Mat.Accent");
        _placeText.Use(TextBlock.ForegroundProperty, "Mat.AccentText");

        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4) };
        dot.Use(Border.BackgroundProperty, "Mat.Accent");
        _nowLine.Use(Border.BackgroundProperty, "Mat.Accent");
        Canvas.SetLeft(dot, -4);
        Canvas.SetTop(_nowLine, 3.25);
        _now.Children.Add(dot);
        _now.Children.Add(_nowLine);
        _now.ZIndex = 10;

        _scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _track };
        var frame = new Border { Child = _scroll, CornerRadius = new CornerRadius(MatTokens.Size.RadiusLg), BorderThickness = new Thickness(1), ClipToBounds = true };
        frame.Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(frame, T("Zeitleiste", "Timeline"));
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("300,16,*"), Children = { _trayFrame, Ui.Cell(frame, 0, 2) } };

        _track.SizeChanged += (_, _) => Arrange();
        _scroll.SizeChanged += (_, _) => ScrollToNow();
        _clock.Tick += (_, _) => PlaceNow();
        _scroller.Tick += (_, _) => ScrollOn();
        AttachedToVisualTree += (_, _) =>
        {
            _scrolled = false;
            _clock.Start();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _clock.Stop();
            _scroller.Stop();
        };
    }

    public InfoBar? Message { get; set; }

    public event EventHandler<TaskItem>? Opened;

    public event EventHandler? Changed;

    /// <summary>A task as it is drawn: in the day (its block) or at the left (no block).</summary>
    private sealed record Entry(TaskRow Row, DayBlock<TaskRow>? Block, Border Border, TextBlock? Time);

    // ---- For tests -----------------------------------------------------------------------------------------------------

    /// <summary>The tasks in the day as „09:00–10:30 Bericht“.</summary>
    public IReadOnlyList<string> Timed => [.. _entries.Where(entry => entry.Block is not null).Select(entry => $"{entry.Time!.Text} {entry.Row.Task.Content}")];

    /// <summary>The tasks at the left (overdue ones first).</summary>
    public IReadOnlyList<string> Untimed => [.. _entries.Where(entry => entry.Block is null).Select(entry => entry.Row.Task.Content)];

    public Control? CardOf(string taskId) => _entries.FirstOrDefault(entry => entry.Row.Task.Id == taskId)?.Border;

    public IReadOnlyList<Button> Gaps => [.. _track.Children.OfType<Button>()];

    /// <summary>A point of the day at that time, in the coordinates of <paramref name="relativeTo"/>.</summary>
    public Point? PointOf(TimeOnly time, Visual relativeTo) => _track.TranslatePoint(new Point(60, _layout.TopOf(DayPlan.MinuteOf(time))), relativeTo);

    public bool IsPlaceShown => _place.IsVisible;

    // ---- Showing -------------------------------------------------------------------------------------------------------

    /// <summary>The day with its open tasks (on today the overdue ones, too).</summary>
    public void Show(DateOnly day, IReadOnlyList<TaskRow> rows)
    {
        if (_drag is not null || _stretched is not null)
        {
            return; // a task in the hand: what changed elsewhere is shown when it is let go
        }

        if (_day != day)
        {
            _scrolled = false;
        }

        _day = day;
        _rows = rows;
        var today = AppClock.Today;
        var writable = LibraryService.CanWrite;
        var timed = rows.Where(row => DayPlan.PlaceOf(row.Task, day, today) == DayPlace.Timed).ToList();
        var untimed = rows.Where(row => DayPlan.PlaceOf(row.Task, day, today) == DayPlace.Open).ToList();
        _layout = DayPlan.Layout(timed, row => new DaySpan(DayPlan.MinuteOf(row.Task.Time!.Value), row.Task.DurationMinutes), day == today ? NowMinute : null, DayScale.Default);

        _entries.Clear();
        _lines.Clear();
        _tray.Children.Clear();
        _track.Children.Clear();
        ShowTray([.. untimed.Where(row => row.Task.DueDate < day)], [.. untimed.Where(row => row.Task.DueDate == day)], writable);

        for (var minute = _layout.From; minute <= _layout.To; minute += 60)
        {
            var top = _layout.TopOf(minute);
            var line = new Border { Height = 1, IsHitTestVisible = false }.Use(Border.BackgroundProperty, "Mat.Border");
            Canvas.SetTop(line, top);
            _lines.Add((line, top, 1));
            _track.Children.Add(line);
            var hour = new TextBlock { Text = Dates.Time(DayPlan.TimeAt(minute % DayPlan.DayMinutes)), FontSize = MatTokens.Type.FsXs, Width = HoursWidth - 10, TextAlignment = TextAlignment.Right, IsHitTestVisible = false }.Themed("MatText.Muted");
            Canvas.SetLeft(hour, -HoursWidth);
            Canvas.SetTop(hour, top - 8);
            _track.Children.Add(hour);
        }

        foreach (var gap in _layout.Gaps)
        {
            var button = Gap(gap, writable);
            Canvas.SetTop(button, gap.Top + ((gap.Height - 28) / 2));
            _track.Children.Add(button);
        }

        foreach (var block in _layout.Blocks)
        {
            var entry = Block(block, writable);
            _entries.Add(entry);
            Canvas.SetTop(entry.Border, block.Top);
            _track.Children.Add(entry.Border);
        }

        _track.Children.Add(_place);
        _track.Children.Add(_now);
        _track.Height = _layout.Height;
        PlaceNow();
        Arrange();
        ScrollToNow();
    }

    private static int NowMinute => DayPlan.MinuteOf(TimeOnly.FromDateTime(AppClock.Now.DateTime));

    /// <summary>The widths: tasks at the same time share the day.</summary>
    private void Arrange()
    {
        var width = Math.Max(0, _track.Bounds.Width);
        foreach (var (line, _, _) in _lines)
        {
            line.Width = width;
        }

        foreach (var entry in _entries)
        {
            if (entry.Block is { } block)
            {
                var share = width / block.Columns;
                Canvas.SetLeft(entry.Border, share * block.Column);
                entry.Border.Width = Math.Max(0, share - (block.Column < block.Columns - 1 ? 4 : 0));
            }
        }

        _place.Width = width;
        _nowLine.Width = width;
    }

    private void PlaceNow()
    {
        _now.IsVisible = _day == AppClock.Today;
        Canvas.SetTop(_now, _layout.TopOf(NowMinute) - 4);
    }

    /// <summary>The first look at the day: the time it is in the upper third.</summary>
    private void ScrollToNow()
    {
        if (_scrolled || _scroll.Viewport.Height <= 0 || _layout.Height <= 0)
        {
            return;
        }

        _scrolled = true;
        _scroll.Offset = new Vector(0, Math.Max(0, _layout.TopOf(NowMinute) - (_scroll.Viewport.Height / 3)));
    }

    private void ShowTray(List<TaskRow> overdue, List<TaskRow> open, bool writable)
    {
        void Group(string title, string? hint, List<TaskRow> rows, string? colour)
        {
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(2, _tray.Children.Count > 0 ? 10 : 0, 0, 0) };
            var name = Ui.Text(title, weight: FontWeight.SemiBold);
            if (colour is not null)
            {
                name.Use(TextBlock.ForegroundProperty, colour);
            }

            heading.Children.Add(name);
            heading.Children.Add(Ui.Text(rows.Count.ToString(CultureInfo.InvariantCulture), "MatText.Muted"));
            if (hint is not null)
            {
                heading.Children.Add(Ui.Text(hint, "MatText.Muted", MatTokens.Type.FsXs));
            }

            _tray.Children.Add(heading);
            foreach (var row in rows)
            {
                var entry = Card(row, writable);
                _entries.Add(entry);
                _tray.Children.Add(entry.Border);
            }
        }

        if (overdue.Count > 0)
        {
            Group(T("Überfällig", "Overdue"), null, overdue, "Mat.DangerText");
        }

        Group(T("Ohne Uhrzeit", "No time"), open.Count > 0 && writable ? T("in den Tag ziehen", "drag into the day") : null, open, null);
        if (open.Count == 0)
        {
            var none = Ui.Text(T("Keine Aufgaben ohne Uhrzeit.", "No tasks without a time."), "MatText.Muted");
            none.Margin = new Thickness(2, 0, 0, 0);
            _tray.Children.Add(none);
        }
    }

    private Button Gap(DayGap gap, bool writable)
    {
        var start = DayPlan.TimeAt((gap.Start + DayPlan.Step - 1) / DayPlan.Step * DayPlan.Step);
        var button = Ui.Button("plus", F("{0} frei", "{0} free", Dates.Duration(gap.Minutes / 5 * 5))).Themed("MatButton.Ghost");
        button.Height = 28;
        button.Padding = new Thickness(8, 2);
        button.IsEnabled = writable;
        AutomationProperties.SetName(button, F("Aufgabe um {0} hinzufügen", "Add a task at {0}", Dates.Time(start)));
        button.Flyout = QuickAddFlyouts.Make(new QuickAddDefaults(DueDate: _day, DueTime: start), F("um {0}", "at {0}", Dates.Time(start)), Message, () => Changed?.Invoke(this, EventArgs.Empty));
        return button;
    }

    /// <summary>A task without a time (and an overdue one).</summary>
    private Entry Card(TaskRow row, bool writable)
    {
        var task = row.Task;
        var text = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = task.Content, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis } } };
        var details = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (task.DueDate < _day)
        {
            details.Children.Add(Ui.Colored(Dates.Relative(task.DueDate!.Value, _day), "Mat.DangerText", MatTokens.Type.FsXs));
        }

        if (task.DurationMinutes is { } minutes)
        {
            details.Children.Add(Ui.Text(Dates.Duration(minutes), "MatText.Muted", MatTokens.Type.FsXs));
        }

        AddMarks(details, row);
        if (details.Children.Count > 0)
        {
            text.Children.Add(details);
        }

        return Make(row, null, text, null, new Thickness(8, 7), writable, task.Content + (details.Children.Count > 0 ? ", " + TaskFormat.Due(task, AppClock.Today) : ""));
    }

    /// <summary>A task at its time.</summary>
    private Entry Block(DayBlock<TaskRow> block, bool writable)
    {
        var row = block.Row;
        var height = Math.Max(24, block.Height - Air);
        var wraps = height >= 62;
        var title = new TextBlock { Text = row.Task.Content, FontWeight = FontWeight.SemiBold, TextWrapping = wraps ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxLines = wraps ? Math.Max(1, (int)((height - 26) / 19)) : 1, TextTrimming = TextTrimming.CharacterEllipsis };
        var time = Ui.Text(Dates.Span(DayPlan.TimeAt(block.Span.Start), row.Task.DurationMinutes), "MatText.Muted", MatTokens.Type.FsXs);
        var details = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { time } };
        AddMarks(details, row);
        var entry = Make(row, block, new StackPanel { Children = { title, details } }, time, new Thickness(8, 3), writable, $"{time.Text} {row.Task.Content}");
        entry.Border.Height = height;
        return entry;
    }

    private static void AddMarks(StackPanel details, TaskRow row)
    {
        if (row.Task.IsRepeating)
        {
            var repeat = new MatIcon { Icon = "refresh", Size = 12, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
            ToolTip.SetTip(repeat, TaskFormat.Repeat(row.Task));
            details.Children.Add(repeat);
        }

        if (row.Project is { IsInbox: false } project)
        {
            details.Children.Add(TaskCells.DataChip(null, ProjectService.NameOf(project), project.Color));
        }
    }

    private Entry Make(TaskRow row, DayBlock<TaskRow>? block, Control text, TextBlock? time, Thickness padding, bool writable, string name)
    {
        var task = row.Task;
        var check = TaskCells.CheckButton(task);
        check.IsEnabled = writable;
        check.MinHeight = check.MinWidth = 0;
        check.Height = check.Width = 22;
        check.Padding = new Thickness(1);
        check.Margin = default;
        check.Click += async (_, _) => await ToggleAsync(task);
        text.Margin = new Thickness(8, 0, 0, 0);
        var body = new Panel { Children = { new DockPanel { Margin = padding, Children = { Ui.Docked(check, Dock.Left), text } } } };
        var border = new Border
        {
            Child = body,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(MatTokens.Size.Radius),
            ClipToBounds = true,
            Focusable = true,
            Cursor = writable ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
        };
        border.Use(Border.BackgroundProperty, task.Priority switch { 1 => "Mat.DangerBg", 2 => "Mat.WarningBg", 3 => "Mat.InfoBg", _ => "Mat.Surface2" });
        border.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        AutomationProperties.SetName(border, name);
        ToolTip.SetTip(border, name);
        var entry = new Entry(row, block, border, time);
        border.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            Opened?.Invoke(this, task);
        };
        border.GotFocus += (_, _) => border.Use(Border.BorderBrushProperty, "Mat.Accent");
        border.LostFocus += (_, _) => border.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        border.KeyDown += async (_, e) => await OnKeyAsync(entry, e);
        border.ContextFlyout = TaskMenu.For(task, () => Opened?.Invoke(this, task), RunAsync, this);
        if (!writable)
        {
            border.PointerPressed += (_, _) => border.Focus();
            return entry;
        }

        border.PointerPressed += (_, e) => Hold(entry, e);
        border.PointerMoved += (_, e) => Move(e);
        border.PointerReleased += async (_, e) => await LetGoAsync(e);
        border.PointerCaptureLost += (_, _) => Lost(entry);
        if (block is not null)
        {
            body.Children.Add(Edge(entry));
        }

        return entry;
    }

    /// <summary>The lower edge of a task in the day: dragged, it changes how long the task takes.</summary>
    private Border Edge(Entry entry)
    {
        var bar = new Border { Width = 28, Height = 3, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
        bar.Use(Border.BackgroundProperty, TaskCells.PriorityColor(entry.Row.Task.Priority));
        bar.Opacity = 0.55;
        var edge = new Border { Child = bar, Height = 9, VerticalAlignment = VerticalAlignment.Bottom, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeNorthSouth), Tag = "edge" };
        edge.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(edge).Properties.IsLeftButtonPressed)
            {
                return;
            }

            e.Handled = true;
            e.Pointer.Capture(edge);
            entry.Border.Focus();
            entry.Border.ZIndex = 5;
            _stretched = entry;
            _length = entry.Block!.Span.End - entry.Block.Span.Start;
        };
        edge.PointerMoved += (_, e) =>
        {
            if (_stretched != entry)
            {
                return;
            }

            e.Handled = true;
            var end = _layout.MinuteAt(e.GetPosition(_track).Y);
            _length = Math.Max(DayPlan.Step, end - entry.Block!.Span.Start);
            entry.Border.Height = Math.Max(24, _layout.TopOf(entry.Block.Span.Start + _length) - entry.Block.Top - Air);
            entry.Time!.Text = Dates.Span(DayPlan.TimeAt(entry.Block.Span.Start), _length);
        };
        edge.PointerReleased += async (_, e) =>
        {
            if (_stretched != entry)
            {
                return;
            }

            e.Handled = true;
            _stretched = null;
            e.Pointer.Capture(null);
            await StretchAsync(entry.Row.Task, _length);
        };
        edge.PointerCaptureLost += (_, _) =>
        {
            if (_stretched == entry)
            {
                _stretched = null;
                Refresh();
            }
        };
        return edge;
    }

    /// <summary>The control for the lower edge of a task (for the tests).</summary>
    public Control? EdgeOf(string taskId) => CardOf(taskId)?.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => border.Tag as string == "edge");

    private void Refresh() => Show(_day, _rows);

    // ---- Keys ----------------------------------------------------------------------------------------------------------

    private async Task OnKeyAsync(Entry entry, KeyEventArgs e)
    {
        var task = entry.Row.Task;
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var writable = LibraryService.CanWrite;
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                Opened?.Invoke(this, task);
                break;
            case Key.Space when writable:
                e.Handled = true;
                await ToggleAsync(task);
                break;
            case Key.Up or Key.Down when alt && writable && entry.Block is { } block:
                e.Handled = true;
                var by = e.Key == Key.Up ? -1 : 1;
                if (shift)
                {
                    await StretchAsync(task, Math.Clamp(Next(task.DurationMinutes ?? DayPlan.DefaultMinutes, by), DayPlan.Step, DayPlan.DayMinutes - block.Span.Start));
                }
                else
                {
                    await PlanAsync(task, DayPlan.TimeAt(Latest(Next(block.Span.Start, by))));
                }

                break;
            case Key.Right when alt && writable && entry.Block is null:
                e.Handled = true;
                await PlanAsync(task, DayPlan.TimeAt(Latest(Next(NowMinute, 1))));
                break;
            case Key.Left when alt && writable && entry.Block is not null:
                e.Handled = true;
                await PlanAsync(task, null);
                break;
        }
    }

    /// <summary>The next quarter of an hour in a direction.</summary>
    private static int Next(int minute, int by)
        => by < 0 ? (((minute + DayPlan.Step - 1) / DayPlan.Step) - 1) * DayPlan.Step : ((minute / DayPlan.Step) + 1) * DayPlan.Step;

    private static int Latest(int minute) => Math.Clamp(minute, 0, DayPlan.DayMinutes - DayPlan.Step);

    // ---- Dragging ------------------------------------------------------------------------------------------------------

    private void Hold(Entry entry, PointerPressedEventArgs e)
    {
        entry.Border.Focus();
        if (!e.GetCurrentPoint(entry.Border).Properties.IsLeftButtonPressed || e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        _held = entry;
        _heldAt = e.GetPosition(this);
        // a task of the day keeps the place it is held at, one from the left comes in just above the pointer
        _grip = entry.Block is null ? 12 : e.GetPosition(entry.Border).Y;
    }

    private void Move(PointerEventArgs e)
    {
        if (_held is not { } entry)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (_drag is null && (Math.Abs(position.Y - _heldAt.Y) > TaskDrag.Threshold || Math.Abs(position.X - _heldAt.X) > TaskDrag.Threshold))
        {
            _drag = TaskDrag.Begin(entry.Border, entry.Row.Task, e);
            _drag.Cancelled += (_, _) => ShowTarget(null);
        }

        if (_drag is not { IsCancelled: false } drag)
        {
            return;
        }

        _pointer = e;
        if (drag.Move(e))
        {
            ShowTarget(null);
            _scroller.Stop();
            return;
        }

        ShowTarget(TargetAt(e));
        var y = e.GetPosition(_scroll).Y;
        _scroller.IsEnabled = IsOver(_scroll, e) && (y < ScrollEdge || y > _scroll.Bounds.Height - ScrollEdge);
    }

    /// <summary>The day goes on while a task is held at its edge.</summary>
    private void ScrollOn()
    {
        if (_drag is null || _pointer is not { } pointer)
        {
            _scroller.Stop();
            return;
        }

        var y = pointer.GetPosition(_scroll).Y;
        var by = y < ScrollEdge ? -8 : y > _scroll.Bounds.Height - ScrollEdge ? 8 : 0;
        _scroll.Offset = new Vector(0, Math.Clamp(_scroll.Offset.Y + by, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
        ShowTarget(TargetAt(pointer));
    }

    private async Task LetGoAsync(PointerReleasedEventArgs e)
    {
        var entry = _held;
        var drag = _drag;
        var target = drag is null ? null : TargetAt(e);
        _held = null;
        _drag = null;
        _pointer = null;
        _scroller.Stop();
        if (entry is null || drag is null)
        {
            return;
        }

        drag.End(e);
        ShowTarget(null);
        if (drag.IsCancelled || await drag.DropOnMenuAsync(RunAsync, Message))
        {
            return;
        }

        if (target is { } to && Changes(entry.Row.Task, to.Time))
        {
            await PlanAsync(entry.Row.Task, to.Time);
        }
    }

    private void Lost(Entry entry)
    {
        if (_held != entry || _drag is not { } drag)
        {
            return;
        }

        // the system took the pointer away: the task stays where it was
        _held = null;
        _drag = null;
        _pointer = null;
        _scroller.Stop();
        drag.End();
        ShowTarget(null);
    }

    /// <summary>Where the task in the hand would go: a time of the day, or no time (the left side).</summary>
    private sealed record Target(TimeOnly? Time);

    private Target? TargetAt(PointerEventArgs e)
    {
        if (IsOver(_trayFrame, e))
        {
            return new Target(null);
        }

        return IsOver(_scroll, e) ? new Target(DayPlan.TimeAt(Latest(_layout.MinuteAt(e.GetPosition(_track).Y - _grip)))) : null;
    }

    private static bool IsOver(Control control, PointerEventArgs e) => new Rect(control.Bounds.Size).Contains(e.GetPosition(control));

    private bool Changes(TaskItem task, TimeOnly? time)
    {
        var planned = TaskRules.Plan(task, _day, time);
        return (planned.DueDate, planned.DueTime, planned.PlannedAt) != (task.DueDate, task.DueTime, task.PlannedAt);
    }

    private void ShowTarget(Target? target)
    {
        var task = _held?.Row.Task;
        if (task is null || target is null || !Changes(task, target.Time))
        {
            target = null;
        }

        var over = target is { Time: null };
        _trayFrame.Background = Brushes.Transparent;
        if (over)
        {
            _trayFrame.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        }

        _place.IsVisible = target is { Time: not null };
        if (target?.Time is { } time)
        {
            var start = DayPlan.MinuteOf(time);
            var top = _layout.TopOf(start);
            _placeText.Text = Dates.Span(time, task!.DurationMinutes);
            Canvas.SetTop(_place, top);
            _place.Height = Math.Max(26, _layout.TopOf(new DaySpan(start, task.DurationMinutes).End) - top);
        }

        _drag?.SetHint(target is null ? null : target.Time is { } at ? Dates.Time(at) : T("Ohne Uhrzeit", "No time"));
    }

    // ---- Changes -------------------------------------------------------------------------------------------------------

    /// <summary>A task onto a time of the day (null: none), as a drop does it; the focus stays on it.</summary>
    public async Task PlanAsync(TaskItem task, TimeOnly? time)
    {
        PlannedTask? planned = null;
        if (await RunAsync(async () => planned = await TaskService.PlanAsync(task, _day, time)) && planned is not null)
        {
            if (planned.Taken)
            {
                Message?.Show(F("Jetzt deine Aufgabe: „{0}“", "Now yours: “{0}”", task.Content), InfoSeverity.Success);
            }
            else if (planned.Once && time is { } at)
            {
                Message?.Show(F("„{0}“: nur diesmal um {1}.", "“{0}”: only this time at {1}.", task.Content, Dates.Time(at)), InfoSeverity.Success);
            }
        }

        FocusOn(task);
    }

    /// <summary>How long a task takes, as its lower edge says it.</summary>
    public async Task StretchAsync(TaskItem task, int minutes)
    {
        if (minutes == task.DurationMinutes)
        {
            Refresh();
            return;
        }

        await RunAsync(() => TaskService.SetDurationAsync(task, minutes));
        FocusOn(task);
    }

    private void FocusOn(TaskItem task) => Ui.Post(() => (CardOf(task.Id) as InputElement)?.Focus());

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
