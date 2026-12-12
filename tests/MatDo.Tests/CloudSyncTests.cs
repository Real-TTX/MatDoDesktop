using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Tests;

/// <summary>
/// ThixCloud (MatCloud, app "do") against <see cref="FakeCloud"/>: the lists of one computer appear on the other – never a password or a token –, the
/// ThixCloud list is mirrored record by record both ways (a readable folder list on every device), deletions are tombstones, a push that lost is merged
/// per field and pushed again, and a folder without its <c>.thixdo/library.json</c> sends nothing.
/// </summary>
public sealed class CloudSyncTests : IDisposable
{
    private const string Server = "https://cloud.example.com";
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

    /// <summary>Opens the ThixCloud list of this computer and reads it.</summary>
    private static async Task<Library> OpenCloudListAsync()
    {
        var list = LibraryService.List().Single(library => library.Kind == LibraryKind.Cloud);
        await LibraryService.OpenAsync(list.Id);
        await LibraryService.ScanAsync();
        return list;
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
        Assert.Equal(["Firma", "NAS", "Privat", "ThixCloud"], LibraryService.List().Select(each => each.Name).Order());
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

    [Fact]
    public async Task A_push_that_lost_is_merged_per_field_and_pushed_again()
    {
        var start = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.FromHours(1));
        AppClock.Pin(start);
        await ConnectAsync("anna-pc", "Anna-PC");
        await OpenCloudListAsync();
        var task = await TestData.TaskAsync("Angebot");
        await CloudSyncService.SyncOnceAsync();

        await ConnectAsync("ben-pc", "Ben-Laptop");
        await CloudSyncService.SyncOnceAsync();
        await OpenCloudListAsync();

        // Anna changes the priority at 10:05 (offline), Ben the description at 10:10 and syncs first
        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        await OpenCloudListAsync();
        AppClock.Pin(start.AddMinutes(5));
        var onAnna = TaskService.Find(task.Id)!;
        await TaskService.SaveAsync(onAnna with { Priority = 1 }, onAnna);

        _data.UseComputer("ben-pc");
        CloudSyncService.ResetForTests();
        await OpenCloudListAsync();
        AppClock.Pin(start.AddMinutes(10));
        var onBen = TaskService.Find(task.Id)!;
        await TaskService.SaveAsync(onBen with { Description = "für Becker" }, onBen);
        await CloudSyncService.SyncOnceAsync();

        // Anna's push loses: merged, pushed again – both changes are in the cloud
        _data.UseComputer("anna-pc");
        CloudSyncService.ResetForTests();
        AppClock.Pin(start.AddMinutes(15));
        await CloudSyncService.SyncOnceAsync();
        await CloudSyncService.SyncOnceAsync();
        var inCloud = LibraryFiles.FromJson<TaskItem>(_cloud.Items[("tasks", task.Id)].Data!)!;
        Assert.Equal(1, inCloud.Priority);
        Assert.Equal("für Becker", inCloud.Description);
        await OpenCloudListAsync();
        Assert.Equal(1, TaskService.Find(task.Id)!.Priority);
        Assert.Equal("für Becker", TaskService.Find(task.Id)!.Description);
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
