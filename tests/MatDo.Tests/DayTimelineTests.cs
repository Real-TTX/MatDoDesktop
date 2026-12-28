using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Tests;

/// <summary>
/// How long a task takes and the timeline of Heute (docs/FORMAT.md, fields <c>durationMinutes</c> and <c>plannedAt</c>): the quick add reads both, a task dragged
/// to a time keeps it, a repeating one only this once, one of a team that nobody has becomes the person's; a MatDo that keeps no length is offered none.
/// </summary>
public sealed class DayTimelineTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeMatDo _server = new();

    public DayTimelineTests() => MatDoClient.HandlerForTests = () => _server;

    public void Dispose()
    {
        AppClock.Pin(null);
        _data.Dispose();
    }

    private async Task OpenMatDoAsync()
    {
        var library = LibraryService.Save(new LibraryInput { Name = "Firma", Kind = LibraryKind.MatDo, ServerUrl = FakeMatDo.Server, Token = _server.IssueToken(), AccountName = "Anna" });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
    }

    [Fact]
    public async Task The_quick_add_reads_how_long_a_task_takes()
    {
        await _data.OpenNewAsync();
        var today = AppClock.Today;
        var bericht = await QuickAddService.AddAsync("Bericht morgen 9–10:30");
        Assert.Equal(("Bericht", today.AddDays(1), new TimeOnly(9, 0), 90), (bericht.Content, bericht.DueDate, bericht.DueTime, bericht.DurationMinutes));
        Assert.Equal("Morgen 09:00–10:30", TaskFormat.Due(bericht, today));

        var wischen = await QuickAddService.AddAsync("Wischen 30 Min.", new QuickAddDefaults(DueDate: today));
        Assert.Equal(("Wischen", today, null, 30), (wischen.Content, wischen.DueDate, wischen.DueTime, wischen.DurationMinutes));
        Assert.Equal("Heute · 30 Min.", TaskFormat.Due(wischen, today));

        // a free time of the timeline is a default: a day of the text's own wins with its time
        var free = new QuickAddDefaults(DueDate: today, DueTime: new TimeOnly(11, 15));
        Assert.Equal(new TimeOnly(11, 15), (await QuickAddService.AddAsync("Post holen", free)).DueTime);
        Assert.Equal(new TimeOnly(16, 0), (await QuickAddService.AddAsync("Kuchen 16 Uhr", free)).DueTime);
        var later = await QuickAddService.AddAsync("Einkaufen morgen", free);
        Assert.Equal((today.AddDays(1), null), (later.DueDate, later.DueTime));

        var json = LibraryFiles.ToJson(TaskService.Find(bericht.Id)!);
        Assert.Contains("\"durationMinutes\": 90", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_task_dragged_to_a_time_keeps_it_and_loses_it_again()
    {
        await _data.OpenNewAsync();
        var today = AppClock.Today;
        var task = await TaskService.SaveAsync(TaskService.New() with { Content = "Anruf", DueDate = today.AddDays(-2), DurationMinutes = 20 }, null);

        var planned = await TaskService.PlanAsync(task, today, new TimeOnly(9, 45));
        Assert.False(planned.Once);
        Assert.False(planned.Taken);
        Assert.Equal((today, new TimeOnly(9, 45), null, 20), (planned.Task.DueDate, planned.Task.DueTime, planned.Task.PlannedAt, planned.Task.DurationMinutes));

        Assert.Equal(50, (await TaskService.SetDurationAsync(planned.Task, 50)).DurationMinutes);
        var open = await TaskService.PlanAsync(planned.Task, today, null);
        Assert.Equal((today, null, 50), (open.Task.DueDate, open.Task.DueTime, open.Task.DurationMinutes));

        // the times order Heute, and one no day has is not kept
        await TaskService.SaveAsync(TaskService.New() with { Content = "Früh", DueDate = today, DueTime = new TimeOnly(7, 0) }, null);
        Assert.Equal(["Früh", "Anruf"], TaskService.Today().Select(row => row.Task.Content));
        Assert.Null((await TaskService.SaveAsync(open.Task with { DurationMinutes = 5000 }, open.Task)).DurationMinutes);
    }

    [Fact]
    public async Task A_repeating_task_is_moved_only_this_once()
    {
        await _data.OpenNewAsync();
        var today = AppClock.Today;
        var task = await TaskService.SaveAsync(TaskService.New() with { Content = "Wochenbericht", DueDate = today, DueTime = new TimeOnly(10, 0), Recurrence = "w:1" }, null);

        var planned = await TaskService.PlanAsync(task, today, new TimeOnly(14, 0));
        Assert.True(planned.Once);
        Assert.Equal(new TimeOnly(10, 0), planned.Task.DueTime);
        Assert.Equal(new TimeOnly(14, 0), planned.Task.Time);
        Assert.Equal("Heute 14:00", TaskFormat.Due(planned.Task, today));

        // the reminder comes at the time it was moved to
        Assert.Empty(ReminderService.DueBetween(today.ToDateTime(new TimeOnly(9, 55)), today.ToDateTime(new TimeOnly(10, 5))));
        Assert.Single(ReminderService.DueBetween(today.ToDateTime(new TimeOnly(13, 55)), today.ToDateTime(new TimeOnly(14, 5))));

        // read again from its file, then checked off: the next one is at its own time
        var file = Directory.EnumerateFiles(LibraryService.CurrentRoot!, "*.json", SearchOption.AllDirectories).Single(path => File.ReadAllText(path).Contains("Wochenbericht", StringComparison.Ordinal) && !path.Contains(".thix", StringComparison.OrdinalIgnoreCase));
        Assert.Contains($"\"plannedAt\": \"{today:yyyy-MM-dd}T14:00\"", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
        var next = await TaskService.CompleteAsync(planned.Task);
        Assert.Equal((today.AddDays(7), new TimeOnly(10, 0)), (next.DueDate, next.Time));

        // another date or time by hand ends it, too
        var again = (await TaskService.PlanAsync(next, today, new TimeOnly(15, 0))).Task;
        Assert.Equal(new TimeOnly(15, 0), again.Time);
        var moved = await TaskService.ScheduleOnAsync(again, today.AddDays(1));
        Assert.Equal((null, new TimeOnly(10, 0)), (moved.PlannedAt, moved.Time));
    }

    [Fact]
    public async Task On_MatDo_a_team_task_nobody_has_becomes_the_persons_and_only_the_changed_fields_are_sent()
    {
        var team = _server.AddTeamProject("Putzplan");
        var free = _server.AddElsewhere("Bad putzen", team.Id, AppClock.Today);
        var own = _server.AddElsewhere("Post", null, AppClock.Today);
        await OpenMatDoAsync();
        Assert.True(LibraryService.PlansDays);

        var planned = await TaskService.PlanAsync(TaskService.Find(free.Id)!, AppClock.Today, new TimeOnly(17, 30));
        Assert.True(planned.Taken);
        Assert.Equal("1", _server.Tasks[free.Id].AssigneeId);
        Assert.Equal(["assigneeId", "dueTime"], _server.Patches[^1].Select(field => field.Key).Order());

        Assert.False((await TaskService.PlanAsync(TaskService.Find(own.Id)!, AppClock.Today, new TimeOnly(8, 0))).Taken);
        Assert.Equal(["dueTime"], _server.Patches[^1].Select(field => field.Key));
        await TaskService.SetDurationAsync(TaskService.Find(own.Id)!, 45);
        Assert.Equal(["durationMinutes"], _server.Patches[^1].Select(field => field.Key));

        // the quick add of the server takes the free time along and answers with the length
        var added = await QuickAddService.AddAsync("Fenster 45 Min.", new QuickAddDefaults(DueDate: AppClock.Today, DueTime: new TimeOnly(12, 0)));
        Assert.Equal((new TimeOnly(12, 0), 45), (added.DueTime, added.DurationMinutes));
        Assert.Equal(45, (await QuickAddService.PreviewAsync("Fenster 45 Min.")).DurationMinutes);
    }

    [Fact]
    public async Task A_MatDo_before_the_timeline_is_offered_no_length()
    {
        _server.WithoutDurations = true;
        await OpenMatDoAsync();
        Assert.False(LibraryService.PlansDays);
        Assert.Contains("30 Min", QuickAddService.Preview("Wischen 30 Min.").Content, StringComparison.Ordinal);
    }
}
