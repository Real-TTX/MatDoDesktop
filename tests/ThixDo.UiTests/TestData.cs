using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixDo.Core.Business;
using ThixDo.Core.Infrastructure;
using ThixDo.Core.Models;
using ThixDo.Dialogs;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AvaloniaTestApplication(typeof(ThixDo.UiTests.TestApp))]

namespace ThixDo.UiTests;

public static class TestApp
{
    /// <summary>What late work of a test threw on the dispatcher (it never takes the next test with it).</summary>
    public static List<Exception> LateErrors { get; } = [];

    // A dispatcher whose test ended must not stay the context of the thread (the next test would wait for it for ever), and an exception of late work is
    // taken, not thrown into the next test – see the hang patterns of the Thix apps.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .AfterPlatformServicesSetup(_ => SynchronizationContext.SetSynchronizationContext(null))
        .AfterSetup(_ => Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            LateErrors.Add(e.Exception);
            e.Handled = true;
        });
}

/// <summary>A UI test's own world: a temporary data folder, the token store in memory, no policies, no cloud, the dialogs of the system answered by the test.</summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixdo-uitests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        LibraryService.Close();
        Database.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "data"));
        SettingsStore.Reset();
        SettingsService.Update(settings => settings with { WatchIntervalSeconds = 3600 });
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff");
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        AutostartService.UseInMemoryEntry(false);
        CloudClient.HandlerForTests = null;
        Core.Sources.MatDoClient.HandlerForTests = null;
        CloudSyncService.ResetForTests();
        Core.Sources.MatDoSource.FollowsEvents = false;
        CloudSyncService.RunsInBackground = false;
        AppClock.Pin(null);
        Ui.OpenExternalForTests = Opened.Add;
        FolderPicker.AnswerForTests = _ => PickedFolder;
        FilePicker.SaveAnswerForTests = (_, name) => SavedFile = Path.Combine(Folder, name);
        FilePicker.OpenAnswerForTests = _ => OpenedFiles;
    }

    public string Folder { get; }

    public List<string> Opened { get; } = [];

    public string? PickedFolder { get; set; }

    public string? SavedFile { get; private set; }

    public List<string> OpenedFiles { get; } = [];

    /// <summary>The sample list "Privat", opened.</summary>
    public async Task<string> OpenSampleAsync()
    {
        var folder = Path.Combine(Folder, "Privat");
        await Task.Run(() => SampleLibrary.CreateAsync(folder));
        return folder;
    }

    /// <summary>An empty list (only its inbox), opened.</summary>
    public async Task<string> OpenEmptyAsync()
    {
        var folder = Path.Combine(Folder, "Privat");
        Directory.CreateDirectory(folder);
        var library = LibraryService.Save(new LibraryInput { Name = "Privat", Kind = LibraryKind.Folder, FolderPath = folder });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
        return folder;
    }

    public static async Task<MainWindow> WindowAsync()
    {
        var window = new MainWindow { Width = 1320, Height = 860 };
        window.Show();
        await SettleAsync();
        return window;
    }

    public static async Task SettleAsync(int rounds = 8)
    {
        for (var round = 0; round < rounds; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }
    }

    /// <summary>Waits (pumping the dispatcher) until the condition holds, at most 20 seconds (a CI runner is slower); <paramref name="state"/> tells what the page said then.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what, Func<string>? state = null)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            if (condition())
            {
                return;
            }

            await SettleAsync(1);
        }

        Assert.Fail($"Waited in vain: {what}{(state is null ? "" : $" – {state()}")}");
    }

    public void Dispose()
    {
        Ui.OpenExternalForTests = null;
        FolderPicker.AnswerForTests = null;
        FilePicker.SaveAnswerForTests = null;
        FilePicker.OpenAnswerForTests = null;
        CloudSyncService.Stop();
        LibraryService.Close();
        Database.Close();
        CloudClient.HandlerForTests = null;
        Core.Sources.MatDoClient.HandlerForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        AutostartService.UseInMemoryEntry(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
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

/// <summary>Where the sources are, for the tests that read them: the folder of ThixDo.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ThixDo.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("ThixDo.slnx was not found above " + AppContext.BaseDirectory);
    }
}
