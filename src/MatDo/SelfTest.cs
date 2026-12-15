using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo;

/// <summary>
/// "MatDo.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could break silently: JSON of
/// settings, sync, the update manifest and MatDo's app API, SQLite (the lists), the list format (the sample list written through the services, a merge per
/// field), the parser, the protected token store, Windows shortcuts (COM) and every window of the app with its bindings. It runs in a fresh temporary data
/// folder (Program sets it), never touches the user's data, writes a report and ends with exit code 0 (all passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        // the checks read German texts and the German sample list, also on an English runner of CI
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"MatDo {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, WatchIntervalSeconds = 60 });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { Theme: ThemeChoice.Dark, WatchIntervalSeconds: 60 }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"MatDoSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"MatDoSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "MatDoSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "libraries", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.Find(CloudApps.Do) is not null, "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("MatDo app API (JSON, sign-in in the browser)", () =>
        {
            var start = JsonSerializer.Deserialize<MatDoDeviceStart>(
                """{"deviceCode":"d","userCode":"WXYZ-1234","verificationUrl":"https://do.example.com/Account/Apps/Link?code=WXYZ-1234","interval":3,"expiresIn":600}""", LibraryFiles.Options);
            Ensure(start is { UserCode: "WXYZ-1234", Interval: 3, ExpiresIn: 600 } && start.VerificationUrl.EndsWith("WXYZ-1234", StringComparison.Ordinal), "device start not read");
            var token = JsonSerializer.Deserialize<MatDoDeviceToken>("""{"token":"mdo_x","accountName":"Anna"}""", LibraryFiles.Options);
            Ensure(token is { Token: "mdo_x", AccountName: "Anna" }, "device token not read");
            var changes = JsonSerializer.Deserialize<MatDoChanges>(
                """{"full":true,"projects":[{"id":"1","name":"Inbox","isInbox":true}],"labels":[],"tasks":[{"id":"47","projectId":"1","content":"Milch","dueDate":"2026-12-11","dueTime":"09:30","priority":1}],"deleted":[{"kind":"task","id":"3"}],"cursor":"c"}""",
                LibraryFiles.Options);
            Ensure(changes is { Full: true, Cursor: "c" } && changes.Tasks[0].DueTime == new TimeOnly(9, 30) && changes.Deleted[0].Id == "3", "change feed not read");
            return Task.FromResult("");
        });

        var sampleFolder = Path.Combine(AppPaths.DataDirectory, "Beispiel");
        await Check("sample list (format, SQLite, index, journal, parser)", async () =>
        {
            await SampleLibrary.CreateAsync(sampleFolder);
            var tasks = TaskService.All();
            Ensure(tasks.Count >= 15, $"{tasks.Count} tasks");
            Ensure(File.Exists(Path.Combine(sampleFolder, LibraryLayout.ProjectsFolder, "Eingang.json")), "Projekte/Eingang.json missing");
            Ensure(Directory.EnumerateFiles(Path.Combine(sampleFolder, LibraryLayout.CompletedFolder), "*.json", SearchOption.AllDirectories).Any(), "Erledigt/ empty");
            Ensure(Directory.EnumerateFiles(LibraryLayout.JournalDirectory(sampleFolder), "*.jsonl").Any(), "no journal");
            var quick = await QuickAddService.AddAsync("Selbsttest morgen 9 Uhr p1 #Arbeit @wichtig jeden Montag");
            Ensure(quick is { Priority: 1, DueTime.Hour: 9, Recurrence: "w:1:1" } && quick.Labels.Count == 1, "the quick add read the text wrong");
            var merged = TaskRules.Merge(quick, quick with { Priority = 2 }, quick with { Description = "x" });
            Ensure(merged is { Priority: 2, Description: "x" }, "merge per field");
            return $"{tasks.Count} tasks, {ProjectService.All().Count} projects, {LabelService.All().Count} labels";
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var stored = TokenStore.Save("self-test", "geheim");
            Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
            TokenStore.Delete("self-test");
            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "MatDo.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            window.ShowToday();
            await Settle(20);
            Ensure(window.TasksPage.List.Rows.Count >= 2, $"Heute shows {window.TasksPage.List.Rows.Count} tasks");
            window.ShowInbox();
            await Settle();
            window.ShowUpcoming();
            await Settle();
            var project = ProjectService.List()[0];
            window.ShowProject(project.Id);
            await Settle();
            window.ShowTaskForm(TaskService.Open()[0].Id);
            await Settle(30);
            window.GoBack();
            window.ShowTaskForm(null);
            await Settle(20);
            window.GoBack();
            window.ShowFilters();
            await Settle();
            window.ShowCompleted();
            await Settle();
            Ensure(window.CompletedPage.Table.ItemCount >= 1, "nothing completed listed");
            window.ShowProjects();
            await Settle();
            window.ShowProjectForm(project.Id);
            await Settle();
            window.ShowLabels();
            await Settle();
            window.ShowLabelForm(LabelService.List()[0].Id);
            await Settle();
            Dialogs.QuickAddWindow.Open().Close();
            await Settle();
            window.ShowLibraries();
            await Settle();
            Ensure(window.LibrariesPage.Table.ItemCount == 1, "no list listed");
            window.ShowLibraryForm(LibraryService.Current!.Id);
            await Settle();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.MatDoSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        Database.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle(int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
