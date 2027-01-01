using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Tests;

/// <summary>
/// Folder lists (a folder, a NAS share, the copy of the cloud list): readable files that move with name, project and completion, a journal line per change,
/// two computers on one share (a change shows on the other, edits of different fields of one task are both kept), check-offs, the quick add, a list of a
/// newer MatDo read only, the index as a cache, the sample list.
/// </summary>
public sealed class LibraryTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public async Task A_new_list_has_its_inbox_and_readable_files()
    {
        var library = await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var inbox = ProjectService.Inbox()!;
        Assert.Equal("inbox", inbox.Id);
        Assert.True(File.Exists(Path.Combine(root, "Projekte", "Eingang.json")));
        Assert.True(File.Exists(Path.Combine(root, ".thixdo", "library.json")));
        Assert.Equal(library.Id, LibraryFiles.ReadManifest(root)!.Id);

        var task = await TestData.TaskAsync("Milch kaufen");
        var file = Path.Combine(root, "Aufgaben", "Eingang", "Milch kaufen.json");
        Assert.True(File.Exists(file));
        var text = await File.ReadAllTextAsync(file);
        Assert.Contains("\"content\": \"Milch kaufen\"", text, StringComparison.Ordinal);
        Assert.Contains("\"updatedBy\": \"ANNA-PC\"", text, StringComparison.Ordinal);
        Assert.Equal(1, task.Revision);

        var journal = Directory.GetFiles(Path.Combine(root, ".thixdo", "journal"), "*.jsonl").Single();
        Assert.Contains(task.Id, await File.ReadAllTextAsync(journal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_move_with_name_project_and_completion()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        var task = await TestData.TaskAsync("Rasen mähen", haus.Id);
        var twin = await TestData.TaskAsync("Rasen mähen", haus.Id);
        Assert.True(File.Exists(Path.Combine(root, "Aufgaben", "Haus", "Rasen mähen.json")));
        Assert.True(File.Exists(Path.Combine(root, "Aufgaben", "Haus", $"Rasen mähen {LibraryLayout.ShortId(twin.Id)}.json")));

        task = await TaskService.SaveAsync(task with { Content = "Rasen vertikutieren" }, task);
        Assert.True(File.Exists(Path.Combine(root, "Aufgaben", "Haus", "Rasen vertikutieren.json")));

        // the project gets another name: the folder of its tasks follows
        haus = await ProjectService.SaveAsync(haus with { Name = "Haus und Garten" }, haus);
        Assert.True(File.Exists(Path.Combine(root, "Projekte", "Haus und Garten.json")));
        Assert.False(File.Exists(Path.Combine(root, "Projekte", "Haus.json")));
        Assert.True(File.Exists(Path.Combine(root, "Aufgaben", "Haus und Garten", "Rasen vertikutieren.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "Aufgaben", "Haus")));

        // completed: into Erledigt/<year>; reopened: back
        task = await TaskService.CompleteAsync(TaskService.Find(task.Id)!);
        Assert.True(File.Exists(TestData.FileOf(task.Id)));
        Assert.StartsWith(Path.Combine(root, "Erledigt", AppClock.Today.Year.ToString()), TestData.FileOf(task.Id), StringComparison.Ordinal);
        task = await TaskService.ReopenAsync(task);
        Assert.Equal(Path.Combine(root, "Aufgaben", "Haus und Garten", "Rasen vertikutieren.json"), TestData.FileOf(task.Id));

        var history = TaskService.HistoryOf(task);
        Assert.Contains(history, entry => entry.Change == JournalChange.Completed);
        Assert.Contains(history, entry => entry.Change == JournalChange.Moved);
        Assert.Contains(history, entry => entry.Change == JournalChange.Reopened);
    }

    [Fact]
    public async Task Moving_a_task_takes_its_sub_tasks_along_and_deleting_puts_all_into_the_trash()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var arbeit = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Arbeit" }, null);
        var parent = await TestData.TaskAsync("Umzug");
        var child = await TestData.TaskAsync("Kartons", parentId: parent.Id);
        var grandchild = await TestData.TaskAsync("Klebeband", parentId: child.Id);

        await TaskService.MoveToProjectAsync(parent, arbeit.Id);
        Assert.Equal(arbeit.Id, TaskService.Find(child.Id)!.ProjectId);
        Assert.Equal(arbeit.Id, TaskService.Find(grandchild.Id)!.ProjectId);
        Assert.True(File.Exists(Path.Combine(root, "Aufgaben", "Arbeit", "Klebeband.json")));

        var tree = TaskService.OfProject(arbeit.Id)[0].Rows;
        Assert.Equal([0, 1, 2], tree.Select(row => row.Depth));
        Assert.Equal(1, tree[0].Children);

        await TaskService.DeleteAsync(TaskService.Find(parent.Id)!);
        Assert.Empty(TaskService.All());
        Assert.False(Directory.Exists(Path.Combine(root, "Aufgaben", "Arbeit")));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(root, ".thixdo", "trash"), "*.json", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task A_change_on_one_computer_shows_on_the_other()
    {
        var library = await _data.OpenNewAsync();
        var folder = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Angebot schreiben", due: AppClock.Today);

        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(folder);
        Assert.Equal("Angebot schreiben", TaskService.Find(task.Id)!.Content);
        await TaskService.CompleteAsync(TaskService.Find(task.Id)!);

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.True(TaskService.Find(task.Id)!.IsCompleted);
        Assert.Equal("BEN-PC", TaskService.Find(task.Id)!.Completions[0].By);
    }

    [Fact]
    public async Task Two_computers_editing_different_fields_of_one_task_keep_both()
    {
        var library = await _data.OpenNewAsync();
        var folder = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Angebot schreiben");

        // Ben changes the date and adds a comment while Anna's page still shows the task as it was
        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(folder);
        var onBen = TaskService.Find(task.Id)!;
        onBen = await TaskService.SaveAsync(onBen with { DueDate = AppClock.Today.AddDays(3) }, onBen);
        await TaskService.AddCommentAsync(onBen, "Preise prüfen");

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync(library.Id);
        var saved = await TaskService.SaveAsync(task with { Priority = 1, Description = "für Becker" }, task);

        Assert.Equal(1, saved.Priority);
        Assert.Equal("für Becker", saved.Description);
        Assert.Equal(AppClock.Today.AddDays(3), saved.DueDate);
        Assert.Equal("Preise prüfen", saved.Comments.Single().Text);
        Assert.Equal(4, saved.Revision);
        var onDisk = LibraryFiles.ReadJson<TaskItem>(TestData.FileOf(task.Id))!;
        Assert.Equal(1, onDisk.Priority);
        Assert.Equal(AppClock.Today.AddDays(3), onDisk.DueDate);
    }

    /// <summary>Ben renamed the task and so its file; Anna's list has not looked again yet when she saves.</summary>
    [Fact]
    public async Task A_save_right_after_another_computer_renamed_the_task_keeps_both()
    {
        var library = await _data.OpenNewAsync();
        var folder = LibraryService.CurrentRoot!;
        var task = await TestData.TaskAsync("Angebot schreiben");

        _data.UseComputer("ben-pc");
        await TestData.OpenFolderAsync(folder);
        var onBen = TaskService.Find(task.Id)!;
        await TaskService.SaveAsync(onBen with { Content = "Angebot Becker" }, onBen);

        _data.UseComputer("anna-pc");
        await LibraryService.OpenAsync(library.Id);
        var saved = await TaskService.SaveAsync(task with { Priority = 1 }, task);
        Assert.Equal("Angebot Becker", saved.Content);
        Assert.Equal(1, saved.Priority);
        Assert.Equal(["Angebot Becker.json"], Directory.GetFiles(Path.Combine(folder, "Aufgaben"), "*.json", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public async Task The_journals_tell_when_a_task_was_deleted_last()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        var at = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.FromHours(1));
        AppClock.Pin(at);
        var task = await TestData.TaskAsync("Milch");
        var file = TestData.FileOf(task.Id);
        await TaskService.DeleteAsync(task);
        Assert.Equal(at, LibraryJournal.Deletions(root)[task.Id]);

        // put back by hand, and deleted again
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Move(Directory.GetFiles(LibraryLayout.TrashDirectory(root), "Milch.json", SearchOption.AllDirectories).Single(), file);
        await LibraryService.ScanAsync();
        AppClock.Pin(at.AddMinutes(5));
        await TaskService.DeleteAsync(TaskService.Find(task.Id)!);
        Assert.Equal(at.AddMinutes(5), LibraryJournal.Deletions(root)[task.Id]);
    }

    /// <summary>Who looks for changes knows a file by its size and its time: two versions written within one tick of the clock have different times.</summary>
    [Fact]
    public void A_file_written_again_at_once_shows_that_it_changed()
    {
        var file = _data.Path_("Einstellungen.json");
        var stamps = new List<string>();
        for (var number = 100; number < 200; number++)
        {
            LibraryFiles.WriteJson(file, number);
            stamps.Add(FolderSource.StampOf(new FileInfo(file)));
        }

        Assert.Equal(stamps.Count, stamps.Distinct().Count());
    }

    [Fact]
    public async Task A_repeating_task_moves_on_and_its_history_grows()
    {
        await _data.OpenNewAsync();
        var today = AppClock.Today;
        var parent = await TaskService.SaveAsync(TaskService.New() with { Content = "Putzen", DueDate = today, Recurrence = "d:2", DeadlineDate = today.AddDays(1) }, null);
        var child = await TestData.TaskAsync("Bad", parentId: parent.Id);
        await TaskService.CompleteAsync(TaskService.Find(child.Id)!);
        Assert.True(TaskService.Find(child.Id)!.IsCompleted);

        var moved = await TaskService.CompleteAsync(TaskService.Find(parent.Id)!);
        Assert.False(moved.IsCompleted);
        Assert.Equal(today.AddDays(2), moved.DueDate);
        Assert.Equal(today.AddDays(3), moved.DeadlineDate);
        Assert.False(TaskService.Find(child.Id)!.IsCompleted);
        Assert.Contains(TaskService.Completed(), entry => entry.Task.Id == parent.Id && entry.Completion.NextDue == today.AddDays(2));
    }

    [Fact]
    public async Task The_quick_add_reads_the_text_with_the_lists_projects_labels_and_keywords()
    {
        await _data.OpenNewAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus" }, null);
        haus = await ProjectService.AddSectionAsync(haus, "Garten");
        await KeywordService.SaveAsync(new Dictionary<MatDo.Domain.Parsing.KeywordKind, string> { [MatDo.Domain.Parsing.KeywordKind.Project] = "Projekt", [MatDo.Domain.Parsing.KeywordKind.Label] = "Label" });

        var task = await QuickAddService.AddAsync("Rasen mähen morgen 17 Uhr #Haus /Garten @draußen p2 jeden Samstag");
        Assert.Equal("Rasen mähen", task.Content);
        Assert.Equal(haus.Id, task.ProjectId);
        Assert.Equal(haus.Sections[0].Id, task.SectionId);
        Assert.Equal(2, task.Priority);
        Assert.Equal(new TimeOnly(17, 0), task.DueTime);
        Assert.Equal("w:1:6", task.Recurrence);
        Assert.Equal("draußen", LabelService.Find(task.Labels.Single())!.Name);

        var keyword = await QuickAddService.AddAsync("Projekt Haus Dach prüfen");
        Assert.Equal(haus.Id, keyword.ProjectId);
        Assert.Equal("Dach prüfen", keyword.Content);

        // the page's defaults lose against the text
        var onDay = await QuickAddService.AddAsync("Brot", new QuickAddDefaults(DueDate: AppClock.Today.AddDays(5)));
        Assert.Equal(AppClock.Today.AddDays(5), onDay.DueDate);
        var fromText = await QuickAddService.AddAsync("Brot heute", new QuickAddDefaults(DueDate: AppClock.Today.AddDays(5)));
        Assert.Equal(AppClock.Today, fromText.DueDate);

        // a day in short, as in Todoist (MatDo.Domain 1.5): the next Monday and tomorrow, and a "Fr." before a name stays text
        var monday = await QuickAddService.AddAsync("Zahnarzt mo 9 Uhr");
        Assert.Equal(("Zahnarzt", DayOfWeek.Monday, new TimeOnly(9, 0)), (monday.Content, monday.DueDate!.Value.DayOfWeek, monday.DueTime!.Value));
        var tomorrow = await QuickAddService.AddAsync("Müll mor");
        Assert.Equal(("Müll", AppClock.Today.AddDays(1)), (tomorrow.Content, tomorrow.DueDate!.Value));
        Assert.Null((await QuickAddService.AddAsync("Fr. Müller anrufen")).DueDate);

        // an ordinal before a weekday is that weekday of the month, not a day of the month (MatDo.Domain 1.6); a day of the year is its first date
        var third = await QuickAddService.AddAsync("Stammtisch every 3rd friday");
        Assert.Equal(("Stammtisch", "m:1:3x5", DayOfWeek.Friday), (third.Content, third.Recurrence, third.DueDate!.Value.DayOfWeek));
        var eve = await QuickAddService.AddAsync("Baum jeden 24.12.");
        Assert.Equal(("Baum", "y:1", 12, 24), (eve.Content, eve.Recurrence, eve.DueDate!.Value.Month, eve.DueDate!.Value.Day));
        // any ending of "jede" before a number (MatDo.Domain 1.6.1)
        var washer = await QuickAddService.AddAsync("Waschmaschine reinigen jede 3 Monate");
        Assert.Equal(("Waschmaschine reinigen", "m:3"), (washer.Content, washer.Recurrence));

        var preview = QuickAddService.Preview("Milch morgen #Haus");
        Assert.Contains(preview.Marks, mark => mark.Kind == MatDo.Domain.Parsing.TokenKind.Date);
        Assert.Contains(preview.Marks, mark => mark.Kind == MatDo.Domain.Parsing.TokenKind.Project);
    }

    [Fact]
    public async Task Views_show_today_with_overdue_upcoming_and_labels()
    {
        await _data.OpenNewAsync();
        var today = AppClock.Today;
        await TestData.TaskAsync("Gestern", due: today.AddDays(-1));
        await TestData.TaskAsync("Heute", due: today);
        await TestData.TaskAsync("Übermorgen", due: today.AddDays(2));
        await TestData.TaskAsync("Ohne Datum");

        Assert.Equal(["Gestern", "Heute"], TaskService.Today().Select(row => row.Task.Content));
        var upcoming = TaskService.Upcoming();
        Assert.Equal("Überfällig", upcoming[0].Title);
        Assert.Equal(1 + TaskService.UpcomingDays, upcoming.Count);
        Assert.Equal("Übermorgen", upcoming.Single(group => group.Day == today.AddDays(2)).Rows.Single().Task.Content);
        Assert.Equal(4, TaskService.OfProject(ProjectService.Inbox()!.Id)[0].Rows.Count);
        Assert.Single(TaskService.Search(new TaskFilter(Due: DueFilter.NoDate)));
        Assert.Single(TaskService.Search(new TaskFilter(Text: "morgen")));
    }

    [Fact]
    public async Task Projects_sections_and_labels_are_checked_and_kept()
    {
        await _data.OpenNewAsync();
        var error = await Assert.ThrowsAsync<BusinessException>(() => ProjectService.SaveAsync(ProjectService.New() with { Name = " " }, null));
        Assert.Equal(nameof(TaskProject.Name), error.Field);
        await Assert.ThrowsAsync<BusinessException>(() => ProjectService.DeleteAsync(ProjectService.Inbox()!));
        await Assert.ThrowsAsync<BusinessException>(() => ProjectService.SaveAsync(ProjectService.New() with { Name = "Bunt", Color = "#123456" }, null));

        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus", Color = "#299438" }, null);
        haus = await ProjectService.AddSectionAsync(haus, "A");
        haus = await ProjectService.AddSectionAsync(haus, "B");
        haus = await ProjectService.MoveSectionAsync(haus, haus.Sections.Single(section => section.Name == "B").Id, -1);
        Assert.Equal(["B", "A"], haus.Sections.OrderBy(section => section.SortOrder).Select(section => section.Name));
        var task = await TaskService.SaveAsync(TaskService.New() with { Content = "x", ProjectId = haus.Id, SectionId = haus.Sections[0].Id }, null);
        haus = await ProjectService.DeleteSectionAsync(haus, task.SectionId!);
        Assert.Null(TaskService.Find(task.Id)!.SectionId);

        var label = await LabelService.SaveAsync(LabelService.New() with { Name = "@wichtig" }, null);
        Assert.Equal("wichtig", label.Name);
        await TaskService.SaveAsync(TaskService.Find(task.Id)! with { Labels = [label.Id] }, TaskService.Find(task.Id));
        await LabelService.DeleteAsync(label);
        Assert.Empty(TaskService.Find(task.Id)!.Labels);
    }

    [Fact]
    public async Task A_second_inbox_gives_its_tasks_to_the_inbox_and_goes()
    {
        var folder = _data.Path_("Alt");
        Directory.CreateDirectory(Path.Combine(folder, "Projekte"));
        Directory.CreateDirectory(Path.Combine(folder, "Aufgaben", "Eingang"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Projekte", "Eingang.json"), """{ "id": "4f1c-alt", "name": "Eingang", "isInbox": true, "revision": 1 }""");
        await File.WriteAllTextAsync(Path.Combine(folder, "Aufgaben", "Eingang", "Milch.json"), """{ "id": "t1", "projectId": "4f1c-alt", "content": "Milch", "revision": 1 }""");
        await TestData.OpenFolderAsync(folder, "Alt");

        Assert.Equal("inbox", ProjectService.Inbox()!.Id);
        Assert.Single(ProjectService.All(), project => project.IsInbox);
        Assert.Equal("inbox", TaskService.Find("t1")!.ProjectId);
        Assert.Equal("Milch", TaskService.OfProject("inbox")[0].Rows.Single().Task.Content);

        // read again from the files: still one inbox
        await LibraryService.ScanAsync();
        Assert.Single(ProjectService.All(), project => project.IsInbox);
    }

    [Fact]
    public async Task A_list_of_a_newer_MatDo_is_only_read()
    {
        var folder = _data.Path_("Neuer");
        Directory.CreateDirectory(Path.Combine(folder, ".thixdo"));
        await File.WriteAllTextAsync(Path.Combine(folder, ".thixdo", "library.json"), """{ "id": "4f1c0000-0000-0000-0000-000000000000", "name": "Neuer", "formatVersion": 2 }""");
        Directory.CreateDirectory(Path.Combine(folder, "Projekte"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Projekte", "Eingang.json"), """{ "id": "inbox", "name": "Eingang", "isInbox": true, "revision": 1 }""");
        await TestData.OpenFolderAsync(folder, "Neuer");

        Assert.False(LibraryService.CanWrite);
        Assert.NotNull(LibraryService.ReadOnlyReason);
        await Assert.ThrowsAsync<BusinessException>(() => TestData.TaskAsync("geht nicht"));
    }

    [Fact]
    public async Task A_check_off_of_a_repeating_task_that_was_moved_since_says_so_when_it_cannot_be_taken_back()
    {
        await _data.OpenNewAsync();
        var repeating = await TaskService.SaveAsync(TaskService.New() with { Content = "Wochenbericht", DueDate = AppClock.Today, Recurrence = "w:1" }, null);
        var moved = await TaskService.CompleteAsync(repeating);
        Assert.Equal(AppClock.Today.AddDays(7), moved.DueDate);
        moved = await TaskService.ScheduleOnAsync(moved, AppClock.Today.AddDays(9));

        var error = await Assert.ThrowsAsync<BusinessException>(() => TaskService.ReopenAsync(moved));
        Assert.Equal(FolderSource.MovedSince, error.Message);

        // an open task without any check-off is simply not done
        var open = await TestData.TaskAsync("Offen");
        error = await Assert.ThrowsAsync<BusinessException>(() => TaskService.ReopenAsync(open));
        Assert.Equal("Diese Aufgabe ist nicht erledigt.", error.Message);
    }

    [Fact]
    public async Task A_record_of_a_newer_format_is_shown_but_not_written()
    {
        await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        Directory.CreateDirectory(Path.Combine(root, "Aufgaben", "Eingang"));
        await File.WriteAllTextAsync(Path.Combine(root, "Aufgaben", "Eingang", "Neu.json"), """{ "id": "n1", "projectId": "inbox", "content": "Neu", "revision": 1, "formatVersion": 2 }""");
        await LibraryService.ScanAsync();
        var task = TaskService.Find("n1")!;
        Assert.Equal("Neu", task.Content);
        await Assert.ThrowsAsync<BusinessException>(() => TaskService.SaveAsync(task with { Priority = 1 }, task));
    }

    [Fact]
    public async Task Files_written_by_hand_are_read_and_the_index_is_a_cache()
    {
        var library = await _data.OpenNewAsync();
        var root = LibraryService.CurrentRoot!;
        Directory.CreateDirectory(Path.Combine(root, "Aufgaben", "Eingang"));
        await File.WriteAllTextAsync(Path.Combine(root, "Aufgaben", "Eingang", "Von Hand.json"), """{ "id": "hand-1", "projectId": "inbox", "content": "Von Hand", "dueDate": "2026-12-24" }""");
        var result = await LibraryService.ScanAsync();
        Assert.Equal(1, result.Added);
        Assert.Equal(new DateOnly(2026, 12, 24), TaskService.Find("hand-1")!.DueDate);

        LibraryService.Close();
        File.Delete(Path.Combine(AppPaths.LibraryDirectory(library.Id), "index.json"));
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        Assert.NotNull(TaskService.Find("hand-1"));
        Assert.NotNull(ProjectService.Inbox());
    }

    [Fact]
    public async Task The_sample_list_has_every_kind_of_task()
    {
        await SampleLibrary.CreateAsync(_data.Path_("Beispiel"));
        Assert.True(ProjectService.List().Count >= 4);
        Assert.Contains(TaskService.All(), task => task.ParentId is not null);
        Assert.Contains(TaskService.All(), task => task.IsRepeating);
        Assert.Contains(TaskService.All(), task => task.IsCompleted);
        Assert.Contains(TaskService.All(), task => task.Comments.Count > 0);
        Assert.NotEmpty(TaskService.Today());
        Assert.NotEmpty(TaskService.Completed());
        Assert.Equal(3, TaskService.OfProject(ProjectService.Inbox()!.Id)[0].Rows.Count);
    }
}
