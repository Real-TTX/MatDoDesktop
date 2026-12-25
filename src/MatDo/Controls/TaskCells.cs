using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Controls;

/// <summary>
/// The small parts of a task as every list shows them: the check circle in the colour of the priority, the chips (date in words with the time, the repeat
/// symbol, the deadline, the labels, the project). The colours of the priorities are MatDesktop's (p1 danger, p2 warning, p3 info, p4 muted – MatDo's red,
/// orange, blue, grey); the colour of a project or label is the record's own from MatDo's palette (data, not chrome: <see cref="DataBrush"/>).
/// </summary>
internal static class TaskCells
{
    /// <summary>The resource of a priority's colour.</summary>
    public static string PriorityColor(int priority) => priority switch
    {
        1 => "Mat.Danger",
        2 => "Mat.Warning",
        3 => "Mat.Info",
        _ => "Mat.TextMuted",
    };

    /// <summary>The colour a person chose for a project or a label (one of MatDo's palette); grey for anything else.</summary>
    public static IBrush DataBrush(string? hex)
    {
        try
        {
            return Palette.IsColor(hex) ? Brush.Parse(hex!) : Brush.Parse(Palette.Colors[^2].Hex);
        }
        catch (FormatException)
        {
            return Brushes.Gray;
        }
    }

    /// <summary>A dot in the colour of a project or label.</summary>
    public static Ellipse Dot(string? hex, double size = 10) => new()
    {
        Width = size,
        Height = size,
        Fill = DataBrush(hex),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The round check box of a task: its ring in the priority's colour; a completed task is filled with a check.</summary>
    public static Button CheckButton(TaskItem task)
    {
        var ring = new Ellipse { Width = 18, Height = 18, StrokeThickness = task.Priority < 4 ? 2 : 1.5 };
        ring.Use(Shape.StrokeProperty, PriorityColor(task.Priority));
        if (task.Priority < 4)
        {
            ring.Use(Shape.FillProperty, task.Priority switch { 1 => "Mat.DangerBg", 2 => "Mat.WarningBg", _ => "Mat.InfoBg" });
        }

        var check = new MatIcon { Icon = "check", Size = 12, IsVisible = task.IsCompleted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (task.IsCompleted)
        {
            ring.Use(Shape.FillProperty, PriorityColor(task.Priority));
            check.Use(MatIcon.ForegroundProperty, "Mat.Surface");
        }

        var button = new Button
        {
            Content = new Panel { Width = 18, Height = 18, Children = { ring, check } },
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
        }.Themed("MatButton.Icon");
        var name = task.IsCompleted ? F("„{0}“ wieder öffnen", "Reopen “{0}”", task.Content) : task.IsRepeating ? F("„{0}“ erledigen (wiederholt sich)", "Complete “{0}” (repeats)", task.Content) : F("„{0}“ erledigen", "Complete “{0}”", task.Content);
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, task.IsCompleted ? T("Wieder öffnen", "Reopen") : T("Erledigen", "Complete"));
        return button;
    }

    /// <summary>The chips under a task's title: date (red when overdue), repeat, deadline, labels and – where the list mixes projects – the project.</summary>
    public static WrapPanel Chips(TaskRow row, bool showProject, DateOnly today)
    {
        var task = row.Task;
        var chips = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 2 };
        if (task.DueDate is { } due)
        {
            var colour = task.IsCompleted ? "Mat.TextMuted" : due < today ? "Mat.DangerText" : due == today ? "Mat.SuccessText" : due == today.AddDays(1) ? "Mat.WarningText" : "Mat.TextMuted";
            chips.Children.Add(Chip("calendar", TaskFormat.Due(task, today), colour));
        }
        else if (task.DurationMinutes is { } minutes)
        {
            chips.Children.Add(Chip("clock", Dates.Duration(minutes), "Mat.TextMuted"));
        }

        if (task.IsRepeating)
        {
            var repeat = Chip("refresh", "", "Mat.TextMuted");
            ToolTip.SetTip(repeat, TaskFormat.Repeat(task));
            Avalonia.Automation.AutomationProperties.SetName(repeat, TaskFormat.Repeat(task));
            chips.Children.Add(repeat);
        }

        if (task.DeadlineDate is { } deadline)
        {
            chips.Children.Add(Chip("alert", T("Frist ", "Deadline ") + Dates.Relative(deadline, today), deadline < today && !task.IsCompleted ? "Mat.DangerText" : "Mat.TextMuted"));
        }

        if (task.Comments.Count > 0)
        {
            chips.Children.Add(Chip("comment", task.Comments.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "Mat.TextMuted"));
        }

        if (row.Children > 0)
        {
            var open = TaskService.ChildrenOf(task.Id);
            chips.Children.Add(Chip("list-checks", $"{open.Count(child => child.IsCompleted)}/{open.Count}", "Mat.TextMuted"));
        }

        foreach (var label in row.Labels)
        {
            chips.Children.Add(DataChip("tag", label.Name, label.Color));
        }

        if (task.AssigneeName is { Length: > 0 } assignee)
        {
            chips.Children.Add(Chip("user", assignee, "Mat.TextMuted"));
        }

        if (showProject && row.Project is { } project)
        {
            chips.Children.Add(DataChip(null, ProjectService.NameOf(project), project.Color));
        }

        return chips;
    }

    /// <summary>An icon with a short text in one colour (a resource).</summary>
    public static StackPanel Chip(string icon, string text, string colour)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        panel.Children.Add(new MatIcon { Icon = icon, Size = 13, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, colour));
        if (text.Length > 0)
        {
            panel.Children.Add(new TextBlock { Text = text, FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, colour));
        }

        return panel;
    }

    /// <summary>A label or project: a dot (or icon) in its own colour and its name.</summary>
    public static StackPanel DataChip(string? icon, string text, string? hex)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (icon is not null)
        {
            panel.Children.Add(new MatIcon { Icon = icon, Size = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = DataBrush(hex) });
        }
        else
        {
            panel.Children.Add(Dot(hex, 8));
        }

        panel.Children.Add(new TextBlock { Text = text, FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
        return panel;
    }

    /// <summary>The resources of a mark of the quick add (the parser's kinds, like MatDo's colours).</summary>
    public static string MarkColor(TokenKind kind) => kind switch
    {
        TokenKind.Date or TokenKind.Time or TokenKind.Duration or TokenKind.Recurrence => "Mat.Success",
        TokenKind.Project or TokenKind.Section => "Mat.Info",
        TokenKind.Label => "Mat.Warning",
        TokenKind.Priority or TokenKind.Deadline => "Mat.Danger",
        _ => "Mat.Accent",
    };

    /// <summary>Today as the lists use it.</summary>
    public static DateOnly Today => AppClock.Today;
}
