using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Controls;

/// <summary>
/// The quick add of a page (and of the quick add window): one line of text, read by the parser while it is typed – what it finds is marked in the text
/// (a tint over the words, like MatDo's editor) and shown as chips below (date, repetition, project, section, labels, priority, deadline). Enter adds the
/// task where the page stands (<see cref="Defaults"/>: defaults, not choices – what the text says wins), Esc empties the box.
/// </summary>
internal sealed class QuickAddBox : UserControl
{
    private readonly TextBox _box = new()
    {
        Watermark = T("Aufgabe hinzufügen – z. B. „Rasen mähen morgen 17 Uhr #Haus @draußen p2“", "Add a task – e.g. “Mow the lawn tomorrow 5pm #Home @outside p2”"),
        AcceptsReturn = false,
    };

    private readonly MarksLayer _marks;
    private readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 2, Margin = new Thickness(2, 6, 0, 0), IsVisible = false };
    private readonly Button _add = Ui.Button("plus", T("Hinzufügen", "Add"), "MatButton.Primary");
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private int _parseRun;

    public QuickAddBox()
    {
        _marks = new MarksLayer(_box);
        AutomationProperties.SetName(_box, T("Neue Aufgabe", "New task"));
        _box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddAsync();
            }
            else if (e.Key == Key.Escape && (_box.Text ?? "").Length > 0)
            {
                e.Handled = true;
                _box.Text = "";
            }
        };
        _box.TextChanged += (_, _) =>
        {
            _debounce.Stop();
            _debounce.Start();
        };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await RefreshMarksAsync();
        };
        _add.Click += async (_, _) => await AddAsync();
        var row = new DockPanel();
        row.Children.Add(Ui.Docked(_add, Dock.Right));
        _add.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(new Panel { Children = { _box, _marks } });
        Content = new StackPanel { Children = { row, _chips } };
    }

    /// <summary>Where the page stands (project, section, day, label, parent).</summary>
    public QuickAddDefaults Defaults { get; set; } = new();

    /// <summary>Where errors go (the message bar of the page).</summary>
    public InfoBar? Message { get; set; }

    /// <summary>A task was added (the page shows it).</summary>
    public event EventHandler<TaskItem>? Added;

    public TextBox Box => _box;

    public Button AddButton => _add;

    /// <summary>The marks of the text as the parser read them last.</summary>
    public IReadOnlyList<QuickAddMark> Marks { get; private set; } = [];

    /// <summary>The chips as text (for the tests and the screen readers).</summary>
    public IReadOnlyList<string> ChipTexts => [.. _chips.Children.OfType<Control>().Select(chip => AutomationProperties.GetName(chip) ?? "")];

    public void FocusBox() => _box.Focus();

    /// <summary>Reads the text now (the box waits a moment after each key).</summary>
    public async Task RefreshMarksAsync()
    {
        var text = _box.Text ?? "";
        var run = ++_parseRun;
        QuickAddPreview preview;
        try
        {
            preview = text.Trim().Length == 0 ? new QuickAddPreview() : await QuickAddService.PreviewAsync(text);
        }
        catch (BusinessException)
        {
            preview = new QuickAddPreview();
        }

        if (run != _parseRun)
        {
            return; // typed on meanwhile
        }

        Marks = preview.Marks;
        _marks.Show(preview.Marks);
        ShowChips(preview);
    }

    private void ShowChips(QuickAddPreview preview)
    {
        _chips.Children.Clear();
        var today = TaskCells.Today;
        void Add(string icon, string text, string colour)
        {
            var chip = TaskCells.Chip(icon, text, colour);
            AutomationProperties.SetName(chip, text);
            _chips.Children.Add(chip);
        }

        if (preview.DueDate is { } due)
        {
            Add("calendar", Dates.Relative(due, preview.DueTime, preview.DurationMinutes, today), "Mat.SuccessText");
        }
        else if (preview.DueTime is { } time)
        {
            Add("clock", Dates.Span(time, preview.DurationMinutes), "Mat.SuccessText");
        }

        // beside a time it stands in the span above
        if (preview.DurationMinutes is { } minutes && preview.DueTime is null)
        {
            Add("clock", Dates.Duration(minutes), "Mat.SuccessText");
        }

        if (preview.Recurrence is { } rule)
        {
            Add("refresh", Recurrence.Describe(rule), "Mat.SuccessText");
        }

        if (preview.ProjectName is { } named)
        {
            // the inbox by either of its names is shown in the language of the program
            var project = named.Equals("Eingang", StringComparison.OrdinalIgnoreCase) || named.Equals("Inbox", StringComparison.OrdinalIgnoreCase) ? T("Eingang", "Inbox") : named;
            Add("folder", preview.SectionName is { } section ? $"{project} / {section}" : project, "Mat.InfoText");
        }
        else if (preview.SectionName is { } section)
        {
            Add("folder", "/ " + section, "Mat.InfoText");
        }

        foreach (var label in preview.Labels)
        {
            Add("tag", label, "Mat.WarningText");
        }

        if (preview.Priority is { } priority and < 4)
        {
            Add("alert", $"P{priority}", "Mat.DangerText");
        }

        if (preview.DeadlineDate is { } deadline)
        {
            Add("alert", T("Frist ", "Deadline ") + Dates.Relative(deadline, today), "Mat.DangerText");
        }

        if (preview.Description is { Length: > 0 })
        {
            Add("align-left", T("Beschreibung", "Description"), "Mat.AccentText");
        }

        _chips.IsVisible = _chips.Children.Count > 0;
    }

    /// <summary>Adds the task of the text; true when it was added.</summary>
    public async Task<bool> AddAsync()
    {
        var text = _box.Text ?? "";
        if (text.Trim().Length == 0)
        {
            return false;
        }

        TaskItem? made = null;
        var done = Message is null
            ? await RunQuietlyAsync(async () => made = await QuickAddService.AddAsync(text, Defaults))
            : await PageActions.RunAsync(Message, async () => made = await QuickAddService.AddAsync(text, Defaults));
        if (!done || made is null)
        {
            return false;
        }

        _box.Text = "";
        Marks = [];
        _marks.Show([]);
        _chips.Children.Clear();
        _chips.IsVisible = false;
        Added?.Invoke(this, made);
        return true;
    }

    private static async Task<bool> RunQuietlyAsync(Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (BusinessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The tints over the marked words: drawn above the text box (not hit-testable) at the places its text presenter gives for each mark, in the colours of
    /// MatDesktop with little opacity, so the text stays readable.
    /// </summary>
    private sealed class MarksLayer : Control
    {
        private readonly TextBox _box;
        private IReadOnlyList<QuickAddMark> _marks = [];

        public MarksLayer(TextBox box)
        {
            _box = box;
            IsHitTestVisible = false;
            ClipToBounds = true;
            box.LayoutUpdated += (_, _) =>
            {
                if (_marks.Count > 0)
                {
                    InvalidateVisual();
                }
            };
        }

        public void Show(IReadOnlyList<QuickAddMark> marks)
        {
            _marks = marks;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (_marks.Count == 0 || _box.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter)
            {
                return;
            }

            var length = (_box.Text ?? "").Length;
            foreach (var mark in _marks)
            {
                if (mark.Start < 0 || mark.Start + mark.Length > length || mark.Length <= 0
                    || this.FindResource(ActualThemeVariant, TaskCells.MarkColor(mark.Kind)) is not { } resource)
                {
                    continue;
                }

                var brush = resource as IBrush ?? (resource is Color color ? Brush.Parse(color.ToString()) : null);
                if (brush is null)
                {
                    continue;
                }

                foreach (var rect in presenter.TextLayout.HitTestTextRange(mark.Start, mark.Length))
                {
                    if (presenter.TranslatePoint(rect.TopLeft, this) is not { } topLeft)
                    {
                        continue;
                    }

                    using (context.PushOpacity(0.22))
                    {
                        context.FillRectangle(brush, new Rect(topLeft.X - 1, topLeft.Y - 1, rect.Width + 2, rect.Height + 2), 3);
                    }
                }
            }
        }
    }
}
