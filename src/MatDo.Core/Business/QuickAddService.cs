using System.Globalization;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Core.Business;

/// <summary>
/// Where the quick add stands (MatDo's <c>QuickAddContext</c>): the project and section of a project page, the day of Heute or a day of Demnächst, the
/// label of a label page, the task of a task page, a free time of the timeline (only while the text names no day of its own). Defaults, not choices: what the text says wins.
/// </summary>
public sealed record QuickAddDefaults(string? ProjectId = null, string? SectionId = null, DateOnly? DueDate = null, string? LabelId = null, string? ParentId = null,
    TimeOnly? DueTime = null);

/// <summary>
/// The quick add: one line of text read into a task by the parser (a copy of MatDo's, <see cref="QuickAddParser"/>) with the projects, labels, sections and
/// keywords of the open list. A MatDo list asks its server (<c>POST parse</c>, <c>POST tasks/quick</c>): its keywords and parser are the truth there.
/// </summary>
public static class QuickAddService
{
    /// <summary>What the parser knows about the open list.</summary>
    public static ParseContext Context(IReadOnlySet<TokenKind>? disabled = null)
    {
        var projects = ProjectService.All().Where(project => !project.IsArchived).ToList();
        var sections = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var project in projects)
        {
            var names = project.Sections.OrderBy(section => section.SortOrder).Select(section => section.Name).ToList();
            sections[project.Name.ToLower(CultureInfo.InvariantCulture)] = names;
            if (project.IsInbox)
            {
                sections[string.Empty] = names;
            }
        }

        var settings = KeywordService.Get();
        var keywords = Enum.GetValues<KeywordKind>().ToDictionary(kind => kind, kind => settings.WordsOf(kind));
        return new ParseContext
        {
            Today = AppClock.Today,
            Now = TimeOnly.FromDateTime(AppClock.Now.DateTime),
            Projects = projects.Where(project => !project.IsInbox).Select(project => project.Name).Append("Eingang").Append("Inbox").Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Labels = LabelService.All().Select(label => label.Name).ToList(),
            Sections = sections,
            Keywords = keywords,
            AllowNewProjects = false,
            AllowNewLabels = true,
            // a MatDo that keeps no length would lose the words: they stay in the title
            Disabled = LibraryService.PlansDays ? disabled ?? new HashSet<TokenKind>() : new HashSet<TokenKind>(disabled ?? new HashSet<TokenKind>()) { TokenKind.Duration },
        };
    }

    /// <summary>What this computer's parser reads (the live marks of the quick add box).</summary>
    public static QuickAddPreview Preview(string text)
    {
        var parse = QuickAddParser.Parse(text, Context());
        var project = ResolveProject(parse.Project);
        return new QuickAddPreview
        {
            Content = parse.Title,
            DueDate = parse.DueDate,
            DueTime = parse.DueTime,
            DurationMinutes = parse.DurationMinutes,
            Recurrence = parse.Recurrence,
            RecurrenceText = parse.RecurrenceText,
            Priority = parse.Priority,
            ProjectName = project is null ? parse.Project : ProjectService.NameOf(project),
            SectionName = parse.Section,
            Labels = parse.Labels,
            DeadlineDate = parse.Deadline,
            Description = parse.Description,
            Marks = [.. parse.Tokens.Select(token => new QuickAddMark(token.Start, token.Length, token.Kind))],
        };
    }

    /// <summary>The marks of the server for a MatDo list (its keywords), this computer's otherwise or when it cannot be reached.</summary>
    public static async Task<QuickAddPreview> PreviewAsync(string text, CancellationToken cancellationToken = default)
    {
        if (LibraryService.Session is { Source.IsServer: true } session && text.Trim().Length > 0
            && await session.Source.ParseAsync(text, cancellationToken) is { } server)
        {
            return server;
        }

        return Preview(text);
    }

    /// <summary>Makes the task of a quick add text where the page stands (<paramref name="defaults"/>).</summary>
    public static async Task<TaskItem> AddAsync(string text, QuickAddDefaults? defaults = null, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        session.EnsureWritable();
        if (text.Trim().Length == 0)
        {
            throw new BusinessException(T("Schreib, was zu tun ist.", "Write what needs to be done."), "QuickAdd");
        }

        if (session.Source.IsServer)
        {
            var request = new QuickAddRequest(text.Trim(), defaults?.ProjectId, defaults?.SectionId, defaults?.ParentId, defaults?.DueDate, defaults?.LabelId, defaults?.DueTime);
            var made = await TaskService.ChangeAsync(session, async () => await session.Source.QuickAddAsync(session.Index, request, cancellationToken), cancellationToken);
            if (made is not null && defaults?.LabelId is { } label && !made.Labels.Contains(label) && !made.Id.StartsWith("local-", StringComparison.Ordinal))
            {
                made = await TaskService.SaveAsync(made with { Labels = [.. made.Labels, label] }, made, cancellationToken);
            }

            return made ?? throw new BusinessException(T("MatDo hat keine Aufgabe angelegt.", "MatDo did not create a task."), "QuickAdd");
        }

        var parse = QuickAddParser.Parse(text, Context());
        if (string.IsNullOrWhiteSpace(parse.Title))
        {
            throw new BusinessException(T("Die Aufgabe braucht einen Namen – im Text steht nur, wann oder wo.", "The task needs a name – the text only says when or where."), "QuickAdd");
        }

        // the project: what the text says, else where the page stands, else the inbox; a sub-task goes with its parent
        var parent = defaults?.ParentId is { } parentId ? TaskService.Find(parentId) : null;
        var project = parent is not null ? ProjectService.Find(parent.ProjectId) : null;
        project ??= ResolveProject(parse.Project) ?? ProjectService.Find(defaults?.ProjectId) ?? ProjectService.Inbox()
            ?? throw new BusinessException(T("Die Liste hat noch keinen Eingang – einen Moment, sie wird noch gelesen.", "The list has no inbox yet – one moment, it is still being read."), "QuickAdd");

        string? sectionId = parent?.SectionId;
        if (parent is null && parse.Section is { } sectionName)
        {
            sectionId = project.Sections.FirstOrDefault(section => section.Name.Equals(sectionName, StringComparison.CurrentCultureIgnoreCase))?.Id;
        }
        else if (parent is null && defaults?.SectionId is { } defaultSection && project.Sections.Any(section => section.Id == defaultSection))
        {
            sectionId = defaultSection;
        }

        var labels = new List<string>();
        foreach (var name in parse.Labels)
        {
            var label = LabelService.FindByName(name) ?? await LabelService.SaveAsync(LabelService.New() with { Name = name }, null, cancellationToken);
            labels.Add(label.Id);
        }

        if (defaults?.LabelId is { } defaultLabel && LabelService.Find(defaultLabel) is not null && !labels.Contains(defaultLabel))
        {
            labels.Add(defaultLabel);
        }

        var task = new TaskItem
        {
            ProjectId = project.Id,
            SectionId = sectionId,
            ParentId = parent?.Id,
            Content = parse.Title.Length > TaskService.MaxContentLength ? parse.Title[..TaskService.MaxContentLength] : parse.Title,
            Description = parse.Description,
            Priority = parse.Priority ?? 4,
            DueDate = parse.DueDate ?? defaults?.DueDate,
            DueTime = parse.DueTime ?? (parse.DueDate is null && defaults?.DueDate is not null ? defaults.DueTime : null),
            DurationMinutes = parse.DurationMinutes,
            Recurrence = parse.Recurrence,
            RecurrenceText = parse.RecurrenceText,
            DeadlineDate = parse.Deadline,
            Labels = labels,
            Source = TaskSources.App,
        };
        return await TaskService.SaveAsync(task, null, cancellationToken);
    }

    private static TaskProject? ResolveProject(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (name.Equals("Eingang", StringComparison.OrdinalIgnoreCase) || name.Equals("Inbox", StringComparison.OrdinalIgnoreCase))
        {
            return ProjectService.Inbox();
        }

        return ProjectService.All().Where(project => !project.IsArchived && !project.IsInbox && project.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(project => project.TeamId is not null).ThenBy(project => project.Id, StringComparer.Ordinal).FirstOrDefault();
    }
}

/// <summary>Dates, priorities and repetitions of tasks in words (German, as the UI).</summary>
public static class TaskFormat
{
    /// <summary>"Heute", "Morgen", "Freitag", "12. Dez." – with the time: "Morgen 09:30", with the length: "Morgen 09:30–10:15", "Morgen · 45 Min.".</summary>
    public static string Due(TaskItem task, DateOnly today) => Due(task.DueDate, task.Time, task.DurationMinutes, today);

    public static string Due(DateOnly? date, TimeOnly? time, int? minutes, DateOnly today)
        => date is not { } due ? minutes is { } alone ? Dates.Duration(alone) : ""
            : Dates.Relative(due, time, minutes, today) + (time is null && minutes is { } length ? " · " + Dates.Duration(length) : "");

    /// <summary>The heading of a day of Demnächst: "Heute · Mi. 9. Dez.", "Morgen · Do. 10. Dez.", "Fr. 11. Dez.".</summary>
    public static string DayHeading(DateOnly date, DateOnly today) => (date.DayNumber - today.DayNumber) switch
    {
        0 => F("Heute · {0}", "Today · {0}", Dates.Short(date)),
        1 => F("Morgen · {0}", "Tomorrow · {0}", Dates.Short(date)),
        _ => Dates.Long(date),
    };

    public static string Priority(int priority) => priority is >= 1 and <= 3 ? F("Priorität {0}", "Priority {0}", priority) : T("Keine Priorität", "No priority");

    public static string Repeat(TaskItem task) => task.IsRepeating ? Recurrence.Describe(task.Recurrence) : "";

    public static bool IsOverdue(TaskItem task, DateOnly today) => !task.IsCompleted && task.DueDate is { } due && due < today;
}

/// <summary>The reminders of the tray: the open tasks with a time that falls into a span (the desktop shows a notification at that time).</summary>
public static class ReminderService
{
    /// <summary>The open tasks of the open list whose date and time lie after <paramref name="from"/> and at or before <paramref name="to"/> (local time).</summary>
    public static IReadOnlyList<TaskItem> DueBetween(DateTime from, DateTime to)
        => [.. TaskService.Open().Where(task => task.DueDate is { } date && task.Time is { } time && date.ToDateTime(time) is var at && at > from && at <= to)
            .OrderBy(task => task.DueDate).ThenBy(task => task.Time)];
}
