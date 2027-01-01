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

namespace MatDo.Controls;

/// <summary>
/// The calendar of a project (its view „Kalender“, as MatDo's): a month (the weeks that hold it, Monday first) or a week (this computer remembers which,
/// <see cref="AppSettings.CalendarWeek"/>), paged with ‹ Heute ›; the tasks on their due day (time first, the check in the priority's colour), the later dates
/// of a repeating task dimmed with the repeat symbol (shown, not moved), the tasks without a date in a strip under it. A task dragged onto a day gets that
/// day – its time and repetition stay, so a repeating task moves only this date (<see cref="TaskService.ScheduleOnAsync"/>) –, onto the strip it loses its
/// date; Alt+←/→ moves the focused task a day, Alt+↑/↓ a week. A day's number opens the quick add with that day. Filter &amp; Labels shows all tasks in it.
/// </summary>
internal sealed class TaskCalendar : UserControl
{
    private readonly TextBlock _title = new() { FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _week = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 2, 0, 0) };
    private readonly ToggleButton _month = new() { Content = T("Monat", "Month"), MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly ToggleButton _weekMode = new() { Content = T("Woche", "Week"), MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Grid _grid = new();
    private readonly WrapPanel _undated = new() { Orientation = Orientation.Horizontal, ItemWidth = double.NaN };
    private readonly Border _strip;
    private readonly TextBlock _undatedTitle = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _addUndated = Ui.Button("plus", T("Aufgabe ohne Datum", "Task without date")).Themed("MatButton.Ghost");
    private readonly List<Day> _days = [];
    private readonly List<Chip> _chips = [];
    private TaskProject? _project;
    private TaskFilter? _filter;
    private Chip? _dragging;
    private Point _dragStart;
    private TaskDrag? _drag;
    private Border? _over;

    public TaskCalendar()
    {
        _week.Themed("MatText.Muted");
        var prev = Icon("chevron-left", T("Zurück", "Back"));
        var next = Icon("chevron-right", T("Weiter", "Next"));
        var today = Ui.Button("calendar", T("Heute", "Today"));
        prev.Click += (_, _) => Page(-1);
        next.Click += (_, _) => Page(1);
        today.Click += (_, _) =>
        {
            Anchor = AppClock.Today;
            Refresh();
        };
        _month.Click += (_, _) => SetWeek(false);
        _weekMode.Click += (_, _) => SetWeek(true);
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _month, _weekMode } };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(Ui.Docked(modes, Dock.Right));
        bar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { prev, today, next, new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), Children = { _title, _week } } } });

        var stripHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { Ui.Docked(_addUndated, Dock.Right), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "calendar", Size = 16 }, _undatedTitle } } } };
        _strip = new Border
        {
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(12, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(MatTokens.Size.RadiusLg),
            Child = new StackPanel { Children = { stripHead, _undated } },
        };
        _strip.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        AutomationProperties.SetName(_strip, T("Ohne Datum", "No date"));

        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(MatTokens.Size.RadiusLg), ClipToBounds = true, Child = _grid };
        frame.Use(Border.BorderBrushProperty, "Mat.Border");
        frame.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            // the room at the right is the scroll bar's: it lies over the content
            Content = new StackPanel { Margin = new Thickness(0, 4, 14, 12), Children = { bar, frame, _strip } },
        };
    }

    public InfoBar? Message { get; set; }

    public event EventHandler<TaskItem>? Opened;

    public event EventHandler? Changed;

    /// <summary>The day whose month or week is shown.</summary>
    public DateOnly Anchor { get; set; } = AppClock.Today;

    public string Mode => SettingsService.Get().CalendarWeek ? ProjectCalendar.Week : ProjectCalendar.Month;

    private sealed record Day(CalendarDay Value, Border Cell, StackPanel Items, Button Number);

    private sealed record Chip(TaskItem Task, DateOnly? Date, bool Occurrence, Border Border);

    // ---- For tests -----------------------------------------------------------------------------------------------------

    public string Title => _title.Text ?? "";

    public IReadOnlyList<string> TasksOn(DateOnly day) => [.. _chips.Where(chip => chip.Date == day).Select(chip => (chip.Occurrence ? "↻ " : "") + chip.Task.Content)];

    public IReadOnlyList<string> Undated => [.. _chips.Where(chip => chip.Date is null).Select(chip => chip.Task.Content)];

    public int DayCount => _days.Count;

    public Button? NumberOf(DateOnly day) => _days.FirstOrDefault(d => d.Value.Date == day)?.Number;

    public Control? ChipOf(string taskId, DateOnly? day) => _chips.FirstOrDefault(chip => chip.Task.Id == taskId && chip.Date == day && !chip.Occurrence)?.Border;

    // ---- Showing -------------------------------------------------------------------------------------------------------

    public void Show(TaskProject project)
    {
        _project = project;
        _filter = null;
        Refresh();
    }

    /// <summary>The tasks of every project that match the filter.</summary>
    public void Show(TaskFilter filter)
    {
        _project = null;
        _filter = filter;
        Refresh();
    }

    public void Refresh()
    {
        if (_project is null && _filter is null)
        {
            return;
        }

        var mode = Mode;
        var week = mode == ProjectCalendar.Week;
        _month.IsChecked = !week;
        _weekMode.IsChecked = week;
        var (days, undated) = _project is null ? TaskService.CalendarOf(_filter!, mode, Anchor) : TaskService.CalendarOf(_project.Id, mode, Anchor);
        var (from, to) = ProjectCalendar.Range(mode, Anchor);
        _title.Text = week && from.Month != to.Month ? $"{Dates.Short(from)} – {Dates.Short(to)} {to.Year.ToString(CultureInfo.InvariantCulture)}" : MonthYear(week ? from : Anchor);
        _week.Text = week ? F("KW {0}", "Week {0}", ProjectCalendar.WeekNumber(from).ToString(CultureInfo.InvariantCulture)) : "";
        var today = AppClock.Today;
        var writable = LibraryService.CanWrite;

        _days.Clear();
        _chips.Clear();
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*");
        var weeks = days.Count / 7;
        if (!week)
        {
            _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var i = 0; i < 7; i++)
            {
                var head = new TextBlock { Text = Weekday(days[i].Date).ToUpper(CultureInfo.CurrentCulture), FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 6) }.Themed("MatText.Muted");
                var headCell = new Border { Child = head };
                headCell.Use(Border.BackgroundProperty, "Mat.Surface2");
                _grid.Children.Add(Ui.Cell(headCell, 0, i));
            }
        }

        var top = week ? 0 : 1;
        for (var w = 0; w < weeks; w++)
        {
            _grid.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Auto)));
            for (var i = 0; i < 7; i++)
            {
                var day = days[w * 7 + i];
                var built = BuildDay(day, week, i, w + top, today, writable);
                _days.Add(built);
                _grid.Children.Add(Ui.Cell(built.Cell, w + top, i));
            }
        }

        _undated.Children.Clear();
        _undatedTitle.Text = F("Ohne Datum · {0}", "No date · {0}", undated.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var row in undated)
        {
            var chip = BuildChip(row, null, occurrence: false, writable, strip: true);
            _undated.Children.Add(chip.Border);
        }

        _addUndated.IsEnabled = writable;
        _addUndated.Flyout = QuickAddFlyouts.Make(new QuickAddDefaults(ProjectId: _project?.Id), T("ohne Datum", "without date"), Message, () => Changed?.Invoke(this, EventArgs.Empty));
    }

    private Day BuildDay(CalendarDay day, bool week, int column, int row, DateOnly today, bool writable)
    {
        var number = new TextBlock { Text = day.Date.Day.ToString(CultureInfo.InvariantCulture), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var circle = new Border { MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(12), Padding = new Thickness(4, 0), Child = number };
        if (day.IsToday)
        {
            circle.Use(Border.BackgroundProperty, "Mat.Accent");
            number.Use(TextBlock.ForegroundProperty, "Mat.OnAccent");
        }
        else if (!day.InPeriod)
        {
            number.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        }

        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (week)
        {
            label.Children.Add(new TextBlock { Text = Weekday(day.Date), VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
        }

        label.Children.Add(circle);
        var button = new Button { Content = label, Padding = new Thickness(4, 2), IsEnabled = writable, HorizontalAlignment = HorizontalAlignment.Left }.Themed("MatButton.Ghost");
        var name = Dates.Long(day.Date, withYear: true);
        AutomationProperties.SetName(button, F("Aufgabe am {0} hinzufügen", "Add task on {0}", name));
        ToolTip.SetTip(button, T("Aufgabe an diesem Tag hinzufügen", "Add a task on this day"));
        button.Flyout = QuickAddFlyouts.Make(new QuickAddDefaults(ProjectId: _project?.Id, DueDate: day.Date), F("am {0}", "on {0}", Dates.Short(day.Date)), Message, () => Changed?.Invoke(this, EventArgs.Empty));

        var items = new StackPanel { Spacing = 3 };
        foreach (var item in day.Items)
        {
            items.Children.Add(BuildChip(item.Row, day.Date, item.Occurrence, writable, strip: false).Border);
        }

        var cell = new Border
        {
            MinHeight = week ? 260 : 104,
            Padding = new Thickness(4, 4, 4, 8),
            BorderThickness = new Thickness(column > 0 ? 1 : 0, row > 0 ? 1 : 0, 0, 0),
            Child = new StackPanel { Spacing = 4, Children = { button, items } },
            Tag = day.Date,
        };
        cell.Use(Border.BorderBrushProperty, "Mat.Border");
        cell.Use(Border.BackgroundProperty, day.InPeriod ? "Mat.Surface" : "Mat.Surface2");
        AutomationProperties.SetName(cell, name);
        return new Day(day, cell, items, button);
    }

    private Chip BuildChip(TaskRow row, DateOnly? date, bool occurrence, bool writable, bool strip)
    {
        var task = row.Task;
        // the title takes what is left of the day and is cut there
        var content = new DockPanel();
        var gap = new Thickness(0, 0, 5, 0);
        if (occurrence)
        {
            content.Children.Add(new MatIcon { Icon = "refresh", Size = 13, Margin = gap, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, TaskCells.PriorityColor(task.Priority)));
        }
        else
        {
            var check = TaskCells.CheckButton(task);
            check.IsEnabled = writable;
            // compact in a day: no room of a full button around the circle
            check.MinHeight = check.MinWidth = 0;
            check.Height = check.Width = 20;
            check.Padding = new Thickness(1);
            check.Margin = gap;
            check.VerticalAlignment = VerticalAlignment.Center;
            check.Click += async (_, _) => await ToggleAsync(task);
            content.Children.Add(check);
        }

        // a later date is at the task's own time, whatever this one was moved to
        var due = occurrence ? task.DueTime : task.Time;
        if (due is { } time && !strip)
        {
            content.Children.Add(new TextBlock { Text = time.ToString("HH:mm", CultureInfo.InvariantCulture), FontSize = MatTokens.Type.FsXs, Margin = gap, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
        }

        content.Children.Add(new TextBlock { Text = task.Content, FontSize = strip ? MatTokens.Type.FsSm : MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var border = new Border
        {
            Child = content,
            Padding = new Thickness(4, 2, 6, 2),
            Margin = strip ? new Thickness(0, 0, 6, 6) : default,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(MatTokens.Size.RadiusSm),
            Focusable = true,
            Opacity = occurrence ? 0.62 : 1,
            Cursor = writable && !occurrence ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
        };
        border.Use(Border.BackgroundProperty, task.Priority switch { 1 => "Mat.DangerBg", 2 => "Mat.WarningBg", 3 => "Mat.InfoBg", _ => "Mat.Surface2" });
        border.Use(Border.BorderBrushProperty, "Mat.Border");
        var when = due is { } at ? $"{at:HH\\:mm} " : "";
        AutomationProperties.SetName(border, occurrence ? when + F("{0} (Wiederholung)", "{0} (repeat)", task.Content) : when + task.Content);
        ToolTip.SetTip(border, _project is null && row.Project is { } project ? $"{task.Content} · {ProjectService.NameOf(project)}" : task.Content);
        var chip = new Chip(task, date, occurrence, border);
        _chips.Add(chip);
        border.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            Opened?.Invoke(this, task);
        };
        border.GotFocus += (_, _) => border.Use(Border.BorderBrushProperty, "Mat.Accent");
        border.LostFocus += (_, _) => border.Use(Border.BorderBrushProperty, "Mat.Border");
        border.KeyDown += async (_, e) => await OnChipKeyAsync(chip, e);
        if (occurrence)
        {
            border.PointerPressed += (_, _) => border.Focus();
            return chip;
        }

        border.ContextFlyout = TaskMenu.For(task, () => Opened?.Invoke(this, task), RunAsync, this);
        if (writable)
        {
            border.PointerPressed += (_, e) => StartDrag(chip, e);
            border.PointerMoved += (_, e) => MoveDrag(e);
            border.PointerReleased += async (_, e) => await EndDragAsync(e);
        }
        else
        {
            border.PointerPressed += (_, _) => border.Focus();
        }

        return chip;
    }

    // ---- Paging --------------------------------------------------------------------------------------------------------

    public void Page(int by)
    {
        Anchor = ProjectCalendar.Step(Mode, Anchor, by);
        Refresh();
    }

    public void SetWeek(bool week)
    {
        SettingsService.Remember(settings => settings with { CalendarWeek = week });
        Refresh();
    }

    // ---- Moving --------------------------------------------------------------------------------------------------------

    private async Task OnChipKeyAsync(Chip chip, KeyEventArgs e)
    {
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                Opened?.Invoke(this, chip.Task);
                break;
            case Key.Space when !chip.Occurrence && LibraryService.CanWrite:
                e.Handled = true;
                await ToggleAsync(chip.Task);
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when alt && !chip.Occurrence && chip.Date is { } day && LibraryService.CanWrite:
                e.Handled = true;
                await MoveToAsync(chip.Task, day.AddDays(e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -7, _ => 7 }));
                break;
        }
    }

    /// <summary>A task onto a day (null: no date), as a drop does it; the focus stays on it.</summary>
    public async Task MoveToAsync(TaskItem task, DateOnly? day)
    {
        if (await RunAsync(() => TaskService.ScheduleOnAsync(task, day)) && Message is not null)
        {
            Message.Show(day is { } d ? F("„{0}“ ist jetzt am {1}.", "“{0}” is now on {1}.", task.Content, Dates.Short(d)) : F("„{0}“ hat kein Datum mehr.", "“{0}” has no date anymore.", task.Content), InfoSeverity.Success);
        }

        Ui.Post(() => (ChipOf(task.Id, day) as InputElement)?.Focus());
    }

    private void StartDrag(Chip chip, PointerPressedEventArgs e)
    {
        chip.Border.Focus();
        if (!e.GetCurrentPoint(chip.Border).Properties.IsLeftButtonPressed || e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        _dragging = chip;
        _dragStart = e.GetPosition(this);
    }

    private void MoveDrag(PointerEventArgs e)
    {
        if (_dragging is not { } chip)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (_drag is null && (Math.Abs(position.Y - _dragStart.Y) > TaskDrag.Threshold || Math.Abs(position.X - _dragStart.X) > TaskDrag.Threshold))
        {
            _drag = TaskDrag.Begin(chip.Border, chip.Task, e);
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

        var target = TargetAt(position);
        Highlight(target);
        var day = target is null || target == _strip ? (DateOnly?)null : (DateOnly)target.Tag!;
        drag.SetHint(target is null || day == chip.Date ? null : day is { } d ? TaskDrops.Day(d) : T("Kein Datum", "No date"));
    }

    private async Task EndDragAsync(PointerReleasedEventArgs e)
    {
        var chip = _dragging;
        var drag = _drag;
        _dragging = null;
        _drag = null;
        if (chip is null || drag is null)
        {
            return;
        }

        drag.End(e);
        Highlight(null);
        if (drag.IsCancelled || await drag.DropOnMenuAsync(RunAsync, Message))
        {
            return;
        }

        var target = TargetAt(e.GetPosition(this));
        if (target is null)
        {
            return;
        }

        var day = target == _strip ? (DateOnly?)null : (DateOnly)target.Tag!;
        if (day != chip.Date)
        {
            await MoveToAsync(chip.Task, day);
        }
    }

    /// <summary>The day under the pointer, or the strip of the tasks without a date.</summary>
    private Border? TargetAt(Point position)
    {
        bool Inside(Control control) => control.TranslatePoint(default, this) is { } origin
                                        && position.X >= origin.X && position.X <= origin.X + control.Bounds.Width
                                        && position.Y >= origin.Y && position.Y <= origin.Y + control.Bounds.Height;
        return _days.FirstOrDefault(day => Inside(day.Cell))?.Cell ?? (Inside(_strip) ? _strip : null);
    }

    private void Highlight(Border? target)
    {
        if (_over == target)
        {
            return;
        }

        if (_over is not null)
        {
            if (_over == _strip)
            {
                _over.Background = null;
            }
            else
            {
                _over.Use(Border.BackgroundProperty, _days.First(day => day.Cell == _over).Value.InPeriod ? "Mat.Surface" : "Mat.Surface2");
            }
        }

        _over = target;
        _over?.Use(Border.BackgroundProperty, "Mat.AccentSoft");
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

    private static Button Icon(string icon, string name)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 16 }, Padding = new Thickness(6) }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    /// <summary>"Dezember 2026" / "December 2026" (the domain's names, in the language of the app).</summary>
    private static string MonthYear(DateOnly date) => Dates.MonthYear(date);

    /// <summary>"Mo." / "Mon".</summary>
    private static string Weekday(DateOnly date) => Dates.WeekdayShort(date);
}
