using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatCloud.Contract;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Core.Business;

/// <summary>
/// The ThixCloud list (<see cref="LibraryKind.Cloud"/>) in MatCloud's general sync, record by record (docs/FORMAT.md › ThixCloud): collections
/// <c>projects</c>, <c>labels</c>, <c>tasks</c> (key = the record's id, data = its JSON) and <c>settings</c> (key <c>settings</c>). On this computer the list
/// is a full folder list in the format – one works in it as in any folder list (also offline); every round of the sync sends the records whose files
/// changed and writes what came from the other devices. The cloud's rule is last writer wins per item; a push that lost gets the item that won and is
/// merged per field against the version both sides had (the base) and pushed again. What this computer sent or took (and that base) is kept in
/// <c>mirror.json</c> beside the index, never in the list. A folder without <c>.thixdo/library.json</c> sends nothing (above all no deletions).
/// </summary>
public static class CloudRecordMirror
{
    public const string Projects = "projects";
    public const string Labels = "labels";
    public const string Tasks = "tasks";
    public const string Settings = "settings";

    /// <summary>The collections of the records, in the order the pull applies them (a task needs its project for its folder).</summary>
    public static IReadOnlyList<string> Collections { get; } = [Settings, Projects, Labels, Tasks];

    private static readonly Lock Gate = new();

    private static readonly JsonSerializerOptions Compact = new(LibraryFiles.Options) { WriteIndented = false };

    /// <summary>Records came from the cloud into the open list (the index reads them).</summary>
    public static event EventHandler? RecordsArrived;

    /// <summary>The ThixCloud list of this computer while it is mirrored (null without one, and once it is a MatDo list on the MatCloud: then nothing is mirrored).</summary>
    internal static Library? CloudList() => AppStore.LoadLibraries().FirstOrDefault(library => library.Kind == LibraryKind.Cloud && !library.IsOnMatCloud);

    /// <summary>A record of the cloud list that this computer changed, made or deleted and had not pushed yet.</summary>
    /// <param name="Collection"><c>projects</c>, <c>labels</c>, <c>tasks</c> or <c>settings</c>.</param>
    /// <param name="Id">Its id in the folder = its key in the general sync.</param>
    /// <param name="Local">The record as the folder has it (compact JSON); null when it was deleted here.</param>
    /// <param name="Base">The version the cloud had when this computer last sent or took it (the base); null when it never went up.</param>
    internal sealed record UnsentRecord(string Collection, string Id, string? Local, string? Base);

    /// <summary>
    /// What this computer changed, made or deleted in the folder of the cloud list and did not push yet, compared with the bases in <c>mirror.json</c>
    /// (the move of the list into MatDo replays it). Changes nothing; a folder without <c>.thixdo/library.json</c> has nothing to send.
    /// </summary>
    internal static List<UnsentRecord> Unsent(Library list)
    {
        var unsent = new List<UnsentRecord>();
        if (list.FolderPath.Length == 0 || !File.Exists(LibraryLayout.ManifestFile(list.FolderPath)))
        {
            return unsent;
        }

        var state = Load(list.Id);
        var byPath = state.Records.Where(pair => !pair.Value.IsDeleted && pair.Value.Path.Length > 0)
            .GroupBy(pair => pair.Value.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, kind, file) in Files(list.FolderPath))
        {
            if (byPath.TryGetValue(path, out var knownKey))
            {
                // a file that cannot be read now is never taken for a deletion
                seen.Add(knownKey);
                if (state.Records[knownKey] is { } same && same.Stamp.Length > 0 && same.Stamp == FolderSource.StampOf(file))
                {
                    continue;
                }
            }

            if (ReadLocal(file.FullName, kind) is not { } local)
            {
                continue;
            }

            var key = KeyOf(local.Collection, local.Id);
            if (unsent.Any(record => KeyOf(record.Collection, record.Id) == key))
            {
                continue; // two files of one id: the first one counts
            }

            seen.Add(key);

            state.Records.TryGetValue(key, out var known);
            if (known is { IsDeleted: false } && known.Hash == local.Hash)
            {
                continue;
            }

            unsent.Add(new UnsentRecord(local.Collection, local.Id, local.Json, known is { IsDeleted: false } ? known.Data : null));
        }

        foreach (var (key, known) in state.Records.Where(pair => !pair.Value.IsDeleted && !seen.Contains(pair.Key)))
        {
            var (collection, id) = SplitKey(key);
            unsent.Add(new UnsentRecord(collection, id, null, known.Data));
        }

        return unsent;
    }

    /// <summary>The records of the cloud list whose files changed since the last round, as items to push (at most <paramref name="limit"/>).</summary>
    internal static List<SyncItemDto> PendingItems(int limit)
    {
        var items = new List<SyncItemDto>();
        if (CloudList() is not { } list || !File.Exists(LibraryLayout.ManifestFile(list.FolderPath)))
        {
            return items;
        }

        var state = Load(list.Id);
        var byPath = state.Records.Where(pair => !pair.Value.IsDeleted && pair.Value.Path.Length > 0)
            .GroupBy(pair => pair.Value.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, kind, file) in Files(list.FolderPath))
        {
            var stamp = FolderSource.StampOf(file);
            if (byPath.TryGetValue(path, out var knownKey) && state.Records[knownKey] is { } known && known.Stamp == stamp)
            {
                seen.Add(knownKey);
                continue;
            }

            if (ReadLocal(file.FullName, kind) is not { } local)
            {
                continue; // being written, or broken: next round
            }

            var key = KeyOf(local.Collection, local.Id);
            seen.Add(key);
            state.Records.TryGetValue(key, out var before);
            if (before is { IsDeleted: false } && before.Hash == local.Hash)
            {
                // only the file changed (moved, touched): nothing to send
                Remember(list.Id, key, before with { Stamp = stamp, Path = path });
                continue;
            }

            items.Add(new SyncItemDto { Collection = local.Collection, Key = local.Id, Data = local.Json, ContentHash = local.Hash, UpdatedAt = local.UpdatedAt });
            if (items.Count >= limit)
            {
                return items;
            }
        }

        foreach (var (key, known) in state.Records.Where(pair => !pair.Value.IsDeleted && !seen.Contains(pair.Key)))
        {
            var (collection, id) = SplitKey(key);
            items.Add(new SyncItemDto { Collection = collection, Key = id, UpdatedAt = AppClock.UtcNow, IsDeleted = true });
            if (items.Count >= limit)
            {
                break;
            }
        }

        return items;
    }

    /// <summary>The cloud took an item – or refused it in favour of a newer one: that is merged per field with this computer's change.</summary>
    internal static void Pushed(SyncItemDto item, SyncPushResult result)
    {
        if (CloudList() is not { } list)
        {
            return;
        }

        var key = KeyOf(item.Collection, item.Key);
        if (!result.Applied && result.Current is { } newer)
        {
            Load(list.Id).Records.TryGetValue(key, out var known);
            if (newer.IsDeleted || newer.Data is null || item.IsDeleted)
            {
                Apply(newer);
                return;
            }

            // both changed it: what this computer changed wins, the rest is the newer version's (CONCEPT.md › Conflicts)
            var merged = MergeLost(item, known?.Data, newer);
            var arrived = WriteRecord(list, item.Collection, merged.Node, known?.Path);
            if (arrived is not null)
            {
                Remember(list.Id, key, new MirrorRecord(Hash(newer.Data), "", arrived.Value.Path, false, newer.Data));
                Arrived(list);
            }

            return;
        }

        if (item.IsDeleted)
        {
            Remember(list.Id, key, new MirrorRecord("", "", "", true, null));
            return;
        }

        var path = FindPath(list.FolderPath, item.Collection, item.Key, Load(list.Id).Records.GetValueOrDefault(key)?.Path);
        var file = path is null ? null : new FileInfo(LibraryLayout.ToLocal(list.FolderPath, path));
        Remember(list.Id, key, new MirrorRecord(item.ContentHash ?? Hash(item.Data!), file is { Exists: true } ? FolderSource.StampOf(file) : "", path ?? "", false, item.Data));
    }

    /// <summary>A record (or its deletion) from another device: written into the folder of the cloud list, merged with a change of this computer.</summary>
    internal static void Apply(SyncItemDto item)
    {
        if (CloudList() is not { } list || !Collections.Contains(item.Collection) || !IsSafeId(item.Key))
        {
            return;
        }

        var key = KeyOf(item.Collection, item.Key);
        var state = Load(list.Id);
        state.Records.TryGetValue(key, out var known);
        if (!item.IsDeleted && item.Data is not null && known is { IsDeleted: false } && known.Hash == Hash(item.Data))
        {
            return; // what this computer sent itself
        }

        var path = FindPath(list.FolderPath, item.Collection, item.Key, known?.Path);
        var file = path is null ? null : new FileInfo(LibraryLayout.ToLocal(list.FolderPath, path));
        var local = file is { Exists: true } ? ReadLocal(file.FullName, KindOf(item.Collection)) : null;
        var changedHere = local is not null && (known is null || known.Hash != local.Hash);
        try
        {
            if (item.IsDeleted || item.Data is null)
            {
                if (changedHere && local!.UpdatedAt > item.UpdatedAt)
                {
                    return; // changed here after it was deleted elsewhere: it goes up again
                }

                if (file is { Exists: true })
                {
                    var trash = Path.Combine(LibraryLayout.TrashDirectory(list.FolderPath), AppClock.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture));
                    var target = LibraryLayout.ToLocal(trash, path!);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(file.FullName, target, overwrite: true);
                }

                Remember(list.Id, key, new MirrorRecord("", "", "", true, null));
                Arrived(list);
                return;
            }

            var node = JsonNode.Parse(item.Data) as JsonObject ?? throw new JsonException("no object");
            if (changedHere)
            {
                if (local!.UpdatedAt >= item.UpdatedAt)
                {
                    return; // this computer's change is newer: it goes up with the next push (and is merged there if it loses)
                }

                // the newer one from the cloud, with what this computer changed since the base
                node = MergeLost(new SyncItemDto { Collection = item.Collection, Key = item.Key, Data = local.Json, UpdatedAt = local.UpdatedAt }, known?.Data, item).Node;
                var mergedPath = WriteRecord(list, item.Collection, node, path);
                Remember(list.Id, key, new MirrorRecord(Hash(item.Data), "", mergedPath?.Path ?? "", false, item.Data));
                Arrived(list);
                return;
            }

            var written = WriteRecord(list, item.Collection, node, path);
            if (written is { } done)
            {
                Remember(list.Id, key, new MirrorRecord(Hash(item.Data), done.Stamp, done.Path, false, item.Data));
                Arrived(list);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            Log.Warning($"Cloud list: {key} could not be written ({ex.Message})");
        }
    }

    /// <summary>Forgets what this computer sent of the cloud list (a new connection sends everything again).</summary>
    internal static void Forget(Guid libraryId)
    {
        lock (Gate)
        {
            var file = StateFile(libraryId);
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    // ---- Merge and write ---------------------------------------------------------------------------------------------

    /// <summary>This computer's version merged per field with the newer one; stamped later than both, so it wins the next push.</summary>
    private static (JsonObject Node, string Json) MergeLost(SyncItemDto mine, string? baseData, SyncItemDto theirs)
    {
        var type = TypeOf(mine.Collection);
        var m = JsonSerializer.Deserialize(mine.Data!, type, LibraryFiles.Options)!;
        var t = JsonSerializer.Deserialize(theirs.Data!, type, LibraryFiles.Options)!;

        // without a base (never synced) the cloud's version is the base: this computer's differing fields win
        var b = baseData is null ? t : JsonSerializer.Deserialize(baseData, type, LibraryFiles.Options)!;
        var merge = typeof(TaskRules).GetMethod(nameof(TaskRules.Merge))!.MakeGenericMethod(type);
        var merged = merge.Invoke(null, [b, m, t])!;
        var node = (JsonObject)JsonSerializer.SerializeToNode(merged, type, LibraryFiles.Options)!;
        var revision = Math.Max(node["revision"]?.GetValue<long>() ?? 0, JsonNode.Parse(mine.Data!)?["revision"]?.GetValue<long>() ?? 0) + 1;
        node["revision"] = revision;
        var now = AppClock.Now;
        node["updatedAt"] = (now > theirs.UpdatedAt ? now : theirs.UpdatedAt.AddMilliseconds(1)).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        node["updatedBy"] = AppInfo.MachineName;
        return (node, node.ToJsonString(Compact));
    }

    /// <summary>Writes a record into its place in the folder (moved when its name, project or completion changed); its path and file stamp.</summary>
    private static (string Path, string Stamp)? WriteRecord(Library list, string collection, JsonObject node, string? oldPath)
    {
        var root = list.FolderPath;
        if (!File.Exists(LibraryLayout.ManifestFile(root)))
        {
            // the copy of the list on this computer starts with its first record
            Directory.CreateDirectory(root);
            LibraryFiles.WriteManifest(root, new LibraryManifest { Id = list.Id, Name = list.Name, Created = AppClock.Now, CreatedBy = $"{AppInfo.ProductName} {AppInfo.Version}" });
        }

        string path;
        if (collection == Settings)
        {
            path = LibraryLayout.SettingsFileName;
        }
        else
        {
            if (JsonSerializer.Deserialize(node.ToJsonString(), TypeOf(collection), LibraryFiles.Options) is not ITaskRecord record || !IsSafeId(record.Id))
            {
                return null;
            }

            var projects = ProjectNames(root);
            path = LibraryLayout.PathOf(record, id => projects.GetValueOrDefault(id));
            var local = LibraryLayout.ToLocal(root, path);
            if (File.Exists(local) && !string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase)
                && ReadLocal(local, KindOf(collection)) is { } holder && holder.Id != record.Id)
            {
                path = LibraryLayout.UniquePathOf(record, id => projects.GetValueOrDefault(id));
            }
        }

        var target = LibraryLayout.ToLocal(root, path);
        LibraryFiles.WriteJson(target, node);
        if (oldPath is { Length: > 0 } && !oldPath.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            var old = LibraryLayout.ToLocal(root, oldPath);
            if (File.Exists(old))
            {
                File.Delete(old);
            }
        }

        // a project that got another name: its open tasks follow into the folder of the new name
        if (collection == Projects && node["id"]?.GetValue<string>() is { } projectId)
        {
            MoveTasksOf(root, projectId);
        }

        return (path, FolderSource.StampOf(new FileInfo(target)));
    }

    private static void MoveTasksOf(string root, string projectId)
    {
        var projects = ProjectNames(root);
        foreach (var (path, kind, file) in Files(root).Where(entry => entry.Path.StartsWith(LibraryLayout.TasksFolder + "/", StringComparison.Ordinal)))
        {
            if (FolderSource.ReadRecord(file.FullName, RecordKind.Task) is not TaskItem { IsCompleted: false } task || task.ProjectId != projectId)
            {
                continue;
            }

            var target = LibraryLayout.PathOf(task, id => projects.GetValueOrDefault(id));
            if (target.Equals(path, StringComparison.Ordinal))
            {
                continue;
            }

            var local = LibraryLayout.ToLocal(root, target);
            if (File.Exists(local))
            {
                target = LibraryLayout.UniquePathOf(task, id => projects.GetValueOrDefault(id));
                local = LibraryLayout.ToLocal(root, target);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.Move(file.FullName, local);
        }
    }

    // ---- Files -------------------------------------------------------------------------------------------------------

    /// <summary>A record file of the folder as it travels: its collection, id, compact JSON, hash and time.</summary>
    private sealed record LocalRecord(string Collection, string Id, string Json, string Hash, DateTimeOffset UpdatedAt);

    private static LocalRecord? ReadLocal(string file, RecordKind? kind)
    {
        try
        {
            if (kind is null)
            {
                var settings = LibraryFiles.ReadJson<ListSettings>(file);
                if (settings is null)
                {
                    return null;
                }

                var json = JsonSerializer.Serialize(settings, Compact);
                return new LocalRecord(Settings, ListSettings.SettingsId, json, Hash(json), settings.UpdatedAt);
            }

            if (FolderSource.ReadRecord(file, kind.Value) is not { } record || !IsSafeId(record.Id))
            {
                return null;
            }

            var text = JsonSerializer.Serialize(record, record.GetType(), Compact);
            return new LocalRecord(CollectionOf(kind.Value), record.Id, text, Hash(text), record.UpdatedAt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Every record file of the folder (and the settings) with its kind; not the trash, not the list's own data.</summary>
    private static IEnumerable<(string Path, RecordKind? Kind, FileInfo File)> Files(string root)
    {
        var settings = new FileInfo(LibraryLayout.SettingsFile(root));
        if (settings.Exists)
        {
            yield return (LibraryLayout.SettingsFileName, null, settings);
        }

        foreach (var (folder, kind) in LibraryLayout.RecordFolders)
        {
            var directory = new DirectoryInfo(LibraryLayout.ToLocal(root, folder));
            if (!directory.Exists)
            {
                continue;
            }

            List<FileInfo> files;
            try
            {
                files = directory.EnumerateFiles("*" + LibraryLayout.RecordExtension, SearchOption.AllDirectories).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files.Where(file => !file.Name.StartsWith('.') && !file.Name.Contains(".tmp-", StringComparison.Ordinal)))
            {
                yield return (LibraryLayout.ToLibrary(root, file.FullName), kind, file);
            }
        }
    }

    /// <summary>The path of a record in the folder: the one this computer knows, else the file that carries its id.</summary>
    private static string? FindPath(string root, string collection, string id, string? known)
    {
        if (collection == Settings)
        {
            return LibraryLayout.SettingsFileName;
        }

        if (known is { Length: > 0 } && File.Exists(LibraryLayout.ToLocal(root, known)))
        {
            return known;
        }

        var kind = KindOf(collection);
        foreach (var (path, fileKind, file) in Files(root))
        {
            if (fileKind == kind && FolderSource.ReadRecord(file.FullName, kind!.Value)?.Id == id)
            {
                return path;
            }
        }

        return null;
    }

    private static Dictionary<string, string> ProjectNames(string root)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var directory = new DirectoryInfo(LibraryLayout.ToLocal(root, LibraryLayout.ProjectsFolder));
        if (!directory.Exists)
        {
            return names;
        }

        foreach (var file in directory.EnumerateFiles("*" + LibraryLayout.RecordExtension))
        {
            if (FolderSource.ReadRecord(file.FullName, RecordKind.Project) is TaskProject project)
            {
                names[project.Id] = project.Name;
            }
        }

        return names;
    }

    // ---- Keys and state ----------------------------------------------------------------------------------------------

    /// <summary>An id from the cloud is a name in the folder at most through <see cref="LibraryLayout.SafeName"/>; it may not be empty or carry a path.</summary>
    internal static bool IsSafeId(string? id)
        => !string.IsNullOrWhiteSpace(id) && id.Length <= 100 && !id.Any(character => char.IsControl(character) || character is '/' or '\\' or ':') && id is not ("." or "..");

    private static string KeyOf(string collection, string id) => $"{collection}/{id}";

    private static (string Collection, string Id) SplitKey(string key)
    {
        var slash = key.IndexOf('/');
        return (key[..slash], key[(slash + 1)..]);
    }

    private static string CollectionOf(RecordKind kind) => kind switch
    {
        RecordKind.Project => Projects,
        RecordKind.Label => Labels,
        _ => Tasks,
    };

    private static RecordKind? KindOf(string collection) => collection switch
    {
        Projects => RecordKind.Project,
        Labels => RecordKind.Label,
        Tasks => RecordKind.Task,
        _ => null,
    };

    private static Type TypeOf(string collection) => KindOf(collection) is { } kind ? LibraryIndex.TypeOf(kind) : typeof(ListSettings);

    private static string Hash(string data)
    {
        // the same record gives the same text whatever device wrote it: read and written again
        try
        {
            var node = JsonNode.Parse(data);
            data = node?.ToJsonString(Compact) ?? data;
        }
        catch (JsonException)
        {
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    }

    private static void Arrived(Library list)
    {
        if (LibraryService.Current?.Id == list.Id)
        {
            RecordsArrived?.Invoke(null, EventArgs.Empty);
        }
    }

    private static string StateFile(Guid libraryId) => Path.Combine(AppPaths.LibraryDirectory(libraryId), "mirror.json");

    private static MirrorState Load(Guid libraryId)
    {
        lock (Gate)
        {
            return LibraryFiles.ReadJson<MirrorState>(StateFile(libraryId)) ?? new MirrorState();
        }
    }

    private static void Remember(Guid libraryId, string key, MirrorRecord record)
    {
        lock (Gate)
        {
            var state = LibraryFiles.ReadJson<MirrorState>(StateFile(libraryId)) ?? new MirrorState();
            state.Records[key] = record;
            LibraryFiles.WriteJson(StateFile(libraryId), state);
        }
    }

    /// <summary>What this computer knows of one record in the cloud: the hash of what the cloud has, the file it lies in, and that version (the base of a merge).</summary>
    private sealed record MirrorRecord(string Hash, string Stamp, string Path, bool IsDeleted, string? Data);

    private sealed record MirrorState
    {
        public Dictionary<string, MirrorRecord> Records { get; init; } = new(StringComparer.Ordinal);
    }
}
