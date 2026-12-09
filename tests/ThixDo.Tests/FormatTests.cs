using System.Text.Json;
using ThixDo.Core.Business;
using ThixDo.Core.Files;
using ThixDo.Core.Models;

namespace ThixDo.Tests;

/// <summary>The format without a list: paths and safe names, the JSON of a record (unknown fields kept), check-off rules and the merge per field.</summary>
public sealed class FormatTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 32, 0, TimeSpan.FromHours(1));

    private static string? Haus(string id) => id == "p1" ? "Haus und Garten" : null;

    [Fact]
    public void Paths_follow_name_project_and_completion()
    {
        Assert.Equal("Projekte/Haus und Garten.json", LibraryLayout.PathOf(new TaskProject { Id = "p1", Name = "Haus und Garten" }, Haus));
        Assert.Equal("Labels/wichtig.json", LibraryLayout.PathOf(new TaskLabel { Id = "l1", Name = "wichtig" }, Haus));
        Assert.Equal("Aufgaben/Haus und Garten/Rasen mähen.json", LibraryLayout.PathOf(new TaskItem { Id = "7c0a1b2c", ProjectId = "p1", Content = "Rasen mähen" }, Haus));
        Assert.Equal("Aufgaben/Haus und Garten/Rasen mähen 7c0a1b.json", LibraryLayout.UniquePathOf(new TaskItem { Id = "7c0a1b2c-…", ProjectId = "p1", Content = "Rasen mähen" }, Haus));
        Assert.Equal("Aufgaben/Ohne Projekt/Rasen mähen.json", LibraryLayout.PathOf(new TaskItem { Id = "x", ProjectId = "gone", Content = "Rasen mähen" }, Haus));
        Assert.Equal("Erledigt/2026/2026-12-09 Rasen mähen.json",
            LibraryLayout.PathOf(new TaskItem { Id = "x", ProjectId = "p1", Content = "Rasen mähen", IsCompleted = true, CompletedAt = Now }, Haus));
        Assert.Equal(RecordKind.Task, LibraryLayout.KindOf("Erledigt/2026/a.json"));
        Assert.Null(LibraryLayout.KindOf(".thixdo/library.json"));
    }

    [Theory]
    [InlineData("Rechnung: 2026/12 \"Müller\"?", "Rechnung 2026 12 Müller")]
    [InlineData("Ende mit Punkt.", "Ende mit Punkt")]
    [InlineData("  ...  ", "abcdef")]
    [InlineData("a<b>c|d*e", "a b c d e")]
    public void Names_are_safe_for_every_file_system(string text, string expected) => Assert.Equal(expected, LibraryLayout.SafeName(text, "abcdef12-3456"));

    [Fact]
    public void Long_names_are_cut()
        => Assert.Equal(LibraryLayout.MaxNameLength, LibraryLayout.SafeName(new string('x', 300), "id").Length);

    [Fact]
    public void A_record_keeps_what_this_version_does_not_know()
    {
        var json = """{ "id": "t1", "revision": 2, "content": "Milch", "priority": 2, "dueDate": "2026-12-11", "dueTime": "09:30", "futureField": { "a": 1 } }""";
        var task = LibraryFiles.FromJson<TaskItem>(json)!;
        Assert.Equal(new TimeOnly(9, 30), task.DueTime);
        var written = LibraryFiles.ToJson(task with { Content = "Hafermilch" });
        Assert.Contains("\"futureField\"", written, StringComparison.Ordinal);
        Assert.Contains("\"dueTime\": \"09:30\"", written, StringComparison.Ordinal);
        Assert.Contains("\"dueDate\": \"2026-12-11\"", written, StringComparison.Ordinal);
        Assert.Contains("\"content\": \"Hafermilch\"", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Checking_off_a_plain_task_completes_it_with_its_sub_tasks()
    {
        var parent = new TaskItem { Id = "a", Content = "Umzug", DueDate = Today };
        var child = new TaskItem { Id = "b", ParentId = "a", Content = "Kartons" };
        var grandchild = new TaskItem { Id = "c", ParentId = "b", Content = "Klebeband" };
        var changed = TaskRules.Complete(parent, [parent, child, grandchild], Today, Now, "ANNA-PC");
        Assert.Equal(["a", "b", "c"], changed.Select(task => task.Id));
        Assert.All(changed, task => Assert.True(task.IsCompleted));
        Assert.Equal(Today, changed[0].Completions.Single().DueDate);
        Assert.Null(changed[0].Completions.Single().NextDue);
    }

    [Fact]
    public void Checking_off_a_repeating_task_moves_it_with_its_deadline_and_opens_its_sub_tasks()
    {
        var task = new TaskItem { Id = "a", Content = "Rasen mähen", DueDate = Today, Recurrence = "w:1", DeadlineDate = Today.AddDays(2) };
        var done = new TaskItem { Id = "b", ParentId = "a", Content = "Kanten", IsCompleted = true, CompletedAt = Now };
        var changed = TaskRules.Complete(task, [task, done], Today, Now, "ANNA-PC");
        Assert.False(changed[0].IsCompleted);
        Assert.Equal(Today.AddDays(7), changed[0].DueDate);
        Assert.Equal(Today.AddDays(9), changed[0].DeadlineDate);
        Assert.Equal(Today.AddDays(7), changed[0].Completions[0].NextDue);
        Assert.False(changed.Single(item => item.Id == "b").IsCompleted);

        // reopened: back to the date it had
        var back = TaskRules.Reopen(changed[0])!;
        Assert.Equal(Today, back.DueDate);
        Assert.Equal(Today.AddDays(2), back.DeadlineDate);
        Assert.Empty(back.Completions);
    }

    [Fact]
    public void A_repeating_task_past_its_end_is_completed()
    {
        var task = new TaskItem { Id = "a", Content = "Kurs", DueDate = Today, Recurrence = "w:1;u=2026-12-12" };
        var changed = TaskRules.Complete(task, [task], Today, Now, "ANNA-PC");
        Assert.True(changed[0].IsCompleted);
    }

    [Fact]
    public void Check_offs_are_capped_at_one_hundred()
    {
        var task = new TaskItem { Id = "a", Content = "Blumen gießen", DueDate = Today, Recurrence = "d:1" };
        for (var day = 0; day < 120; day++)
        {
            task = TaskRules.Complete(task, [task], Today.AddDays(day), Now.AddDays(day), "ANNA-PC")[0];
        }

        Assert.Equal(TaskItem.MaxCompletions, task.Completions.Count);
        Assert.Equal(Today.AddDays(120), task.DueDate);
        Assert.True(task.Completions[0].At > task.Completions[1].At);
    }

    [Fact]
    public void Two_computers_changing_different_fields_keep_both()
    {
        var original = new TaskItem { Id = "a", Revision = 3, Content = "Angebot", Priority = 4, DueDate = Today, Comments = [new TaskComment { Id = "c1", Text = "alt", CreatedAt = Now }] };
        var mine = original with { Priority = 1, Comments = [.. original.Comments, new TaskComment { Id = "c2", Text = "von Anna", CreatedAt = Now.AddMinutes(1) }] };
        var theirs = original with { Revision = 4, DueDate = Today.AddDays(1), Description = "von Ben", Comments = [.. original.Comments, new TaskComment { Id = "c3", Text = "von Ben", CreatedAt = Now.AddMinutes(2) }] };

        var merged = TaskRules.Merge(original, mine, theirs);
        Assert.Equal(1, merged.Priority);
        Assert.Equal(Today.AddDays(1), merged.DueDate);
        Assert.Equal("von Ben", merged.Description);
        Assert.Equal(4, merged.Revision);
        Assert.Equal(["c1", "c2", "c3"], merged.Comments.Select(comment => comment.Id));
    }

    [Fact]
    public void The_same_field_changed_twice_takes_the_later_change_and_removals_stay()
    {
        var original = new TaskItem { Id = "a", Content = "Angebot", Comments = [new TaskComment { Id = "c1", Text = "alt" }], Labels = ["x"] };
        var theirs = original with { Content = "Angebot Becker", Labels = ["x", "y"] };
        var mine = original with { Content = "Angebot Müller", Comments = [] };
        var merged = TaskRules.Merge(original, mine, theirs);
        Assert.Equal("Angebot Müller", merged.Content);
        Assert.Empty(merged.Comments);
        Assert.Equal(["x", "y"], merged.Labels);
    }

    [Fact]
    public void Unknown_fields_of_the_newer_version_survive_a_merge()
    {
        var original = LibraryFiles.FromJson<TaskItem>("""{ "id": "a", "content": "x" }""")!;
        var theirs = LibraryFiles.FromJson<TaskItem>("""{ "id": "a", "content": "x", "newThing": 5 }""")!;
        var merged = TaskRules.Merge(original, original with { Priority = 2 }, theirs);
        Assert.Equal(5, merged.Extra!["newThing"].GetInt32());
        Assert.Equal(2, merged.Priority);
    }

    [Fact]
    public void Journal_lines_are_short_and_readable()
    {
        var line = JsonSerializer.Serialize(new JournalEntry { Change = JournalChange.Completed, Path = "Erledigt/2026/x.json", Id = "a", Summary = "Erledigt", Device = "ANNA-PC" });
        Assert.Contains("\"c\":\"Completed\"", line, StringComparison.Ordinal);
        Assert.Contains("\"i\":\"a\"", line, StringComparison.Ordinal);
        Assert.Contains("\"d\":\"ANNA-PC\"", line, StringComparison.Ordinal);
    }
}
