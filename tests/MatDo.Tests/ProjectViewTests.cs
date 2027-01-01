using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Tests;

/// <summary>
/// The views of a project (docs/FORMAT.md › Project, field <c>view</c>): read and written with the record (missing = the list, a newer client's view kept),
/// switched and saved, the board (a column per section, a card moved with its sub-tasks and the order), the calendar (MatDo's ProjectCalendar: the period,
/// the later dates of a repeating task, a task moved onto a day keeps its time and rule), and a MatDo list that sends only <c>view</c>.
/// </summary>
public sealed class ProjectViewTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_view_is_read_and_written_with_the_project_and_an_unknown_one_survives()
    {
        var old = LibraryFiles.FromJson<TaskProject>("""{ "id": "p", "name": "Haus" }""")!;
        Assert.Equal(ProjectViews.List, old.View);
        var board = LibraryFiles.FromJson<TaskProject>("""{ "id": "p", "name": "Haus", "view": "board" }""")!;
        Assert.Equal(ProjectViews.Board, board.View);
        Assert.Contains("\"view\": \"board\"", LibraryFiles.ToJson(board), StringComparison.Ordinal);
        var newer = LibraryFiles.FromJson<TaskProject>("""{ "id": "p", "name": "Haus", "view": "timeline" }""")!;
        Assert.Equal("timeline", newer.View);
        Assert.Equal(ProjectViews.List, ProjectViews.Of(newer.View));
        Assert.Contains("\"view\": \"timeline\"", LibraryFiles.ToJson(newer with { Name = "Haus und Garten" }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_list_keeps_the_view_in_the_file_of_the_project()
    {
        await _data.OpenNewAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        var saved = await ProjectService.SetViewAsync(haus, ProjectViews.Calendar);
        Assert.Equal(ProjectViews.Calendar, saved.View);
        Assert.Contains("\"view\": \"calendar\"", await File.ReadAllTextAsync(Path.Combine(LibraryService.CurrentRoot!, "Projekte", "Haus.json")), StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => ProjectService.SetViewAsync(saved, "gantt"));
        Assert.Equal(ProjectViews.Board, (await ProjectService.SetViewAsync(ProjectService.Inbox()!, ProjectViews.Board)).View);
    }

    [Fact]
    public async Task The_board_and_the_calendar_of_all_tasks_follow_the_filter()
    {
        await _data.OpenNewAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        var garten = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Garten" }, null);
        await ProjectService.SaveAsync(ProjectService.New() with { Name = "Leer" }, null);
        var day = AppClock.Today.AddDays(1);
        var beet = await TaskService.SaveAsync(TaskService.New() with { Content = "Beet", ProjectId = garten.Id, DueDate = day }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Erde", ParentId = beet.Id }, null);
        var fenster = await TaskService.SaveAsync(TaskService.New() with { Content = "Fenster", ProjectId = haus.Id }, null);

        // a column per project with a task, the inbox always; a sub-task is no card of its own
        var board = TaskService.BoardOf(new TaskFilter());
        Assert.Equal(["Garten", "Haus"], board.Skip(1).Select(column => column.Project.Name).Order());
        Assert.True(board[0].Project.IsInbox);
        Assert.Equal(["Beet"], board.First(column => column.Project.Id == garten.Id).Rows.Select(row => row.Task.Content));

        // with a filter every task that matches, only its projects
        var found = TaskService.BoardOf(new TaskFilter(Text: "erde"));
        Assert.Equal(["Garten"], found.Select(column => column.Project.Name));
        Assert.Equal(["Erde"], found[0].Rows.Select(row => row.Task.Content));

        var (days, undated) = TaskService.CalendarOf(new TaskFilter(), MatDo.Domain.Calendar.ProjectCalendar.Week, day);
        Assert.Equal(["Beet"], days.First(value => value.Date == day).Items.Select(item => item.Row.Task.Content));
        Assert.Equal(["Fenster"], undated.Select(row => row.Task.Content));

        // checked off: gone from both, whatever the list shows
        await TaskService.CompleteAsync(fenster);
        Assert.DoesNotContain(TaskService.BoardOf(new TaskFilter(IncludeCompleted: true)), column => column.Project.Id == haus.Id);
    }

    [Fact]
    public async Task A_card_moved_into_another_column_takes_its_sub_tasks_and_the_order_of_the_column()
    {
        await _data.OpenNewAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        haus = await ProjectService.AddSectionAsync(haus, "Planung");
        haus = await ProjectService.AddSectionAsync(haus, "Erledigen");
        var (planung, erledigen) = (haus.Sections[0].Id, haus.Sections[1].Id);
        var beet = await TaskService.SaveAsync(TaskService.New() with { Content = "Hochbeet", ProjectId = haus.Id, SectionId = planung }, null);
        var holz = await TaskService.SaveAsync(TaskService.New() with { Content = "Holz", ParentId = beet.Id }, null);
        var hecke = await TaskService.SaveAsync(TaskService.New() with { Content = "Hecke", ProjectId = haus.Id, SectionId = erledigen }, null);
        var zaun = await TaskService.SaveAsync(TaskService.New() with { Content = "Zaun", ProjectId = haus.Id }, null);

        var board = TaskService.BoardOf(haus.Id);
        Assert.Equal([null, "Planung", "Erledigen"], board.Select(column => column.Section?.Name));
        Assert.Equal(["Hochbeet"], board[1].Rows.Select(row => row.Task.Content));
        Assert.Equal(1, board[1].Rows[0].Children);

        await TaskService.MoveToSectionAsync(beet, erledigen, [beet.Id, hecke.Id]);
        Assert.Equal(erledigen, TaskService.Find(beet.Id)!.SectionId);
        Assert.Equal(erledigen, TaskService.Find(holz.Id)!.SectionId);
        Assert.Equal(["Hochbeet", "Hecke"], TaskService.BoardOf(haus.Id)[2].Rows.Select(row => row.Task.Content));
        Assert.Empty(TaskService.BoardOf(haus.Id)[1].Rows);

        // a sub-task moved on its own is a card of its own; no section = the first column
        await TaskService.MoveToSectionAsync(TaskService.Find(holz.Id)!, null, [zaun.Id, holz.Id]);
        var loose = TaskService.Find(holz.Id)!;
        Assert.Null(loose.ParentId);
        Assert.Null(loose.SectionId);
        Assert.Equal(["Zaun", "Holz"], TaskService.BoardOf(haus.Id)[0].Rows.Select(row => row.Task.Content));
        await Assert.ThrowsAsync<BusinessException>(() => TaskService.MoveToSectionAsync(zaun, "keiner"));
    }

    [Fact]
    public async Task The_calendar_shows_the_tasks_on_their_days_and_a_task_moved_keeps_its_time_and_repetition()
    {
        await _data.OpenNewAsync();
        AppClock.Pin(new DateTimeOffset(2026, 12, 9, 8, 15, 0, TimeSpan.FromHours(1))); // a week later is in the same month
        var today = AppClock.Today;
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        var rasen = await TaskService.SaveAsync(TaskService.New() with { Content = "Rasen", ProjectId = haus.Id, DueDate = today, DueTime = new TimeOnly(17, 0), Recurrence = "w:1", RecurrenceText = "jede Woche" }, null);
        await TaskService.SaveAsync(TaskService.New() with { Content = "Fenster", ProjectId = haus.Id }, null);

        var (days, undated) = TaskService.CalendarOf(haus.Id, ProjectCalendar.Week, today);
        Assert.Equal(7, days.Count);
        Assert.Equal(["Rasen"], days.Single(day => day.Date == today).Items.Select(item => item.Row.Task.Content));
        Assert.Equal(["Fenster"], undated.Select(row => row.Task.Content));
        var (month, _) = TaskService.CalendarOf(haus.Id, ProjectCalendar.Month, today);
        Assert.Contains(month, day => day.Items.Any(item => item.Occurrence && item.Date == today.AddDays(7)));

        // onto another day: only this date; the next ones follow from there
        var moved = await TaskService.ScheduleOnAsync(rasen, today.AddDays(2));
        Assert.Equal(today.AddDays(2), moved.DueDate);
        Assert.Equal(new TimeOnly(17, 0), moved.DueTime);
        Assert.Equal("w:1", moved.Recurrence);
        var cleared = await TaskService.ScheduleOnAsync(moved, null);
        Assert.Null(cleared.DueDate);
        Assert.Null(cleared.DueTime);
        Assert.Null(cleared.Recurrence);
    }

    [Fact]
    public void The_calendar_is_MatDos_the_period_and_the_later_dates()
    {
        var thursday = new DateOnly(2026, 12, 10);
        Assert.Equal((new DateOnly(2026, 11, 30), new DateOnly(2027, 1, 3)), ProjectCalendar.Range(ProjectCalendar.Month, thursday));
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), ProjectCalendar.Range(ProjectCalendar.Week, thursday));
        Assert.Equal(new DateOnly(2027, 1, 1), ProjectCalendar.Step(ProjectCalendar.Month, thursday, 1));
        Assert.Equal(53, ProjectCalendar.WeekNumber(new DateOnly(2026, 12, 28)));
        Assert.Equal([13, 16, 19, 22, 25, 28, 31], ProjectCalendar.Occurrences("d:3", thursday, new DateOnly(2026, 11, 30), new DateOnly(2027, 1, 3)).Where(d => d.Month == 12).Select(d => d.Day));
        Assert.Equal([new DateOnly(2026, 12, 22)], ProjectCalendar.Occurrences("w:1:2;u=2026-12-22", new DateOnly(2026, 12, 15), thursday, new DateOnly(2027, 1, 3)));
        Assert.Empty(ProjectCalendar.Occurrences("d:3;c", thursday, thursday, new DateOnly(2027, 1, 3)));
    }
}
