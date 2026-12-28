using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;

namespace MatDo.Controls;

/// <summary>
/// The date of a task in one panel, like MatDo's <c>_DuePop</c>: presets (Heute, Morgen, Wochenende, Nächste Woche, Kein Datum), the day, the time, how long it takes and the
/// repetition – the presets of the day (<see cref="Recurrence.Presets"/>) or a rule of one's own: every n days / weeks / months / years, weekdays, the day of
/// the month, from the check-off, until a day. The summary above says it in words ("Morgen 09:30 · Jeden Montag").
/// </summary>
internal sealed class DuePanel : UserControl
{
    private const string NoRepeat = "";
    private const string OwnRule = "own";

    private readonly TextBlock _summary = new() { FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap };
    private readonly CalendarDatePicker _date = new() { Watermark = T("Kein Datum", "No date"), SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern, MinWidth = 160 };
    private readonly TextBox _time = new() { Watermark = T("Uhrzeit, z. B. 09:30", "Time, e.g. 09:30"), Width = 170 };
    private readonly ComboBox _duration = new() { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _repeat = new() { MinWidth = 260 };
    private readonly StackPanel _own = new() { Spacing = 8, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    private readonly NumericUpDown _every = new() { Minimum = 1, Maximum = 365, Value = 1, Increment = 1, FormatString = "0", Width = 120 };
    private readonly ComboBox _unit = new() { Width = 140, ItemsSource = new[] { T("Tage", "Days"), T("Wochen", "Weeks"), T("Monate", "Months"), T("Jahre", "Years") }, SelectedIndex = 1 };
    private readonly WrapPanel _weekdays = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6 };
    private readonly ComboBox _monthPart = new() { MinWidth = 260, IsVisible = false };
    private readonly CheckBox _fromDone = new() { Content = T("Ab Erledigung zählen", "Count from completion") };
    private readonly CalendarDatePicker _until = new() { Watermark = T("ohne Ende", "no end"), SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern, MinWidth = 160 };
    private readonly List<(string Value, string Label)> _presets = [];
    private bool _loading;

    public DuePanel()
    {
        AutomationProperties.SetName(_date, T("Datum", "Date"));
        AutomationProperties.SetName(_time, T("Uhrzeit", "Time"));
        AutomationProperties.SetName(_duration, T("Dauer", "Duration"));
        AutomationProperties.SetName(_repeat, T("Wiederholung", "Repeat"));
        AutomationProperties.SetName(_every, T("Alle", "Every"));
        AutomationProperties.SetName(_unit, T("Einheit", "Unit"));
        AutomationProperties.SetName(_until, T("Bis", "Until"));
        var presets = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (var (label, icon, days) in new (string, string, Func<DateOnly, DateOnly?>)[]
                 {
                     (T("Heute", "Today"), "calendar", today => today),
                     (T("Morgen", "Tomorrow"), "sun", today => today.AddDays(1)),
                     (T("Wochenende", "Weekend"), "home", today => today.AddDays(((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7)),
                     (T("Nächste Woche", "Next week"), "arrow-right", today => today.AddDays((((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7) is 0 ? 7 : ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7)),
                     (T("Kein Datum", "No date"), "x", _ => null),
                 })
        {
            var button = Ui.Button(icon, label);
            button.Click += (_, _) => SetDate(days(AppClock.Today));
            presets.Children.Add(button);
        }

        for (var day = 1; day <= 7; day++)
        {
            var box = new ToggleButton { Content = Dates.WeekdayName(day)[..2], Tag = day, MinWidth = 40 };
            AutomationProperties.SetName(box, Dates.WeekdayName(day));
            box.IsCheckedChanged += (_, _) => Changed();
            _weekdays.Children.Add(box);
        }

        _date.SelectedDateChanged += (_, _) =>
        {
            if (!_loading)
            {
                FillPresets(CurrentRule());
                Changed();
            }
        };
        _time.TextChanged += (_, _) => Changed();
        _duration.SelectionChanged += (_, _) => Changed();
        _repeat.SelectionChanged += (_, _) =>
        {
            _own.IsVisible = _repeat.SelectedItem is ComboBoxItem { Tag: OwnRule };
            Changed();
        };
        _every.ValueChanged += (_, _) => Changed();
        _unit.SelectionChanged += (_, _) => Changed();
        _monthPart.SelectionChanged += (_, _) => Changed();
        _fromDone.IsCheckedChanged += (_, _) => Changed();
        _until.SelectedDateChanged += (_, _) => Changed();

        _own.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Ui.Text(T("Alle", "Every")), _every, _unit } });
        _own.Children.Add(_weekdays);
        _own.Children.Add(_monthPart);
        _own.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _fromDone, Ui.Text(T("bis", "until")), _until } });
        Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                _summary,
                presets,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _date, _time, _duration } },
                _repeat,
                _own,
            },
        };
    }

    private (DateOnly?, TimeOnly?, string?) _loaded;
    private TimeOnly? _plannedAt;

    public CalendarDatePicker DateBox => _date;

    public TextBox TimeBox => _time;

    public ComboBox RepeatBox => _repeat;

    public ComboBox DurationBox => _duration;

    /// <summary>How long a task takes, as MatDo offers it (DuePopModel.Durations), in minutes.</summary>
    internal static readonly int[] Durations = [5, 10, 15, 20, 30, 45, 60, 75, 90, 120, 150, 180, 240, 300, 360, 480];

    /// <summary>How long it takes (null: not said); it stands without a date too.</summary>
    public int? Minutes => (_duration.SelectedItem as ComboBoxItem)?.Tag as int?;

    public string Summary => _summary.Text ?? "";

    /// <summary>The day chosen.</summary>
    public DateOnly? Date => _date.SelectedDate is { } date ? DateOnly.FromDateTime(date) : null;

    /// <param name="plannedAt">The time of just this occurrence of a repeating task (it was moved in the timeline), or null.</param>
    public void Load(DateOnly? date, TimeOnly? time, string? rule, int? minutes = null, TimeOnly? plannedAt = null)
    {
        _loading = true;
        _loaded = (date, time, rule);
        _plannedAt = plannedAt;
        // those offered, and the one the task has (a text or the timeline may say any); a list that keeps none shows none
        _duration.IsVisible = LibraryService.PlansDays;
        _duration.ItemsSource = new List<ComboBoxItem> { new() { Content = T("Dauer offen", "No duration") } }
            .Concat(Durations.Concat(minutes is { } own ? [own] : []).Distinct().Order().Select(length => new ComboBoxItem { Content = Dates.Duration(length), Tag = length })).ToList();
        _duration.SelectedItem = ((IEnumerable<ComboBoxItem>)_duration.ItemsSource).First(item => item.Tag as int? == minutes);
        _date.SelectedDate = date?.ToDateTime(TimeOnly.MinValue);
        _time.Text = time is { } t ? Dates.Time(t) : "";
        _loading = false;
        FillPresets(rule);
        Changed();
    }

    /// <summary>Sets the day (a preset); a repeating rule keeps its kind.</summary>
    public void SetDate(DateOnly? date)
    {
        _date.SelectedDate = date?.ToDateTime(TimeOnly.MinValue);
        if (date is null)
        {
            _time.Text = "";
            FillPresets(null);
        }

        Changed();
    }

    /// <summary>What the panel says: the day, the time, the rule – or the field and sentence of a mistake.</summary>
    public (DateOnly? Date, TimeOnly? Time, string? Rule, string? ErrorField, string? Error) Read()
    {
        var date = Date;
        TimeOnly? time = null;
        var timeText = (_time.Text ?? "").Trim();
        if (timeText.Length > 0)
        {
            time = Dates.ParseTime(timeText.Replace('.', ':'));
            if (time is null)
            {
                return (date, null, null, "DueTime", T("Die Uhrzeit ist eine Zeit wie 09:30.", "Enter a time like 09:30."));
            }
        }

        var rule = CurrentRule();
        if (rule is not null && date is null)
        {
            date = Recurrence.FirstOnOrAfter(rule, AppClock.Today);
        }

        return (date, time, rule, null, null);
    }

    /// <summary>The rule of the panel now (null: no repetition).</summary>
    public string? CurrentRule()
    {
        if (_repeat.SelectedItem is not ComboBoxItem { Tag: string tag } || tag == NoRepeat)
        {
            return null;
        }

        if (tag != OwnRule)
        {
            return tag;
        }

        var n = (int)(_every.Value ?? 1);
        var kind = _unit.SelectedIndex switch { 0 => 'd', 2 => 'm', 3 => 'y', _ => 'w' };
        var rule = $"{kind}:{n.ToString(CultureInfo.InvariantCulture)}";
        if (kind == 'w')
        {
            var days = _weekdays.Children.OfType<ToggleButton>().Where(box => box.IsChecked == true).Select(box => (int)box.Tag!).ToList();
            if (days.Count > 0)
            {
                rule += ":" + string.Join(',', days);
            }
        }
        else if (kind == 'm' && _monthPart.SelectedItem is ComboBoxItem { Tag: string part })
        {
            rule += ":" + part;
        }

        if (_fromDone.IsChecked == true)
        {
            rule += ";c";
        }

        if (_until.SelectedDate is { } until)
        {
            rule += ";u=" + DateOnly.FromDateTime(until).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return Recurrence.IsValid(rule) ? rule : null;
    }

    /// <summary>The choices of the repetition for the day chosen (the presets name its weekday and day of the month).</summary>
    private void FillPresets(string? rule)
    {
        _loading = true;
        var due = Date ?? AppClock.Today;
        _presets.Clear();
        _presets.AddRange(Recurrence.Presets(due));
        var items = new List<ComboBoxItem> { new() { Content = T("Keine Wiederholung", "No repeat"), Tag = NoRepeat } };
        items.AddRange(_presets.Select(preset => new ComboBoxItem { Content = preset.Label, Tag = preset.Value }));
        items.Add(new ComboBoxItem { Content = T("Eigene Regel …", "Custom rule …"), Tag = OwnRule });
        _repeat.ItemsSource = items;
        _monthPart.ItemsSource = Recurrence.MonthParts(due).Select(part => new ComboBoxItem { Content = part.Label, Tag = part.Part }).ToList();
        _monthPart.SelectedIndex = 0;

        var parsed = Recurrence.Parse(rule);
        if (parsed is null)
        {
            _repeat.SelectedIndex = 0;
        }
        else if (items.FirstOrDefault(item => item.Tag as string == parsed.ToString()) is { } preset)
        {
            _repeat.SelectedItem = preset;
        }
        else
        {
            _repeat.SelectedItem = items[^1];
            _every.Value = parsed.Every;
            _unit.SelectedIndex = parsed.Kind switch { 'd' => 0, 'm' => 2, 'y' => 3, _ => 1 };
            foreach (var box in _weekdays.Children.OfType<ToggleButton>())
            {
                box.IsChecked = parsed.Days.Contains((int)box.Tag!);
            }

            var part = parsed.LastDay ? "L" : parsed.Nth is { } nth ? $"{(nth == -1 ? "L" : nth.ToString(CultureInfo.InvariantCulture))}x{parsed.NthDay}" : parsed.MonthDay?.ToString(CultureInfo.InvariantCulture);
            if (_monthPart.ItemsSource is IEnumerable<ComboBoxItem> parts && parts.FirstOrDefault(item => item.Tag as string == part) is { } chosen)
            {
                _monthPart.SelectedItem = chosen;
            }

            _fromDone.IsChecked = parsed.FromDone;
            _until.SelectedDate = parsed.Until?.ToDateTime(TimeOnly.MinValue);
        }

        _own.IsVisible = _repeat.SelectedItem is ComboBoxItem { Tag: OwnRule };
        _loading = false;
    }

    private void Changed()
    {
        if (_loading)
        {
            return;
        }

        var weekly = _unit.SelectedIndex == 1;
        _weekdays.IsVisible = weekly;
        _monthPart.IsVisible = _unit.SelectedIndex == 2;
        var (date, time, rule, _, _) = Read();
        var text = date is null ? T("Kein Datum", "No date") : Dates.Relative(date.Value, time, Minutes, AppClock.Today);
        if (Minutes is { } length && (date is null || time is null))
        {
            text += " · " + Dates.Duration(length);
        }

        if (date is { } shown && Math.Abs(shown.DayNumber - AppClock.Today.DayNumber) > 2)
        {
            text += $" ({Dates.Short(shown)})";
        }

        if (rule is not null)
        {
            text += " · " + Recurrence.Describe(rule);
        }

        if (_plannedAt is { } once && (date, time, rule) == _loaded)
        {
            text += " · " + F("nur diesmal um {0}", "only this time at {0}", Dates.Time(once));
        }

        _summary.Text = text;
    }
}

/// <summary>A toggle button (MatDesktop's look of a button that stays pressed).</summary>
internal sealed class ToggleButton : Avalonia.Controls.Primitives.ToggleButton
{
    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.Primitives.ToggleButton);
}
