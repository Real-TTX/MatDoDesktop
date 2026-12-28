using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatCloud.Contract;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Platform;
using MatDo.Core.Sources;

namespace MatDo.Core.Business;

/// <summary>
/// The MatCloud list becomes a MatDo list on the MatCloud (MatDesign docs/PRODUCT-MODULES.md sections 4 and 5; docs/FORMAT.md › MatCloud). Every round of the
/// cloud sync asks <c>GET &lt;cloud&gt;/api/v1/do/me</c> – at the first round after the start, then every 15 minutes while it answers 404 (an older MatCloud: the
/// list stays mirrored through the general sync, nothing changes). When MatDo's module answers, this computer moves its copy once:
/// <list type="number">
/// <item>the cloud list is closed while it moves (nobody changes the folder meanwhile);</item>
/// <item>what this computer changed, made or deleted in the folder and had not pushed (<see cref="CloudRecordMirror.Unsent"/>, against the bases in
/// <c>mirror.json</c>) is replayed through MatDo's API: the old keys become MatDo's ids through <c>GET legacy-ids</c>; a change is a <c>PATCH</c> with only the
/// changed fields (check-offs, reopens, comments and sections with their own calls); a task made here and never pushed a <c>POST tasks</c> with a
/// <c>clientId</c> = the old id when it is a uuid, else derived from the list and the old id (a retry gives the same task); a project or label made here is taken over when MatDo has one of that
/// name, else made; a deletion is a <c>DELETE</c>. The steps done are kept in <c>move.json</c>, so an interrupted move goes on where it stopped;</item>
/// <item>the list keeps its id, name and place in the menu, gets the MatCloud as its address (<see cref="Library.IsOnMatCloud"/>) and opens as a
/// <see cref="MatDoSource"/>; its index, mirror state and progress are dropped (the first change feed is full);</item>
/// <item>the old folder is renamed to „&lt;name&gt; (Sicherung &lt;date&gt;)“ beside it (kept in place when the system refuses the rename) and never read or
/// written again: a backup of the readable files, also of a record MatDo refused (logged) and of the keywords, which are MatDo's from now on.</item>
/// </list>
/// A 401 on the way signs the cloud connection out; an unreachable MatCloud leaves everything as it was until the next try.
/// </summary>
internal static class CloudListMove
{
    private static readonly TimeSpan AskAgain = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TryMoveAgain = TimeSpan.FromMinutes(1);
    private static readonly Lock Gate = new();
    private static readonly Dictionary<Guid, Question> Questions = [];

    /// <summary>The next round asks <c>me</c> again (a start, a new sign-in, the tests).</summary>
    internal static void AskSoon()
    {
        lock (Gate)
        {
            Questions.Clear();
        }
    }

    /// <summary>
    /// Asks whether the MatCloud has MatDo's module and moves the cloud list there once it has. True when the records of the cloud list no longer travel
    /// in the general sync (the list is MatDo's, or the module answered and the move is still to finish); false while it is mirrored (an older MatCloud, or
    /// not asked again yet). <paramref name="force"/> asks at once (a push of a record was refused). A 401 of the question is an older MatCloud, too; one
    /// during the move is thrown as the cloud's <see cref="CloudException"/>, so the sync signs out.
    /// </summary>
    internal static async Task<bool> CheckAsync(string serverUrl, string token, bool force, CancellationToken cancellationToken)
    {
        var list = LibraryService.List().FirstOrDefault(library => library.Kind == LibraryKind.Cloud);
        if (list is null)
        {
            return false;
        }

        if (list.IsOnMatCloud)
        {
            return true;
        }

        lock (Gate)
        {
            var asked = Questions.GetValueOrDefault(list.Id);
            if (!force && DateTime.UtcNow < asked.NextAsk)
            {
                return asked.ModuleAnswered;
            }

            Questions[list.Id] = asked with { NextAsk = DateTime.UtcNow + AskAgain };
        }

        using var client = MatDoClient.Create(MatDoEndpoint.MatCloud(serverUrl, token));
        MatDoMe me;
        try
        {
            me = await client.MeAsync(cancellationToken);
        }
        catch (MatDoNotFoundException)
        {
            return false; // an older MatCloud: the general sync as before
        }
        catch (StorageException exception) when (exception.Kind == StorageErrorKind.Authentication)
        {
            // an older MatCloud answers every address of /api it does not know with 401, whatever the token (measured 28.12.2026 with 0.1.237):
            // whether this computer is still signed in says the general sync, which comes next
            return false;
        }
        catch (Exception exception) when (exception is StorageException or BusinessException)
        {
            // not reachable now (ask again soon), or refused – MatDo switched off for the account (403), a route an older MatCloud does not know: later
            Log.Info($"MatDo on the MatCloud: me not answered ({exception.Message})");
            lock (Gate)
            {
                var asked = Questions.GetValueOrDefault(list.Id) with { NextAsk = DateTime.UtcNow + (exception is StorageException ? TryMoveAgain : AskAgain) };
                Questions[list.Id] = asked;
                return asked.ModuleAnswered;
            }
        }

        lock (Gate)
        {
            Questions[list.Id] = Questions.GetValueOrDefault(list.Id) with { ModuleAnswered = true };
        }

        try
        {
            await MoveAsync(list, serverUrl, me, client, cancellationToken);
        }
        catch (StorageException exception) when (exception.Kind == StorageErrorKind.Authentication)
        {
            throw new CloudException(HttpStatusCode.Unauthorized, exception.Message);
        }
        catch (Exception exception) when (exception is StorageException or BusinessException or MatDoNotFoundException or IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"MatDo on the MatCloud: the move of the cloud list waits ({exception.Message})");
            lock (Gate)
            {
                Questions[list.Id] = Questions.GetValueOrDefault(list.Id) with { NextAsk = DateTime.UtcNow + TryMoveAgain };
            }
        }

        return true;
    }

    /// <summary>
    /// This computer signed in at a MatCloud. The MatCloud list that is MatDo's on the same MatCloud and account stays so (what waits in its queue goes up
    /// with the new token; an open one is opened again with it); on another MatCloud or account it starts again as a mirrored list in a new folder (the
    /// next round asks that MatCloud).
    /// </summary>
    internal static void SignedIn(string serverUrl, string userName)
    {
        if (LibraryService.List().FirstOrDefault(library => library.IsOnMatCloud) is not { } list)
        {
            return;
        }

        var directory = AppPaths.LibraryDirectory(list.Id);
        var moved = LibraryFiles.ReadJson<MoveRecord>(Path.Combine(directory, "matcloud.json"));
        var same = CloudSyncService.IsSameServer(list.ServerUrl, serverUrl)
            && (moved?.UserName is not { Length: > 0 } before || string.Equals(before, userName, StringComparison.OrdinalIgnoreCase));
        var wasOpen = LibraryService.Current?.Id == list.Id;
        if (wasOpen)
        {
            LibraryService.Close();
        }

        if (!same)
        {
            AppStore.SaveLibrary(list with { FolderPath = LibraryService.DefaultCloudFolder(list.Name), ServerUrl = "", AccountName = "", UpdateDate = AppClock.Now }, null, SyncState.LocalOnly);
            foreach (var name in new[] { "index.json", "queue.json", "matcloud.json", Replay.ProgressFileName })
            {
                var file = Path.Combine(directory, name);
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }

            Log.Info($"The MatCloud list was MatDo's on {list.ServerUrl}; signed in at {serverUrl} it is mirrored again until that MatCloud answers");
            LibraryService.RaiseListChanged();
        }

        if (wasOpen)
        {
            _ = LibraryService.OpenAsync(list.Id);
        }
    }

    /// <summary>When the cloud list (of this computer) is asked next, and whether MatDo's module answered already (the move then waits for its next try).</summary>
    private readonly record struct Question(DateTime NextAsk, bool ModuleAnswered);

    private static async Task MoveAsync(Library list, string serverUrl, MatDoMe me, MatDoClient client, CancellationToken cancellationToken)
    {
        var wasOpen = LibraryService.Current?.Id == list.Id;
        if (wasOpen)
        {
            LibraryService.Close();
        }

        try
        {
            var unsent = await Task.Run(() => CloudRecordMirror.Unsent(list), cancellationToken);
            var legacy = await client.LegacyIdsAsync(cancellationToken);
            var replay = new Replay(list, client, legacy);
            if (unsent.Count > 0)
            {
                await replay.RunAsync(unsent, cancellationToken);
            }

            Switch(list, serverUrl, me.Name.Length > 0 ? me.Name : SettingsService.Get().Cloud.DisplayName, unsent.Count, replay.Refused);
        }
        finally
        {
            if (wasOpen)
            {
                try
                {
                    await LibraryService.OpenAsync(list.Id, CancellationToken.None);
                }
                catch (BusinessException exception)
                {
                    Log.Warning($"The cloud list could not be opened again: {exception.Message}");
                }
            }
        }
    }

    /// <summary>The list is MatDo's from now on: its address is the MatCloud, its old folder a backup, its index and mirror state gone.</summary>
    private static void Switch(Library list, string serverUrl, string accountName, int replayed, IReadOnlyList<string> refused)
    {
        var backup = BackUp(list.FolderPath);
        AppStore.SaveLibrary(list with { FolderPath = "", ServerUrl = serverUrl, AccountName = accountName, UpdateDate = AppClock.Now }, null, SyncState.LocalOnly);
        var directory = AppPaths.LibraryDirectory(list.Id);
        CloudRecordMirror.Forget(list.Id);
        foreach (var name in new[] { "index.json", "queue.json", Replay.ProgressFileName })
        {
            var file = Path.Combine(directory, name);
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        LibraryFiles.WriteJson(Path.Combine(directory, "matcloud.json"), new MoveRecord(AppClock.Now, serverUrl, SettingsService.Get().Cloud.UserName, backup, replayed, [.. refused]));
        Log.Info($"The MatCloud list is a MatDo list on {serverUrl} now ({replayed} unsent records replayed, {refused.Count} refused); the old copy: {backup ?? "none"}");
        LibraryService.RaiseListChanged();
    }

    /// <summary>The old folder as „&lt;name&gt; (Sicherung yyyy-MM-dd)“ beside it; where the system refuses the rename it stays where it is. Null without one.</summary>
    private static string? BackUp(string folder)
    {
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            return null;
        }

        var stem = $"{folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)} (Sicherung {AppClock.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})";
        var target = stem;
        for (var number = 2; Directory.Exists(target) || File.Exists(target); number++)
        {
            target = $"{stem} {number}";
        }

        try
        {
            Directory.Move(folder, target);
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The old copy of the cloud list stays in {folder} ({exception.Message})");
            return folder;
        }
    }

    /// <summary>What the move did (matcloud.json beside the index of the list on this computer).</summary>
    private sealed record MoveRecord(DateTimeOffset MovedAt, string ServerUrl, string? UserName, string? Backup, int Replayed, List<string> Refused);

    /// <summary>The replay of what this computer had not pushed, through MatDo's API with the ids MatDo gave the moved records.</summary>
    private sealed class Replay(Library list, MatDoClient client, IReadOnlyList<MatDoLegacyId> legacy)
    {
        public const string ProgressFileName = "move.json";

        private static readonly HashSet<string> MovedWithCheckOff = new(StringComparer.Ordinal) { "dueDate", "deadlineDate" };
        private readonly Dictionary<string, string> _legacy = legacy
            .GroupBy(entry => $"{entry.Kind}/{entry.Old}", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.Ordinal);

        /// <summary>The tasks MatCloud moved (every other one was made in MatDo), and those deleted here that stay.</summary>
        private readonly HashSet<string> _movedTasks = [.. legacy.Where(entry => entry.Kind == "task").Select(entry => entry.Id)];
        private readonly HashSet<string> _keptTasks = [];

        private readonly Guid _listId = list.Id;
        private readonly string _progressFile = Path.Combine(AppPaths.LibraryDirectory(list.Id), ProgressFileName);
        private Progress _progress = new();
        private MatDoChanges _feed = new();
        private string? _inbox;

        public List<string> Refused => _progress.Refused;

        public async Task RunAsync(List<CloudRecordMirror.UnsentRecord> unsent, CancellationToken cancellationToken)
        {
            _progress = LibraryFiles.ReadJson<Progress>(_progressFile) ?? new Progress();
            _feed = await client.ChangesAsync(null, cancellationToken);
            _inbox = _feed.Projects.FirstOrDefault(project => project.IsInbox)?.Id;

            var projects = unsent.Where(record => record.Collection == CloudRecordMirror.Projects).ToList();
            var labels = unsent.Where(record => record.Collection == CloudRecordMirror.Labels).ToList();
            var tasks = unsent.Where(record => record.Collection == CloudRecordMirror.Tasks).ToList();

            foreach (var record in ParentsFirst(projects.Where(record => record.Local is not null), json => LibraryFiles.FromJson<TaskProject>(json)?.ParentId))
            {
                await ProjectAsync(record, cancellationToken);
            }

            foreach (var record in labels.Where(record => record.Local is not null))
            {
                await LabelAsync(record, cancellationToken);
            }

            foreach (var record in ParentsFirst(tasks.Where(record => record.Local is not null), json => LibraryFiles.FromJson<TaskItem>(json)?.ParentId))
            {
                await TaskAsync(record, cancellationToken);
            }

            // known before the first of them goes: a delete takes along everything below
            _keptTasks.UnionWith(tasks.Where(record => record.Local is null && Moved("task", record.Id) is { } id && IsKeptThere(record, id)).Select(record => Moved("task", record.Id)!));
            foreach (var (records, kind, path) in new[] { (tasks, "task", "tasks"), (labels, "label", "labels"), (projects, "project", "projects") })
            {
                foreach (var record in records.Where(record => record.Local is null))
                {
                    if (Map(kind, record.Id) is { } id && !(kind == "project" && id == _inbox))
                    {
                        if (IsKeptThere(record, id))
                        {
                            Log.Info($"Cloud list: {record.Collection}/{record.Id} was changed in MatDo after it was deleted here; it stays");
                            continue;
                        }

                        await StepAsync($"{kind}/{record.Id}#delete", record, async () =>
                        {
                            try
                            {
                                await client.SendAsync(HttpMethod.Delete, $"{path}/{id}", null, cancellationToken);
                            }
                            catch (MatDoNotFoundException)
                            {
                                // gone already (with its parent, or elsewhere)
                            }
                        });
                    }
                }
            }

            if (unsent.Any(record => record.Collection == CloudRecordMirror.Settings))
            {
                Log.Info("Cloud list: the keywords changed here stay in the old copy; MatDo's keywords count from now on");
            }
        }

        // ---- Projects ----------------------------------------------------------------------------------------------

        private async Task ProjectAsync(CloudRecordMirror.UnsentRecord record, CancellationToken cancellationToken)
        {
            var local = LibraryFiles.FromJson<TaskProject>(record.Local!)!;
            var before = record.Base is null ? null : LibraryFiles.FromJson<TaskProject>(record.Base);
            var id = Moved("project", record.Id) ?? (local.IsInbox ? _inbox : null);
            if (id is null)
            {
                // made here and never pushed: MatDo's project of that name (an earlier try, another device), else a new one with its sections
                await StepAsync($"project/{record.Id}#create", record, async () =>
                {
                    var made = _feed.Projects.FirstOrDefault(project => !project.IsInbox && project.TeamId is null && project.Name.Equals(local.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (made is null)
                    {
                        var body = Fields(local, null, isInbox: false);
                        var sections = new JsonArray();
                        foreach (var section in local.Sections.OrderBy(section => section.SortOrder))
                        {
                            sections.Add(new JsonObject { ["name"] = section.Name, ["sortOrder"] = section.SortOrder });
                        }

                        body["sections"] = sections;
                        made = await SendAsync<TaskProject>(HttpMethod.Post, "projects", body, cancellationToken);
                    }

                    _progress.Ids[$"project/{record.Id}"] = made.Id;
                    foreach (var section in local.Sections)
                    {
                        if (made.Sections.FirstOrDefault(candidate => candidate.Name.Equals(section.Name, StringComparison.OrdinalIgnoreCase)) is { } same)
                        {
                            _progress.Ids[$"section/{section.Id}"] = same.Id;
                        }
                    }
                });

                id = Map("project", record.Id);
                if (id is null)
                {
                    return; // refused
                }
            }
            else
            {
                var body = Fields(local, before, local.IsInbox);
                KeepNewerThere(body, record, before, _feed.Projects.FirstOrDefault(project => project.Id == id), local.IsInbox);
                if (body.Count > 0)
                {
                    await StepAsync($"project/{record.Id}#patch", record, () => SendAsync<TaskProject>(HttpMethod.Patch, $"projects/{id}", body, cancellationToken));
                }
            }

            // the sections: made here, renamed or moved, removed
            var baseSections = before?.Sections ?? [];
            var projectThere = _feed.Projects.FirstOrDefault(project => project.Id == id);
            var isNewerThere = IsNewerThere(record, projectThere);
            var onServer = projectThere?.Sections ?? [];
            foreach (var section in local.Sections)
            {
                var sectionId = Map("section", section.Id);
                var old = baseSections.FirstOrDefault(candidate => candidate.Id == section.Id);
                if (sectionId is null)
                {
                    await StepAsync($"section/{section.Id}#create", record, async () =>
                    {
                        if (onServer.FirstOrDefault(candidate => candidate.Name.Equals(section.Name, StringComparison.OrdinalIgnoreCase)) is not { } same)
                        {
                            var project = await SendAsync<TaskProject>(HttpMethod.Post, $"projects/{id}/sections", new JsonObject { ["name"] = section.Name, ["sortOrder"] = section.SortOrder }, cancellationToken);
                            same = project.Sections.LastOrDefault(candidate => candidate.Name.Equals(section.Name, StringComparison.OrdinalIgnoreCase));
                        }

                        if (same is not null)
                        {
                            _progress.Ids[$"section/{section.Id}"] = same.Id;
                        }
                    });
                }
                else if (old is not null && (old.Name != section.Name || old.SortOrder != section.SortOrder)
                    && !(isNewerThere && onServer.FirstOrDefault(candidate => candidate.Id == sectionId) is { } there && (there.Name != old.Name || there.SortOrder != old.SortOrder)))
                {
                    await StepAsync($"section/{section.Id}#patch", record, () => SendAsync<TaskProject>(HttpMethod.Patch, $"sections/{sectionId}",
                        new JsonObject { ["name"] = section.Name, ["sortOrder"] = section.SortOrder }, cancellationToken));
                }
            }

            foreach (var gone in baseSections.Where(old => local.Sections.All(section => section.Id != old.Id)))
            {
                if (Map("section", gone.Id) is { } sectionId)
                {
                    await StepAsync($"section/{gone.Id}#delete", record, () => client.SendAsync(HttpMethod.Delete, $"sections/{sectionId}", null, cancellationToken));
                }
            }
        }

        // ---- Labels ------------------------------------------------------------------------------------------------

        private async Task LabelAsync(CloudRecordMirror.UnsentRecord record, CancellationToken cancellationToken)
        {
            var local = LibraryFiles.FromJson<TaskLabel>(record.Local!)!;
            var before = record.Base is null ? null : LibraryFiles.FromJson<TaskLabel>(record.Base);
            var id = Moved("label", record.Id);
            if (id is null)
            {
                await StepAsync($"label/{record.Id}#create", record, async () =>
                {
                    var made = _feed.Labels.FirstOrDefault(label => LabelName(label.Name).Equals(LabelName(local.Name), StringComparison.OrdinalIgnoreCase))
                        ?? await SendAsync<TaskLabel>(HttpMethod.Post, "labels", Fields(local, null, isInbox: false), cancellationToken);
                    _progress.Ids[$"label/{record.Id}"] = made.Id;
                });
                return;
            }

            var body = Fields(local, before, isInbox: false);
            KeepNewerThere(body, record, before, _feed.Labels.FirstOrDefault(label => label.Id == id), isInbox: false);
            if (body.Count > 0)
            {
                await StepAsync($"label/{record.Id}#patch", record, () => SendAsync<TaskLabel>(HttpMethod.Patch, $"labels/{id}", body, cancellationToken));
            }
        }

        /// <summary>A label's name as MatDo keeps it: one word (spaces become '-'), without a leading '@'.</summary>
        private static string LabelName(string name) => name.Trim().TrimStart('@').Replace(' ', '-');

        // ---- Tasks -------------------------------------------------------------------------------------------------

        private async Task TaskAsync(CloudRecordMirror.UnsentRecord record, CancellationToken cancellationToken)
        {
            var local = LibraryFiles.FromJson<TaskItem>(record.Local!)!;
            var before = record.Base is null ? null : LibraryFiles.FromJson<TaskItem>(record.Base);
            var id = Moved("task", record.Id);
            if (id is null)
            {
                // made here and never pushed: POST with a clientId of its own (a retry after a lost answer gives the same task)
                await StepAsync($"task/{record.Id}#create", record, async () =>
                {
                    var body = Fields(local, null, isInbox: false);
                    body["clientId"] = ClientIdOf(record.Id);
                    var made = await SendAsync<TaskItem>(HttpMethod.Post, "tasks", body, cancellationToken);
                    _progress.Ids[$"task/{record.Id}"] = made.Id;
                });

                if (Map("task", record.Id) is not { } made)
                {
                    return;
                }

                if (local.IsCompleted)
                {
                    await StepAsync($"task/{record.Id}#complete", record, () => SendAsync<TaskItem>(HttpMethod.Post, $"tasks/{made}/complete", null, cancellationToken));
                }

                foreach (var comment in local.Comments)
                {
                    await StepAsync($"task/{record.Id}#comment/{comment.Id}", record, () => SendAsync<TaskItem>(HttpMethod.Post, $"tasks/{made}/comments", new JsonObject { ["text"] = comment.Text }, cancellationToken));
                }

                return;
            }

            var onServer = _feed.Tasks.FirstOrDefault(task => task.Id == id);
            var wasCompleted = before?.IsCompleted ?? onServer?.IsCompleted ?? false;
            var baseCompletions = (before ?? onServer)?.Completions.Select(completion => completion.Id).ToHashSet(StringComparer.Ordinal) ?? [];
            var checkOffs = before is null ? 0 : local.Completions.Count(completion => !baseCompletions.Contains(completion.Id));
            var completed = (local.IsCompleted && !wasCompleted) || checkOffs > 0;
            var reopened = !completed && ((wasCompleted && !local.IsCompleted) || (before is not null && before.Completions.Count > local.Completions.Count));

            // checked off, reopened or moved to another day in MatDo after that: once more would check off its next date
            if (IsNewerThere(record, onServer) && before is not null && (onServer!.IsCompleted != before.IsCompleted || onServer.DueDate != before.DueDate))
            {
                completed = reopened = false;
            }

            // a check-off (or reopen) moves the date itself: only what the person changed besides goes in the PATCH
            var body = Fields(local, before, isInbox: false);
            KeepNewerThere(body, record, before, onServer, isInbox: false);
            if (completed || reopened)
            {
                foreach (var field in MovedWithCheckOff)
                {
                    body.Remove(field);
                }
            }

            if (body.Count > 0)
            {
                await StepAsync($"task/{record.Id}#patch", record, () => SendAsync<TaskItem>(HttpMethod.Patch, $"tasks/{id}", body, cancellationToken));
            }

            if (completed)
            {
                for (var number = 0; number < Math.Clamp(checkOffs, 1, 10); number++)
                {
                    await StepAsync($"task/{record.Id}#complete/{number}", record, () => SendAsync<TaskItem>(HttpMethod.Post, $"tasks/{id}/complete", null, cancellationToken));
                }
            }
            else if (reopened)
            {
                await StepAsync($"task/{record.Id}#reopen", record, () => SendAsync<TaskItem>(HttpMethod.Post, $"tasks/{id}/reopen", null, cancellationToken));
            }

            var baseComments = before?.Comments ?? onServer?.Comments ?? [];
            foreach (var comment in local.Comments.Where(comment => baseComments.All(old => old.Id != comment.Id)))
            {
                await StepAsync($"task/{record.Id}#comment/{comment.Id}", record, () => SendAsync<TaskItem>(HttpMethod.Post, $"tasks/{id}/comments", new JsonObject { ["text"] = comment.Text }, cancellationToken));
            }

            // a comment removed here: MatDo gave the moved comments ids of its own – the one with the same text (and the time nearest to it)
            foreach (var gone in (before?.Comments ?? []).Where(old => local.Comments.All(comment => comment.Id != old.Id)))
            {
                var match = onServer?.Comments.Where(comment => comment.Text == gone.Text).OrderBy(comment => Math.Abs((comment.CreatedAt - gone.CreatedAt).TotalSeconds)).FirstOrDefault();
                if (match is not null)
                {
                    await StepAsync($"task/{record.Id}#uncomment/{gone.Id}", record, () => SendAsync<TaskItem>(HttpMethod.Delete, $"tasks/{id}/comments/{match.Id}", null, cancellationToken));
                }
            }
        }

        /// <summary>
        /// The clientId of a task made in the folder: its old id when that is a uuid (MatDo's import keeps the old key of a task as its clientId, so a task
        /// the cloud had already – a push whose answer was lost – comes back instead of a second one; MatDo for iPhone does the same), else one derived from
        /// the list and the old id; the same on every try.
        /// </summary>
        private string ClientIdOf(string oldId)
        {
            if (Guid.TryParse(oldId, out var uuid))
            {
                return uuid.ToString("D");
            }

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{_listId:N}/task/{oldId}"))[..16];
            bytes[7] = (byte)((bytes[7] & 0x0F) | 0x40);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            return new Guid(bytes).ToString("D");
        }

        // ---- What somebody changed in MatDo meanwhile --------------------------------------------------------------

        /// <summary>
        /// MatDo's version is later than this computer's. That alone says little – MatCloud's move stamped every record with its own time –, only together with
        /// a value that is not the base's any more: then somebody changed it in MatDo after it was changed here.
        /// </summary>
        private static bool IsNewerThere(CloudRecordMirror.UnsentRecord record, ITaskRecord? there) => there is not null && (record.At is not { } at || there.UpdatedAt > at);

        /// <summary>An old state of this computer never goes over a newer change: takes out of <paramref name="body"/> what was changed in MatDo later than here.</summary>
        private void KeepNewerThere<T>(JsonObject body, CloudRecordMirror.UnsentRecord record, T? before, T? there, bool isInbox)
            where T : class, ITaskRecord
        {
            if (before is null || !IsNewerThere(record, there))
            {
                return;
            }

            foreach (var name in ChangedThere(before, there!, isInbox).Where(body.ContainsKey).ToList())
            {
                Log.Info($"Cloud list: {name} of {record.Collection}/{record.Id} was changed in MatDo later than here; MatDo's stays");
                body.Remove(name);
            }
        }

        /// <summary>A record deleted here was changed in MatDo after that (or nobody knows when it was deleted): it stays. Its place in the order is no change.</summary>
        private bool IsKeptThere(CloudRecordMirror.UnsentRecord record, string id)
        {
            return record.Base is { } json && record.Collection switch
            {
                CloudRecordMirror.Projects => IsKept(LibraryFiles.FromJson<TaskProject>(json), _feed.Projects.FirstOrDefault(project => project.Id == id))
                    || HoldsNewer(record, task => task.ProjectId == id),
                CloudRecordMirror.Labels => IsKept(LibraryFiles.FromJson<TaskLabel>(json), _feed.Labels.FirstOrDefault(label => label.Id == id)),
                CloudRecordMirror.Tasks => IsKept(LibraryFiles.FromJson<TaskItem>(json), _feed.Tasks.FirstOrDefault(task => task.Id == id))
                    || HoldsNewer(record, task => IsBelow(task, id)),
                _ => false,
            };

            bool IsKept<T>(T? before, T? there)
                where T : class, ITaskRecord => before is not null && IsNewerThere(record, there)
                    && (ChangedThere(before, there!, isInbox: false).Any(name => name != "sortOrder")
                        || (before is TaskItem task && there is TaskItem now && (task.IsCompleted != now.IsCompleted || now.Comments.Count > task.Comments.Count)));
        }

        /// <summary>MatDo deletes along what is in a project or below a task: something made there after the deletion here, or kept there, keeps it.</summary>
        private bool HoldsNewer(CloudRecordMirror.UnsentRecord record, Func<TaskItem, bool> isInside)
            => _feed.Tasks.Any(task => isInside(task) && (_keptTasks.Contains(task.Id)
                || (!_movedTasks.Contains(task.Id) && (record.At is not { } at || task.CreatedAt > at))));

        private bool IsBelow(TaskItem task, string id)
        {
            var above = task.ParentId;
            for (var step = 0; above is not null && step < 20; step++)
            {
                if (above == id)
                {
                    return true;
                }

                above = _feed.Tasks.FirstOrDefault(other => other.Id == above)?.ParentId;
            }

            return false;
        }

        /// <summary>The fields in which MatDo's version is not the base any more (the base with MatDo's ids).</summary>
        private List<string> ChangedThere<T>(T before, T there, bool isInbox)
            where T : class
        {
            var was = Fields(before, null, isInbox);
            var now = JsonSerializer.SerializeToNode(there, LibraryFiles.Options) as JsonObject ?? [];
            return [.. was.Select(pair => pair.Key).Union(now.Select(pair => pair.Key))
                .Where(name => !MatDoSource.ServerOnlyFields.Contains(name) && !JsonNode.DeepEquals(Sorted(was[name]), Sorted(now[name])))];

            // (the order of the labels says nothing)
            static JsonNode? Sorted(JsonNode? value) => value is JsonArray list
                ? new JsonArray([.. list.Select(node => node?.ToJsonString() ?? "").Order(StringComparer.Ordinal).Select(text => (JsonNode)JsonValue.Create(text)!)])
                : value;
        }

        // ---- Bodies and ids ----------------------------------------------------------------------------------------

        /// <summary>
        /// The fields of a body: those that differ from <paramref name="before"/> (all without a base), never what MatDo keeps itself, the ids of the
        /// general sync replaced by MatDo's (a project MatDo does not know: the inbox; a section, parent or label it does not know: left out).
        /// </summary>
        private JsonObject Fields<T>(T local, T? before, bool isInbox)
            where T : class
        {
            var all = JsonSerializer.SerializeToNode(local, LibraryFiles.Options) as JsonObject ?? [];
            var names = before is null ? all.Select(pair => pair.Key).ToList() : TaskRules.ChangedFields(before, local).ToList();
            var body = new JsonObject();
            foreach (var name in names.Where(name => !MatDoSource.ServerOnlyFields.Contains(name) && name != "isInbox"))
            {
                if (isInbox && name is "name" or "parentId" or "isArchived")
                {
                    continue; // MatDo's inbox keeps its name and place
                }

                var value = all[name]?.DeepClone();
                switch (name)
                {
                    case "projectId" when local is TaskItem:
                        value = value?.GetValue<string>() is { Length: > 0 } project ? Map("project", project) ?? _inbox : _inbox;
                        break;
                    case "parentId" when local is TaskProject:
                        value = value?.GetValue<string>() is { Length: > 0 } parentProject ? Map("project", parentProject) : null;
                        break;
                    case "parentId":
                        value = value?.GetValue<string>() is { Length: > 0 } parent ? Map("task", parent) : null;
                        break;
                    case "sectionId":
                        value = value?.GetValue<string>() is { Length: > 0 } section ? Map("section", section) : null;
                        break;
                    case "labels" when value is JsonArray labels:
                        var mapped = new JsonArray();
                        foreach (var label in labels.Select(node => node?.GetValue<string>()).OfType<string>())
                        {
                            if (Map("label", label) is { } labelId)
                            {
                                mapped.Add(labelId);
                            }
                        }

                        value = mapped;
                        break;
                }

                body[name] = value;
            }

            return body;
        }

        /// <summary>
        /// MatDo's id of a record MatCloud moved (<c>legacy-ids</c>; the inbox is MatDo's) – null for one made here and never pushed, also when an earlier try
        /// of this move made it already (that one is never changed again with all its fields).
        /// </summary>
        private string? Moved(string kind, string old)
            => _legacy.GetValueOrDefault($"{kind}/{old}") ?? (kind == "project" && old == FolderSource.InboxId ? _inbox : null);

        /// <summary>MatDo's id of a record of the general sync: one made by this replay, else the one MatDo moved (<c>legacy-ids</c>; the inbox is MatDo's).</summary>
        private string? Map(string kind, string? old)
        {
            if (string.IsNullOrEmpty(old))
            {
                return null;
            }

            var key = $"{kind}/{old}";
            return _progress.Ids.GetValueOrDefault(key) ?? _legacy.GetValueOrDefault(key) ?? (kind == "project" && old == FolderSource.InboxId ? _inbox : null);
        }

        private async Task<T> SendAsync<T>(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
        {
            var answer = await client.SendForAnswerAsync(method, path, body, cancellationToken);
            return answer is { ValueKind: JsonValueKind.Object } element
                ? element.Deserialize<T>(LibraryFiles.Options) ?? throw new StorageException(StorageErrorKind.Unknown, CoreLanguage.T("MatDo hat eine leere Antwort geschickt.", "MatDo sent an empty answer."))
                : throw new StorageException(StorageErrorKind.Unknown, CoreLanguage.T("MatDo hat eine leere Antwort geschickt.", "MatDo sent an empty answer."));
        }

        /// <summary>
        /// One step, once: done steps are kept in <c>move.json</c> (an interrupted move goes on). What MatDo refuses is logged and stays in the old copy;
        /// an unreachable MatCloud or a 401 ends the move here (it is tried again).
        /// </summary>
        private async Task StepAsync(string step, CloudRecordMirror.UnsentRecord record, Func<Task> run)
        {
            if (_progress.Done.Contains(step))
            {
                return;
            }

            try
            {
                await run();
            }
            catch (Exception exception) when (exception is BusinessException or MatDoNotFoundException)
            {
                var what = $"{record.Collection}/{record.Id} ({step}): {exception.Message}";
                Log.Warning($"Cloud list: MatDo refused {what}; it stays in the old copy");
                _progress.Refused.Add(what);
            }

            _progress.Done.Add(step);
            LibraryFiles.WriteJson(_progressFile, _progress);
        }

        private static IEnumerable<CloudRecordMirror.UnsentRecord> ParentsFirst(IEnumerable<CloudRecordMirror.UnsentRecord> records, Func<string, string?> parentOf)
        {
            var waiting = records.ToList();
            while (waiting.Count > 0)
            {
                var ids = waiting.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
                var ready = waiting.Where(record => parentOf(record.Local!) is not { } parent || !ids.Contains(parent) || parent == record.Id).ToList();
                if (ready.Count == 0)
                {
                    ready = [waiting[0]]; // a loop of parents written by hand
                }

                foreach (var record in ready)
                {
                    waiting.Remove(record);
                    yield return record;
                }
            }
        }

        private sealed record Progress
        {
            public Dictionary<string, string> Ids { get; init; } = new(StringComparer.Ordinal);

            public HashSet<string> Done { get; init; } = new(StringComparer.Ordinal);

            public List<string> Refused { get; init; } = [];
        }
    }
}
