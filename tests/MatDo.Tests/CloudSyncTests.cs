using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Tests;

/// <summary>
/// MatCloud (app "do") against <see cref="FakeCloud"/>: the lists of one computer appear on the other – never a password or a token –, the
/// MatCloud list is mirrored record by record both ways (a readable folder list on every device), deletions are tombstones, a push that lost is merged
/// per field and pushed again, and a folder without its <c>.thixdo/library.json</c> sends nothing. An old state of this computer never writes over what
/// is newer: not after it was signed out or offline, not when MatCloud lost its data or an older backup is back.
/// </summary>
public sealed class CloudSyncTests : IDisposable
{
    private const string Server = "https://cloud.example.com";
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 10, 0, 0, TimeSpan.FromHours(1));
    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();

    public CloudSyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
    }

    public void Dispose() => _data.Dispose();

    private async Task ConnectAsync(string computer, string device)
    {
        _data.UseComputer(computer);
        CloudSyncService.ResetForTests();
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, device);
    }

    /// <summary>Opens the MatCloud list of this computer and reads it.</summary>
    private static async Task<Library> OpenCloudListAsync()
    {
        var list = LibraryService.List().Single(library => library.Kind == LibraryKind.Cloud);
        await LibraryService.OpenAsync(list.Id);
        await LibraryService.ScanAsync();
        return list;
    }

    /// <summary>The MatCloud list of anna-pc with these tasks, open and synced; the clock stands at <see cref="Start"/>.</summary>
    private async Task<IReadOnlyList<TaskItem>> SyncedAsync(params string[] contents)
    {
        AppClock.Pin(Start);
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var tasks = new List<TaskItem>();
        foreach (var content in contents)
        {
            tasks.Add(await TestData.TaskAsync(content));
        }

        await SyncAsync();
        _cloud.Pushed.Clear();
        return tasks;
    }

    /// <summary>One round; the open list then reads what came (the app does it on <see cref="CloudRecordMirror.RecordsArrived"/>).</summary>
    private static async Task SyncAsync()
    {
        await CloudSyncService.SyncOnceAsync();
        await LibraryService.ScanAsync();
    }

    /// <summary>The same account signs in again on this computer.</summary>
    private static Task SignInAgainAsync() => CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");

    /// <summary>This computer changes a task, <paramref name="minute"/> minutes after <see cref="Start"/>.</summary>
    private static async Task ChangeAsync(TaskItem task, int minute, Func<TaskItem, TaskItem> change)
    {
        AppClock.Pin(Start.AddMinutes(minute));
        var current = TaskService.Find(task.Id)!;
        await TaskService.SaveAsync(change(current), current);
    }

    /// <summary>Another device of the account changes a field of a task, <paramref name="minute"/> minutes after <see cref="Start"/>.</summary>
    private void ChangeElsewhere(TaskItem task, int minute, string field, System.Text.Json.Nodes.JsonNode value)
        => _cloud.ChangeElsewhere("tasks", task.Id, Start.AddMinutes(minute), record => record[field] = value);

    /// <summary>What this computer remembers of the cloud list, beside its index.</summary>
    private static string MirrorFile() => Path.Combine(AppPaths.LibraryDirectory(LibraryService.List().Single(library => library.Kind == LibraryKind.Cloud).Id), "mirror.json");

    private TaskItem InCloud(TaskItem task) => LibraryFiles.FromJson<TaskItem>(_cloud.Items[("tasks", task.Id)].Data!)!;

    /// <summary>The files of the list with this task in them (not the trash).</summary>
    private static List<string> FilesOf(TaskItem task) =>
        [.. new[] { LibraryLayout.TasksFolder, LibraryLayout.CompletedFolder }.Select(folder => LibraryLayout.ToLocal(LibraryService.CurrentRoot!, folder)).Where(Directory.Exists)
            .SelectMany(folder => Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories)).Where(file => File.ReadAllText(file).Contains(task.Id, StringComparison.Ordinal))];

    /// <summary>This computer and MatCloud have the same task, and nothing is left to send.</summary>
    private void AssertBoth(TaskItem task, Action<TaskItem> check)
    {
        check(TaskService.Find(task.Id)!);
        check(InCloud(task));
        Assert.Empty(CloudRecordMirror.PendingItems(10));
    }

    [Fact]
    public async Task Lists_reach_the_other_computer_without_their_secrets()
    {
        var folder = _data.Path_("Privat");
        Directory.CreateDirectory(folder);
        await ConnectAsync("anna-pc", "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        LibraryService.Save(new LibraryInput { Name = "NAS", Kind = LibraryKind.NetworkShare, ShareAddress = @"\\nas\aufgaben", UserName = "anna", Password = "nas-geheim" });
        LibraryService.Save(new LibraryInput { Name = "Firma", Kind = LibraryKind.MatDo, ServerUrl = "https://do.example.com", Token = "mdo_geheim" });
        await CloudSyncService.SyncOnceAsync();

        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("geheim", StringComparison.Ordinal) == true);
        Assert.Equal(3, _cloud.Live("libraries").Count);

        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        Assert.Equal(["Firma", "MatCloud", "NAS", "Privat"], LibraryService.List().Select(each => each.Name).Order());
        Assert.All(LibraryService.List(), each => Assert.False(each.HasSecret));
        Assert.Equal(folder, LibraryService.Find(library.Id)!.FolderPath);
    }

    [Fact]
    public async Task The_cloud_list_is_mirrored_record_by_record_both_ways()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus", Color = "#299438" }, null);
        var task = await TestData.TaskAsync("Rasen mähen", haus.Id, AppClock.Today);
        await KeywordService.SaveAsync(new Dictionary<MatDo.Domain.Parsing.KeywordKind, string> { [MatDo.Domain.Parsing.KeywordKind.Project] = "Projekt" });
        await CloudSyncService.SyncOnceAsync();

        Assert.Contains(_cloud.Live("projects"), item => item.Key == haus.Id);
        Assert.Contains(_cloud.Live("projects"), item => item.Key == "inbox");
        Assert.Contains(_cloud.Live("tasks"), item => item.Key == task.Id && item.Data!.Contains("Rasen mähen", StringComparison.Ordinal));
        Assert.Single(_cloud.Live("settings"));
        Assert.Empty(_cloud.Live("libraries"));

        // Ben: the same list, a readable folder of its own
        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        var onBen = await OpenCloudListAsync();
        Assert.StartsWith(_data.Folder, onBen.FolderPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(onBen.FolderPath, "Aufgaben", "Haus", "Rasen mähen.json")));
        Assert.Equal("Rasen mähen", TaskService.Find(task.Id)!.Content);
        Assert.Single(ProjectService.All(), project => project.IsInbox);

        // Ben checks it off and renames the project: Anna gets both
        await TaskService.CompleteAsync(TaskService.Find(task.Id)!);
        await ProjectService.SaveAsync(ProjectService.Find(haus.Id)! with { Name = "Haus und Garten" }, ProjectService.Find(haus.Id));
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        var onAnna = await OpenCloudListAsync();
        Assert.True(TaskService.Find(task.Id)!.IsCompleted);
        Assert.Equal("Haus und Garten", ProjectService.Find(haus.Id)!.Name);
        Assert.True(File.Exists(Path.Combine(onAnna.FolderPath, "Projekte", "Haus und Garten.json")));
        Assert.False(File.Exists(Path.Combine(onAnna.FolderPath, "Projekte", "Haus.json")));

        // a deletion is a tombstone that reaches Ben
        await TaskService.DeleteAsync(TaskService.Find(task.Id)!);
        await CloudSyncService.SyncOnceAsync();
        Assert.True(_cloud.Items[("tasks", task.Id)].IsDeleted);
        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();
        Assert.Null(TaskService.Find(task.Id));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    public async Task Different_fields_changed_on_two_computers_are_both_kept(int minuteOfAnna)
    {
        AppClock.Pin(Start);
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var task = await TestData.TaskAsync("Angebot");
        await CloudSyncService.SyncOnceAsync();

        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();

        // Anna changes the priority (offline) – before or after Ben –, Ben the description at 10:10 and syncs first
        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await OpenCloudListAsync();
        await ChangeAsync(task, minuteOfAnna, onAnna => onAnna with { Priority = 1 });

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await OpenCloudListAsync();
        await ChangeAsync(task, 10, onBen => onBen with { Description = "für Becker" });
        await CloudSyncService.SyncOnceAsync();

        // Anna reads Ben's change before she sends hers: merged, both changes are in the cloud
        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        AppClock.Pin(Start.AddMinutes(20));
        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal(1, both.Priority);
            Assert.Equal("für Becker", both.Description);
        });
    }

    // ---- Changes made here and elsewhere ---------------------------------------------------------------------------

    [Fact]
    public async Task What_this_computer_changed_offline_keeps_what_another_device_changed_in_the_same_task()
    {
        var task = (await SyncedAsync("Angebot"))[0];

        // another device changes the description; this computer, still offline, the priority – later, so MatCloud alone would take its whole record
        ChangeElsewhere(task, 5, "description", "für Becker");
        await ChangeAsync(task, 10, current => current with { Priority = 1 });

        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(1, both.Priority);
        });
    }

    /// <summary>A file this computer only took over was not changed here, however another device writes its JSON.</summary>
    [Fact]
    public async Task What_only_others_changed_is_never_sent_from_here()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 5, "description", "für Becker");
        await SyncAsync();
        ChangeElsewhere(task, 6, "priority", 2);
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(2, both.Priority);
        });
        Assert.Empty(_cloud.Pushed);
    }

    [Theory]
    [InlineData(5, 10, "vom iPhone")]
    [InlineData(10, 5, "vom Computer")]
    public async Task The_later_one_wins_when_both_changed_the_same_field(int minuteHere, int minuteThere, string expected)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, minuteThere, "content", "vom iPhone");
        await ChangeAsync(task, minuteHere, current => current with { Content = "vom Computer" });

        AppClock.Pin(Start.AddMinutes(20));
        await SyncAsync();
        AssertBoth(task, both => Assert.Equal(expected, both.Content));
    }

    /// <summary>A merge is no change of its own: it must not beat what somebody changed after the two versions it was made of.</summary>
    [Fact]
    public async Task A_merge_does_not_count_as_later_than_the_changes_it_brings_together()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 5, "description", "für Becker");
        await ChangeAsync(task, 10, current => current with { Priority = 1 });

        // hours later the two are brought together: a third device that changed the priority at 10:30 and was offline until now is still the last one
        AppClock.Pin(Start.AddHours(5));
        await SyncAsync();
        Assert.InRange(InCloud(task).UpdatedAt, Start.AddMinutes(10), Start.AddMinutes(11));
        Assert.Equal(InCloud(task).UpdatedAt, _cloud.Items[("tasks", task.Id)].UpdatedAt);
    }

    [Fact]
    public async Task A_push_that_lost_is_merged_per_field_and_pushed_again()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        await ChangeAsync(task, 5, current => current with { Priority = 1 });

        // another device is faster: its change comes in after this computer has read the cloud, and before it sends
        _cloud.DuringNextPush = () =>
        {
            ChangeElsewhere(task, 10, "description", "für Becker");
            return Task.CompletedTask;
        };
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal(1, both.Priority);
            Assert.Equal("für Becker", both.Description);
        });
    }

    /// <summary>A clock behind the one of the device that wrote the record last: the change is not lost and not sent for ever.</summary>
    [Fact]
    public async Task A_change_of_a_computer_whose_clock_is_behind_goes_up()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 30, "description", "für Becker");
        await SyncAsync();
        await ChangeAsync(task, 5, current => current with { Priority = 1 });
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal(1, both.Priority);
            Assert.Equal("für Becker", both.Description);
        });
    }

    [Fact]
    public async Task A_change_made_while_a_push_is_on_its_way_goes_up_too()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        await ChangeAsync(task, 5, current => current with { Priority = 1 });
        _cloud.DuringNextPush = () => ChangeAsync(task, 6, current => current with { Description = "für Becker" });
        await SyncAsync();
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal(1, both.Priority);
            Assert.Equal("für Becker", both.Description);
        });
    }

    /// <summary>The form of a task is open while another device's version comes in – with the revision the form started from: a device that did not know it.</summary>
    [Fact]
    public async Task A_save_that_started_from_another_version_with_the_same_revision_is_merged()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        await ChangeAsync(task, 5, current => current with { Priority = 2 });
        await SyncAsync();
        var form = TaskService.Find(task.Id)!;
        _cloud.ChangeElsewhere("tasks", task.Id, Start.AddMinutes(10), record =>
        {
            record["description"] = "für Becker";
            record["revision"] = form.Revision - 1;
        });
        await SyncAsync();
        Assert.Equal(form.Revision, TaskService.Find(task.Id)!.Revision);

        AppClock.Pin(Start.AddMinutes(15));
        await TaskService.SaveAsync(form with { Priority = 1 }, form);
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(1, both.Priority);
        });
    }

    /// <summary>
    /// The task was renamed, checked off or its project renamed elsewhere: its file lies in another place since the last round, and the open list has not read
    /// the folder again yet when somebody saves here. Both changes stay, in one file.
    /// </summary>
    [Theory]
    [InlineData("renamed")]
    [InlineData("completed")]
    [InlineData("project renamed")]
    public async Task A_save_right_after_the_file_moved_keeps_both_changes(string elsewhere)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        _cloud.ChangeElsewhere("projects", "haus", Start.AddMinutes(1), record => record["name"] = "Haus");
        ChangeElsewhere(task, 2, "projectId", "haus");
        await SyncAsync();
        var file = TestData.FileOf(task.Id);
        if (elsewhere == "project renamed")
        {
            _cloud.ChangeElsewhere("projects", "haus", Start.AddMinutes(5), record => record["name"] = "Garten");
        }
        else
        {
            _cloud.ChangeElsewhere("tasks", task.Id, Start.AddMinutes(5), record =>
            {
                if (elsewhere == "renamed")
                {
                    record["content"] = "Angebot Becker";
                    return;
                }

                record["isCompleted"] = true;
                record["completedAt"] = Start.AddMinutes(5);
            });
        }

        await CloudSyncService.SyncOnceAsync();
        Assert.False(File.Exists(file));
        await ChangeAsync(task, 10, current => current with { Priority = 1 });
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal(1, both.Priority);
            Assert.Equal(elsewhere == "renamed" ? "Angebot Becker" : "Angebot", both.Content);
            Assert.Equal(elsewhere == "completed", both.IsCompleted);
        });
        Assert.Single(FilesOf(task));
    }

    /// <summary>The same moment, but another new task has the old file name by now: it is not written over.</summary>
    [Fact]
    public async Task A_save_right_after_another_task_took_the_file_name_leaves_that_one_alone()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 5, "content", "Angebot Becker");
        var other = task with { Id = "neu-1" };
        _cloud.ChangeElsewhere("tasks", other.Id, Start.AddMinutes(6), record =>
        {
            record["content"] = "Angebot";
            record["projectId"] = "inbox";
        });
        await CloudSyncService.SyncOnceAsync();
        await ChangeAsync(task, 10, current => current with { Priority = 1 });
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("Angebot Becker", both.Content);
            Assert.Equal(1, both.Priority);
        });
        AssertBoth(other, both =>
        {
            Assert.Equal("Angebot", both.Content);
            Assert.NotEqual(1, both.Priority);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_deletion_right_after_the_file_moved_counts(bool isSubTask)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var child = await TestData.TaskAsync("Preise prüfen", parentId: task.Id);
        await SyncAsync();
        ChangeElsewhere(isSubTask ? child : task, 5, "content", "Angebot Becker");
        await CloudSyncService.SyncOnceAsync();
        AppClock.Pin(Start.AddMinutes(10));
        await TaskService.DeleteAsync(task);
        await SyncAsync();
        Assert.All([task, child], gone =>
        {
            Assert.True(_cloud.Items[("tasks", gone.Id)].IsDeleted);
            Assert.Null(TaskService.Find(gone.Id));
            Assert.Empty(FilesOf(gone));
        });
    }

    /// <summary>Deleted elsewhere a moment ago: who saves now hears it, as a moment later, and the task stays deleted.</summary>
    [Fact]
    public async Task A_save_right_after_the_task_was_deleted_says_so()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        _cloud.DeleteElsewhere("tasks", task.Id, Start.AddMinutes(5));
        await CloudSyncService.SyncOnceAsync();
        await Assert.ThrowsAsync<BusinessException>(() => ChangeAsync(task, 10, current => current with { Priority = 1 }));
        await SyncAsync();
        Assert.True(_cloud.Items[("tasks", task.Id)].IsDeleted);
        Assert.Empty(FilesOf(task));
    }

    /// <summary>The identity of a task is its id: its old file name may belong to another task by now.</summary>
    [Fact]
    public async Task A_new_task_with_the_old_name_of_another_one_is_not_mixed_up_with_it()
    {
        var offer = (await SyncedAsync("Angebot"))[0];
        await ChangeAsync(offer, 5, current => current with { Content = "Angebot Becker" });
        var second = await TestData.TaskAsync("Angebot");
        ChangeElsewhere(offer, 6, "description", "bis Freitag");
        await SyncAsync();
        AssertBoth(offer, both =>
        {
            Assert.Equal("Angebot Becker", both.Content);
            Assert.Equal("bis Freitag", both.Description);
        });
        AssertBoth(second, both =>
        {
            Assert.Equal("Angebot", both.Content);
            Assert.True(string.IsNullOrEmpty(both.Description));
        });
    }

    [Fact]
    public async Task A_task_from_another_device_does_not_take_the_file_of_one_with_the_same_name()
    {
        var mine = (await SyncedAsync("Milch"))[0];
        var other = mine with { Id = "0f0f0f0f-1111-2222-3333-444444444444" };
        _cloud.ChangeElsewhere("tasks", other.Id, Start.AddMinutes(5), record =>
        {
            record["content"] = "Milch";
            record["projectId"] = "inbox";
            record["description"] = "vom iPhone";
        });
        await SyncAsync();
        AssertBoth(mine, both => Assert.True(string.IsNullOrEmpty(both.Description)));
        AssertBoth(other, both => Assert.Equal("vom iPhone", both.Description));
        Assert.EndsWith("Milch.json", TestData.FileOf(mine.Id), StringComparison.Ordinal);
        Assert.EndsWith("Milch 0f0f0f.json", TestData.FileOf(other.Id), StringComparison.Ordinal);
    }

    /// <summary>
    /// The file is held by another program just when a change of another device arrives (it cannot be read, or only not replaced): the old file must not go up
    /// over it afterwards.
    /// </summary>
    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Read)]
    public async Task A_change_that_could_not_be_written_waits_and_is_not_written_over(FileShare others)
    {
        if (others != FileShare.None && !OperatingSystem.IsWindows())
        {
            return; // only Windows refuses to replace a file that is open
        }

        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 5, "description", "für Becker");
        using (new FileStream(TestData.FileOf(task.Id), FileMode.Open, FileAccess.Read, others))
        {
            await CloudSyncService.SyncOnceAsync();
        }

        Assert.Empty(Directory.GetFiles(LibraryService.CurrentRoot!, "*.tmp-*", SearchOption.AllDirectories));

        // it waits on the disk, too: the next start of MatDo knows it
        var waiting = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(MirrorFile()))!["waiting"]![$"tasks/{task.Id}"]!["data"]!.GetValue<string>();
        Assert.Equal("für Becker", LibraryFiles.FromJson<TaskItem>(waiting)!.Description);
        await ChangeAsync(task, 10, current => current with { Priority = 1 });
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(1, both.Priority);
        });
    }

    /// <summary>What a newer MatDo wrote and this one cannot read stays as it is in the cloud, also when the task is changed here.</summary>
    [Fact]
    public async Task A_version_this_MatDo_cannot_read_is_not_written_over()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 5, "priority", "hoch");
        await ChangeAsync(task, 10, current => current with { Description = "für Becker" });
        await SyncAsync();
        Assert.Contains("hoch", _cloud.Items[("tasks", task.Id)].Data!, StringComparison.Ordinal);
        Assert.Empty(_cloud.Pushed);
        Assert.Equal("für Becker", TaskService.Find(task.Id)!.Description);

        // one it can read follows: now both changes are there
        ChangeElsewhere(task, 15, "priority", 1);
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(1, both.Priority);
        });
    }

    /// <summary>What a newer MatDo wrote in a format of its own is not mixed with a change of this one (docs/FORMAT.md › Versions): it waits for the update of MatDo.</summary>
    [Fact]
    public async Task A_record_of_a_newer_format_is_not_merged()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 5, "formatVersion", 2);
        await ChangeAsync(task, 10, current => current with { Description = "für Becker" });
        await SyncAsync();
        Assert.Empty(_cloud.Pushed);
        Assert.Equal(2, InCloud(task).FormatVersion);
        Assert.Equal("für Becker", TaskService.Find(task.Id)!.Description);
    }

    /// <summary>One record another program filled with nonsense waits; everything else goes on.</summary>
    [Fact]
    public async Task A_record_that_makes_no_sense_does_not_stop_the_others()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        await ProjectService.AddSectionAsync(ProjectService.Inbox()!, "Heute noch");
        _cloud.ChangeElsewhere("projects", "inbox", Start.AddMinutes(5), record => record["sections"] = System.Text.Json.Nodes.JsonNode.Parse("[null]"));
        ChangeElsewhere(task, 6, "description", "für Becker");
        File.Delete(MirrorFile());
        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("für Becker", both.Description));
        Assert.Empty(_cloud.Pushed);
        Assert.Equal("Heute noch", ProjectService.Inbox()!.Sections.Single().Name);
    }

    /// <summary>The loop as the app runs it: the long poll ends when another device changed something, and a change of the lists here wakes it.</summary>
    [Fact]
    public async Task The_running_sync_takes_over_and_sends_on_its_own()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        CloudSyncService.RunsInBackground = true;
        CloudSyncService.Start();
        await UntilAsync(() => CloudSyncService.Status.State == CloudState.Online);
        ChangeElsewhere(task, 5, "description", "für Becker");
        await UntilAsync(() => File.ReadAllText(TestData.FileOf(task.Id)).Contains("für Becker", StringComparison.Ordinal));

        var folder = _data.Path_("Privat");
        Directory.CreateDirectory(folder);
        var library = LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        await UntilAsync(() => _cloud.Live("libraries").Any(item => item.Key == library.Id.ToString("D")));
        CloudSyncService.Stop();

        static async Task UntilAsync(Func<bool> isSo)
        {
            for (var attempt = 0; attempt < 500 && !isSo(); attempt++)
            {
                await Task.Delay(20);
            }

            Assert.True(isSo());
        }
    }

    [Fact]
    public async Task The_open_list_hears_when_something_came_and_only_then()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        var old = File.ReadAllBytes(file);
        var times = 0;
        EventHandler count = (_, _) => times++;
        CloudRecordMirror.RecordsArrived += count;
        try
        {
            await ChangeAsync(task, 5, current => current with { Priority = 1 });
            await CloudSyncService.SyncOnceAsync();
            Assert.Equal(0, times);
            ChangeElsewhere(task, 10, "description", "für Becker");
            await CloudSyncService.SyncOnceAsync();
            Assert.Equal(1, times);

            // an older file is back: the later version takes its place
            File.WriteAllBytes(file, old);
            await CloudSyncService.SyncOnceAsync();
            Assert.Equal(2, times);
        }
        finally
        {
            CloudRecordMirror.RecordsArrived -= count;
        }
    }

    [Fact]
    public async Task Others_changes_arrive_while_MatCloud_takes_nothing()
    {
        var tasks = await SyncedAsync("Angebot", "Milch");
        ChangeElsewhere(tasks[0], 5, "description", "für Becker");
        await ChangeAsync(tasks[1], 6, current => current with { Priority = 1 });
        _cloud.IsFull = true;
        await Assert.ThrowsAsync<MatCloud.Contract.CloudException>(() => CloudSyncService.SyncOnceAsync());
        await LibraryService.ScanAsync();
        Assert.Equal("für Becker", TaskService.Find(tasks[0].Id)!.Description);

        _cloud.IsFull = false;
        await SyncAsync();
        AssertBoth(tasks[1], both => Assert.Equal(1, both.Priority));
    }

    // ---- Deleted here, changed elsewhere ---------------------------------------------------------------------------

    [Theory]
    [InlineData(5, 10, true)]
    [InlineData(10, 5, false)]
    public async Task The_later_one_wins_when_a_deletion_meets_a_change(int minuteHere, int minuteThere, bool isThere)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, minuteThere, "description", "für Becker");
        AppClock.Pin(Start.AddMinutes(minuteHere));
        await TaskService.DeleteAsync(TaskService.Find(task.Id)!);

        // it is sent later than both: what counts is when it was deleted
        AppClock.Pin(Start.AddMinutes(20));
        await SyncAsync();
        Assert.Equal(isThere, !_cloud.Items[("tasks", task.Id)].IsDeleted);
        Assert.Equal(isThere ? "für Becker" : null, TaskService.Find(task.Id)?.Description);
        if (!isThere)
        {
            Assert.Equal(Start.AddMinutes(minuteHere), _cloud.Items[("tasks", task.Id)].UpdatedAt);
        }

        Assert.Empty(CloudRecordMirror.PendingItems(10));
    }

    [Theory]
    [InlineData(10, 5, true)]
    [InlineData(5, 10, false)]
    public async Task The_later_one_wins_when_a_change_meets_a_deletion(int minuteHere, int minuteThere, bool isThere)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        await ChangeAsync(task, minuteHere, current => current with { Priority = 1 });
        _cloud.DeleteElsewhere("tasks", task.Id, Start.AddMinutes(minuteThere));
        AppClock.Pin(Start.AddMinutes(20));
        await SyncAsync();
        Assert.Equal(isThere, !_cloud.Items[("tasks", task.Id)].IsDeleted);
        Assert.Equal(isThere ? 1 : null, TaskService.Find(task.Id)?.Priority);
        Assert.Empty(CloudRecordMirror.PendingItems(10));
    }

    /// <summary>Saved again as it was: that is no change, so the deletion of the other device stands.</summary>
    [Fact]
    public async Task A_task_saved_without_a_change_does_not_come_back()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        _cloud.DeleteElsewhere("tasks", task.Id, Start.AddMinutes(5));
        await ChangeAsync(task, 10, current => current);
        await SyncAsync();
        Assert.True(_cloud.Items[("tasks", task.Id)].IsDeleted);
        Assert.Null(TaskService.Find(task.Id));
    }

    [Fact]
    public async Task A_deletion_wins_over_a_version_of_a_device_whose_clock_is_ahead()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 30, "description", "für Becker");
        await SyncAsync();
        AppClock.Pin(Start.AddMinutes(5));
        await TaskService.DeleteAsync(TaskService.Find(task.Id)!);
        await SyncAsync();
        Assert.True(_cloud.Items[("tasks", task.Id)].IsDeleted);
        Assert.Null(TaskService.Find(task.Id));
    }

    /// <summary>A file deleted by hand says no time: it is gone everywhere, unless somebody changed the task meanwhile.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_deleted_by_hand_deletes_only_what_nobody_changed(bool isChangedElsewhere)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        File.Delete(TestData.FileOf(task.Id));
        if (isChangedElsewhere)
        {
            ChangeElsewhere(task, 5, "description", "für Becker");
        }

        AppClock.Pin(Start.AddMinutes(20));
        await SyncAsync();
        Assert.Equal(isChangedElsewhere, !_cloud.Items[("tasks", task.Id)].IsDeleted);
        Assert.Equal(isChangedElsewhere ? "für Becker" : null, TaskService.Find(task.Id)?.Description);
    }

    /// <summary>A file another program holds is not gone, also when it was given another name by hand: above all it is not deleted on the other devices.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_is_held_is_no_deletion(bool isRenamed)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        if (isRenamed)
        {
            File.Move(file, file.Replace("Angebot.json", "Angebot alt.json", StringComparison.Ordinal));
            file = file.Replace("Angebot.json", "Angebot alt.json", StringComparison.Ordinal);
        }

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await CloudSyncService.SyncOnceAsync();
        }

        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("Angebot", both.Content));
        Assert.Empty(_cloud.Pushed);
    }

    /// <summary>A file broken by hand is no deletion, either; the next change from elsewhere mends it, and the trash of the list keeps the broken one.</summary>
    [Fact]
    public async Task A_broken_file_is_mended_and_deletes_nothing()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        File.WriteAllText(file, "{ \"id\": ");
        await CloudSyncService.SyncOnceAsync();
        Assert.Empty(_cloud.Pushed);

        ChangeElsewhere(task, 5, "description", "für Becker");
        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("für Becker", both.Description));
        Assert.Contains(Directory.GetFiles(LibraryLayout.TrashDirectory(LibraryService.CurrentRoot!), "Angebot.json", SearchOption.AllDirectories), broken => File.ReadAllText(broken) == "{ \"id\": ");
    }

    /// <summary>
    /// A task on its way into another folder is not gone, and a record the sync just writes is not missing: the sync, the saves and the scan of the open list
    /// never work in the folder at once.
    /// </summary>
    [Fact]
    public async Task A_task_that_is_just_being_moved_is_no_deletion()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        Task<List<MatCloud.Contract.SyncItemDto>> pending;
        Task<TaskItem> save;
        Task scan;
        lock (CloudRecordMirror.Writing)
        {
            File.Move(file, file + ".tmp-1");
            pending = Task.Run(() => CloudRecordMirror.PendingItems(10));
            save = TaskService.CompleteAsync(task);
            scan = LibraryService.ScanAsync();
            Thread.Sleep(100);
            Assert.False(pending.IsCompleted || save.IsCompleted || scan.IsCompleted);
            File.Move(file + ".tmp-1", file);
        }

        Assert.DoesNotContain(await pending, item => item.IsDeleted);
        Assert.True((await save).IsCompleted);
        await scan;
        await SyncAsync();
        AssertBoth(task, both => Assert.True(both.IsCompleted));
    }

    /// <summary>Two files with the same id (a copy by hand, a conflict copy of a sync program): the later version counts, and the sync goes on.</summary>
    [Fact]
    public async Task A_copy_of_a_task_file_changes_nothing()
    {
        var tasks = await SyncedAsync("Angebot", "Milch");
        var file = TestData.FileOf(tasks[0].Id);
        File.Copy(file, file.Replace("Angebot.json", "Angebot - Kopie.json", StringComparison.Ordinal));
        await ChangeAsync(tasks[0], 5, current => current with { Priority = 1 });
        await ChangeAsync(tasks[1], 6, current => current with { Priority = 2 });
        await CloudSyncService.SyncOnceAsync();
        Assert.Equal(1, InCloud(tasks[0]).Priority);
        Assert.Equal(2, InCloud(tasks[1]).Priority);
        Assert.Equal(2, _cloud.Pushed.Count);
        Assert.Empty(CloudRecordMirror.PendingItems(10));
    }

    // ---- Signed out and in again -----------------------------------------------------------------------------------

    [Fact]
    public async Task What_others_did_while_this_computer_was_signed_out_stays()
    {
        var tasks = await SyncedAsync("Müll rausbringen", "Hecke schneiden", "Altes Ding", "Unnötig");
        var (bins, hedge, old, needless) = (tasks[0], tasks[1], tasks[2], tasks[3]);
        await CloudSyncService.DisconnectAsync();
        ChangeElsewhere(bins, 5, "content", "Müll und Papier rausbringen");
        ChangeElsewhere(hedge, 6, "content", "Hecke schneiden und düngen");
        _cloud.DeleteElsewhere("tasks", old.Id, Start.AddMinutes(7));

        // this computer goes on, too
        await ChangeAsync(hedge, 10, current => current with { Priority = 1 });
        await TaskService.DeleteAsync(TaskService.Find(needless.Id)!);
        AppClock.Pin(Start.AddMinutes(20));
        await SignInAgainAsync();
        await SyncAsync();

        AssertBoth(bins, both => Assert.Equal("Müll und Papier rausbringen", both.Content));
        AssertBoth(hedge, both =>
        {
            Assert.Equal("Hecke schneiden und düngen", both.Content);
            Assert.Equal(1, both.Priority);
        });
        Assert.Null(TaskService.Find(old.Id));
        Assert.True(_cloud.Items[("tasks", old.Id)].IsDeleted);
        Assert.Null(TaskService.Find(needless.Id));
        Assert.True(_cloud.Items[("tasks", needless.Id)].IsDeleted);
    }

    [Fact]
    public async Task Projects_labels_and_keywords_others_changed_meanwhile_stay_too()
    {
        await SyncedAsync("Angebot");
        var house = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus", Color = "#299438" }, null);
        var label = await LabelService.SaveAsync(LabelService.New() with { Name = "draußen" }, null);
        var mowing = await TestData.TaskAsync("Rasen mähen", house.Id);
        await KeywordService.SaveAsync(new Dictionary<MatDo.Domain.Parsing.KeywordKind, string> { [MatDo.Domain.Parsing.KeywordKind.Project] = "Projekt" });
        await SyncAsync();
        await CloudSyncService.DisconnectAsync();
        _cloud.ChangeElsewhere("projects", house.Id, Start.AddMinutes(5), record => record["name"] = "Haus und Garten");
        _cloud.ChangeElsewhere("labels", label.Id, Start.AddMinutes(5), record => record["name"] = "im Garten");
        _cloud.ChangeElsewhere("settings", "settings", Start.AddMinutes(5), record => record["keywords"] = System.Text.Json.Nodes.JsonNode.Parse("""{ "project": ["Bereich"] }"""));
        await ChangeAsync(mowing, 6, current => current with { Priority = 1 });
        _cloud.Pushed.Clear();
        await SignInAgainAsync();
        await SyncAsync();

        Assert.Equal("Haus und Garten", ProjectService.Find(house.Id)!.Name);
        Assert.Equal("im Garten", LabelService.All().Single().Name);
        Assert.Equal(["Bereich"], KeywordService.Get().Keywords["project"]);
        AssertBoth(mowing, both => Assert.Equal(1, both.Priority));
        Assert.EndsWith(Path.Combine("Aufgaben", "Haus und Garten", "Rasen mähen.json"), TestData.FileOf(mowing.Id), StringComparison.Ordinal);
        Assert.Equal([mowing.Id], _cloud.Pushed.Select(item => item.Key));
    }

    [Fact]
    public async Task Signing_in_again_sends_only_what_is_newer_here_or_missing_there()
    {
        var tasks = await SyncedAsync("Müll rausbringen", "Hecke schneiden");
        var folder = _data.Path_("Privat");
        Directory.CreateDirectory(folder);
        LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        await SyncAsync();
        _cloud.Pushed.Clear();

        await CloudSyncService.DisconnectAsync();
        await SignInAgainAsync();
        await SyncAsync();
        Assert.Empty(_cloud.Pushed);

        await CloudSyncService.DisconnectAsync();
        ChangeElsewhere(tasks[0], 5, "priority", 2);
        await ChangeAsync(tasks[1], 6, current => current with { Priority = 1 });
        var milk = await TestData.TaskAsync("Milch");
        await SignInAgainAsync();
        await SyncAsync();
        Assert.Equal(new[] { tasks[1].Id, milk.Id }.Order(), _cloud.Pushed.Select(item => item.Key).Order());
    }

    /// <summary>
    /// Everything is read again in several answers, and the network breaks off in the middle: what did not come yet is not missing in the cloud, and what is not
    /// here yet was not deleted.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reading_everything_in_parts_loses_and_sends_nothing(bool isNewComputer)
    {
        var tasks = await SyncedAsync("Angebot", "Milch", "Hecke schneiden", "Müll rausbringen", "Anna anrufen");
        ChangeElsewhere(tasks[1], 5, "priority", 1);
        _cloud.PageSize = 2;
        if (isNewComputer)
        {
            await ConnectAsync("ben-pc", "Ben-Laptop");
        }
        else
        {
            await CloudSyncService.DisconnectAsync();
            await SignInAgainAsync();
        }

        _cloud.BreaksOffAfter = 2;
        await Assert.ThrowsAsync<HttpRequestException>(() => CloudSyncService.SyncOnceAsync());
        Assert.Empty(CloudRecordMirror.PendingItems(100));
        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();
        Assert.Equal(tasks.Select(task => task.Content).Order(), TaskService.All().Select(task => task.Content).Order());
        Assert.Equal(1, TaskService.Find(tasks[1].Id)!.Priority);
        await SyncAsync();
        Assert.Empty(_cloud.Pushed);
    }

    /// <summary>
    /// mirror.json as MatDo wrote it before it kept the times: the versions in it are still what both had – but a folder that is a new one by now did not lose
    /// its tasks by a deletion.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_an_older_MatDo_remembered_still_counts(bool isNewFolder)
    {
        var tasks = await SyncedAsync("Angebot", "Milch");
        ChangeElsewhere(tasks[0], 5, "description", "für Becker");
        await ChangeAsync(tasks[0], 10, current => current with { Priority = 1 });
        var state = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(MirrorFile()))!.AsObject();
        state.Remove("folder");
        state.Remove("waiting");
        foreach (var record in state["records"]!.AsObject().Select(pair => pair.Value!.AsObject()))
        {
            record.Remove("updatedAt");
        }

        File.WriteAllText(MirrorFile(), state.ToJsonString());
        AppClock.Pin(Start.AddMinutes(20));
        if (isNewFolder)
        {
            var folder = LibraryService.Current!.FolderPath;
            LibraryService.Close();
            Directory.Delete(folder, recursive: true);
            await OpenCloudListAsync();
        }

        await SyncAsync();
        AssertBoth(tasks[0], both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(isNewFolder ? 4 : 1, both.Priority);
        });
        AssertBoth(tasks[1], both => Assert.Equal("Milch", both.Content));
        Assert.Equal(isNewFolder ? [] : [tasks[0].Id], _cloud.Pushed.Select(item => item.Key));
    }

    /// <summary>
    /// Nobody knows what was changed on which side (mirror.json is gone or broken, or an older MatDo forgot it): the later version counts as a whole, and what
    /// both sides collect is united.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_version_both_had_the_later_one_wins_as_a_whole(bool isBroken)
    {
        var tasks = await SyncedAsync("Müll rausbringen", "Hecke schneiden");
        var (bins, hedge) = (tasks[0], tasks[1]);
        AppClock.Pin(Start.AddMinutes(1));
        await TaskService.AddCommentAsync(TaskService.Find(bins.Id)!, "vom Computer");
        await ProjectService.AddSectionAsync(ProjectService.Inbox()!, "Heute noch");
        ChangeElsewhere(bins, 5, "content", "Müll und Papier");
        ChangeElsewhere(bins, 6, "comments", System.Text.Json.Nodes.JsonNode.Parse("""[{ "id": "c1", "author": "Anna", "text": "vom iPhone", "createdAt": "2026-12-09T10:06:00+01:00" }]""")!);
        _cloud.ChangeElsewhere("projects", "inbox", Start.AddMinutes(6), record => record["sections"] = System.Text.Json.Nodes.JsonNode.Parse("""[{ "id": "s1", "name": "Später", "sortOrder": 0 }]"""));
        ChangeElsewhere(hedge, 5, "priority", 2);
        await ChangeAsync(hedge, 10, current => current with { Content = "Hecke schneiden und düngen" });
        File.Delete(MirrorFile());
        if (isBroken)
        {
            File.WriteAllText(MirrorFile(), "{ \"records\": ");
        }

        AppClock.Pin(Start.AddMinutes(20));
        await SyncAsync();
        AssertBoth(bins, both =>
        {
            Assert.Equal("Müll und Papier", both.Content);
            Assert.Equal(["vom Computer", "vom iPhone"], both.Comments.Select(comment => comment.Text).Order());
        });
        AssertBoth(hedge, both =>
        {
            Assert.Equal("Hecke schneiden und düngen", both.Content);
            Assert.Equal(4, both.Priority);
        });
        Assert.Equal(["Heute noch", "Später"], ProjectService.Inbox()!.Sections.Select(section => section.Name).Order());
        Assert.Equal(2, LibraryFiles.FromJson<TaskProject>(_cloud.Items[("projects", "inbox")].Data!)!.Sections.Count);
    }

    /// <summary>The list was removed on this computer and added again: its folder is as it was then.</summary>
    [Fact]
    public async Task A_list_added_again_does_not_bring_its_old_state_back()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        LibraryService.Delete(LibraryService.Current!.Id);
        ChangeElsewhere(task, 5, "content", "Angebot Becker");
        await CloudSyncService.SyncOnceAsync();

        AppClock.Pin(Start.AddMinutes(10));
        LibraryService.Save(new LibraryInput { Name = "MatCloud", Kind = LibraryKind.Cloud });
        await OpenCloudListAsync();
        Assert.Equal("Angebot", TaskService.Find(task.Id)!.Content);
        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("Angebot Becker", both.Content));
    }

    [Fact]
    public async Task Another_account_gets_the_whole_list_and_the_first_one_keeps_its_own()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        await CloudSyncService.DisconnectAsync();
        var other = new FakeCloud();
        CloudClient.HandlerForTests = () => other;
        await CloudSyncService.ConnectAsync("https://cloud.example.org", FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        await SyncAsync();
        Assert.Contains(other.Live("tasks"), item => item.Key == task.Id);
        Assert.Contains(other.Live("projects"), item => item.Key == "inbox");
        Assert.False(_cloud.Items[("tasks", task.Id)].IsDeleted);
    }

    [Theory]
    [InlineData("https://matcloud.info", "anna", true)]
    [InlineData("https://matcloud.info", "Anna", true)]
    [InlineData("https://cloud.thixapps.de", "anna", true)]
    [InlineData("https://Cloud.Bymat.net", "anna", true)]
    [InlineData("https://matcloud.info", "ben", false)]
    [InlineData("https://cloud.example.com", "anna", false)]
    [InlineData("", "", false)]
    public void The_addresses_of_matcloud_info_are_one_account(string serverBefore, string nameBefore, bool isSame)
        => Assert.Equal(isSame, CloudSyncService.IsSameAccount(new CloudSettings { ServerUrl = serverBefore, UserName = nameBefore }, "https://matcloud.info", "anna"));

    // ---- MatCloud knows less than this computer --------------------------------------------------------------------

    [Fact]
    public async Task A_cloud_whose_data_was_deleted_gets_everything_again()
    {
        var task = (await SyncedAsync("Rasen mähen"))[0];
        var garden = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Garten", Color = "#299438" }, null);
        var label = await LabelService.SaveAsync(LabelService.New() with { Name = "draußen" }, null);
        var gone = await TestData.TaskAsync("Milch");
        await SyncAsync();
        await TaskService.DeleteAsync(TaskService.Find(gone.Id)!);
        await SyncAsync();

        // the person deleted the data of MatDo in MatCloud: that signs its devices out
        _cloud.DeleteData();
        var refused = await Assert.ThrowsAsync<MatCloud.Contract.CloudException>(() => CloudSyncService.SyncOnceAsync());
        Assert.True(refused.IsUnauthorized);
        await SignInAgainAsync();
        await SyncAsync();
        Assert.Equal([task.Id], _cloud.Live("tasks").Select(item => item.Key));
        Assert.Equal(new[] { garden.Id, "inbox" }.Order(), _cloud.Live("projects").Select(item => item.Key).Order());
        Assert.Equal([label.Id], _cloud.Live("labels").Select(item => item.Key));
        Assert.Equal("Rasen mähen", TaskService.Find(task.Id)!.Content);

        _cloud.Pushed.Clear();
        await SyncAsync();
        Assert.Empty(_cloud.Pushed);
    }

    /// <summary>The network breaks off while everything is read again: the next round begins anew, else what the cloud lost would stay lost.</summary>
    [Fact]
    public async Task A_cloud_whose_data_was_deleted_gets_everything_again_after_a_break_too()
    {
        var task = (await SyncedAsync("Rasen mähen"))[0];
        _cloud.DeleteData();
        for (var number = 1; number <= 4; number++)
        {
            _cloud.ChangeElsewhere("tasks", $"neu-{number}", Start.AddMinutes(number), record =>
            {
                record["content"] = $"Neu {number}";
                record["projectId"] = "inbox";
            });
        }

        _cloud.PageSize = 2;
        _cloud.BreaksOffAfter = 1;
        await SignInAgainAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => CloudSyncService.SyncOnceAsync());
        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("Rasen mähen", both.Content));
        Assert.Equal(5, TaskService.All().Count);
        Assert.Equal(5, _cloud.Live("tasks").Count);
    }

    [Fact]
    public async Task An_older_backup_of_the_cloud_is_brought_up_to_date()
    {
        var tasks = await SyncedAsync("Hecke schneiden", "Müll rausbringen", "Angebot");
        var (hedge, bins, offer) = (tasks[0], tasks[1], tasks[2]);
        var backup = _cloud.Backup();
        await ChangeAsync(hedge, 5, current => current with { Content = "Hecke schneiden und düngen" });
        var milk = await TestData.TaskAsync("Milch");
        ChangeElsewhere(offer, 6, "description", "für Becker");
        var folder = _data.Path_("Privat");
        Directory.CreateDirectory(folder);
        var library = LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        await SyncAsync();

        // the backup is back, and another device goes on with it: its change has a revision this computer had read before
        _cloud.Restore(backup);
        ChangeElsewhere(bins, 10, "priority", 1);
        await ChangeAsync(offer, 11, current => current with { Priority = 2 });
        AppClock.Pin(Start.AddMinutes(20));
        await SyncAsync();

        AssertBoth(hedge, both => Assert.Equal("Hecke schneiden und düngen", both.Content));
        AssertBoth(milk, both => Assert.Equal("Milch", both.Content));
        AssertBoth(bins, both => Assert.Equal(1, both.Priority));
        AssertBoth(offer, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(2, both.Priority);
        });
        Assert.Contains(_cloud.Live("libraries"), item => item.Key == library.Id.ToString("D"));
    }

    /// <summary>Who brings an older backup back wants what is in it: a task deleted since then is there again, on this computer too.</summary>
    [Fact]
    public async Task A_task_a_backup_brings_back_comes_back_here()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var backup = _cloud.Backup();
        AppClock.Pin(Start.AddMinutes(5));
        await TaskService.DeleteAsync(TaskService.Find(task.Id)!);
        await SyncAsync();
        Assert.True(_cloud.Items[("tasks", task.Id)].IsDeleted);

        _cloud.Restore(backup);
        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("Angebot", both.Content));
    }

    /// <summary>
    /// The long poll answers at once when the cloud is behind or somebody else changes the same task all the time, and there is something to send every time when
    /// the cloud takes nothing: that must not become one request after the other.
    /// </summary>
    [Theory]
    [InlineData("behind")]
    [InlineData("full")]
    [InlineData("refusing")]
    [InlineData("busy")]
    public async Task A_cloud_that_never_catches_up_is_not_asked_without_a_pause(string cloud)
    {
        var task = (await SyncedAsync("Hecke schneiden"))[0];
        var backup = _cloud.Backup();
        await ChangeAsync(task, 5, current => current with { Priority = 1 });
        await SyncAsync();
        _cloud.Restore(backup);
        _cloud.IsAlwaysBehind = cloud == "behind";
        _cloud.IsFull = cloud == "full";
        _cloud.IsRefusing = cloud == "refusing";
        _cloud.DuringNextPush = cloud == "busy" ? ChangeAgain : null;
        var before = _cloud.Requests;
        CloudSyncService.RunsInBackground = true;
        CloudSyncService.Start();
        await Task.Delay(1500);
        CloudSyncService.Stop();
        Assert.InRange(_cloud.Requests - before, 3, 30);

        Task ChangeAgain()
        {
            ChangeElsewhere(task, 10 + _cloud.Pushed.Count, "description", $"Stand {_cloud.Pushed.Count}");
            _cloud.DuringNextPush = ChangeAgain;
            return Task.CompletedTask;
        }
    }

    // ---- The folder of the list ------------------------------------------------------------------------------------

    /// <summary>
    /// The folder of the list was deleted by hand while MatDo was closed; opened again it is a new, empty one with a list file: that everything is gone there
    /// is no deletion – it comes back from MatCloud.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_emptied_folder_is_filled_again_and_deletes_nothing(bool isSignedOut)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        if (isSignedOut)
        {
            await CloudSyncService.DisconnectAsync();
        }

        var folder = LibraryService.Current!.FolderPath;
        LibraryService.Close();
        Directory.Delete(folder, recursive: true);
        AppClock.Pin(Start.AddMinutes(5));
        await OpenCloudListAsync();
        Assert.Null(TaskService.Find(task.Id));
        if (isSignedOut)
        {
            await SignInAgainAsync();
        }

        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("Angebot", both.Content));
        Assert.DoesNotContain(_cloud.Pushed, item => item.IsDeleted);
    }

    /// <summary>The folder was deleted while the list was not open: there is no half list then, and nothing is deleted. Opened again, all of it comes back.</summary>
    [Fact]
    public async Task A_deleted_folder_gets_nothing_until_the_list_is_opened_again()
    {
        var tasks = await SyncedAsync("Angebot", "Milch");
        var folder = LibraryService.Current!.FolderPath;
        LibraryService.Close();
        Directory.Delete(folder, recursive: true);
        ChangeElsewhere(tasks[0], 5, "description", "für Becker");
        await CloudSyncService.SyncOnceAsync();
        Assert.False(Directory.Exists(folder));

        AppClock.Pin(Start.AddMinutes(10));
        await OpenCloudListAsync();
        await SyncAsync();
        AssertBoth(tasks[0], both => Assert.Equal("für Becker", both.Description));
        AssertBoth(tasks[1], both => Assert.Equal("Milch", both.Content));
        Assert.Empty(_cloud.Pushed);
    }

    /// <summary>The drive of the folder is not there for a while (and MatDo is started again meanwhile): nothing gets lost on either side.</summary>
    [Fact]
    public async Task While_the_folder_is_away_what_comes_waits()
    {
        var tasks = await SyncedAsync("Angebot", "Milch");
        await ChangeAsync(tasks[0], 4, current => current with { Priority = 1 });
        var folder = LibraryService.Current!.FolderPath;
        LibraryService.Close();
        Directory.Move(folder, folder + " weg");
        ChangeElsewhere(tasks[0], 5, "description", "für Becker");
        _cloud.DeleteElsewhere("tasks", tasks[1].Id, Start.AddMinutes(6));
        await CloudSyncService.SyncOnceAsync();
        Assert.False(Directory.Exists(folder));
        Assert.Empty(_cloud.Pushed);

        // (another computer in between: this one reads again what it remembered)
        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        Directory.Move(folder + " weg", folder);
        AppClock.Pin(Start.AddMinutes(10));
        await OpenCloudListAsync();
        await SyncAsync();
        AssertBoth(tasks[0], both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(1, both.Priority);
        });
        Assert.Null(TaskService.Find(tasks[1].Id));
    }

    /// <summary>The list file (or the mark of this computer) is held for a moment (a backup, a virus scanner): nothing is sent or written then, and what both
    /// sides had is not forgotten.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_list_file_that_cannot_be_read_right_now_changes_nothing(bool isMark)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        ChangeElsewhere(task, 5, "description", "für Becker");
        await ChangeAsync(task, 10, current => current with { Priority = 1 });
        var root = LibraryService.CurrentRoot!;
        using (new FileStream(isMark ? LibraryLayout.MirrorMarkFile(root, SettingsService.DeviceId()) : LibraryLayout.ManifestFile(root), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await CloudSyncService.SyncOnceAsync();
        }

        Assert.Empty(_cloud.Pushed);
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(1, both.Priority);
        });
    }

    /// <summary>Another folder in the place of the list's own one (its list file was made at another time): what is not in it was not deleted.</summary>
    [Fact]
    public async Task Another_folder_in_its_place_deletes_nothing()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var folder = LibraryService.Current!.FolderPath;
        LibraryService.Close();
        Directory.Delete(folder, recursive: true);
        LibraryFiles.WriteManifest(folder, new LibraryManifest { Id = Guid.NewGuid(), Name = "Privat", Created = Start.AddYears(-1) });
        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();
        AssertBoth(task, both => Assert.Equal("Angebot", both.Content));
        Assert.Empty(_cloud.Pushed);
    }

    /// <summary>
    /// The folder is an older copy of itself (a backup, a sync program brought it back), MatDo's own data is not: what is older in it was not changed here, and
    /// what is missing in it was not deleted here.
    /// </summary>
    [Theory]
    [InlineData("changed elsewhere")]
    [InlineData("comment deleted elsewhere")]
    [InlineData("deleted elsewhere")]
    [InlineData("added here")]
    public async Task An_older_copy_of_the_folder_changes_and_deletes_nothing(string since)
    {
        var tasks = await SyncedAsync("Angebot", "Hecke schneiden");
        var (offer, hedge) = (tasks[0], tasks[1]);
        await TaskService.AddCommentAsync(TaskService.Find(offer.Id)!, "ruft zurück");
        await SyncAsync();
        var folder = LibraryService.Current!.FolderPath;
        var backup = _data.Path_("Sicherung");
        CopyFolder(folder, backup);

        // since the backup: something of an older task (or only on this computer), and a new one
        var milk = "neu-1";
        if (since == "added here")
        {
            AppClock.Pin(Start.AddMinutes(6));
            milk = (await TestData.TaskAsync("Milch")).Id;
        }
        else
        {
            _cloud.ChangeElsewhere("tasks", milk, Start.AddMinutes(6), record =>
            {
                record["content"] = "Milch";
                record["projectId"] = "inbox";
            });
            switch (since)
            {
                case "changed elsewhere":
                    ChangeElsewhere(offer, 5, "description", "für Becker");
                    break;
                case "comment deleted elsewhere":
                    ChangeElsewhere(offer, 5, "comments", new System.Text.Json.Nodes.JsonArray());
                    break;
                default:
                    _cloud.DeleteElsewhere("tasks", offer.Id, Start.AddMinutes(5));
                    break;
            }
        }

        await SyncAsync();
        LibraryService.Close();
        Directory.Delete(folder, recursive: true);
        Directory.Move(backup, folder);
        _cloud.Pushed.Clear();
        AppClock.Pin(Start.AddMinutes(20));
        ChangeElsewhere(hedge, 15, "priority", 1);
        await OpenCloudListAsync();
        await SyncAsync();

        Assert.Empty(_cloud.Pushed);
        Assert.Equal("Milch", TaskService.Find(milk)!.Content);
        Assert.Equal(1, TaskService.Find(hedge.Id)!.Priority);
        Assert.Equal(since == "changed elsewhere" ? "für Becker" : null, TaskService.Find(offer.Id)?.Description);
        Assert.Equal(since is "changed elsewhere" or "added here" ? 1 : 0, TaskService.Find(offer.Id)?.Comments.Count ?? 0);
        Assert.Equal(since == "deleted elsewhere", TaskService.Find(offer.Id) is null);
        Assert.Empty(CloudRecordMirror.PendingItems(10));

        static void CopyFolder(string from, string to)
        {
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
    }

    /// <summary>
    /// An older copy of a task was changed here before the sync saw it: nobody can tell that change from what is old. The later version counts as a whole, but
    /// a comment another device wrote since is not deleted by it.
    /// </summary>
    [Fact]
    public async Task An_older_copy_that_was_changed_keeps_the_comments_of_others()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        var old = File.ReadAllBytes(file);
        ChangeElsewhere(task, 5, "description", "für Becker");
        ChangeElsewhere(task, 6, "comments", System.Text.Json.Nodes.JsonNode.Parse("""[{ "id": "c1", "author": "Ben", "text": "vom iPhone", "createdAt": "2026-12-09T10:06:00+01:00" }]""")!);
        await SyncAsync();

        File.WriteAllBytes(file, old);
        await LibraryService.ScanAsync();
        await ChangeAsync(task, 10, current => current with { Priority = 1 });
        ChangeElsewhere(task, 8, "content", "Angebot Becker");
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal(1, both.Priority);
            Assert.Equal("Angebot", both.Content);
            Assert.Equal("vom iPhone", both.Comments.Single().Text);
        });
    }

    /// <summary>An older file that cannot be replaced right now (a virus scanner reads it) is not sent; the later version takes its place as soon as it can.</summary>
    [Fact]
    public async Task An_older_file_in_use_is_not_sent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // (elsewhere a file somebody reads can be replaced)
        }

        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        var old = File.ReadAllBytes(file);
        await ChangeAsync(task, 5, current => current with { Description = "für Becker" });
        await SyncAsync();
        _cloud.Pushed.Clear();
        File.WriteAllBytes(file, old);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await SyncAsync();
            Assert.Empty(_cloud.Pushed);
        }

        await SyncAsync();
        Assert.Empty(_cloud.Pushed);
        AssertBoth(task, both => Assert.Equal("für Becker", both.Description));
    }

    /// <summary>The file of a deleted task is back (another program put it there): the deletion was later, so it goes into the trash again.</summary>
    [Fact]
    public async Task The_file_of_a_deleted_task_does_not_bring_it_back()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        var old = File.ReadAllBytes(file);
        AppClock.Pin(Start.AddMinutes(5));
        await TaskService.DeleteAsync(TaskService.Find(task.Id)!);
        await SyncAsync();
        _cloud.Pushed.Clear();

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, old);
        await LibraryService.ScanAsync();
        await SyncAsync();
        Assert.Null(TaskService.Find(task.Id));
        Assert.False(File.Exists(file));
        Assert.Empty(_cloud.Pushed);
        Assert.True(_cloud.Items[("tasks", task.Id)].IsDeleted);
    }

    /// <summary>The open list makes its inbox anew when the file is gone: an empty one, stamped as old as can be. The sections of the real one stay.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_inbox_keeps_its_sections_when_its_file_is_gone(bool isOpen)
    {
        await SyncedAsync("Angebot");
        AppClock.Pin(Start.AddMinutes(5));
        await ProjectService.AddSectionAsync(ProjectService.Inbox()!, "Heute noch");
        await SyncAsync();
        var root = LibraryService.CurrentRoot!;
        if (!isOpen)
        {
            LibraryService.Close();
        }

        AppClock.Pin(Start.AddMinutes(10));
        File.Delete(LibraryLayout.ToLocal(root, "Projekte/Eingang.json"));
        if (isOpen)
        {
            await LibraryService.ScanAsync();
        }

        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();
        await SyncAsync();
        await SyncAsync();
        Assert.Equal("Heute noch", ProjectService.Inbox()!.Sections.Single().Name);
        Assert.Contains("Heute noch", _cloud.Items[("projects", "inbox")].Data!, StringComparison.Ordinal);
        Assert.Empty(CloudRecordMirror.PendingItems(10));
    }

    /// <summary>One older file is brought back, just when another device changes the same task: the older one is no change of this computer.</summary>
    [Fact]
    public async Task An_older_file_brought_back_does_not_mix_with_a_new_change()
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        var old = File.ReadAllBytes(file);
        await ChangeAsync(task, 5, current => current with { Description = "für Becker" });
        await SyncAsync();
        File.WriteAllBytes(file, old);
        ChangeElsewhere(task, 10, "priority", 1);
        await SyncAsync();
        AssertBoth(task, both =>
        {
            Assert.Equal("für Becker", both.Description);
            Assert.Equal(1, both.Priority);
        });
    }

    /// <summary>
    /// A file changed in a text editor keeps the revision and the time it had, one a script wrote anew may have neither: that is a change of this computer, as in
    /// every folder list.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_changed_by_hand_goes_up(bool isWrittenAnew)
    {
        var task = (await SyncedAsync("Angebot"))[0];
        var file = TestData.FileOf(task.Id);
        File.WriteAllText(file, isWrittenAnew
            ? $$"""{ "id": "{{task.Id}}", "projectId": "inbox", "content": "Angebot Becker" }"""
            : File.ReadAllText(file).Replace("\"Angebot\"", "\"Angebot Becker\"", StringComparison.Ordinal));
        await SyncAsync();
        AssertBoth(task, both => Assert.Equal("Angebot Becker", both.Content));
    }

    /// <summary>After a restart this computer still knows what it read and sent: only what is new is read then.</summary>
    [Fact]
    public async Task What_it_knows_of_the_cloud_is_on_the_disk()
    {
        await SyncedAsync("Angebot");
        File.SetLastWriteTimeUtc(MirrorFile(), DateTime.UtcNow.AddMinutes(1)); // (another time than the one in memory: read again)
        Assert.True(CloudRecordMirror.HasReadEverything());
        Assert.Empty(CloudRecordMirror.PendingItems(10));
    }

    [Fact]
    public async Task A_folder_without_its_list_file_sends_nothing()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        var list = await OpenCloudListAsync();
        await TestData.TaskAsync("Milch");
        await CloudSyncService.SyncOnceAsync();
        Assert.Single(_cloud.Live("tasks"));

        // the folder is emptied (a drive not there, deleted by hand): no deletions go up
        LibraryService.Close();
        Directory.Delete(list.FolderPath, recursive: true);
        Directory.CreateDirectory(list.FolderPath);
        await CloudSyncService.SyncOnceAsync();
        Assert.Single(_cloud.Live("tasks"));
        Assert.Contains(_cloud.Live("projects"), item => item.Key == "inbox");
    }

    [Fact]
    public async Task Ids_from_the_cloud_never_become_paths()
    {
        Assert.True(CloudRecordMirror.IsSafeId("7c0a1b2c-0000-0000-0000-000000000000"));
        Assert.False(CloudRecordMirror.IsSafeId("../a"));
        Assert.False(CloudRecordMirror.IsSafeId("a/b"));
        Assert.False(CloudRecordMirror.IsSafeId("C:x"));
        Assert.False(CloudRecordMirror.IsSafeId(""));

        await ConnectAsync("anna-pc", "Anna-PC");
        var list = await OpenCloudListAsync();
        _cloud.Items[("tasks", "../../evil")] = new MatCloud.Contract.SyncItemDto
        {
            Collection = "tasks",
            Key = "../../evil",
            Data = """{ "id": "../../evil", "content": "x", "projectId": "inbox" }""",
            UpdatedAt = DateTimeOffset.UtcNow,
            Revision = _cloud.Revision + 1,
        };
        await CloudSyncService.SyncOnceAsync();
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(list.FolderPath)!, "evil*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_removed_list_goes_on_every_computer_but_its_files_stay()
    {
        var folder = _data.Path_("Privat");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Einstellungen.json"), "{}");
        await ConnectAsync("anna-pc", "Anna-PC");
        var library = LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        await CloudSyncService.SyncOnceAsync();

        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        LibraryService.Delete(library.Id);
        await CloudSyncService.SyncOnceAsync();

        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        Assert.DoesNotContain(LibraryService.List(), each => each.Kind == LibraryKind.Folder);
        Assert.True(File.Exists(Path.Combine(folder, "Einstellungen.json")));
    }
}
