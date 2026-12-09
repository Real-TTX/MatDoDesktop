using MatCloud.Contract;
using ThixDo.Core.Business;
using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;
using ThixDo.Core.Platform;
using ThixDo.Core.Sources;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixDo.Tests;

/// <summary>
/// A test's own world: a temporary folder, a data folder per "computer" (<see cref="UseComputer"/>: two computers on one share), the token store in memory,
/// no policies, no real cloud, MatDo or file system actions. Tests never touch real data, the Keychain, the registry or LaunchAgents.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixdo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        LibraryService.Close();
        Database.Close();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real ThixLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        MatDoClient.HandlerForTests = null;
        MatDoSource.FollowsEvents = false;
        LibraryService.SignInPollInterval = TimeSpan.FromMilliseconds(5);
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        CloudSyncService.ResetForTests();
        LibraryService.WatchesInBackground = false;
        CloudSyncService.RunsInBackground = false;
        AppClock.Pin(null);
        UseComputer("anna-pc");
    }

    public string Folder { get; }

    public List<(string Action, string Path)> Actions { get; } = [];

    /// <summary>Another computer: its own data folder (settings, device id, index) – the library folder is the same "share".</summary>
    public void UseComputer(string name)
    {
        LibraryService.Close();
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "computers", name));
        AppInfo.UseMachineNameForTests(name.ToUpperInvariant());
        SettingsStore.Reset();
        SettingsService.Update(settings => settings with { WatchIntervalSeconds = 3600 });
    }

    /// <summary>A new, empty folder list opened on the current computer.</summary>
    public async Task<Library> OpenNewAsync(string name = "Privat")
    {
        var folder = Path.Combine(Folder, name);
        Directory.CreateDirectory(folder);
        return await OpenFolderAsync(folder, name);
    }

    public static async Task<Library> OpenFolderAsync(string folder, string name = "Privat")
    {
        var library = LibraryService.List().FirstOrDefault(item => item.FolderPath == folder)
            ?? LibraryService.Save(new LibraryInput { Name = name, Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return library;
    }

    /// <summary>A task saved through the services (in the inbox unless a project is given).</summary>
    public static Task<TaskItem> TaskAsync(string content, string? projectId = null, DateOnly? due = null, string? recurrence = null, string? parentId = null)
        => TaskService.SaveAsync(TaskService.New() with { Content = content, ProjectId = projectId ?? ProjectService.Inbox()!.Id, DueDate = due, Recurrence = recurrence, ParentId = parentId }, null);

    /// <summary>The file of a record in the open folder list.</summary>
    public static string FileOf(string id) => Path.Combine(LibraryService.CurrentRoot!, LibraryService.Session!.Index.Entry(RecordKind.Task, id)!.Path.Replace('/', Path.DirectorySeparatorChar));

    public string Path_(params string[] parts) => Path.Combine([Folder, .. parts]);

    public void Dispose()
    {
        CloudSyncService.Stop();
        LibraryService.Close();
        Database.Close();
        CloudClient.HandlerForTests = null;
        MatDoClient.HandlerForTests = null;
        MatDoSource.FollowsEvents = false;
        LibraryService.SignInPollInterval = TimeSpan.FromMilliseconds(5);
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppInfo.UseMachineNameForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
