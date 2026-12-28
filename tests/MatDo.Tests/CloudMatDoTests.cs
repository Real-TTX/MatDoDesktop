using MatDo.Core.Business;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Tests;

/// <summary>
/// The MatCloud list on a MatCloud with MatDo's module (MatDesign docs/PRODUCT-MODULES.md sections 4 and 5, docs/FORMAT.md › MatCloud) against
/// <see cref="FakeCloud"/> with a <see cref="FakeMatDo"/> behind <c>/api/v1/do</c>: an older MatCloud (404) keeps the mirror; one with the module makes the
/// list a MatDo list – what this computer had not pushed is replayed with MatDo's ids (PATCH with only the changed fields, POST with a clientId, DELETE)
/// without duplicates, the old folder stays as a backup, <c>libraries</c> still go through the general sync, and a 401 signs the cloud out.
/// </summary>
public sealed class CloudMatDoTests : IDisposable
{
    private const string Server = "https://cloud.example.com";
    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();

    public CloudMatDoTests()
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

    private static Library CloudList() => LibraryService.List().Single(library => library.Kind == LibraryKind.Cloud);

    private static async Task<Library> OpenCloudListAsync()
    {
        var list = CloudList();
        await LibraryService.OpenAsync(list.Id);
        await LibraryService.ScanAsync();
        return list;
    }

    /// <summary>The MatCloud takes MatDo's module; the next round asks at once (as after a start).</summary>
    private FakeMatDo InstallModule()
    {
        _cloud.MatDo = new FakeMatDo();
        _cloud.ModuleRequests.Clear();
        CloudSyncService.ResetForTests();
        return _cloud.MatDo;
    }

    [Fact]
    public async Task An_older_MatCloud_keeps_the_mirror_and_is_asked_only_now_and_then()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var task = await TestData.TaskAsync("Milch");
        await CloudSyncService.SyncOnceAsync();
        await CloudSyncService.SyncOnceAsync();

        Assert.Equal(["GET me"], _cloud.ModuleRequests);
        Assert.False(CloudList().IsOnMatCloud);
        Assert.Contains(_cloud.Live("tasks"), item => item.Key == task.Id);
        Assert.False(LibraryService.IsServer);
    }

    [Fact]
    public async Task On_a_MatCloud_with_the_module_the_cloud_list_becomes_a_MatDo_list_and_what_was_not_pushed_is_replayed_once()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        var before = await OpenCloudListAsync();
        var haus = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Haus", Color = "#299438" }, null);
        haus = await ProjectService.AddSectionAsync(haus, "Garten");
        var wichtig = await LabelService.SaveAsync(LabelService.New() with { Name = "wichtig" }, null);
        var angebot = await TestData.TaskAsync("Angebot", haus.Id, AppClock.Today);
        var weg = await TestData.TaskAsync("Wird gelöscht");
        var erledigt = await TestData.TaskAsync("Abhaken");
        await CloudSyncService.SyncOnceAsync();
        Assert.Equal(5, _cloud.Live("tasks").Count + _cloud.Live("projects").Count);

        // offline on this computer: a change, a check-off, a deletion, a new task with a sub-task in the section, a new label – nothing pushed
        var mine = TaskService.Find(angebot.Id)!;
        await TaskService.SaveAsync(mine with { Priority = 1, Labels = [wichtig.Id] }, mine);
        await TaskService.CompleteAsync(TaskService.Find(erledigt.Id)!);
        await TaskService.DeleteAsync(TaskService.Find(weg.Id)!);
        var neu = await TaskService.SaveAsync(TaskService.New() with { Content = "Neu offline", ProjectId = haus.Id, SectionId = haus.Sections.Single().Id }, null);
        var unter = await TestData.TaskAsync("Unteraufgabe", haus.Id, parentId: neu.Id);
        var dringend = await LabelService.SaveAsync(LabelService.New() with { Name = "dringend" }, null);
        var mitLabel = TaskService.Find(unter.Id)!;
        await TaskService.SaveAsync(mitLabel with { Labels = [dringend.Id] }, mitLabel);

        var matDo = InstallModule();
        await CloudSyncService.SyncOnceAsync();

        // asked first, then the old ids
        Assert.Equal(["GET me", "GET legacy-ids"], _cloud.ModuleRequests.Take(2));
        var list = CloudList();
        Assert.True(list.IsOnMatCloud);
        Assert.Equal(before.Id, list.Id);
        Assert.Equal("MatCloud", list.Name);
        Assert.Equal(Server, list.ServerUrl);
        Assert.Equal(Server + "/Do/", LibraryService.WebUrl(list));

        // the replay: MatDo's ids, only the changed fields, the check-off as MatDo's call, the deletion, the new ones made
        var id = _cloud.LegacyIds.ToDictionary(entry => $"{entry.Kind}/{entry.Old}", entry => entry.Id);
        var angebotOnMatDo = matDo.Tasks[id[$"task/{angebot.Id}"]];
        Assert.Equal(1, angebotOnMatDo.Priority);
        Assert.Equal([id[$"label/{wichtig.Id}"]], angebotOnMatDo.Labels);
        Assert.Contains(matDo.Patches, patch => patch.Select(pair => pair.Key).Order().SequenceEqual(["labels", "priority"]));
        Assert.True(matDo.Tasks[id[$"task/{erledigt.Id}"]].IsCompleted);
        Assert.Contains($"POST tasks/{id[$"task/{erledigt.Id}"]}/complete", matDo.Requests);
        Assert.False(matDo.Tasks.ContainsKey(id[$"task/{weg.Id}"]));
        Assert.Contains($"DELETE tasks/{id[$"task/{weg.Id}"]}", matDo.Requests);
        var neuOnMatDo = matDo.Tasks.Values.Single(task => task.Content == "Neu offline");
        Assert.Equal(id[$"project/{haus.Id}"], neuOnMatDo.ProjectId);
        Assert.Equal(id[$"section/{haus.Sections.Single().Id}"], neuOnMatDo.SectionId);
        var unterOnMatDo = matDo.Tasks.Values.Single(task => task.Content == "Unteraufgabe");
        Assert.Equal(neuOnMatDo.Id, unterOnMatDo.ParentId);
        Assert.Equal([matDo.Labels.Values.Single(label => label.Name == "dringend").Id], unterOnMatDo.Labels);
        Assert.Equal(2, matDo.ClientIds.Count);

        // the old folder is a backup beside it, the list opens on MatDo's API
        Assert.False(Directory.Exists(before.FolderPath));
        var backup = Directory.GetDirectories(Path.GetDirectoryName(before.FolderPath)!, "MatCloud (Sicherung *)").Single();
        Assert.True(File.Exists(Path.Combine(backup, "Aufgaben", "Haus", "Angebot.json")));
        Assert.Equal(list.Id, LibraryService.Current?.Id);
        await LibraryService.ScanAsync();
        Assert.True(LibraryService.IsServer);
        Assert.Equal(1, TaskService.Find(angebotOnMatDo.Id)!.Priority);
        Assert.Equal("Eingang", ProjectService.NameOf(ProjectService.Inbox()!));
        Assert.Null(TaskService.Find(angebot.Id));

        // once: the next rounds replay nothing again and push no record into the general sync
        var tasksBefore = matDo.Tasks.Count;
        var revision = _cloud.Revision;
        await CloudSyncService.SyncOnceAsync();
        await CloudSyncService.SyncOnceAsync();
        Assert.Equal(tasksBefore, matDo.Tasks.Count);
        Assert.Equal(revision, _cloud.Revision);
        Assert.DoesNotContain("GET legacy-ids", _cloud.ModuleRequests.Skip(2));

        // a change now goes to MatDo on the MatCloud
        var saved = await TaskService.SaveAsync(TaskService.Find(angebotOnMatDo.Id)! with { Description = "für Becker" }, TaskService.Find(angebotOnMatDo.Id));
        Assert.Equal("für Becker", matDo.Tasks[saved.Id].Description);
        Assert.Contains($"PATCH tasks/{saved.Id}", _cloud.ModuleRequests);
    }

    [Fact]
    public async Task A_move_broken_off_in_the_middle_goes_on_where_it_stopped_without_duplicates()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        var before = await OpenCloudListAsync();
        var pushed = await TestData.TaskAsync("Schon oben");
        await CloudSyncService.SyncOnceAsync();
        var mine = TaskService.Find(pushed.Id)!;
        await TaskService.SaveAsync(mine with { Priority = 2 }, mine);
        await TestData.TaskAsync("Erste neue");
        await TestData.TaskAsync("Zweite neue");

        // me and the change feed answer, one step of the replay too, then the network breaks
        var matDo = InstallModule();
        matDo.FailAfterCalls = 3;
        await CloudSyncService.SyncOnceAsync();
        Assert.False(CloudList().IsOnMatCloud);
        Assert.True(Directory.Exists(before.FolderPath));
        Assert.Equal(before.Id, LibraryService.Current?.Id);
        Assert.False(LibraryService.IsServer); // the folder list again until the move is done
        Assert.InRange(matDo.Tasks.Count, 1, 2); // the moved task, and the new one when the step done was its POST

        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        Assert.True(CloudList().IsOnMatCloud);
        Assert.Single(matDo.Tasks.Values, task => task.Content == "Erste neue");
        Assert.Single(matDo.Tasks.Values, task => task.Content == "Zweite neue");
        Assert.Equal(2, matDo.Tasks[_cloud.LegacyIds.Single(entry => entry.Old == pushed.Id).Id].Priority);
        Assert.Single(matDo.Patches);
        Assert.Equal(2, matDo.ClientIds.Count);
    }

    [Fact]
    public async Task The_lists_of_the_person_still_travel_in_the_general_sync()
    {
        var folder = _data.Path_("Privat");
        Directory.CreateDirectory(folder);
        await ConnectAsync("anna-pc", "Anna-PC");
        InstallModule();
        await CloudSyncService.SyncOnceAsync();
        Assert.True(CloudList().IsOnMatCloud);

        var privat = LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        await CloudSyncService.SyncOnceAsync();
        Assert.Contains(_cloud.Live("libraries"), item => item.Key == privat.Id.ToString("D"));
        Assert.Single(_cloud.Live("libraries"));

        // another computer gets the folder list and its own MatCloud list, which is MatDo's at once (nothing to replay)
        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        Assert.NotNull(LibraryService.Find(privat.Id));
        Assert.True(CloudList().IsOnMatCloud);
        await OpenCloudListAsync();
        Assert.True(LibraryService.IsServer);
        Assert.NotNull(ProjectService.Inbox());
    }

    [Fact]
    public async Task A_push_refused_after_the_switch_asks_at_once_and_replays_what_waited()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var task = await TestData.TaskAsync("Rasen mähen");
        await CloudSyncService.SyncOnceAsync(); // asked: 404, the next question in 15 minutes

        // the MatCloud takes the module; another device asks first (the import runs), Anna changes the task offline
        var matDo = _cloud.MatDo = new FakeMatDo();
        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        Assert.True(_cloud.IsImported);

        _data.UseComputer("anna-pc");
        await OpenCloudListAsync();
        var mine = TaskService.Find(task.Id)!;
        await TaskService.SaveAsync(mine with { Content = "Rasen mähen und harken" }, mine);
        await CloudSyncService.SyncOnceAsync(); // the push of the task answers 403: asked at once, moved

        Assert.True(CloudList().IsOnMatCloud);
        var id = _cloud.LegacyIds.Single(entry => entry.Kind == "task" && entry.Old == task.Id).Id;
        Assert.Equal("Rasen mähen und harken", matDo.Tasks[id].Content);
        Assert.Single(matDo.Tasks);
        Assert.Equal(["content"], matDo.Patches.Single().Select(pair => pair.Key));
    }

    [Fact]
    public async Task What_somebody_changed_in_MatDo_later_stays_when_a_computer_comes_back_with_an_old_state()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var titel = await TestData.TaskAsync("Angebot");
        var geloescht = await TestData.TaskAsync("Rechnung");
        var weg = await TestData.TaskAsync("Notiz");
        var abgehakt = await TestData.TaskAsync("Gießen");
        var umzug = await ProjectService.SaveAsync(ProjectService.New() with { Name = "Umzug" }, null);
        await CloudSyncService.SyncOnceAsync();

        // Anna's computer is offline: a new title and priority, three deletions, a check-off
        await ProjectService.DeleteAsync(umzug);
        var mine = TaskService.Find(titel.Id)!;
        await TaskService.SaveAsync(mine with { Content = "Angebot (alt)", Priority = 1 }, mine);
        await TaskService.DeleteAsync(TaskService.Find(geloescht.Id)!);
        await TaskService.DeleteAsync(TaskService.Find(weg.Id)!);
        await TaskService.CompleteAsync(TaskService.Find(abgehakt.Id)!);

        // the MatCloud takes the module, Ben's computer moves first, and later somebody goes on working in MatDo
        var matDo = _cloud.MatDo = new FakeMatDo();
        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        Assert.True(_cloud.IsImported);
        string Id(string old, string kind = "task") => _cloud.LegacyIds.Single(entry => entry.Kind == kind && entry.Old == old).Id;
        matDo.AddElsewhere("Kartons", Id(umzug.Id, "project"));
        matDo.ChangeElsewhere(Id(titel.Id), task => task with { Content = "Angebot Becker" });
        matDo.ChangeElsewhere(Id(geloescht.Id), task => task with { Description = "noch offen" });
        matDo.ChangeElsewhere(Id(abgehakt.Id), task => task with { IsCompleted = true });

        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();

        Assert.True(CloudList().IsOnMatCloud);
        Assert.Equal("Angebot Becker", matDo.Tasks[Id(titel.Id)].Content); // the later title stays,
        Assert.Equal(1, matDo.Tasks[Id(titel.Id)].Priority);               // what only Anna changed arrives
        Assert.Equal("noch offen", matDo.Tasks[Id(geloescht.Id)].Description);
        Assert.False(matDo.Tasks.ContainsKey(Id(weg.Id)));
        Assert.Contains(matDo.Projects.Values, project => project.Name == "Umzug"); // a task was put into it after it was deleted here
        Assert.Contains(matDo.Tasks.Values, task => task.Content == "Kartons");
        Assert.DoesNotContain($"POST tasks/{Id(abgehakt.Id)}/complete", matDo.Requests);
    }

    [Fact]
    public async Task A_change_in_the_general_sync_is_merged_before_the_move_replays_what_was_changed_here()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var task = await TestData.TaskAsync("Angebot");
        await CloudSyncService.SyncOnceAsync();
        var mine = TaskService.Find(task.Id)!;
        await TaskService.SaveAsync(mine with { Priority = 1 }, mine);

        // another device changed the title in the general sync, then the MatCloud took the module
        await ConnectAsync("ben-pc", "Ben-Laptop");
        await OpenCloudListAsync();
        await CloudSyncService.SyncOnceAsync();
        await LibraryService.ScanAsync();
        var his = TaskService.Find(task.Id)!;
        await TaskService.SaveAsync(his with { Content = "Angebot Becker" }, his);
        await CloudSyncService.SyncOnceAsync();

        var matDo = _cloud.MatDo = new FakeMatDo();
        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();

        Assert.True(CloudList().IsOnMatCloud);
        var moved = matDo.Tasks.Values.Single();
        Assert.Equal("Angebot Becker", moved.Content);
        Assert.Equal(1, moved.Priority);
        Assert.Equal(["priority"], matDo.Patches.Single().Select(pair => pair.Key));
    }

    [Fact]
    public async Task While_the_folder_of_the_list_is_away_the_move_waits()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        var list = await OpenCloudListAsync();
        await TestData.TaskAsync("Milch");
        await CloudSyncService.SyncOnceAsync();
        LibraryService.Close();

        // its list file cannot be found: nobody knows what is missing, so nothing is deleted in MatDo and the list stays as it is
        var manifest = Path.Combine(list.FolderPath, ".thixdo", "library.json");
        File.Move(manifest, manifest + ".away");
        var matDo = InstallModule();
        await CloudSyncService.SyncOnceAsync();
        Assert.False(CloudList().IsOnMatCloud);
        Assert.Single(matDo.Tasks);

        File.Move(manifest + ".away", manifest);
        CloudSyncService.ResetForTests();
        await CloudSyncService.SyncOnceAsync();
        Assert.True(CloudList().IsOnMatCloud);
        Assert.Single(matDo.Tasks);
        Assert.DoesNotContain(matDo.Requests, request => request.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_token_the_MatCloud_no_longer_knows_signs_the_cloud_out()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        InstallModule();
        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();
        Assert.True(LibraryService.CanWrite);

        _cloud.RemoveAllDevices();
        await Assert.ThrowsAnyAsync<Exception>(() => LibraryService.PollAsync());
        Assert.False(CloudSyncService.IsConnected);
        Assert.Equal(CloudState.SignedOut, CloudSyncService.Status.State);
        Assert.False(LibraryService.CanWrite);
        Assert.Contains("MatCloud", LibraryService.ReadOnlyReason, StringComparison.Ordinal);
        Assert.Equal(LibraryState.Offline, LibraryService.Status.State);

        // the list stays MatDo's and opens again with the next sign-in
        Assert.True(CloudList().IsOnMatCloud);
        await CloudSyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "Anna-PC");
        await OpenCloudListAsync();
        Assert.True(LibraryService.CanWrite);
    }

    [Fact]
    public async Task A_MatCloud_that_switched_MatDo_off_for_the_account_changes_nothing()
    {
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        await TestData.TaskAsync("Milch");
        InstallModule();
        _cloud.IsAppSwitchedOff = true;
        await Assert.ThrowsAnyAsync<Exception>(() => CloudSyncService.SyncOnceAsync());
        Assert.False(CloudList().IsOnMatCloud);
        Assert.False(_cloud.IsImported);
    }
}
