using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Platform;

namespace MatDo.Core.Sources;

/// <summary>A change made while MatDo could not be reached: sent again, in order, when it can (<c>queue.json</c> beside the index).</summary>
internal sealed record QueuedChange
{
    public string Method { get; init; } = "POST";

    public string Path { get; init; } = "";

    public string? Body { get; init; }

    /// <summary>What the answer is: <c>task</c>, <c>project</c>, <c>label</c> or <c>none</c>.</summary>
    public string Answer { get; init; } = "none";

    /// <summary>The id the record has here until MatDo gives its own (a task made offline: <c>local-…</c>).</summary>
    public string? TempId { get; init; }

    public DateTimeOffset At { get; init; }
}

/// <summary>
/// A list on a MatDo server: the records stay there, the index follows MatDo's change feed (a cursor, every 30 s and at once on an <c>events</c> message).
/// MatDo parses the quick add, checks off with its own rules and keeps the history; MatDo sends what a person did (only the fields they changed, so
/// MatDo keeps what others changed meanwhile) and takes what MatDo answers. Without a network the change is made here and queued (a new task with a
/// <c>clientId</c>, so a retry never makes it twice) until MatDo is reached again. A token MatDo no longer knows (401) signs the list out.
/// </summary>
internal sealed class MatDoSource : ITaskSource
{
    private const string CursorKey = "matdo-cursor";
    private const string LocalPrefix = "local-";
    /// <summary>The fields MatDo keeps itself: never in a body of POST or PATCH (comments, check-offs and sections have calls of their own).</summary>
    internal static readonly HashSet<string> ServerOnlyFields = new(StringComparer.Ordinal)
    {
        "id", "revision", "updatedAt", "updatedBy", "createdAt", "comments", "completions", "isCompleted", "completedAt", "source", "teamId", "teamName", "assigneeName",
        "formatVersion", "sections", "attachments",
    };

    private const string DurationKey = "matdo-duration";

    private const string PersonKey = "matdo-person";

    private readonly MatDoEndpoint _endpoint;
    private readonly MatDoClient _client;
    private readonly string _queueFile;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private MatDoClient? _transfer;
    private List<string>? _features;
    private string? _userId;
    private string? _readOnlyReason;
    private bool _opened;

    public MatDoSource(Library library, string? token)
        : this(library, MatDoEndpoint.Server(library.ServerUrl, token))
    {
    }

    /// <summary>A list on MatDo's app API at <paramref name="endpoint"/>: a MatDo server, or the MatCloud list on a MatCloud with MatDo's module.</summary>
    public MatDoSource(Library library, MatDoEndpoint endpoint)
    {
        Library = library;
        _endpoint = endpoint;
        _client = MatDoClient.Create(endpoint);
        _queueFile = Path.Combine(AppPaths.LibraryDirectory(library.Id), "queue.json");
    }

    /// <summary>MatDo told that something changed elsewhere (its <c>events</c>): the list looks at the change feed now.</summary>
    public event EventHandler? RemoteChanged;

    /// <summary>The <c>events</c> stream is followed in the background (the tests poll themselves).</summary>
    internal static bool FollowsEvents { get; set; } = true;

    public Library Library { get; }

    public string? Root => null;

    public bool CanWrite => _opened && _readOnlyReason is null;

    public bool IsServer => true;

    /// <summary>MatDo says it with its feature <c>duration</c> (kept with the list, so it is known without a network, too).</summary>
    public bool PlansDays { get; private set; }

    public string? PersonId { get; private set; }

    public string? ReadOnlyReason => _readOnlyReason ?? (_opened ? null : T("MatDo ist nicht erreichbar.", "MatDo cannot be reached."));

    /// <summary>The changes waiting for MatDo.</summary>
    public int QueuedCount => ReadQueue().Count;

    public async Task OpenAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_endpoint.Token))
        {
            _readOnlyReason = _endpoint.IsMatCloud
                ? T("MatDo ist auf diesem Computer nicht mit der MatCloud verbunden. Melde es unter Einstellungen › MatCloud an.", "MatDo is not connected to MatCloud on this computer. Sign it in under Settings › MatCloud.")
                : T("Diese Liste ist auf diesem Computer nicht bei MatDo angemeldet. Melde sie unter „Listen“ im Browser an.", "This list is not signed in to MatDo on this computer. Sign it in under “Lists” in the browser.");
            throw new StorageException(StorageErrorKind.Authentication, _readOnlyReason);
        }

        // the last state of the list is shown at once; changes are queued while MatDo is away
        _opened = true;
        PlansDays = index.GetState(DurationKey) is not null;
        PersonId = index.GetState(PersonKey);
        MatDoMe me;
        try
        {
            me = await CallAsync(() => _client.MeAsync(cancellationToken));
        }
        catch (MatDoNotFoundException)
        {
            // a MatCloud that took MatDo's module away again (an emergency rollback), or a MatDo without the app API: what this computer knows stays shown
            _readOnlyReason = _endpoint.IsMatCloud
                ? T("Diese MatCloud bietet MatDo nicht mehr an. Die Liste wird nur gezeigt.", "This MatCloud no longer offers MatDo. The list is only shown.")
                : T("Dieser MatDo kennt die App-Schnittstelle nicht.", "This MatDo does not know the interface for apps.");
            throw new StorageException(StorageErrorKind.Unknown, _readOnlyReason);
        }
        catch (BusinessException ex)
        {
            // 403: the app is switched off for the account (MatCloud)
            throw new StorageException(StorageErrorKind.AccessDenied, ex.Message);
        }

        if (me.Keywords is { Count: > 0 } keywords)
        {
            index.PutSettings(new ListSettings { Keywords = new(keywords, StringComparer.OrdinalIgnoreCase) }, "me");
        }

        index.SetState("matdo-account", me.Name);
        _features = me.Features;
        _userId = me.Id;
        PlansDays = me.Features.Contains("duration");
        PersonId = me.Id;
        index.SetState(DurationKey, PlansDays ? "1" : null);
        index.SetState(PersonKey, me.Id);
        if (FollowsEvents)
        {
            _ = Task.Run(FollowEventsAsync, CancellationToken.None);
        }
    }

    // ---- Read ------------------------------------------------------------------------------------------------------

    public async Task<ScanResult> ScanAsync(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        await FlushAsync(index, cancellationToken);
        var (added, changed, removed) = await TakeChangesAsync(index, cancellationToken);
        index.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));
        index.Save();
        return new ScanResult(added, changed, removed, 0, index.Count);
    }

    public async Task<bool> PollAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        var flushed = await FlushAsync(index, cancellationToken);
        var (added, changed, removed) = await TakeChangesAsync(index, cancellationToken);
        if (added + changed + removed > 0 || flushed > 0)
        {
            index.Save();
            return true;
        }

        return false;
    }

    private async Task<(int Added, int Changed, int Removed)> TakeChangesAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        var changes = await CallAsync(() => _client.ChangesAsync(index.GetState(CursorKey), cancellationToken));
        int added = 0, changed = 0, removed = 0;
        if (changes.Full)
        {
            // everything again (the first time, or the person sees other projects now): the state is replaced; what waits in the queue stays shown
            var waiting = index.All<TaskItem>().Where(task => task.Id.StartsWith(LocalPrefix, StringComparison.Ordinal)).ToList();
            removed = index.Count;
            index.Clear();
            foreach (var task in waiting)
            {
                Put(index, task);
            }
        }

        foreach (var record in changes.Projects.Cast<ITaskRecord>().Concat(changes.Labels).Concat(changes.Tasks))
        {
            if (index.Entry(record) is { } known && known.Record.Revision > record.Revision)
            {
                continue; // a record may come twice: the newer revision stays
            }

            if (index.Entry(record) is null)
            {
                added++;
            }
            else
            {
                changed++;
            }

            Put(index, record);
        }

        foreach (var deleted in changes.Deleted)
        {
            var kind = deleted.Kind switch { "project" => RecordKind.Project, "label" => RecordKind.Label, _ => RecordKind.Task };
            if (index.Entry(kind, deleted.Id) is not null)
            {
                index.Remove(kind, deleted.Id);
                removed++;
            }
        }

        if (changes.Settings is { Keywords.Count: > 0 } settings)
        {
            index.PutSettings(settings, "changes");
        }

        index.SetState(CursorKey, changes.Cursor);
        return (added, changed, removed);
    }

    // ---- Write -----------------------------------------------------------------------------------------------------

    public async Task<T> SaveAsync<T>(LibraryIndex index, T record, T? original, string summary, CancellationToken cancellationToken)
        where T : class, ITaskRecord
    {
        EnsureWritable();
        switch (record)
        {
            case TaskItem task when original is null:
            {
                var clientId = Guid.NewGuid().ToString("D");
                var body = ToObject(task);
                foreach (var field in ServerOnlyFields)
                {
                    body.Remove(field);
                }

                body["clientId"] = clientId;
                var temp = task with { Id = LocalPrefix + clientId, Source = TaskSources.App, CreatedAt = AppClock.Now, UpdatedAt = AppClock.Now };
                return (T)(object)await SendOrQueueAsync(index, new QueuedChange { Path = "tasks", Body = body.ToJsonString(), Answer = "task", TempId = temp.Id }, temp, cancellationToken);
            }

            case TaskItem task:
            {
                var body = ChangedBody((TaskItem)(object)original!, task);
                if (body.Count == 0)
                {
                    return (T)(object)task;
                }

                var local = task with { UpdatedAt = AppClock.Now };
                return (T)(object)await SendOrQueueAsync(index, new QueuedChange { Method = "PATCH", Path = $"tasks/{task.Id}", Body = body.ToJsonString(), Answer = "task" }, local, cancellationToken);
            }

            case TaskLabel label:
            {
                var body = original is null ? Without(ToObject(label), ServerOnlyFields) : ChangedBody((TaskLabel)(object)original, label);
                var change = original is null
                    ? new QueuedChange { Path = "labels", Body = body.ToJsonString(), Answer = "label" }
                    : new QueuedChange { Method = "PATCH", Path = $"labels/{label.Id}", Body = body.ToJsonString(), Answer = "label" };
                return (T)(object)await SendNowAsync<TaskLabel>(index, change, cancellationToken);
            }

            case TaskProject project:
                return (T)(object)await SaveProjectAsync(index, project, original as TaskProject, cancellationToken);

            default:
                throw new ArgumentException($"unknown record {record.GetType().Name}", nameof(record));
        }
    }

    /// <summary>A project: its fields with one call, its sections with their own (MatDo's routes).</summary>
    private async Task<TaskProject> SaveProjectAsync(LibraryIndex index, TaskProject project, TaskProject? original, CancellationToken cancellationToken)
    {
        TaskProject saved;
        if (original is null)
        {
            saved = await SendNowAsync<TaskProject>(index, new QueuedChange { Path = "projects", Body = Without(ToObject(project), ServerOnlyFields).ToJsonString(), Answer = "project" }, cancellationToken);
        }
        else
        {
            var body = ChangedBody(original, project);
            saved = body.Count > 0
                ? await SendNowAsync<TaskProject>(index, new QueuedChange { Method = "PATCH", Path = $"projects/{project.Id}", Body = body.ToJsonString(), Answer = "project" }, cancellationToken)
                : original;
        }

        var before = original?.Sections ?? [];
        foreach (var section in before.Where(old => project.Sections.All(now => now.Id != old.Id)))
        {
            saved = await SendNowAsync<TaskProject>(index, new QueuedChange { Method = "DELETE", Path = $"sections/{section.Id}", Answer = "project" }, cancellationToken, allowEmpty: true) ?? saved;
        }

        foreach (var section in project.Sections)
        {
            var old = before.FirstOrDefault(candidate => candidate.Id == section.Id && section.Id.Length > 0);
            if (old is null)
            {
                saved = await SendNowAsync<TaskProject>(index, new QueuedChange
                {
                    Path = $"projects/{saved.Id}/sections",
                    Body = new JsonObject { ["name"] = section.Name, ["sortOrder"] = section.SortOrder }.ToJsonString(),
                    Answer = "project",
                }, cancellationToken);
            }
            else if (old.Name != section.Name || old.SortOrder != section.SortOrder)
            {
                saved = await SendNowAsync<TaskProject>(index, new QueuedChange
                {
                    Method = "PATCH",
                    Path = $"sections/{section.Id}",
                    Body = new JsonObject { ["name"] = section.Name, ["sortOrder"] = section.SortOrder }.ToJsonString(),
                    Answer = "project",
                }, cancellationToken);
            }
        }

        Put(index, saved);
        index.Save();
        return saved;
    }

    public async Task DeleteAsync(LibraryIndex index, ITaskRecord record, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var path = record switch
        {
            TaskItem => "tasks",
            TaskProject => "projects",
            _ => "labels",
        };

        var gone = record switch
        {
            TaskItem task => [task, .. TaskRules.DescendantsOf(task.Id, index.All<TaskItem>())],
            TaskProject project => [project, .. index.All<TaskItem>().Where(task => task.ProjectId == project.Id)],
            _ => new List<ITaskRecord> { record },
        };

        if (record.Id.StartsWith(LocalPrefix, StringComparison.Ordinal))
        {
            // made offline and never sent: it goes from the queue
            WriteQueue(ReadQueue().Where(change => change.TempId != record.Id && !change.Path.Contains(record.Id, StringComparison.Ordinal)).ToList());
        }
        else
        {
            var change = new QueuedChange { Method = "DELETE", Path = $"{path}/{record.Id}" };
            if (record is TaskItem)
            {
                await SendOrQueueAsync(index, change, null, cancellationToken);
            }
            else
            {
                await SendNowAsync<JsonElement?>(index, change, cancellationToken, allowEmpty: true);
            }
        }

        foreach (var item in gone)
        {
            index.Remove(item);
        }

        index.Save();
    }

    public async Task<TaskItem> CompleteAsync(LibraryIndex index, TaskItem task, CancellationToken cancellationToken)
    {
        EnsureWritable();

        // what MatDo will do, shown at once (and kept while it is away)
        var local = TaskRules.Complete(task, index.All<TaskItem>(), AppClock.Today, AppClock.Now, AppInfo.MachineName);
        foreach (var child in local.Skip(1))
        {
            Put(index, child);
        }

        return await SendOrQueueAsync(index, new QueuedChange { Path = $"tasks/{task.Id}/complete", Answer = "task" }, local.FirstOrDefault() ?? task, cancellationToken);
    }

    public async Task<TaskItem> ReopenAsync(LibraryIndex index, TaskItem task, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var local = TaskRules.Reopen(task) ?? task with { IsCompleted = false, CompletedAt = null };
        return await SendOrQueueAsync(index, new QueuedChange { Path = $"tasks/{task.Id}/reopen", Answer = "task" }, local, cancellationToken);
    }

    public async Task ReorderAsync(LibraryIndex index, IReadOnlyList<string> taskIds, CancellationToken cancellationToken)
    {
        EnsureWritable();
        for (var position = 0; position < taskIds.Count; position++)
        {
            if (index.Find<TaskItem>(taskIds[position]) is { } task)
            {
                Put(index, task with { SortOrder = position });
            }
        }

        var ids = new JsonArray();
        foreach (var id in taskIds)
        {
            ids.Add(id);
        }

        await SendOrQueueAsync(index, new QueuedChange { Path = "tasks/reorder", Body = new JsonObject { ["ids"] = ids }.ToJsonString() }, null, cancellationToken);
    }

    public async Task<TaskItem> AddCommentAsync(LibraryIndex index, TaskItem task, string text, string author, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var local = task with { Comments = [.. task.Comments, new TaskComment { Id = LocalPrefix + Guid.NewGuid().ToString("N"), Author = author, Text = text, CreatedAt = AppClock.Now }] };
        return await SendOrQueueAsync(index, new QueuedChange { Path = $"tasks/{task.Id}/comments", Body = new JsonObject { ["text"] = text }.ToJsonString(), Answer = "task" }, local, cancellationToken);
    }

    public async Task<TaskItem> DeleteCommentAsync(LibraryIndex index, TaskItem task, string commentId, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var local = task with { Comments = [.. task.Comments.Where(comment => comment.Id != commentId)] };
        return await SendOrQueueAsync(index, new QueuedChange { Method = "DELETE", Path = $"tasks/{task.Id}/comments/{commentId}", Answer = "task" }, local, cancellationToken);
    }

    // ---- Attachments (docs/ATTACHMENTS.md › MatDo server): the field attachments of a task, the bytes at attachments/{id} ----------------------------

    /// <summary>
    /// A MatDo without the feature <c>attachments</c> (older than its app API with attachments) takes none. Attachments need the connection: an upload is not
    /// queued (25 MB in queue.json would be no queue), the page says so.
    /// </summary>
    public string? AttachmentsUnavailableReason => _features is { } features && !features.Contains("attachments")
        ? T("Dieser MatDo-Server kann noch keine Anhänge – aktualisiere MatDo.", "This MatDo server cannot take attachments yet – update MatDo.")
        : null;

    public Task<IReadOnlyList<AttachedFile>> AttachmentsAsync(LibraryIndex index, string taskId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<AttachedFile>>(index.Find<TaskItem>(taskId) is { } task ? FilesOf(task) : []);

    public async Task<AttachedFile> AddAttachmentAsync(LibraryIndex index, TaskItem task, string name, Stream content, CancellationToken cancellationToken)
    {
        EnsureWritable();
        if (task.Id.StartsWith(LocalPrefix, StringComparison.Ordinal))
        {
            throw new BusinessException(T("Die Aufgabe ist noch nicht bei MatDo angekommen – Dateien hängst du an, sobald die Verbindung wieder da ist.",
                "The task has not reached MatDo yet – attach files once the connection is back."));
        }

        var before = (task.Attachments ?? []).Select(attachment => attachment.Id).ToHashSet(StringComparer.Ordinal);
        var saved = await TransferAsync(() => Transfer.UploadAttachmentAsync(task.Id, name, content, cancellationToken));
        Put(index, saved);
        index.Save();
        return FilesOf(saved).LastOrDefault(file => !before.Contains(file.Id))
            ?? throw new StorageException(StorageErrorKind.Unknown, T("MatDo hat den Anhang nicht zurückgemeldet.", "MatDo did not report the attachment back."));
    }

    public async Task RemoveAttachmentAsync(LibraryIndex index, AttachedFile attachment, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var answer = await TransferAsync(() => _client.SendForAnswerAsync(HttpMethod.Delete, $"attachments/{Uri.EscapeDataString(attachment.Id)}", null, cancellationToken));
        if (answer is { ValueKind: JsonValueKind.Object } element && element.Deserialize<TaskItem>(LibraryFiles.Options) is { } saved)
        {
            Put(index, saved);
            index.Save();
        }

        DropCached(attachment);
    }

    /// <summary>The file of an attachment on this computer: downloaded once into the cache of the list (<c>attachments/&lt;id&gt;/&lt;name&gt;</c>), then taken from there.</summary>
    public async Task<string> LocalFileOfAsync(AttachedFile attachment, CancellationToken cancellationToken)
    {
        var file = CacheFileOf(attachment);
        if (File.Exists(file) && new FileInfo(file).Length == attachment.Size)
        {
            return file;
        }

        await TransferAsync(async () =>
        {
            await Transfer.DownloadAttachmentAsync(attachment.Id, file, cancellationToken);
            return true;
        });
        return file;
    }

    /// <summary>The attachments of a task of the feed; only one's own can be removed.</summary>
    private List<AttachedFile> FilesOf(TaskItem task) =>
    [
        .. (task.Attachments ?? []).Select(attachment => new AttachedFile(task.Id, attachment.Id, attachment.Name, attachment.Size, attachment.CreatedAt,
            attachment.CreatedBy, attachment.CreatedById is null || _userId is null || attachment.CreatedById == _userId)),
    ];

    /// <summary>The client of the transfers: the same server and token with a timeout for 25 MB on a slow line.</summary>
    private MatDoClient Transfer => _transfer ??= MatDoClient.Create(_endpoint, TimeSpan.FromMinutes(10));

    /// <summary>A transfer needs the connection: an unreachable MatDo says so in a sentence (nothing is queued).</summary>
    private async Task<TResult> TransferAsync<TResult>(Func<Task<TResult>> call)
    {
        try
        {
            return await CallAsync(call);
        }
        catch (MatDoNotFoundException)
        {
            throw new BusinessException(T("Das gibt es in MatDo nicht mehr.", "This no longer exists in MatDo."));
        }
        catch (StorageException ex) when (ex.Kind == StorageErrorKind.Unreachable)
        {
            throw new BusinessException(F("Anhänge brauchen die Verbindung zu MatDo – {0}", "Attachments need the connection to MatDo – {0}", ex.Message));
        }
    }

    private string CacheFileOf(AttachedFile attachment)
    {
        var id = new string(attachment.Id.Where(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_').ToArray());
        return Path.Combine(AppPaths.LibraryDirectory(Library.Id), "attachments", id.Length == 0 ? "x" : id, LibraryLayout.SafeFileName(attachment.Name));
    }

    private void DropCached(AttachedFile attachment)
    {
        try
        {
            var folder = Path.GetDirectoryName(CacheFileOf(attachment))!;
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Attachment cache of {Library.Id}: {ex.GetType().Name}");
        }
    }

    public Task<ListSettings> SaveSettingsAsync(LibraryIndex index, ListSettings settings, CancellationToken cancellationToken)
        => throw new BusinessException(T("Die Schlüsselwörter einer MatDo-Liste stellst du in MatDo ein (Einstellungen › Schlüsselwörter).", "You set the keywords of a MatDo list in MatDo (Settings › Keywords)."));

    public async Task<TaskItem?> QuickAddAsync(LibraryIndex index, QuickAddRequest request, CancellationToken cancellationToken)
    {
        EnsureWritable();
        var clientId = Guid.NewGuid().ToString("D");
        var body = new JsonObject { ["text"] = request.Text, ["clientId"] = clientId };
        if (request.ProjectId is { } projectId)
        {
            body["projectId"] = projectId;
        }

        if (request.SectionId is { } sectionId)
        {
            body["sectionId"] = sectionId;
        }

        if (request.ParentId is { } parentId)
        {
            body["parentId"] = parentId;
        }

        if (request.DueDate is { } due)
        {
            body["dueDate"] = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (request.DueTime is { } time)
        {
            body["dueTime"] = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        // offline: the text as it is, MatDo reads it when it gets it
        var inbox = index.All<TaskProject>().FirstOrDefault(project => project.IsInbox);
        var temp = new TaskItem
        {
            Id = LocalPrefix + clientId,
            Content = request.Text.Trim(),
            ProjectId = request.ProjectId ?? inbox?.Id ?? "",
            SectionId = request.SectionId,
            ParentId = request.ParentId,
            DueDate = request.DueDate,
            DueTime = request.DueTime,
            Source = TaskSources.Offline,
            CreatedAt = AppClock.Now,
            UpdatedAt = AppClock.Now,
        };
        return await SendOrQueueAsync(index, new QueuedChange { Path = "tasks/quick", Body = body.ToJsonString(), Answer = "task", TempId = temp.Id }, temp, cancellationToken);
    }

    public async Task<QuickAddPreview?> ParseAsync(string text, CancellationToken cancellationToken)
    {
        if (!CanWrite)
        {
            return null;
        }

        try
        {
            var parsed = await _client.ParseAsync(text, cancellationToken);
            return new QuickAddPreview
            {
                Content = parsed.Content,
                DueDate = parsed.DueDate,
                DueTime = parsed.DueTime,
                DurationMinutes = parsed.DurationMinutes,
                Recurrence = parsed.Recurrence,
                RecurrenceText = parsed.RecurrenceText,
                Priority = parsed.Priority,
                ProjectName = parsed.ProjectName,
                SectionName = parsed.SectionName,
                Labels = parsed.Labels,
                DeadlineDate = parsed.DeadlineDate,
                Description = parsed.Description,
                Marks = [.. parsed.Marks.Select(mark => Enum.TryParse<TokenKind>(mark.Kind, ignoreCase: true, out var kind) ? new QuickAddMark(mark.Start, mark.Length, kind) : null).OfType<QuickAddMark>()],
            };
        }
        catch (Exception ex) when (ex is StorageException or BusinessException or MatDoNotFoundException)
        {
            return null; // the parser of this computer reads it meanwhile
        }
    }

    public async Task<IReadOnlyList<ProjectMember>> MembersAsync(string projectId, CancellationToken cancellationToken)
    {
        try
        {
            return await CallAsync(() => _client.MembersAsync(projectId, cancellationToken));
        }
        catch (Exception ex) when (ex is StorageException { Kind: StorageErrorKind.Unreachable } or MatDoNotFoundException)
        {
            return [];
        }
    }

    public IReadOnlyList<JournalEntry> HistoryOf(string id) => [];

    public void Dispose()
    {
        _stop.Cancel();
        _client.Dispose();
        _transfer?.Dispose();
        _gate.Dispose();
        _stop.Dispose();
    }

    // ---- The queue ---------------------------------------------------------------------------------------------------

    /// <summary>Sends a change; when MatDo cannot be reached it is queued and <paramref name="local"/> is shown meanwhile.</summary>
    private async Task<TaskItem> SendOrQueueAsync(LibraryIndex index, QueuedChange change, TaskItem? local, CancellationToken cancellationToken)
    {
        change = change with { At = AppClock.Now };
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // what waits already goes first: a change of a task made offline needs that task
            if (ReadQueue().Count == 0 || await FlushLockedAsync(index, cancellationToken) >= 0 && ReadQueue().Count == 0)
            {
                try
                {
                    var answer = await SendAsync(change, [], cancellationToken);
                    if (Record(change, answer) is TaskItem task)
                    {
                        Put(index, task);
                        index.Save();
                        return task;
                    }

                    return local ?? new TaskItem();
                }
                catch (StorageException ex) when (ex.Kind == StorageErrorKind.Unreachable)
                {
                    Log.Info($"MatDo list {Library.Id}: {change.Method} {change.Path} queued ({ex.Message})");
                }
            }

            var queue = ReadQueue();
            queue.Add(change);
            WriteQueue(queue);
            if (local is not null)
            {
                Put(index, local);
                index.Save();
            }

            return local ?? new TaskItem();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sends a change that needs MatDo now (projects, labels): offline it is refused with a sentence.</summary>
    private async Task<T> SendNowAsync<T>(LibraryIndex index, QueuedChange change, CancellationToken cancellationToken, bool allowEmpty = false)
    {
        try
        {
            var answer = await SendAsync(change, [], cancellationToken);
            if (Record(change, answer) is { } record)
            {
                Put(index, record);
                index.Save();
                return (T)record;
            }

            return allowEmpty ? default! : throw new StorageException(StorageErrorKind.Unknown, CoreLanguage.T("MatDo hat eine leere Antwort geschickt.", "MatDo sent an empty answer."));
        }
        catch (StorageException ex) when (ex.Kind == StorageErrorKind.Unreachable)
        {
            throw new BusinessException(F("Projekte und Labels einer MatDo-Liste ändern sich nur mit Verbindung: {0}", "Projects and labels of a MatDo list only change with a connection: {0}", ex.Message));
        }
    }

    /// <summary>Sends what waits; the number sent, or -1 when MatDo is still away.</summary>
    internal async Task<int> FlushAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await FlushLockedAsync(index, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<int> FlushLockedAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        var queue = ReadQueue();
        if (queue.Count == 0)
        {
            return 0;
        }

        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var sent = 0;
        while (queue.Count > 0)
        {
            var change = queue[0];
            try
            {
                var answer = await SendAsync(change, ids, cancellationToken);
                if (Record(change, answer) is { } record)
                {
                    if (change.TempId is { } temp)
                    {
                        ids[temp] = record.Id;
                        index.Remove(RecordKind.Task, temp);
                    }

                    Put(index, record);
                }

                sent++;
            }
            catch (StorageException ex) when (ex.Kind == StorageErrorKind.Unreachable)
            {
                WriteQueue(queue);
                index.Save();
                return sent == 0 ? -1 : sent;
            }
            catch (Exception ex) when (ex is BusinessException or MatDoNotFoundException)
            {
                // MatDo refused it (deleted elsewhere meanwhile, a rule): it is dropped; the change feed shows how it is
                Log.Warning($"MatDo list {Library.Id}: queued {change.Method} {change.Path} refused ({ex.Message}), dropped");
                if (change.TempId is { } temp)
                {
                    index.Remove(RecordKind.Task, temp);
                }
            }

            queue.RemoveAt(0);

            // the ids MatDo gave replace the ones of this computer in what still waits
            queue = [.. queue.Select(next => Rewrite(next, ids))];
            WriteQueue(queue);
        }

        index.Save();
        return sent;
    }

    private static QueuedChange Rewrite(QueuedChange change, Dictionary<string, string> ids)
    {
        foreach (var (temp, real) in ids)
        {
            change = change with { Path = change.Path.Replace(temp, real, StringComparison.Ordinal), Body = change.Body?.Replace(temp, real, StringComparison.Ordinal) };
        }

        return change;
    }

    private async Task<JsonElement?> SendAsync(QueuedChange change, Dictionary<string, string> ids, CancellationToken cancellationToken)
    {
        change = Rewrite(change, ids);
        var body = change.Body is null ? null : JsonNode.Parse(change.Body);
        var method = new HttpMethod(change.Method);
        if (change.Answer == "none")
        {
            await CallAsync(async () =>
            {
                await _client.SendAsync(method, change.Path, body, cancellationToken);
                return true;
            });
            return null;
        }

        return await CallAsync(() => _client.SendForAnswerAsync(method, change.Path, body, cancellationToken));
    }

    private static ITaskRecord? Record(QueuedChange change, JsonElement? answer)
    {
        if (answer is not { ValueKind: JsonValueKind.Object } element)
        {
            return null;
        }

        return change.Answer switch
        {
            "task" => element.Deserialize<TaskItem>(LibraryFiles.Options),
            "project" => element.Deserialize<TaskProject>(LibraryFiles.Options),
            "label" => element.Deserialize<TaskLabel>(LibraryFiles.Options),
            _ => null,
        };
    }

    private List<QueuedChange> ReadQueue() => LibraryFiles.ReadJson<List<QueuedChange>>(_queueFile) ?? [];

    private void WriteQueue(List<QueuedChange> queue)
    {
        if (queue.Count == 0)
        {
            if (File.Exists(_queueFile))
            {
                File.Delete(_queueFile);
            }

            return;
        }

        LibraryFiles.WriteJson(_queueFile, queue);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    /// <summary>A call to MatDo; a 401 signs the list out (it says so and is read only until it is signed in again).</summary>
    private async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (StorageException ex) when (ex.Kind == StorageErrorKind.Authentication)
        {
            _readOnlyReason = _endpoint.SignedOutMessage;
            SignedOut?.Invoke(this, EventArgs.Empty);
            throw;
        }
    }

    /// <summary>MatDo answered 401: the list is signed out.</summary>
    public event EventHandler? SignedOut;

    private void EnsureWritable()
    {
        if (_readOnlyReason is { } reason)
        {
            throw new BusinessException(reason);
        }
    }

    private async Task FollowEventsAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested && _readOnlyReason is null)
        {
            try
            {
                using var stream = MatDoClient.Create(_endpoint, Timeout.InfiniteTimeSpan);
                await foreach (var name in stream.EventsAsync(token))
                {
                    if (name == "changed")
                    {
                        RemoteChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (StorageException ex) when (ex.Kind == StorageErrorKind.Authentication)
            {
                _readOnlyReason = _endpoint.SignedOutMessage;
                SignedOut?.Invoke(this, EventArgs.Empty);
                return;
            }
            catch (Exception ex) when (ex is StorageException or IOException or HttpRequestException)
            {
                // the stream broke: the 30-second feed carries on, the stream is tried again
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static void Put(LibraryIndex index, ITaskRecord record)
    {
        var kind = LibraryIndex.KindOf(record).ToString().ToLowerInvariant();
        index.Put(record, $"{kind}/{record.Id}", record.Revision.ToString(CultureInfo.InvariantCulture));
    }

    private static JsonObject ToObject<T>(T value) => JsonSerializer.SerializeToNode(value, value!.GetType(), LibraryFiles.Options) as JsonObject ?? [];

    private static JsonObject Without(JsonObject body, IEnumerable<string> fields)
    {
        foreach (var field in fields)
        {
            body.Remove(field);
        }

        return body;
    }

    /// <summary>Only the fields this change touched (<c>null</c> clears one): MatDo keeps every other field as it is now.</summary>
    private static JsonObject ChangedBody<T>(T original, T changed)
        where T : class
    {
        var after = ToObject(changed);
        var body = new JsonObject();
        foreach (var field in TaskRules.ChangedFields(original, changed).Where(field => !ServerOnlyFields.Contains(field)))
        {
            body[field] = after[field]?.DeepClone();
        }

        return body;
    }
}
