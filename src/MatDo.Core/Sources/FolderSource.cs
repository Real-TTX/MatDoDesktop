using System.Globalization;
using System.Text.Json;
using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Platform;

namespace MatDo.Core.Sources;

/// <summary>
/// A list in a folder: of this computer, of a drive, of a NAS share (connected by MatDo with its own sign-in), or the local copy of the MatCloud list.
/// Every record is a JSON file named after what it is (<see cref="LibraryLayout"/>), written atomically; every change goes into the journal of THIS computer.
/// Several computers open the same share at once – nobody locks anything: a save that started from an older revision of the file merges per field with it
/// (docs/CONCEPT.md › Conflicts). A file moves when the name, the project or the completion of its record changes.
/// </summary>
internal sealed class FolderSource(Library library, Guid deviceId, string deviceName, string? password) : ITaskSource
{
    /// <summary>The id of the inbox of a folder or cloud list: the same on every computer, so two computers that make it at once make the same record.</summary>
    public const string InboxId = "inbox";

    private const string JournalOffsetsKey = "journal-offsets";
    private const string TrashStampFormat = "yyyy-MM-dd HHmmss";
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private string? _root;
    private string? _readOnlyReason;

    public Library Library { get; } = library;

    public string? Root => _root;

    public bool CanWrite => _root is not null && _readOnlyReason is null;

    public bool IsServer => false;

    public bool PlansDays => true;

    public string? PersonId => null;

    public string? ReadOnlyReason => _root is null ? T("Die Liste ist nicht erreichbar.", "The list cannot be reached.") : _readOnlyReason;

    private string RootOrThrow => _root ?? throw new StorageException(StorageErrorKind.Unreachable, T("Die Liste ist nicht erreichbar.", "The list cannot be reached."));

    public async Task OpenAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        string root;
        if (Library.Kind == LibraryKind.NetworkShare)
        {
            var address = NetworkShares.Parse(Library.ShareAddress)
                ?? throw new StorageException(StorageErrorKind.Unreachable, F("„{0}“ ist keine Adresse einer Freigabe.", "“{0}” is not the address of a share.", Library.ShareAddress));
            root = await NetworkShares.ConnectAsync(address, Library.UserName, password, Library.Id, cancellationToken);
        }
        else
        {
            root = Library.FolderPath;
            if (Library.Kind == LibraryKind.Cloud)
            {
                // the local copy of the cloud list is made when it is not there yet (a new device of the account)
                Directory.CreateDirectory(root);
            }
        }

        if (!Directory.Exists(root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("Der Ordner „{0}“ ist nicht erreichbar.", "The folder “{0}” cannot be reached.", root));
        }

        _root = root;

        // a list of a newer MatDo (a newer format) is only read: this one does not know what the newer one writes
        if (LibraryFiles.ReadManifest(root) is { FormatVersion: > LibraryLayout.FormatVersion } newer)
        {
            _readOnlyReason = F("Diese Liste stammt von einer neueren MatDo-Version (Format {0}) und wird nur gelesen. Aktualisiere MatDo.", "This list comes from a newer MatDo version (format {0}) and is read only. Update MatDo.", newer.FormatVersion);
            Log.Warning($"List {Library.Id}: format {newer.FormatVersion} of a newer MatDo, read only");
            return;
        }

        try
        {
            if (LibraryFiles.ReadManifest(root) is null)
            {
                LibraryFiles.WriteManifest(root, new LibraryManifest
                {
                    Id = Library.Id,
                    Name = Library.Name,
                    Created = AppClock.Now,
                    CreatedBy = $"{AppInfo.ProductName} {AppInfo.Version}",
                });
            }

            Directory.CreateDirectory(LibraryLayout.JournalDirectory(root));
            _readOnlyReason = null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _readOnlyReason = T("In diesen Ordner darf MatDo nicht schreiben – die Liste wird nur gelesen.", "MatDo may not write to this folder – the list is read only.");
            Log.Warning($"List {Library.Id}: read only ({ex.GetType().Name})");
        }
    }

    // ---- Read ------------------------------------------------------------------------------------------------------

    public Task<ScanResult> ScanAsync(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => Alone(() => Scan(index, progress, cancellationToken)), cancellationToken);

    private ScanResult Scan(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        if (!Directory.Exists(root))
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("Der Ordner „{0}“ ist nicht erreichbar.", "The folder “{0}” cannot be reached.", root));
        }

        var known = index.Stamps();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Path, RecordKind Kind, FileInfo File)>();
        foreach (var (folder, kind) in LibraryLayout.RecordFolders)
        {
            var directory = new DirectoryInfo(LibraryLayout.ToLocal(root, folder));
            if (!directory.Exists)
            {
                continue;
            }

            foreach (var file in directory.EnumerateFiles("*" + LibraryLayout.RecordExtension, SearchOption.AllDirectories))
            {
                if (file.Name.StartsWith('.') || file.Name.Contains(".tmp-", StringComparison.Ordinal))
                {
                    continue;
                }

                files.Add((LibraryLayout.ToLibrary(root, file.FullName), kind, file));
            }
        }

        int added = 0, changed = 0, removed = 0, failed = 0, done = 0;
        foreach (var (path, kind, file) in files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            seen.Add(path);
            var stamp = StampOf(file);
            if (known.TryGetValue(path, out var knownStamp) && knownStamp == stamp)
            {
                continue;
            }

            if (ReadRecord(file.FullName, kind) is not { } record || record.Id.Length == 0)
            {
                failed++;
                continue;
            }

            // a copy of a file under another name (the id twice): the first path keeps it
            if (index.Entry(record) is { } other && !other.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && seen.Contains(other.Path))
            {
                Log.Warning($"List {Library.Id}: {path} has the id of {other.Path}, left out");
                failed++;
                continue;
            }

            if (known.ContainsKey(path))
            {
                changed++;
            }
            else
            {
                added++;
            }

            index.Put(record, path, stamp);
            if (++done % 50 == 0)
            {
                progress?.Report(new WorkProgress(done, files.Count, path));
            }
        }

        foreach (var path in known.Keys.Where(path => !seen.Contains(path)).ToList())
        {
            index.RemovePath(path);
            removed++;
        }

        var settingsFile = new FileInfo(LibraryLayout.SettingsFile(root));
        var settingsStamp = settingsFile.Exists ? StampOf(settingsFile) : "";
        if (settingsStamp != index.SettingsStamp)
        {
            index.PutSettings(settingsFile.Exists ? LibraryFiles.ReadJson<ListSettings>(settingsFile.FullName) ?? ListSettings.Default : ListSettings.Default, settingsStamp);
            changed++;
        }

        // what the journals say until now is read with this scan
        var (_, offsets) = LibraryJournal.ReadNew(root, deviceId, ReadOffsets(index));
        index.SetState(JournalOffsetsKey, JsonSerializer.Serialize(offsets));
        index.SetState("last-scan", AppClock.Now.ToString("O", CultureInfo.InvariantCulture));

        // a new list (or one whose inbox went) gets its inbox – with the same id on every computer, so two of them make the same record
        if (CanWrite && index.All<TaskProject>().Any(project => project.IsInbox && project.Id != InboxId))
        {
            changed += AdoptStrayInboxes(index);
        }

        if (CanWrite && index.Find<TaskProject>(InboxId) is null)
        {
            // (in the cloud list it is stamped as old as can be: the inbox of another device, with its sections, always wins over it)
            Save(index, new TaskProject { Id = InboxId, Name = "Eingang", IsInbox = true, Color = "#246fe0" }, null, "Eingang angelegt", JournalChange.Saved,
                Library.Kind == LibraryKind.Cloud ? DateTimeOffset.UnixEpoch : null);
            added++;
        }

        index.Save();
        return new ScanResult(added, changed, removed, failed, index.Count);
    }

    /// <summary>
    /// Another project with <c>isInbox</c> (written by hand or by an older client): the list keeps <see cref="InboxId"/>, that project's tasks move into it and
    /// the project goes into the trash (docs/FORMAT.md › Project).
    /// </summary>
    private int AdoptStrayInboxes(LibraryIndex index)
    {
        var changed = 0;
        if (index.Find<TaskProject>(InboxId) is null)
        {
            Save(index, new TaskProject { Id = InboxId, Name = "Eingang", IsInbox = true, Color = "#246fe0" }, null, "Eingang angelegt", JournalChange.Saved,
                Library.Kind == LibraryKind.Cloud ? DateTimeOffset.UnixEpoch : null);
        }

        foreach (var stray in index.All<TaskProject>().Where(project => project.IsInbox && project.Id != InboxId).ToList())
        {
            foreach (var task in index.All<TaskItem>().Where(task => task.ProjectId == stray.Id).ToList())
            {
                Save(index, task with { ProjectId = InboxId, SectionId = null }, task, "In den Eingang übernommen", JournalChange.Saved);
                changed++;
            }

            if (index.Entry(stray) is { } entry)
            {
                var batch = Path.Combine(LibraryLayout.TrashDirectory(RootOrThrow), AppClock.Now.ToString(TrashStampFormat, CultureInfo.InvariantCulture));
                var source = LibraryLayout.ToLocal(RootOrThrow, entry.Path);
                if (File.Exists(source))
                {
                    var target = LibraryLayout.ToLocal(batch, entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(source, target, overwrite: true);
                }

                Journal(new JournalEntry { Change = JournalChange.Deleted, Path = entry.Path, Id = stray.Id, Summary = "Zweiter Eingang: seine Aufgaben liegen jetzt im Eingang" });
                index.Remove(stray);
                changed++;
            }
        }

        RemoveEmptyTaskFolders(RootOrThrow);
        return changed;
    }

    public async Task<bool> PollAsync(LibraryIndex index, CancellationToken cancellationToken)
    {
        var root = RootOrThrow;
        var (entries, _) = await Task.Run(() => LibraryJournal.ReadNew(root, deviceId, ReadOffsets(index)), cancellationToken);
        if (entries.Count == 0)
        {
            return false;
        }

        var result = await ScanAsync(index, null, cancellationToken);

        // an attachment another computer added or removed changes no record, but the page of its task shows it
        return result.HasChanges || entries.Any(entry => LibraryLayout.IsAttachmentPath(entry.Path));
    }

    private static IReadOnlyDictionary<string, long> ReadOffsets(LibraryIndex index)
    {
        try
        {
            return index.GetState(JournalOffsetsKey) is { } json ? JsonSerializer.Deserialize<Dictionary<string, long>>(json) ?? [] : [];
        }
        catch (JsonException)
        {
            return new Dictionary<string, long>();
        }
    }

    // ---- Write -----------------------------------------------------------------------------------------------------

    public Task<T> SaveAsync<T>(LibraryIndex index, T record, T? original, string summary, CancellationToken cancellationToken)
        where T : class, ITaskRecord
        => GatedAsync(() => SaveWithFamily(index, record, original, summary, JournalChange.Saved), cancellationToken);

    /// <summary>A task that moved to another project takes its sub-tasks along; a renamed project moves the files of its tasks.</summary>
    private T SaveWithFamily<T>(LibraryIndex index, T record, T? original, string summary, JournalChange change)
        where T : class, ITaskRecord
    {
        var saved = Save(index, record, original, summary, change);
        if (saved is TaskItem task && original is TaskItem before && (before.ProjectId != task.ProjectId))
        {
            foreach (var child in TaskRules.DescendantsOf(task.Id, index.All<TaskItem>()).Where(child => child.ProjectId != task.ProjectId))
            {
                Save(index, child with { ProjectId = task.ProjectId, SectionId = null }, child, "Mit der übergeordneten Aufgabe verschoben", JournalChange.Saved);
            }
        }

        if (saved is TaskProject project)
        {
            MoveTasksOf(index, project);
        }

        return saved;
    }

    /// <summary>
    /// Writes a record. When the file has another revision or time than <paramref name="original"/>, this save is merged per field with it; the record gets the
    /// next revision of the file. The file moves when its name or folder changes. The caller holds the gate.
    /// </summary>
    private T Save<T>(LibraryIndex index, T record, T? original, string summary, JournalChange change, DateTimeOffset? at = null)
        where T : class, ITaskRecord
    {
        var root = RootOrThrow;
        EnsureWritable();
        var existing = EntryOf(index, record);
        long revision;
        if (existing is not null)
        {
            // the file as it is now, not as the index read it: another computer may have changed it a moment ago
            var current = ReadRecord(LibraryLayout.ToLocal(root, existing.Path), LibraryIndex.KindOf(record)) as T ?? (T)existing.Record;
            if (current.FormatVersion > LibraryLayout.FormatVersion)
            {
                throw new BusinessException(CoreLanguage.T("Das wurde mit einer neueren MatDo-Version gespeichert und lässt sich hier nur lesen. Aktualisiere MatDo.", "This was saved with a newer MatDo version and can only be read here. Update MatDo."));
            }

            // (the MatCloud list: a version of another device can have the same revision as the one this save started from)
            if (original is not null && (current.Revision != original.Revision || current.UpdatedAt != original.UpdatedAt))
            {
                Log.Info($"List {Library.Id}: {record.Id} changed on {current.UpdatedBy} meanwhile (revision {current.Revision}, not {original.Revision}): merged per field");
                record = TaskRules.Merge(original, record, current);
            }

            revision = current.Revision + 1;
        }
        else if (original is not null && original.Revision > 0)
        {
            throw new BusinessException(CoreLanguage.T("Das gibt es in der Liste nicht mehr – ein anderer Computer hat es gelöscht.", "This no longer exists in the list – another computer deleted it."));
        }
        else
        {
            revision = Math.Max(1, record.Revision + 1);
        }

        var saved = Stamped(record, revision, at ?? AppClock.Now);
        var path = FreePath(index, saved);
        var local = LibraryLayout.ToLocal(root, path);
        LibraryFiles.WriteJson(local, (object)saved);
        if (existing is not null && !existing.Path.Equals(path, StringComparison.Ordinal))
        {
            if (!existing.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                DeleteFile(LibraryLayout.ToLocal(root, existing.Path));
            }

            Journal(new JournalEntry { Change = JournalChange.Moved, Path = path, From = existing.Path, Id = saved.Id });
        }

        Journal(new JournalEntry { Change = change, Path = path, Id = saved.Id, Summary = summary });
        index.Put(saved, path, StampOf(new FileInfo(local)));
        index.Save();
        return saved;
    }

    /// <summary>The files of the open tasks of a project follow its name (<c>Aufgaben/&lt;Projekt&gt;/</c>).</summary>
    private void MoveTasksOf(LibraryIndex index, TaskProject project)
    {
        var root = RootOrThrow;
        foreach (var task in index.All<TaskItem>().Where(task => task.ProjectId == project.Id && !task.IsCompleted))
        {
            if (index.Entry(task) is not { } entry)
            {
                continue;
            }

            var path = FreePath(index, task);
            if (path.Equals(entry.Path, StringComparison.Ordinal))
            {
                continue;
            }

            var from = LibraryLayout.ToLocal(root, entry.Path);
            var to = LibraryLayout.ToLocal(root, path);
            if (!File.Exists(from))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to, overwrite: false);
            Journal(new JournalEntry { Change = JournalChange.Moved, Path = path, From = entry.Path, Id = task.Id, Summary = $"Projekt heißt jetzt „{project.Name}“" });
            index.Put(task, path, StampOf(new FileInfo(to)));
        }

        RemoveEmptyTaskFolders(root);
        index.Save();
    }

    public Task DeleteAsync(LibraryIndex index, ITaskRecord record, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        var root = RootOrThrow;
        EnsureWritable();
        var entry = EntryOf(index, record) ?? throw new BusinessException(T("Das gibt es in der Liste nicht mehr.", "This no longer exists in the list."));
        var batch = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString(TrashStampFormat, CultureInfo.InvariantCulture));
        var records = record switch
        {
            TaskItem task => [entry.Record, .. TaskRules.DescendantsOf(task.Id, index.All<TaskItem>())],
            TaskProject project => [entry.Record, .. index.All<TaskItem>().Where(task => task.ProjectId == project.Id)],
            _ => new List<ITaskRecord> { entry.Record },
        };

        foreach (var item in records)
        {
            if (EntryOf(index, item) is not { } itemEntry)
            {
                continue;
            }

            var source = LibraryLayout.ToLocal(root, itemEntry.Path);
            if (File.Exists(source))
            {
                var target = LibraryLayout.ToLocal(batch, itemEntry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(source, target, overwrite: true);
            }

            if (item is TaskItem && LibraryLayout.IsSafeFolderId(item.Id))
            {
                // the attachments go with their task, into the same folder of the trash
                var attachments = LibraryLayout.ToLocal(root, LibraryLayout.AttachmentFolderOf(item.Id));
                if (Directory.Exists(attachments))
                {
                    var target = LibraryLayout.ToLocal(batch, LibraryLayout.AttachmentFolderOf(item.Id));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (Directory.Exists(target))
                    {
                        Directory.Delete(target, recursive: true);
                    }

                    Directory.Move(attachments, target);
                }
            }

            Journal(new JournalEntry { Change = JournalChange.Deleted, Path = itemEntry.Path, Id = item.Id, Summary = "In den Papierkorb gelegt" });
            index.Remove(item);
        }

        RemoveEmptyTaskFolders(root);
        index.Save();
        return true;
    }, cancellationToken);

    public Task<TaskItem> CompleteAsync(LibraryIndex index, TaskItem task, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        var changed = TaskRules.Complete(task, index.All<TaskItem>(), AppClock.Today, AppClock.Now, deviceName);
        if (changed.Count == 0)
        {
            return task;
        }

        var saved = changed[0];
        var main = saved.IsCompleted ? "Erledigt" : $"Erledigt, nächster Termin {saved.DueDate:dd.MM.yyyy}";
        saved = Save(index, saved, task, main, JournalChange.Completed);
        foreach (var child in changed.Skip(1))
        {
            var before = index.Find<TaskItem>(child.Id) ?? child;
            Save(index, child, before, child.IsCompleted ? "Mit der übergeordneten Aufgabe erledigt" : "Wieder offen (die Aufgabe wiederholt sich)", child.IsCompleted ? JournalChange.Completed : JournalChange.Reopened);
        }

        return saved;
    }, cancellationToken);

    /// <summary>Why the newest check-off of a repeating task cannot be taken back: the task stands on another date than the check-off moved it to (MatDo's <c>cannot_reopen</c>).</summary>
    public static string MovedSince => T("Das lässt sich nicht mehr zurücknehmen – die Aufgabe wurde seitdem verschoben.", "This can no longer be undone – the task has been moved since.");

    public Task<TaskItem> ReopenAsync(LibraryIndex index, TaskItem task, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        // nothing to take back: a repeating task moved since its newest check-off – or an open task without a check-off to undo
        var reopened = TaskRules.Reopen(task)
            ?? throw new BusinessException(task.Completions.FirstOrDefault()?.NextDue is not null ? MovedSince : T("Diese Aufgabe ist nicht erledigt.", "This task is not completed."));
        return Save(index, reopened, task, "Wieder geöffnet", JournalChange.Reopened);
    }, cancellationToken);

    public Task ReorderAsync(LibraryIndex index, IReadOnlyList<string> taskIds, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        for (var position = 0; position < taskIds.Count; position++)
        {
            if (index.Find<TaskItem>(taskIds[position]) is { } task && task.SortOrder != position)
            {
                Save(index, task with { SortOrder = position }, task, "Reihenfolge geändert", JournalChange.Saved);
            }
        }

        return true;
    }, cancellationToken);

    public Task<TaskItem> AddCommentAsync(LibraryIndex index, TaskItem task, string text, string author, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        var comment = new TaskComment { Id = Guid.NewGuid().ToString("D"), Author = author, Text = text, CreatedAt = AppClock.Now };
        return Save(index, task with { Comments = [.. task.Comments, comment] }, task, "Kommentar hinzugefügt", JournalChange.Saved);
    }, cancellationToken);

    public Task<TaskItem> DeleteCommentAsync(LibraryIndex index, TaskItem task, string commentId, CancellationToken cancellationToken) => GatedAsync(() =>
        Save(index, task with { Comments = [.. task.Comments.Where(comment => comment.Id != commentId)] }, task, "Kommentar gelöscht", JournalChange.Saved),
        cancellationToken);

    // ---- Attachments (docs/ATTACHMENTS.md: the files of Anhänge/<task id>/ are the attachments) ------------------------

    public string? AttachmentsUnavailableReason => Library.Kind == LibraryKind.Cloud
        ? T("Die MatCloud-Liste trägt noch keine Anhänge – sie kämen nicht auf deine anderen Geräte. Dateien hängst du in einer Ordner- oder NAS-Liste an.",
            "The MatCloud list does not carry attachments yet – they would not reach your other devices. Attach files in a folder or NAS list.")
        : null;

    public Task<IReadOnlyList<AttachedFile>> AttachmentsAsync(LibraryIndex index, string taskId, CancellationToken cancellationToken)
    {
        if (_root is not { } root || !LibraryLayout.IsSafeFolderId(taskId))
        {
            return Task.FromResult<IReadOnlyList<AttachedFile>>([]);
        }

        return Task.Run<IReadOnlyList<AttachedFile>>(() =>
        {
            var directory = new DirectoryInfo(LibraryLayout.ToLocal(root, LibraryLayout.AttachmentFolderOf(taskId)));
            if (!directory.Exists)
            {
                return [];
            }

            return [.. directory.EnumerateFiles()
                .Where(file => LibraryLayout.IsAttachmentName(file.Name))
                .Select(file => new AttachedFile(taskId, file.Name, file.Name, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero).ToLocalTime()))
                .OrderBy(attachment => attachment.AddedAt).ThenBy(attachment => attachment.Name, StringComparer.CurrentCultureIgnoreCase)];
        }, cancellationToken);
    }

    public Task<AttachedFile> AddAttachmentAsync(LibraryIndex index, TaskItem task, string name, Stream content, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        var root = RootOrThrow;
        EnsureWritable();
        EnsureAttachments(task.Id);
        var folder = LibraryLayout.ToLocal(root, LibraryLayout.AttachmentFolderOf(task.Id));
        Directory.CreateDirectory(folder);
        var safe = LibraryLayout.SafeFileName(name);

        // the bytes under a hidden name first: another computer never lists half a file
        var temporary = Path.Combine(folder, $".tmp-{Guid.NewGuid():N}");
        try
        {
            long size;
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                content.CopyTo(file);
                size = file.Length;
            }

            File.SetLastWriteTimeUtc(temporary, AppClock.Now.UtcDateTime);
            for (var attempt = 0; ; attempt++)
            {
                var target = FreeFileName(folder, safe);
                try
                {
                    File.Move(temporary, target);
                    var attached = Path.GetFileName(target);
                    Journal(new JournalEntry { Change = JournalChange.Saved, Path = LibraryLayout.Join(LibraryLayout.AttachmentFolderOf(task.Id), attached), Id = task.Id, Summary = "Anhang hinzugefügt" });
                    return new AttachedFile(task.Id, attached, attached, size, AppClock.Now);
                }
                catch (IOException) when (attempt < 5 && File.Exists(target))
                {
                    // another computer took the name a moment ago: the next number
                }
            }
        }
        finally
        {
            if (File.Exists(temporary))
            {
                DeleteFile(temporary);
            }
        }
    }, cancellationToken);

    public Task RemoveAttachmentAsync(LibraryIndex index, AttachedFile attachment, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        var root = RootOrThrow;
        EnsureWritable();
        EnsureAttachments(attachment.TaskId);
        var path = AttachmentPathOf(attachment);
        var source = LibraryLayout.ToLocal(root, path);
        if (!File.Exists(source))
        {
            throw new BusinessException(T("Diesen Anhang gibt es nicht mehr.", "This attachment no longer exists."));
        }

        var batch = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString(TrashStampFormat, CultureInfo.InvariantCulture));
        var target = LibraryLayout.ToLocal(batch, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(source, target, overwrite: true);
        var folder = Path.GetDirectoryName(source)!;
        if (!Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }

        Journal(new JournalEntry { Change = JournalChange.Deleted, Path = path, Id = attachment.TaskId, Summary = "Anhang entfernt" });
        return true;
    }, cancellationToken);

    public Task<string> LocalFileOfAsync(AttachedFile attachment, CancellationToken cancellationToken)
    {
        var file = LibraryLayout.ToLocal(RootOrThrow, AttachmentPathOf(attachment));
        return File.Exists(file) ? Task.FromResult(file) : throw new BusinessException(T("Diesen Anhang gibt es nicht mehr.", "This attachment no longer exists."));
    }

    private void EnsureAttachments(string taskId)
    {
        if (AttachmentsUnavailableReason is { } reason)
        {
            throw new BusinessException(reason);
        }

        if (!LibraryLayout.IsSafeFolderId(taskId))
        {
            throw new BusinessException(T("Diese Aufgabe nimmt keine Anhänge (ihre Kennung taugt nicht als Ordnername).", "This task takes no attachments (its id cannot name a folder)."));
        }
    }

    private static string AttachmentPathOf(AttachedFile attachment) =>
        LibraryLayout.IsSafeFolderId(attachment.TaskId) && LibraryLayout.IsAttachmentName(attachment.Id)
            ? LibraryLayout.Join(LibraryLayout.AttachmentFolderOf(attachment.TaskId), attachment.Id)
            : throw new BusinessException(T("Diesen Anhang gibt es nicht mehr.", "This attachment no longer exists."));

    /// <summary>The name in the folder, or the first free one with a number: <c>Foto (2).jpg</c>.</summary>
    private static string FreeFileName(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var number = 2; File.Exists(target) || Directory.Exists(target); number++)
        {
            target = Path.Combine(folder, $"{stem} ({number}){extension}");
        }

        return target;
    }

    public Task<ListSettings> SaveSettingsAsync(LibraryIndex index, ListSettings settings, CancellationToken cancellationToken) => GatedAsync(() =>
    {
        EnsureWritable();
        var file = LibraryLayout.SettingsFile(RootOrThrow);
        var current = LibraryFiles.ReadJson<ListSettings>(file);
        var saved = settings with { Id = ListSettings.SettingsId, Revision = (current?.Revision ?? 0) + 1, UpdatedAt = AppClock.Now, UpdatedBy = deviceName };
        LibraryFiles.WriteJson(file, saved);
        Journal(new JournalEntry { Change = JournalChange.Saved, Path = LibraryLayout.SettingsFileName, Id = ListSettings.SettingsId, Summary = "Schlüsselwörter geändert" });
        index.PutSettings(saved, StampOf(new FileInfo(file)));
        index.Save();
        return saved;
    }, cancellationToken);

    public Task<TaskItem?> QuickAddAsync(LibraryIndex index, QuickAddRequest request, CancellationToken cancellationToken) => Task.FromResult<TaskItem?>(null);

    public Task<QuickAddPreview?> ParseAsync(string text, CancellationToken cancellationToken) => Task.FromResult<QuickAddPreview?>(null);

    public Task<IReadOnlyList<ProjectMember>> MembersAsync(string projectId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProjectMember>>([]);

    public event EventHandler? RemoteChanged
    {
        add { }
        remove { }
    }

    public event EventHandler? SignedOut
    {
        add { }
        remove { }
    }

    public IReadOnlyList<JournalEntry> HistoryOf(string id) => _root is null ? [] : LibraryJournal.HistoryOf(_root, id);

    public void Dispose() => _writeGate.Dispose();

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private async Task<T> GatedAsync<T>(Func<T> write, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Alone(write), cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>In the folder of the MatCloud list the sync reads and writes, too: never both at once.</summary>
    private T Alone<T>(Func<T> action)
    {
        if (Library.Kind != LibraryKind.Cloud)
        {
            return action();
        }

        lock (CloudRecordMirror.Writing)
        {
            return action();
        }
    }

    /// <summary>
    /// The entry of a record that is about to be written. The index reads the folder only a moment after another device changed something there: when the file
    /// is not where the index says (renamed, checked off, deleted), it reads first, so this change meets the version that is there now. Null: not in the list
    /// (any more).
    /// </summary>
    private IndexEntry? EntryOf(LibraryIndex index, ITaskRecord record)
    {
        if (index.Entry(record) is { } entry && !IsFileOf(entry))
        {
            Log.Info($"List {Library.Id}: {entry.Path} is not the file of {record.Id} any more, reading the folder first");
            Scan(index, null, CancellationToken.None);
        }

        return index.Entry(record);
    }

    /// <summary>The file of an entry is there and has its record in it – also when it is broken or in use: then it is another version of it at most.</summary>
    private bool IsFileOf(IndexEntry entry)
    {
        var file = new FileInfo(LibraryLayout.ToLocal(RootOrThrow, entry.Path));
        return file.Exists
            && (StampOf(file) == entry.Stamp || ReadRecord(file.FullName, LibraryIndex.KindOf(entry.Record)) is not { } record || record.Id == entry.Record.Id);
    }

    private void EnsureWritable()
    {
        if (_readOnlyReason is { } reason)
        {
            throw new BusinessException(reason);
        }
    }

    /// <summary>The path for a record: its name, or – when another record has that name – its name with the start of its id.</summary>
    private string FreePath(LibraryIndex index, ITaskRecord record)
    {
        string? ProjectName(string id) => index.Find<TaskProject>(id)?.Name;
        var path = LibraryLayout.PathOf(record, ProjectName);
        var holder = index.EntryAt(path);
        var takenOnDisk = holder is null && File.Exists(LibraryLayout.ToLocal(RootOrThrow, path)) && index.Entry(record)?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) != true;
        return (holder is not null && holder.Record.Id != record.Id) || takenOnDisk ? LibraryLayout.UniquePathOf(record, ProjectName) : path;
    }

    private T Stamped<T>(T record, long revision, DateTimeOffset at)
        where T : class, ITaskRecord => record switch
        {
            TaskProject project => (T)(object)(project with { Revision = revision, UpdatedAt = at, UpdatedBy = deviceName }),
            TaskLabel label => (T)(object)(label with { Revision = revision, UpdatedAt = at, UpdatedBy = deviceName }),
            TaskItem task => (T)(object)(task with
            {
                Revision = revision,
                UpdatedAt = at,
                UpdatedBy = deviceName,
                CreatedAt = task.CreatedAt == default ? at : task.CreatedAt,
            }),
            _ => throw new ArgumentException($"unknown record {record.GetType().Name}", nameof(record)),
        };

    internal static ITaskRecord? ReadRecord(string file, RecordKind kind)
    {
        try
        {
            return File.Exists(file) ? LibraryFiles.FromJson(File.ReadAllText(file), LibraryIndex.TypeOf(kind)) as ITaskRecord : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string StampOf(FileInfo file) => $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";

    private static void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>A project folder of <c>Aufgaben/</c> that has no task left goes (a renamed or emptied project leaves no empty folder behind).</summary>
    private static void RemoveEmptyTaskFolders(string root)
    {
        var tasks = new DirectoryInfo(LibraryLayout.ToLocal(root, LibraryLayout.TasksFolder));
        if (!tasks.Exists)
        {
            return;
        }

        foreach (var folder in tasks.EnumerateDirectories())
        {
            try
            {
                if (!folder.EnumerateFileSystemInfos().Any())
                {
                    folder.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // someone writes there right now: it stays
            }
        }
    }

    private void Journal(JournalEntry entry) => LibraryJournal.Append(RootOrThrow, deviceId, [entry with { Time = AppClock.Now, Device = deviceName }]);
}
