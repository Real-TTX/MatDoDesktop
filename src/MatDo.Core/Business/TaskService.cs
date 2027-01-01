using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Core.Business;

/// <summary>A task as a list shows it: the task, how deep it lies under its parent, how many sub-tasks it has, its project and labels.</summary>
public sealed record TaskRow(TaskItem Task, int Depth, int Children, TaskProject? Project, IReadOnlyList<TaskLabel> Labels);

/// <summary>A section of a project with its tasks (the first group of a project has no section).</summary>
public sealed record TaskGroup(string Title, ProjectSection? Section, IReadOnlyList<TaskRow> Rows, DateOnly? Day = null);

/// <summary>A project with its tasks: a column of the board of all tasks.</summary>
public sealed record ProjectTasks(TaskProject Project, IReadOnlyList<TaskRow> Rows);

/// <summary>What <see cref="TaskService.PlanAsync"/> did: the task, whether only this occurrence was moved, whether a team task nobody had is the person's now.</summary>
public sealed record PlannedTask(TaskItem Task, bool Once, bool Taken);

/// <summary>One check-off as the history shows it.</summary>
public sealed record CompletedEntry(TaskItem Task, TaskCompletion Completion, TaskProject? Project);

/// <summary>The filter of the page Filter &amp; Suche.</summary>
public sealed record TaskFilter(string? Text = null, int? Priority = null, string? LabelId = null, string? ProjectId = null, DueFilter Due = DueFilter.Any, bool IncludeCompleted = false)
{
    /// <summary>Something is filtered (completed ones shown too is no filter).</summary>
    public bool IsActive => !string.IsNullOrWhiteSpace(Text) || Priority is not null || LabelId is not null || ProjectId is not null || Due != DueFilter.Any;
}

public enum DueFilter
{
    Any,
    Overdue,
    Today,
    Week,
    NoDate,
}

/// <summary>
/// The tasks of the open list: the views (Eingang, Heute with the overdue ones, Demnächst, a project with its sections and sub-tasks as a tree, a label,
/// Filter &amp; Suche, Erledigt) and every change of a task. Every change goes through the source of the list (<see cref="ITaskSource"/>), one after the other.
/// </summary>
public static class TaskService
{
    public const int UpcomingDays = 14;

    public const int MaxContentLength = 500;

    // ---- Views -------------------------------------------------------------------------------------------------------

    public static IReadOnlyList<TaskItem> All() => LibraryService.Session?.Index.All<TaskItem>() ?? [];

    public static TaskItem? Find(string id) => LibraryService.Session?.Index.Find<TaskItem>(id);

    public static IReadOnlyList<TaskItem> Open() => [.. All().Where(task => !task.IsCompleted)];

    /// <summary>Overdue and today's open tasks: the overdue ones first (oldest first), then by time, priority and order.</summary>
    public static IReadOnlyList<TaskRow> Today()
    {
        var today = AppClock.Today;
        return Rows(Open().Where(task => task.DueDate is { } due && due <= today)
            .OrderBy(task => task.DueDate < today ? 0 : 1).ThenBy(task => task.DueDate).ThenBy(task => task.Time is null).ThenBy(task => task.Time)
            .ThenBy(task => task.Priority).ThenBy(task => task.SortOrder));
    }

    /// <summary>Overdue tasks (the first group of Heute and Demnächst).</summary>
    public static IReadOnlyList<TaskRow> Overdue()
    {
        var today = AppClock.Today;
        return [.. Today().Where(row => row.Task.DueDate < today)];
    }

    /// <summary>Demnächst: the overdue ones, then every day of the next <see cref="UpcomingDays"/> days with its tasks.</summary>
    public static IReadOnlyList<TaskGroup> Upcoming()
    {
        var today = AppClock.Today;
        var groups = new List<TaskGroup>();
        var overdue = Overdue();
        if (overdue.Count > 0)
        {
            groups.Add(new TaskGroup(T("Überfällig", "Overdue"), null, overdue));
        }

        var open = Open();
        for (var day = 0; day < UpcomingDays; day++)
        {
            var date = today.AddDays(day);
            var rows = Rows(open.Where(task => task.DueDate == date).OrderBy(task => task.Time is null).ThenBy(task => task.Time).ThenBy(task => task.Priority).ThenBy(task => task.SortOrder));
            groups.Add(new TaskGroup(TaskFormat.DayHeading(date, today), null, rows, date));
        }

        return groups;
    }

    /// <summary>A project: its tasks without a section, then each section with its tasks – sub-tasks under their task (a tree).</summary>
    public static IReadOnlyList<TaskGroup> OfProject(string projectId)
    {
        var project = ProjectService.Find(projectId);
        var open = Open().Where(task => task.ProjectId == projectId).ToList();
        var sectionIds = project?.Sections.Select(section => section.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        var groups = new List<TaskGroup>
        {
            new("", null, Tree(open.Where(task => task.SectionId is null || !sectionIds.Contains(task.SectionId)).ToList())),
        };
        foreach (var section in project?.Sections.OrderBy(section => section.SortOrder) ?? Enumerable.Empty<ProjectSection>())
        {
            groups.Add(new TaskGroup(section.Name, section, Tree(open.Where(task => task.SectionId == section.Id).ToList())));
        }

        return groups;
    }

    /// <summary>The board of a project (its view <c>board</c>): a column for the tasks without a section, then one per section; a card is a task of its own
    /// (its sub-tasks are counted on it, <see cref="TaskRow.Children"/>).</summary>
    public static IReadOnlyList<TaskGroup> BoardOf(string projectId)
        => [.. OfProject(projectId).Select(group => group with { Rows = [.. group.Rows.Where(row => row.Depth == 0)] })];

    /// <summary>The calendar of a project (its view <c>calendar</c>): the days of a month or a week with their tasks (sub-tasks too, the later dates of a
    /// repeating task as occurrences) and the tasks without a date (its own tasks, not the sub-tasks).</summary>
    public static (IReadOnlyList<CalendarDay> Days, IReadOnlyList<TaskRow> Undated) CalendarOf(string projectId, string mode, DateOnly anchor)
    {
        var rows = Tree(Open().Where(task => task.ProjectId == projectId).ToList());
        return (ProjectCalendar.Days(mode, anchor, AppClock.Today, rows, row => row.Task), [.. rows.Where(row => row.Task.DueDate is null && row.Depth == 0)]);
    }

    /// <summary>The open tasks of a label.</summary>
    public static IReadOnlyList<TaskRow> OfLabel(string labelId)
        => Rows(Open().Where(task => task.Labels.Contains(labelId)).OrderBy(task => task.DueDate is null).ThenBy(task => task.DueDate).ThenBy(task => task.Priority));

    /// <summary>Filter &amp; Suche: words in the title or description, priority, label, project, due; flat.</summary>
    public static IReadOnlyList<TaskRow> Search(TaskFilter filter)
    {
        var today = AppClock.Today;
        var words = (filter.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var tasks = All().Where(task => filter.IncludeCompleted || !task.IsCompleted)
            .Where(task => words.All(word => task.Content.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                                          || (task.Description?.Contains(word, StringComparison.CurrentCultureIgnoreCase) ?? false)))
            .Where(task => filter.Priority is null || task.Priority == filter.Priority)
            .Where(task => filter.LabelId is null || task.Labels.Contains(filter.LabelId))
            .Where(task => filter.ProjectId is null || task.ProjectId == filter.ProjectId)
            .Where(task => filter.Due switch
            {
                DueFilter.Overdue => task.DueDate < today,
                DueFilter.Today => task.DueDate <= today,
                DueFilter.Week => task.DueDate is { } due && due <= today.AddDays(7),
                DueFilter.NoDate => task.DueDate is null,
                _ => true,
            });
        return Rows(tasks.OrderBy(task => task.IsCompleted).ThenBy(task => task.DueDate is null).ThenBy(task => task.DueDate).ThenBy(task => task.Priority)
            .ThenBy(task => task.Content, StringComparer.CurrentCultureIgnoreCase));
    }

    /// <summary>The board of all tasks: a column per project that has a task for the filter (the inbox always while nothing is filtered), in the order of the menu.
    /// Without a filter a card is a task of its own (its sub-tasks are counted on it), with one every task that matches; never the completed ones.</summary>
    public static IReadOnlyList<ProjectTasks> BoardOf(TaskFilter filter)
    {
        var inbox = ProjectService.Inbox();
        var rows = OwnRows(filter).ToLookup(row => (row.Project ?? inbox)?.Id);
        var projects = ProjectService.Targets().ToList();
        // an archived project keeps its tasks in sight
        projects.AddRange(rows.Where(group => projects.All(project => project.Id != group.Key)).Select(group => group.First().Project).OfType<TaskProject>());
        return [.. projects.Where(project => rows.Contains(project.Id) || project.IsInbox && !filter.IsActive).Select(project => new ProjectTasks(project, [.. rows[project.Id]]))];
    }

    /// <summary>The calendar of all tasks that match the filter, as <see cref="CalendarOf(string, string, DateOnly)"/>.</summary>
    public static (IReadOnlyList<CalendarDay> Days, IReadOnlyList<TaskRow> Undated) CalendarOf(TaskFilter filter, string mode, DateOnly anchor)
        => (ProjectCalendar.Days(mode, anchor, AppClock.Today, Search(filter with { IncludeCompleted = false }), row => row.Task), [.. OwnRows(filter).Where(row => row.Task.DueDate is null)]);

    private static IReadOnlyList<TaskRow> OwnRows(TaskFilter filter)
        => [.. Search(filter with { IncludeCompleted = false }).Where(row => filter.IsActive || row.Task.ParentId is null || Find(row.Task.ParentId) is null)];

    /// <summary>Erledigt: every check-off (one row per time), newest first.</summary>
    public static IReadOnlyList<CompletedEntry> Completed(int limit = 300)
        => [.. All().SelectMany(task => task.Completions.Select(completion => new CompletedEntry(task, completion, ProjectService.Find(task.ProjectId))))
            .OrderByDescending(entry => entry.Completion.At).Take(limit)];

    public static int CountToday() => Today().Count;

    public static int CountOpen(string projectId) => All().Count(task => !task.IsCompleted && task.ProjectId == projectId);

    public static int CountOfLabel(string labelId) => All().Count(task => !task.IsCompleted && task.Labels.Contains(labelId));

    /// <summary>The sub-tasks of a task (open and completed), in their order.</summary>
    public static IReadOnlyList<TaskItem> ChildrenOf(string taskId) => [.. All().Where(task => task.ParentId == taskId).OrderBy(task => task.IsCompleted).ThenBy(task => task.SortOrder)];

    /// <summary>The history of a task: the journals of every computer (a folder list) – the check-offs are in the task itself.</summary>
    public static IReadOnlyList<JournalEntry> HistoryOf(TaskItem task) => LibraryService.Session?.Source.HistoryOf(task.Id) ?? [];

    /// <summary>The members of a team project (a MatDo list), for the assignee.</summary>
    public static Task<IReadOnlyList<ProjectMember>> MembersAsync(string projectId, CancellationToken cancellationToken = default)
        => LibraryService.Session is { } session && ProjectService.Find(projectId)?.TeamId is not null
            ? session.Source.MembersAsync(projectId, cancellationToken)
            : Task.FromResult<IReadOnlyList<ProjectMember>>([]);

    /// <summary>Rows with depth: sub-tasks under their task (any depth), in the order given.</summary>
    public static IReadOnlyList<TaskRow> Tree(IReadOnlyList<TaskItem> tasks)
    {
        var ordered = tasks.OrderBy(task => task.SortOrder).ThenBy(task => task.CreatedAt).ToList();
        var ids = ordered.Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
        var children = ordered.Where(task => task.ParentId is { } parent && ids.Contains(parent)).GroupBy(task => task.ParentId!).ToDictionary(group => group.Key, group => group.ToList());
        var result = new List<TaskRow>(ordered.Count);
        var done = new HashSet<string>(StringComparer.Ordinal);
        void Add(TaskItem task, int depth)
        {
            if (!done.Add(task.Id))
            {
                return;
            }

            var below = children.TryGetValue(task.Id, out var list) ? list : [];
            result.Add(Row(task, depth, below.Count));
            foreach (var child in below)
            {
                Add(child, depth + 1);
            }
        }

        foreach (var root in ordered.Where(task => task.ParentId is not { } parent || !ids.Contains(parent)))
        {
            Add(root, 0);
        }

        return result;
    }

    private static IReadOnlyList<TaskRow> Rows(IEnumerable<TaskItem> tasks) => [.. tasks.Select(task => Row(task, 0, 0))];

    private static TaskRow Row(TaskItem task, int depth, int children)
    {
        var labels = task.Labels.Select(LabelService.Find).OfType<TaskLabel>().OrderBy(label => label.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new TaskRow(task, depth, children, ProjectService.Find(task.ProjectId), labels);
    }

    // ---- Changes -----------------------------------------------------------------------------------------------------

    /// <summary>A new task where the page stands (project, section, day, label, parent).</summary>
    public static TaskItem New(QuickAddDefaults? defaults = null)
    {
        var parent = defaults?.ParentId is { } parentId ? Find(parentId) : null;
        var project = parent?.ProjectId ?? defaults?.ProjectId ?? ProjectService.Inbox()?.Id ?? "";
        return new TaskItem
        {
            ProjectId = project,
            SectionId = parent?.SectionId ?? defaults?.SectionId,
            ParentId = parent?.Id,
            DueDate = defaults?.DueDate,
            DueTime = defaults?.DueDate is null ? null : defaults.DueTime,
            Labels = defaults?.LabelId is { } label ? [label] : [],
            Source = TaskSources.App,
        };
    }

    /// <summary>Saves a task (a new one, or a change of <paramref name="original"/>): checked here, written by the source (merged with a newer version).</summary>
    public static Task<TaskItem> SaveAsync(TaskItem task, TaskItem? original, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var checkedTask = Check(task, original);
        return ChangeAsync(session, async () =>
        {
            if (original is null)
            {
                checkedTask = checkedTask with
                {
                    Id = checkedTask.Id.Length > 0 ? checkedTask.Id : Guid.NewGuid().ToString("D"),
                    SortOrder = NextSortOrder(checkedTask.ProjectId),
                };
            }

            return await session.Source.SaveAsync(session.Index, checkedTask, original, original is null ? "Angelegt" : Summary(original, checkedTask), cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Checks a task off (a repeating one moves to its next date; sub-tasks go along).</summary>
    public static Task<TaskItem> CompleteAsync(TaskItem task, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        return ChangeAsync(session, () => session.Source.CompleteAsync(session.Index, Fresh(session, task), cancellationToken), cancellationToken);
    }

    /// <summary>Takes back the newest check-off.</summary>
    public static Task<TaskItem> ReopenAsync(TaskItem task, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        return ChangeAsync(session, () => session.Source.ReopenAsync(session.Index, Fresh(session, task), cancellationToken), cancellationToken);
    }

    /// <summary>Puts a task with its sub-tasks into the trash of the list.</summary>
    public static Task DeleteAsync(TaskItem task, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDeleteAllowed();
        var session = LibraryService.RequireSession();
        return ChangeAsync(session, async () =>
        {
            await session.Source.DeleteAsync(session.Index, Fresh(session, task), cancellationToken);
            return true;
        }, cancellationToken);
    }

    /// <summary>Another date (null: none); a repeating task keeps its rule from the new date.</summary>
    public static Task<TaskItem> SetDueAsync(TaskItem task, DateOnly? due, CancellationToken cancellationToken = default)
    {
        var fresh = Find(task.Id) ?? task;
        var changed = due is null
            ? fresh with { DueDate = null, DueTime = null, Recurrence = null, RecurrenceText = null }
            : fresh with { DueDate = fresh.IsRepeating ? Recurrence.FirstOnOrAfter(fresh.Recurrence!, due.Value) : due };
        return SaveAsync(changed, fresh, cancellationToken);
    }

    public static Task<TaskItem> SetPriorityAsync(TaskItem task, int priority, CancellationToken cancellationToken = default)
    {
        var fresh = Find(task.Id) ?? task;
        return SaveAsync(fresh with { Priority = priority }, fresh, cancellationToken);
    }

    /// <summary>Moves a task (with its sub-tasks) into another project, at its end, without a section and without a parent.</summary>
    public static Task<TaskItem> MoveToProjectAsync(TaskItem task, string projectId, string? sectionId = null, CancellationToken cancellationToken = default)
    {
        var fresh = Find(task.Id) ?? task;
        return SaveAsync(fresh with { ProjectId = projectId, SectionId = sectionId, ParentId = fresh.ProjectId == projectId ? fresh.ParentId : null }, fresh, cancellationToken);
    }

    /// <summary>A task dropped onto a day of the calendar: that day, its time and repetition stay (a repeating task moves only this date, as MatDo's
    /// <c>SetDueAsync</c> and the iPhone's <c>Schedule.resolve</c>); no day clears the date, the time and the repetition.</summary>
    public static Task<TaskItem> ScheduleOnAsync(TaskItem task, DateOnly? day, CancellationToken cancellationToken = default)
    {
        var fresh = Find(task.Id) ?? task;
        var changed = day is null
            ? fresh with { DueDate = null, DueTime = null, Recurrence = null, RecurrenceText = null }
            : fresh with { DueDate = day };
        return SaveAsync(changed, fresh, cancellationToken);
    }

    /// <summary>
    /// A task dragged to a time of the timeline (null: out of it, no time) – the domain's <see cref="TaskRules.Plan"/>: a repeating task is moved only this once;
    /// one of a team that nobody has becomes the task of the person who plans it, as on MatDo's page.
    /// </summary>
    public static async Task<PlannedTask> PlanAsync(TaskItem task, DateOnly day, TimeOnly? time, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var fresh = Find(task.Id) ?? task;
        var planned = TaskRules.Plan(fresh, day, time);
        var taken = time is not null && fresh.AssigneeId is null && session.Source.PersonId is not null && ProjectService.Find(fresh.ProjectId)?.TeamId is not null;
        if (taken)
        {
            planned = planned with { AssigneeId = session.Source.PersonId, AssigneeName = Author(session) };
        }

        return new PlannedTask(await SaveAsync(planned, fresh, cancellationToken), planned.IsRepeating && planned.PlannedAt is not null, taken);
    }

    /// <summary>How long a task takes (null: not said).</summary>
    public static Task<TaskItem> SetDurationAsync(TaskItem task, int? minutes, CancellationToken cancellationToken = default)
    {
        var fresh = Find(task.Id) ?? task;
        return SaveAsync(fresh with { DurationMinutes = minutes }, fresh, cancellationToken);
    }

    /// <summary>
    /// A card dropped into a column of the board: the section of its project (null: none), its sub-tasks along (any depth), a sub-task becomes a task of
    /// its own; then the order of that column (<paramref name="columnOrder"/>, the ids top to bottom), when given.
    /// </summary>
    public static async Task<TaskItem> MoveToSectionAsync(TaskItem task, string? sectionId, IReadOnlyList<string>? columnOrder = null, CancellationToken cancellationToken = default)
    {
        var fresh = Find(task.Id) ?? task;
        if (sectionId is not null && ProjectService.Find(fresh.ProjectId)?.Sections.Any(section => section.Id == sectionId) != true)
        {
            throw new BusinessException(T("Diesen Abschnitt gibt es im Projekt nicht.", "This section does not exist in the project."));
        }

        var saved = fresh;
        if (fresh.SectionId != sectionId || fresh.ParentId is not null)
        {
            saved = await SaveAsync(fresh with { SectionId = sectionId, ParentId = null }, fresh, cancellationToken);
            foreach (var child in TaskRules.DescendantsOf(fresh.Id, All()).Where(child => child.SectionId != sectionId).ToList())
            {
                await SaveAsync(child with { SectionId = sectionId }, child, cancellationToken);
            }
        }

        if (columnOrder is { Count: > 1 })
        {
            await ReorderAsync(columnOrder, cancellationToken);
        }

        return Find(saved.Id) ?? saved;
    }

    /// <summary>The order of tasks within one list: <paramref name="taskIds"/> in their new order.</summary>
    public static Task ReorderAsync(IReadOnlyList<string> taskIds, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        return ChangeAsync(session, async () =>
        {
            await session.Source.ReorderAsync(session.Index, taskIds, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public static Task<TaskItem> AddCommentAsync(TaskItem task, string text, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            throw new BusinessException(T("Schreib einen Kommentar.", "Write a comment."), "Comment");
        }

        if (trimmed.Length > 5000)
        {
            throw new BusinessException(T("Der Kommentar ist zu lang (höchstens 5000 Zeichen).", "The comment is too long (at most 5000 characters)."), "Comment");
        }

        return ChangeAsync(session, () => session.Source.AddCommentAsync(session.Index, Fresh(session, task), trimmed, Author(session), cancellationToken), cancellationToken);
    }

    public static Task<TaskItem> DeleteCommentAsync(TaskItem task, string commentId, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        return ChangeAsync(session, () => session.Source.DeleteCommentAsync(session.Index, Fresh(session, task), commentId, cancellationToken), cancellationToken);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------------

    /// <summary>The checks of a task before it is saved; the message at its field.</summary>
    internal static TaskItem Check(TaskItem task, TaskItem? original)
    {
        var content = task.Content.Trim();
        if (content.Length == 0)
        {
            throw new BusinessException(T("Gib der Aufgabe einen Namen.", "Give the task a name."), nameof(TaskItem.Content));
        }

        if (content.Length > MaxContentLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxContentLength), nameof(TaskItem.Content));
        }

        if (task.Priority is < 1 or > 4)
        {
            throw new BusinessException(T("Die Priorität ist 1 bis 4.", "The priority is 1 to 4."), nameof(TaskItem.Priority));
        }

        if (task.Recurrence is { Length: > 0 } rule && !Recurrence.IsValid(rule))
        {
            throw new BusinessException(T("Diese Wiederholung kennt MatDo nicht.", "MatDo does not know this repeat."), nameof(TaskItem.Recurrence));
        }

        if (task.IsRepeating && task.DueDate is null)
        {
            throw new BusinessException(T("Eine Aufgabe, die sich wiederholt, braucht ein Datum.", "A task that repeats needs a date."), nameof(TaskItem.DueDate));
        }

        if (task.DueTime is not null && task.DueDate is null)
        {
            throw new BusinessException(T("Eine Uhrzeit braucht ein Datum.", "A time needs a date."), nameof(TaskItem.DueTime));
        }

        var project = ProjectService.Find(task.ProjectId) ?? throw new BusinessException(T("Wähle ein Projekt.", "Choose a project."), nameof(TaskItem.ProjectId));
        var section = task.SectionId is { } sectionId ? project.Sections.FirstOrDefault(candidate => candidate.Id == sectionId) : null;
        if (task.SectionId is not null && section is null)
        {
            task = task with { SectionId = null };
        }

        if (task.ParentId is { } parentId)
        {
            if (parentId == task.Id || TaskRules.DescendantsOf(task.Id, All()).Any(child => child.Id == parentId))
            {
                throw new BusinessException(T("Eine Aufgabe kann nicht unter sich selbst liegen.", "A task cannot be placed under itself."), nameof(TaskItem.ParentId));
            }

            var parent = Find(parentId) ?? throw new BusinessException(T("Die übergeordnete Aufgabe gibt es nicht mehr.", "The parent task no longer exists."), nameof(TaskItem.ParentId));
            task = task with { ProjectId = parent.ProjectId, SectionId = parent.SectionId };
        }

        if (task.Description is { Length: > 10000 })
        {
            throw new BusinessException(T("Die Beschreibung ist zu lang (höchstens 10000 Zeichen).", "The description is too long (at most 10000 characters)."), nameof(TaskItem.Description));
        }

        // the time of just this occurrence ends with another date, time or repetition
        var plannedAt = task.IsRepeating ? task.PlannedAt : null;
        if (original is not null && plannedAt == original.PlannedAt && (task.DueDate, task.DueTime, task.Recurrence) != (original.DueDate, original.DueTime, original.Recurrence))
        {
            plannedAt = null;
        }

        var labels = task.Labels.Where(id => LabelService.Find(id) is not null).Distinct(StringComparer.Ordinal).ToList();
        return task with
        {
            Content = content,
            Description = string.IsNullOrWhiteSpace(task.Description) ? null : task.Description.Trim(),
            Recurrence = string.IsNullOrWhiteSpace(task.Recurrence) ? null : Recurrence.Parse(task.Recurrence)!.ToString(),
            RecurrenceText = string.IsNullOrWhiteSpace(task.Recurrence) ? null : task.RecurrenceText,
            DurationMinutes = TaskRules.Duration(task.DurationMinutes),
            PlannedAt = plannedAt,
            Labels = labels,
            AssigneeId = project.TeamId is null ? null : task.AssigneeId,
            AssigneeName = project.TeamId is null ? null : task.AssigneeName,
        };
    }

    internal static async Task<T> ChangeAsync<T>(LibrarySession session, Func<Task<T>> change, CancellationToken cancellationToken)
    {
        session.EnsureWritable();
        var result = await session.ChangeOneByOneAsync(change, cancellationToken);
        LibraryService.RaiseChanged();
        return result;
    }

    /// <summary>The task as the index knows it now (a row may show an older one).</summary>
    private static TaskItem Fresh(LibrarySession session, TaskItem task) => session.Index.Find<TaskItem>(task.Id) ?? task;

    private static int NextSortOrder(string projectId) => All().Where(task => task.ProjectId == projectId).Select(task => task.SortOrder + 1).DefaultIfEmpty(0).Max();

    private static string Author(LibrarySession session) =>
        session.Index.GetState("matdo-account") is { Length: > 0 } account ? account : SettingsService.Get().Cloud.DisplayName is { Length: > 0 } name ? name : AppInfo.MachineName;

    /// <summary>What changed, in words, for the journal (<c>Datum, Priorität geändert</c>).</summary>
    private static string Summary(TaskItem before, TaskItem after)
    {
        var names = TaskRules.ChangedFields(before, after).Select(field => field switch
        {
            "content" => "Name",
            "description" => "Beschreibung",
            "dueDate" or "dueTime" or "plannedAt" => "Datum",
            "durationMinutes" => "Dauer",
            "recurrence" or "recurrenceText" => "Wiederholung",
            "deadlineDate" => "Frist",
            "priority" => "Priorität",
            "labels" => "Labels",
            "projectId" => "Projekt",
            "sectionId" => "Abschnitt",
            "parentId" => "Übergeordnete Aufgabe",
            "sortOrder" => "Reihenfolge",
            "assigneeId" or "assigneeName" => "Zuständig",
            _ => null,
        }).OfType<string>().Distinct().ToList();
        return names.Count == 0 ? "Gespeichert" : string.Join(", ", names) + " geändert";
    }

    /// <summary>The German words of the journal (data of the list, written by every computer in German) and their English for the history.</summary>
    private static readonly Dictionary<string, string> JournalWords = new(StringComparer.Ordinal)
    {
        ["Angelegt"] = "Created", ["Gespeichert"] = "Saved", ["Ansicht"] = "View", ["Erledigt"] = "Completed", ["Wieder geöffnet"] = "Reopened",
        ["Eingang angelegt"] = "Inbox created", ["In den Eingang übernommen"] = "Moved into the inbox", ["Mit der übergeordneten Aufgabe verschoben"] = "Moved with the parent task",
        ["Kommentar hinzugefügt"] = "Comment added", ["Kommentar gelöscht"] = "Comment deleted", ["Anhang hinzugefügt"] = "Attachment added", ["Anhang entfernt"] = "Attachment removed",
        ["Name"] = "Name", ["Beschreibung"] = "Description", ["Datum"] = "Date", ["Dauer"] = "Duration", ["Wiederholung"] = "Repeat", ["Frist"] = "Deadline", ["Priorität"] = "Priority",
        ["Labels"] = "Labels", ["Projekt"] = "Project", ["Abschnitt"] = "Section", ["Übergeordnete Aufgabe"] = "Parent task", ["Reihenfolge"] = "Order",
        ["Zuständig"] = "Assignee", ["Schlüsselwörter"] = "Keywords",
    };

    /// <summary>
    /// A summary of the journal as the history shows it: the journal keeps it in German (it is data of the list, the same on every computer), an English program shows the words it knows in
    /// English (<c>Datum, Priorität geändert</c> → <c>Date, Priority changed</c>); a text it does not know (another computer's, MatDo's) is shown as it is.
    /// </summary>
    public static string SummaryText(string summary)
    {
        if (IsGerman || string.IsNullOrEmpty(summary))
        {
            return summary;
        }

        if (JournalWords.TryGetValue(summary, out var word))
        {
            return word;
        }

        const string Next = "Erledigt, nächster Termin ";
        if (summary.StartsWith(Next, StringComparison.Ordinal)
            && DateOnly.TryParseExact(summary[Next.Length..], "dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var next))
        {
            return F("Erledigt, nächster Termin {0:d}", "Completed, next date {0:d}", next);
        }

        const string Changed = " geändert";
        if (summary.EndsWith(Changed, StringComparison.Ordinal))
        {
            var fields = summary[..^Changed.Length].Split(", ");
            if (fields.All(JournalWords.ContainsKey))
            {
                return string.Join(", ", fields.Select(field => JournalWords[field])) + " changed";
            }
        }

        return summary;
    }
}
