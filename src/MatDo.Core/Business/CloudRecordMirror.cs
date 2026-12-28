using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MatCloud.Contract;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Sources;

namespace MatDo.Core.Business;

/// <summary>
/// The MatCloud list (<see cref="LibraryKind.Cloud"/>) in MatCloud's general sync, record by record (docs/FORMAT.md › MatCloud): collections
/// <c>projects</c>, <c>labels</c>, <c>tasks</c> (key = the record's id, data = its JSON) and <c>settings</c> (key <c>settings</c>). On this computer the list
/// is a full folder list in the format – one works in it as in any folder list (also offline). A round of the sync first takes over what the cloud has
/// (<see cref="Apply"/>), then it sends the records whose files changed (<see cref="PendingItems"/>).
/// <para>
/// The version of a record the cloud had when this computer last sent or took it is its base. A record changed here and elsewhere is merged per field
/// against the base; a field both changed is the later one's. Without a base (another account, the list added again) the later version counts as a whole,
/// only what both sides collect (comments, check-offs, sections) is united. A version older than the base means that the cloud went back (an older backup):
/// what is here stays and goes up again. A file older than the base (a backup or a sync program brought it back) is no change of this computer: the base takes
/// its place. A deletion counts from when it was made.
/// </para>
/// <para>
/// The bases are kept in <c>mirror.json</c> beside the index, never in the list, and belong to one folder: the one whose <c>.thixdo/library.json</c> was made
/// at <see cref="MirrorState.Folder"/>. A folder made anew (the old one was deleted) has another one: that everything is missing there is no deletion, all of
/// it is read again. So it is with an older copy of the folder, which does not have the mark this computer left there last (<see cref="MirrorState.Mark"/>).
/// While the folder has no list file (its drive is away), nothing is sent – above all no deletions – and what comes waits.
/// </para>
/// </summary>
public static class CloudRecordMirror
{
    public const string Projects = "projects";
    public const string Labels = "labels";
    public const string Tasks = "tasks";
    public const string Settings = "settings";

    /// <summary>The collections of the records, in the order the pull applies them (a task needs its project for its folder).</summary>
    public static IReadOnlyList<string> Collections { get; } = [Settings, Projects, Labels, Tasks];

    /// <summary>
    /// Held while the folder of the cloud list is read or written – by the sync here, and by the open list (<see cref="FolderSource"/>, a save of the person):
    /// neither writes over what the other one wrote a moment ago, and nobody misses a file that is just being moved. Taken after <see cref="Gate"/>.
    /// </summary>
    internal static readonly Lock Writing = new();

    /// <summary>Two times this close are the same moment: not every device keeps more than milliseconds.</summary>
    private static readonly TimeSpan SameMoment = TimeSpan.FromMilliseconds(1.5);

    /// <summary>How much later than the versions it was made of a merge is stamped: it wins over those, but not over a change somebody made after them.</summary>
    private static readonly TimeSpan JustAfter = TimeSpan.FromMilliseconds(2);

    private static readonly JsonSerializerOptions Compact = new(LibraryFiles.Options) { WriteIndented = false };

    private static readonly Lock Gate = new();

    // mirror.json in memory: read when it is needed first (or was changed on the disk), written by Save
    private static MirrorState? _state;
    private static string _stateFile = "";
    private static string _stateStamp = "";
    private static bool _isChanged;

    /// <summary>Records were written or went into the trash since the last <see cref="Save"/>.</summary>
    private static bool _hasArrived;

    /// <summary>The keys that came since <see cref="StartReading"/> (null: not everything is being read).</summary>
    private static HashSet<string>? _seen;

    /// <summary>Where the records lie (key → path) as the last scan found them, for a record that is not where this computer knows it.</summary>
    private static Dictionary<string, string>? _paths;

    /// <summary>The files of the last <see cref="PendingItems"/>: the path and the stamp each one had when it was read.</summary>
    private static readonly Dictionary<string, (string Path, string Stamp)> Sent = new(StringComparer.Ordinal);

    /// <summary>Records came from the cloud into the open list (the index reads them).</summary>
    public static event EventHandler? RecordsArrived;

    /// <summary>The MatCloud list of this computer while it is mirrored (null without one, and once it is a MatDo list on the MatCloud: then nothing is mirrored).</summary>
    internal static Library? CloudList() => AppStore.LoadLibraries().FirstOrDefault(library => library.Kind == LibraryKind.Cloud && !library.IsOnMatCloud);

    // ---- The move into MatDo -----------------------------------------------------------------------------------------

    /// <summary>A record of the cloud list that this computer changed, made or deleted and had not pushed yet.</summary>
    /// <param name="Collection"><c>projects</c>, <c>labels</c>, <c>tasks</c> or <c>settings</c>.</param>
    /// <param name="Id">Its id in the folder = its key in the general sync.</param>
    /// <param name="Local">The record as the folder has it (compact JSON); null when it was deleted here.</param>
    /// <param name="Base">The version the cloud had when this computer last sent or took it (the base); null when it never went up.</param>
    /// <param name="At">When it was changed or deleted here; null for a file removed by hand: nobody knows.</param>
    internal sealed record UnsentRecord(string Collection, string Id, string? Local, string? Base, DateTimeOffset? At);

    /// <summary>
    /// What this computer changed, made or deleted in the folder of the cloud list and did not push yet, against the bases (the move of the list into MatDo
    /// replays it, <see cref="CloudListMove"/>). The same rules as <see cref="PendingItems"/>: an older file is no change, the inbox is never deleted.
    /// Sends nothing. An <see cref="IOException"/> while nobody can know it (not everything the cloud has was read, the drive is away, a file is in use): the move waits.
    /// </summary>
    internal static List<UnsentRecord> Unsent(Library list)
    {
        lock (Gate)
        lock (Writing)
        {
            var unsent = new List<UnsentRecord>();
            var state = Load(list);
            if (list.FolderPath.Length == 0 || (state.Folder is null && !File.Exists(LibraryLayout.ManifestFile(list.FolderPath))))
            {
                return unsent; // there never was a copy here
            }

            if (!Directory.Exists(list.FolderPath) && Directory.Exists(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(list.FolderPath))))
            {
                Log.Warning("Cloud list: its folder was removed, there is nothing to send from it");
                return unsent; // (the drive is there, the folder is not: no deletions)
            }

            if (!state.IsComplete || FolderOf(list, state) != ListFolder.Own)
            {
                throw new IOException("the folder of the cloud list is not there or not read whole yet");
            }

            var (files, isComplete) = Scan(list.FolderPath, state);
            if (PutBackOlder(list, state, files))
            {
                (files, isComplete) = Scan(list.FolderPath, state);
            }

            if (!isComplete)
            {
                throw new IOException("a file of the cloud list cannot be read right now");
            }

            foreach (var changed in files.Select(file => file.Changed).OfType<RecordText>())
            {
                var last = state.Records.GetValueOrDefault(KeyOf(changed.Collection, changed.Id));
                if (IsOlder(last, changed) || (last is { IsDeleted: false } && !IsChangedHere(last, changed)))
                {
                    continue;
                }

                unsent.Add(new UnsentRecord(changed.Collection, changed.Id, changed.Json, last is null ? null : BaseOf(last, changed), changed.UpdatedAt));
            }

            var here = files.Select(file => file.Key).ToHashSet(StringComparer.Ordinal);
            var inbox = KeyOf(Projects, FolderSource.InboxId);
            var deletions = LibraryJournal.Deletions(list.FolderPath);
            foreach (var (key, known) in state.Records.Where(pair => !pair.Value.IsDeleted && pair.Key != inbox && !here.Contains(pair.Key) && !state.Waiting.ContainsKey(pair.Key)))
            {
                var (collection, id) = SplitKey(key);
                unsent.Add(new UnsentRecord(collection, id, null, known.Data, DeletionOf(known, id, deletions)));
            }

            return unsent;
        }
    }

    // ---- Reading: what the cloud has ---------------------------------------------------------------------------------

    /// <summary>
    /// Everything the cloud has was read into the folder of the list once, so what is different or missing there was changed here. Not so on a new computer, when
    /// the list was added again, when its folder was made anew or is an older copy, or when an older MatDo wrote mirror.json (without the times of the versions).
    /// </summary>
    internal static bool HasReadEverything()
    {
        lock (Gate)
        {
            return CloudList() is not { } list || (Load(list) is { IsComplete: true } state && FolderOf(list, state) is ListFolder.Own or ListFolder.Away);
        }
    }

    /// <summary>From now on everything the cloud has comes, from its first revision (<see cref="Apply"/>), until <see cref="FinishReading"/>.</summary>
    internal static void StartReading()
    {
        lock (Gate)
        {
            if (CloudList() is not { } list)
            {
                return;
            }

            if (Load(list) is { IsComplete: true } before)
            {
                switch (FolderOf(list, before))
                {
                    case ListFolder.Another:
                        Log.Info("Cloud list: its folder is a new one, everything comes from the cloud again");
                        Forget(list.Id);
                        break;
                    case ListFolder.Copy:
                        Log.Info("Cloud list: its folder is an older copy, what is missing in it comes from the cloud again");
                        before.IsComplete = false;
                        break;
                }
            }

            var state = Load(list);
            if (!state.IsComplete)
            {
                state.Folder = LibraryFiles.ReadManifest(list.FolderPath)?.Created;
                state.Mark = ReadMark(list.FolderPath) ?? "";
            }

            _seen = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Everything the cloud has was read. What this computer remembers and the cloud does not know any more (its data was deleted, an older backup is back) is
    /// forgotten: a record whose file is still here is a new one and goes up again.
    /// </summary>
    internal static void FinishReading()
    {
        lock (Gate)
        {
            if (_seen is not { } seen || CloudList() is not { } list)
            {
                return; // (forgotten while it was read: the next round starts again)
            }

            var state = Load(list);
            foreach (var key in state.Records.Keys.Concat(state.Waiting.Keys).Where(key => !seen.Contains(key)).ToList())
            {
                _isChanged |= state.Records.Remove(key) | state.Waiting.Remove(key);
            }

            _seen = null;
            _isChanged |= !state.IsComplete;
            state.IsComplete = true;
        }
    }

    /// <summary>A record (or its deletion) from the cloud: into the folder of the cloud list, merged with a change of this computer.</summary>
    internal static void Apply(SyncItemDto item)
    {
        if (!Collections.Contains(item.Collection) || !IsSafeId(item.Key))
        {
            return;
        }

        lock (Gate)
        {
            if (CloudList() is { } list)
            {
                var state = Load(list);
                _seen?.Add(KeyOf(item.Collection, item.Key));
                TakeOrWait(list, state, item, isRefused: false);
            }
        }
    }

    /// <summary>Tries again what could not be taken over (a file was in use, the drive was away).</summary>
    internal static void RetryWaiting()
    {
        lock (Gate)
        {
            if (CloudList() is not { } list || Load(list) is not { Waiting.Count: > 0 } state || FolderOf(list, state) != ListFolder.Own)
            {
                return;
            }

            foreach (var item in state.Waiting.Values.OrderBy(item => Collections.ToList().IndexOf(item.Collection)).ToList())
            {
                TakeOrWait(list, state, item, isRefused: false);
            }
        }
    }

    // ---- Sending: what changed here ----------------------------------------------------------------------------------

    /// <summary>
    /// The records of the cloud list whose files changed since the last round, as items to push (at most <paramref name="limit"/>). A record whose version
    /// in the cloud could not be taken over yet waits: this computer's older one must not go over it.
    /// </summary>
    internal static List<SyncItemDto> PendingItems(int limit)
    {
        // (nothing moves while the folder is read: a task on its way from one folder into another would look deleted)
        lock (Gate)
        lock (Writing)
        {
            Sent.Clear();
            var items = new List<SyncItemDto>();
            if (CloudList() is not { } list || Load(list) is not { IsComplete: true, Folder: not null } state || FolderOf(list, state) != ListFolder.Own)
            {
                return items;
            }

            var (files, isComplete) = Scan(list.FolderPath, state);
            if (PutBackOlder(list, state, files))
            {
                (files, isComplete) = Scan(list.FolderPath, state);
            }

            _paths = files.ToDictionary(file => file.Key, file => file.Path, StringComparer.Ordinal);
            foreach (var (key, path, stamp, changed, _) in files)
            {
                if (changed is null || state.Waiting.ContainsKey(key))
                {
                    continue;
                }

                var last = state.Records.GetValueOrDefault(key);
                if (last is { IsDeleted: false } && last.Hash == changed.Hash)
                {
                    // only the file changed (moved, touched): nothing to send
                    Remember(state, key, last with { Path = path, Stamp = stamp });
                    continue;
                }

                if (IsOlder(last, changed))
                {
                    continue; // in use: the next round puts the later one back
                }

                Sent[key] = (path, stamp);
                items.Add(new SyncItemDto { Collection = changed.Collection, Key = changed.Id, Data = changed.Json, ContentHash = changed.Hash, UpdatedAt = changed.UpdatedAt });
                if (items.Count >= limit)
                {
                    return items;
                }
            }

            // gone from the folder: deleted here – unless the folder could not be read whole, or is not there any more. Never the inbox: no list is without it,
            // the open list makes it anew (as old as can be, so the one the cloud has takes its place)
            var inbox = KeyOf(Projects, FolderSource.InboxId);
            var gone = state.Records.Where(pair => !pair.Value.IsDeleted && pair.Key != inbox && !_paths.ContainsKey(pair.Key) && !state.Waiting.ContainsKey(pair.Key))
                .Take(limit - items.Count).ToList();
            if (gone.Count == 0 || !isComplete || FolderOf(list, state) != ListFolder.Own)
            {
                return items;
            }

            var deletions = LibraryJournal.Deletions(list.FolderPath);
            foreach (var (key, known) in gone)
            {
                var (collection, id) = SplitKey(key);
                Sent[key] = ("", "");
                items.Add(new SyncItemDto { Collection = collection, Key = id, UpdatedAt = DeletionOf(known, id, deletions) ?? Later(AppClock.Now, TimeOf(known) + JustAfter), IsDeleted = true });
            }

            return items;
        }
    }

    /// <summary>The cloud took an item of <see cref="PendingItems"/> – or it has a later one already: that is merged with this computer's change, and the merge goes up next.</summary>
    internal static void Pushed(SyncItemDto item, SyncPushResult result)
    {
        lock (Gate)
        {
            if (CloudList() is not { } list)
            {
                return;
            }

            var state = Load(list);
            var key = KeyOf(item.Collection, item.Key);
            if (!Sent.TryGetValue(key, out var file))
            {
                return; // forgotten while it was on its way
            }

            if (!result.Applied && result.Current is { } current)
            {
                TakeOrWait(list, state, current, isRefused: true);
                return;
            }

            // (with the stamp the file had when it was read: what was changed since then goes up next)
            Remember(state, key, item.IsDeleted
                ? new MirrorRecord("", "", "", true, null, item.UpdatedAt)
                : new MirrorRecord(item.ContentHash!, file.Stamp, file.Path, false, item.Data, item.UpdatedAt));
        }
    }

    // ---- State -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Writes what this computer knows of the cloud now and tells the open list what came. Only after this a revision counts as read: what a crash loses before
    /// is read once more.
    /// </summary>
    internal static void Save()
    {
        bool hasArrived;
        lock (Gate)
        {
            _paths = null;
            var list = CloudList();
            if (_isChanged && _state is { IsComplete: true } state && list is not null && _stateFile == StateFile(list.Id))
            {
                LeaveMark(list, state);
                LibraryFiles.WriteJson(_stateFile, state);
                _stateStamp = StampOf(_stateFile);
                _isChanged = false;
            }

            hasArrived = _hasArrived && list is not null && LibraryService.Current?.Id == list.Id;
            _hasArrived = false;
        }

        if (hasArrived)
        {
            RecordsArrived?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Forgets what this computer knows of the cloud list (another account, another folder): everything is read again before anything is sent.</summary>
    internal static void Forget(Guid libraryId)
    {
        lock (Gate)
        {
            var file = StateFile(libraryId);
            if (File.Exists(file))
            {
                File.Delete(file);
            }

            if (_stateFile == file)
            {
                SetState(null, "", "");
            }
        }
    }

    // ---- A version of the cloud meets this computer's ----------------------------------------------------------------

    /// <summary>Takes a version of the cloud over, or lets it wait. <paramref name="isRefused"/>: the cloud kept it when this computer sent its own.</summary>
    private static void TakeOrWait(Library list, MirrorState state, SyncItemDto item, bool isRefused)
    {
        var key = KeyOf(item.Collection, item.Key);
        try
        {
            lock (Writing)
            {
                if (Take(list, state, key, item, isRefused))
                {
                    _isChanged |= state.Waiting.Remove(key);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            // a file in use, a record of a newer MatDo, or one no MatDo would write: whatever is wrong with it, the others go on
            if (!state.Waiting.ContainsKey(key))
            {
                Log.Warning($"Cloud list: {key} cannot be taken over yet ({ex.GetType().Name}: {ex.Message})");
            }
        }

        state.Waiting[key] = item;
        _isChanged = true;
    }

    /// <summary>False: not now, the folder of the list is not there.</summary>
    private static bool Take(Library list, MirrorState state, string key, SyncItemDto item, bool isRefused)
    {
        var root = list.FolderPath;
        var theirs = item.IsDeleted || item.Data is null ? null : Read(item.Collection, item.Data) ?? throw new JsonException("a record this version cannot read");
        if (theirs is not null && theirs.Id != item.Key)
        {
            return true; // not the record of this key: nothing to take
        }

        // the version the cloud has from now on; without a stamp the file is looked at again, and what is different in it goes up
        var known = state.Records.GetValueOrDefault(key);
        var version = new MirrorRecord(theirs?.Hash ?? "", "", known?.Path ?? "", theirs is null, theirs?.Json, item.UpdatedAt);
        if (state.IsComplete && !isRefused && known is not null && known.IsDeleted == version.IsDeleted && known.Hash == version.Hash)
        {
            // nothing new: what this computer sent, or has already
            if (known.UpdatedAt != version.UpdatedAt)
            {
                Remember(state, key, known with { UpdatedAt = version.UpdatedAt });
            }

            return true;
        }

        if (FolderOf(list, state) != ListFolder.Own)
        {
            return false;
        }

        var hasGoneBack = known is { IsDeleted: false } && IsLater(TimeOf(known), item.UpdatedAt);
        var local = FindLocal(root, state, item.Collection, item.Key, known?.Path);
        if (known is not null && local is { Record: { } copy } && IsOlder(known, copy))
        {
            local = PutBack(list, state, key, known, local);
        }

        if (theirs is null)
        {
            // deleted there – unless it was changed here after that: then it is a new one and goes up again
            if (local is not null && !(local.Record is { } kept && (hasGoneBack || (IsChangedHere(known, kept) && IsLater(kept.UpdatedAt, item.UpdatedAt)))))
            {
                MoveToTrash(root, local.Path);
            }

            Remember(state, key, version);
            return true;
        }

        if (local is null && known is { IsDeleted: false })
        {
            // deleted here: that goes up when it is later. Nobody knows when a file was removed by hand: then only what nobody changed since goes, and nothing
            // while it is not sure that the file was there at all
            var isDeleted = DeletionOf(known, item.Key, LibraryJournal.Deletions(root)) is { } deletedAt
                ? IsLater(deletedAt, item.UpdatedAt)
                : state.IsComplete && (hasGoneBack || known.Hash == theirs.Hash);
            if (isDeleted)
            {
                Remember(state, key, version);
                return true;
            }
        }

        if (local is { Record: null })
        {
            MoveToTrash(root, local.Path); // broken by hand: the trash keeps it
            local = null;
        }

        JsonObject? merged = null;
        if (local is { Record: { } mine })
        {
            if (hasGoneBack)
            {
                Remember(state, key, version with { Path = local.Path });
                return true;
            }

            if (mine.Hash == theirs.Hash)
            {
                Remember(state, key, version with { Path = local.Path, Stamp = local.Stamp });
                return true;
            }

            if (IsChangedHere(known, mine))
            {
                merged = Merge(BaseOf(known, mine), mine, theirs, item.UpdatedAt);
            }
        }

        var (path, stamp) = Write(list, state, item.Collection, merged ?? (JsonObject)JsonNode.Parse(item.Data!)!, local);
        Remember(state, key, version with { Path = path, Stamp = merged is null ? stamp : "" });
        return true;
    }

    /// <summary>The file has another content than the version the cloud had last – or nobody knows that version.</summary>
    private static bool IsChangedHere(MirrorRecord? known, RecordText mine) =>
        known is not { IsDeleted: false, Data: { } both } || (known.Hash != mine.Hash && !HasSameContent(mine.Collection, both, mine.Json));

    /// <summary>
    /// The version both sides had. A file with a lower revision was not made from it – an older copy came back, and somebody changed that –: nobody knows what
    /// was changed. (A file without a time was written by hand, its revision says nothing.)
    /// </summary>
    private static string? BaseOf(MirrorRecord? known, RecordText mine) =>
        known is { IsDeleted: false, Data: { } data } && (mine.UpdatedAt == default || Read(mine.Collection, data) is not { } both || mine.Revision >= both.Revision) ? data : null;

    /// <summary>
    /// The file is an older version than the one the cloud had last: a backup or a sync program brought it back. A save raises the revision whatever the clock
    /// says; a file changed by hand keeps the revision and the time it had, and one without a time says nothing of its age: these are changes.
    /// </summary>
    private static bool IsOlder(MirrorRecord? known, RecordText copy) =>
        known is not null && copy.UpdatedAt != default && (known.IsDeleted
            ? !IsLater(copy.UpdatedAt, TimeOf(known))
            : known.Data is { } data && Read(copy.Collection, data) is { } both && copy.Revision <= both.Revision && IsLater(both.UpdatedAt, copy.UpdatedAt));

    /// <summary>The version the cloud had last takes the place of an older one; a record that was deleted since then goes into the trash again.</summary>
    private static LocalFile? PutBack(Library list, MirrorState state, string key, MirrorRecord known, LocalFile copy)
    {
        Log.Info($"Cloud list: {copy.Path} is an older version, {(known.IsDeleted ? "it was deleted since then" : "the later one takes its place")}");
        if (known.IsDeleted)
        {
            MoveToTrash(list.FolderPath, copy.Path);
            return null;
        }

        var collection = SplitKey(key).Collection;
        var (path, stamp) = Write(list, state, collection, (JsonObject)JsonNode.Parse(known.Data!)!, copy);
        Remember(state, key, known with { Path = path, Stamp = stamp });
        return new LocalFile(path, stamp, Read(collection, known.Data!));
    }

    /// <summary>Puts the later version back in the place of every older file; true when there was one.</summary>
    private static bool PutBackOlder(Library list, MirrorState state, List<ScannedFile> files)
    {
        var isAny = false;
        foreach (var (key, path, stamp, changed, _) in files)
        {
            if (changed is null || state.Waiting.ContainsKey(key) || state.Records.GetValueOrDefault(key) is not { } known || !IsOlder(known, changed))
            {
                continue;
            }

            try
            {
                PutBack(list, state, key, known, new LocalFile(path, stamp, changed));
                isAny = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // in use: the next round
            }
        }

        return isAny;
    }

    /// <summary>When a record that is gone from the folder was deleted, as the journal says; null for a file removed by hand: nobody knows.</summary>
    private static DateTimeOffset? DeletionOf(MirrorRecord known, string id, IReadOnlyDictionary<string, DateTimeOffset> deletions) =>
        deletions.TryGetValue(id, out var at) && IsLater(at, TimeOf(known)) ? at : null;

    private static DateTimeOffset TimeOf(MirrorRecord version) => version.UpdatedAt ?? DateTimeOffset.MinValue;

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static bool IsLater(DateTimeOffset time, DateTimeOffset than) => time - than > SameMoment;

    // ---- Merge -------------------------------------------------------------------------------------------------------

    private static bool HasSameContent(string collection, string a, string b) => collection switch
    {
        Projects => HasSameContent<TaskProject>(a, b),
        Labels => HasSameContent<TaskLabel>(a, b),
        Tasks => HasSameContent<TaskItem>(a, b),
        _ => HasSameContent<ListSettings>(a, b),
    };

    private static bool HasSameContent<T>(string a, string b)
        where T : class => TaskRules.ChangedFields(Parse<T>(a), Parse<T>(b)).Count == 0;

    /// <summary>
    /// This computer's version (<paramref name="mine"/>) with the one of the cloud (<paramref name="theirs"/>, made <paramref name="at"/>); null: the cloud's
    /// is the result as it is. <paramref name="both"/> is the version both sides had: per field, and a field both changed is the later one's. Without it
    /// nobody knows what each side changed: the later version as a whole, with the comments, check-offs and sections of both.
    /// </summary>
    private static JsonObject? Merge(string? both, RecordText mine, RecordText theirs, DateTimeOffset at) => mine.Collection switch
    {
        Projects => Merge<TaskProject>(both, mine, theirs, at),
        Labels => Merge<TaskLabel>(both, mine, theirs, at),
        Tasks => Merge<TaskItem>(both, mine, theirs, at),
        _ => Merge<ListSettings>(both, mine, theirs, at),
    };

    private static JsonObject? Merge<T>(string? both, RecordText mine, RecordText theirs, DateTimeOffset at)
        where T : class
    {
        var (here, there) = (Parse<T>(mine.Json), Parse<T>(theirs.Json));
        if (TaskRules.ChangedFields(here, there).Count == 0)
        {
            return null;
        }

        if (here is ITaskRecord own && there is ITaskRecord other && (RecordFormat.IsNewer(own) || RecordFormat.IsNewer(other)))
        {
            throw new NotSupportedException("a newer MatDo wrote it, this one cannot merge it");
        }

        var (later, earlier) = IsLater(mine.UpdatedAt, at) ? (here, there) : (there, here);
        var merged = both is null ? Unite(later, earlier) : TaskRules.Merge(Parse<T>(both), later, earlier);
        if (TaskRules.ChangedFields(there, merged).Count == 0)
        {
            return null;
        }

        var record = (JsonObject)JsonSerializer.SerializeToNode(merged, LibraryFiles.Options)!;
        record["revision"] = Math.Max(mine.Revision, theirs.Revision) + 1;
        record["updatedAt"] = Later(mine.UpdatedAt, at) + JustAfter;
        record["updatedBy"] = AppInfo.MachineName;
        return record;
    }

    private static T Unite<T>(T later, T earlier)
        where T : class => (later, earlier) switch
        {
            (TaskItem task, TaskItem other) => (T)(object)TaskRules.Merge(other with { Comments = [], Completions = [], Attachments = null }, task, other),
            (TaskProject project, TaskProject other) => (T)(object)(project with
            {
                Sections = [.. project.Sections, .. other.Sections.Where(section => project.Sections.All(own => own.Id != section.Id))],
            }),
            _ => later,
        };

    private static T Parse<T>(string json)
        where T : class => JsonSerializer.Deserialize<T>(json, LibraryFiles.Options) ?? throw new JsonException("no record");

    // ---- Files -------------------------------------------------------------------------------------------------------

    /// <summary>A record as it travels: compact JSON and its hash, with the time and the revision it carries.</summary>
    private sealed record RecordText(string Collection, string Id, string Json, string Hash, DateTimeOffset UpdatedAt, long Revision);

    /// <summary>A file of the folder with the record in it (null: broken).</summary>
    private sealed record LocalFile(string Path, string Stamp, RecordText? Record);

    /// <summary>A record of the folder: its file, what is in it when that is not the version this computer knows (null: it is, or it is broken), and its time.</summary>
    private sealed record ScannedFile(string Key, string Path, string Stamp, RecordText? Changed, DateTimeOffset UpdatedAt);

    /// <summary>A record read and written again, so the same record gives the same text whatever device wrote it. Null: it cannot be read or has no usable id.</summary>
    private static RecordText? Read(string collection, string json)
    {
        var record = LibraryFiles.FromJson(json, TypeOf(collection));
        var (id, updatedAt, revision) = record switch
        {
            ITaskRecord item => (item.Id, item.UpdatedAt, item.Revision),
            ListSettings settings => (ListSettings.SettingsId, settings.UpdatedAt, settings.Revision),
            _ => ("", default, 0),
        };
        if (record is null || !IsSafeId(id))
        {
            return null;
        }

        var text = JsonSerializer.Serialize(record, record.GetType(), Compact);
        return new RecordText(collection, id, text, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))), updatedAt, revision);
    }

    /// <summary>A file of the folder; null when it is not there. One in use throws: it is not missing, and nobody knows what is in it.</summary>
    private static LocalFile? ReadFile(string root, string path, string collection)
    {
        try
        {
            // the stamp first: a change while it is read shows afterwards
            var file = LibraryLayout.ToLocal(root, path);
            var stamp = StampOf(file);
            return stamp.Length == 0 ? null : new LocalFile(path, stamp, Read(collection, File.ReadAllText(file)));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The file of a record: where this computer knows it, else (renamed, moved) wherever its id is.</summary>
    private static LocalFile? FindLocal(string root, MirrorState state, string collection, string id, string? knownPath)
    {
        if (collection == Settings)
        {
            return ReadFile(root, LibraryLayout.SettingsFileName, collection);
        }

        // (the path may have gone to another record meanwhile: the id decides)
        if (knownPath is { Length: > 0 } && ReadFile(root, knownPath, collection) is { } known && (known.Record is null || known.Record.Id == id))
        {
            return known;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (_paths is null)
            {
                var (files, isComplete) = Scan(root, state);
                if (!isComplete && knownPath is { Length: > 0 })
                {
                    throw new IOException("its file is not where it was, and not every file can be read right now");
                }

                _paths = files.ToDictionary(file => file.Key, file => file.Path, StringComparer.Ordinal);
            }

            if (!_paths.TryGetValue(KeyOf(collection, id), out var path))
            {
                return null;
            }

            if (ReadFile(root, path, collection) is { } found && found.Record?.Id == id)
            {
                return found;
            }

            _paths = null; // moved a moment ago: look again
        }

        return null;
    }

    /// <summary>
    /// The records of the folder. A file whose path and stamp this computer knows is not read again; of several files with the same id (a copy by hand, a
    /// conflict copy of a sync program) the later version counts. Not complete: something could not be read, so a record that is missing may still be there.
    /// </summary>
    private static (List<ScannedFile> Files, bool IsComplete) Scan(string root, MirrorState state)
    {
        var known = state.Records.Where(pair => pair.Value is { IsDeleted: false, Path.Length: > 0 })
            .GroupBy(pair => pair.Value.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.OrdinalIgnoreCase);
        var records = new Dictionary<string, ScannedFile>(StringComparer.Ordinal);
        var (files, isComplete) = Files(root);
        foreach (var (path, collection, file) in files)
        {
            var knownKey = known.GetValueOrDefault(path);
            var stamp = "";
            RecordText? text = null;
            try
            {
                stamp = FolderSource.StampOf(file);
                text = knownKey is not null && state.Records[knownKey].Stamp == stamp ? null : Read(collection, File.ReadAllText(file.FullName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // in use, or moved a moment ago: the next round sees what is in it
                isComplete &= knownKey is not null;
            }

            // a file that is broken or in use is still the record it was: not changed, above all not deleted
            if ((text is null ? knownKey : KeyOf(collection, text.Id)) is not { } key)
            {
                continue;
            }

            var updatedAt = text?.UpdatedAt ?? TimeOf(state.Records[key]);
            if (!records.TryGetValue(key, out var other) || updatedAt > other.UpdatedAt)
            {
                records[key] = new ScannedFile(key, path, stamp, text, updatedAt);
            }
        }

        return ([.. records.Values], isComplete);
    }

    /// <summary>Every record file of the folder (and the settings) with its collection; not the trash, not the list's own data. Not complete: a folder could not be read.</summary>
    private static (List<(string Path, string Collection, FileInfo File)> Files, bool IsComplete) Files(string root)
    {
        var files = new List<(string Path, string Collection, FileInfo File)>();
        var isComplete = true;
        var settings = new FileInfo(LibraryLayout.SettingsFile(root));
        if (settings.Exists)
        {
            files.Add((LibraryLayout.SettingsFileName, Settings, settings));
        }

        foreach (var (folder, kind) in LibraryLayout.RecordFolders)
        {
            var directory = new DirectoryInfo(LibraryLayout.ToLocal(root, folder));
            if (!directory.Exists)
            {
                continue;
            }

            try
            {
                files.AddRange(directory.EnumerateFiles("*" + LibraryLayout.RecordExtension, SearchOption.AllDirectories)
                    .Where(file => !file.Name.StartsWith('.') && !file.Name.Contains(".tmp-", StringComparison.Ordinal))
                    .Select(file => (Path: LibraryLayout.ToLibrary(root, file.FullName), Collection: CollectionOf(kind), File: file))
                    .OrderBy(file => file.Path, StringComparer.Ordinal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                isComplete = false;
            }
        }

        return (files, isComplete);
    }

    /// <summary>
    /// Writes a record into its place in the folder (moved when its name, project or completion changed); its path and file stamp. <paramref name="local"/> is
    /// the file this was decided with (null: there is none): when that is not so any more, nothing is written.
    /// </summary>
    private static (string Path, string Stamp) Write(Library list, MirrorState state, string collection, JsonObject node, LocalFile? local)
    {
        var root = list.FolderPath;
        if (local is not null && StampOf(LibraryLayout.ToLocal(root, local.Path)) != local.Stamp)
        {
            throw new IOException("its file was changed a moment ago");
        }

        if (state.Folder is null)
        {
            // the copy of the list on this computer starts with its first record
            var manifest = new LibraryManifest { Id = list.Id, Name = list.Name, Created = AppClock.Now, CreatedBy = $"{AppInfo.ProductName} {AppInfo.Version}" };
            Directory.CreateDirectory(root);
            LibraryFiles.WriteManifest(root, manifest);
            state.Folder = manifest.Created;
            state.Mark = ReadMark(root) ?? "";
        }

        var path = LibraryLayout.SettingsFileName;
        if (collection != Settings)
        {
            var record = (ITaskRecord)node.Deserialize(TypeOf(collection), LibraryFiles.Options)!;
            var projects = ProjectNames(root);
            path = LibraryLayout.PathOf(record, id => projects.GetValueOrDefault(id));
            if (!path.Equals(local?.Path, StringComparison.OrdinalIgnoreCase) && ReadFile(root, path, collection) is { } holder)
            {
                if (holder.Record?.Id != record.Id)
                {
                    path = LibraryLayout.UniquePathOf(record, id => projects.GetValueOrDefault(id));
                }
                else if (local is null)
                {
                    throw new IOException("its file was made a moment ago");
                }
            }
        }

        var target = LibraryLayout.ToLocal(root, path);
        LibraryFiles.WriteJson(target, node);
        _hasArrived = true;
        if (local is not null && !local.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(LibraryLayout.ToLocal(root, local.Path));
        }

        // a project that got another name: its open tasks follow into the folder of the new name
        if (collection == Projects && node["id"]?.GetValue<string>() is { } projectId)
        {
            MoveTasksOf(root, projectId);
        }

        return (path, StampOf(target));
    }

    private static void MoveTasksOf(string root, string projectId)
    {
        var projects = ProjectNames(root);
        foreach (var (path, _, file) in Files(root).Files.Where(entry => entry.Path.StartsWith(LibraryLayout.TasksFolder + "/", StringComparison.Ordinal)))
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
                local = LibraryLayout.ToLocal(root, LibraryLayout.UniquePathOf(task, id => projects.GetValueOrDefault(id)));
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                File.Move(file.FullName, local);
                _paths = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // in use: it stays in the folder of the old name until it is saved again
            }
        }
    }

    private static void MoveToTrash(string root, string path)
    {
        var trash = Path.Combine(LibraryLayout.TrashDirectory(root), AppClock.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture));
        var target = LibraryLayout.ToLocal(trash, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(LibraryLayout.ToLocal(root, path), target, overwrite: true);
        _hasArrived = true;
    }

    private enum ListFolder
    {
        /// <summary>The one this computer's knowledge belongs to – or there is none yet, and the first record makes it.</summary>
        Own,

        /// <summary>One made at another time: this computer knows nothing of what is or was in it.</summary>
        Another,

        /// <summary>An older copy of it (a backup is back): what is missing in it was not deleted.</summary>
        Copy,

        /// <summary>Not there, or its list file cannot be read right now: nobody knows.</summary>
        Away,
    }

    private static ListFolder FolderOf(Library list, MirrorState state)
    {
        if (!File.Exists(LibraryLayout.ManifestFile(list.FolderPath)))
        {
            return state.Folder is null ? ListFolder.Own : ListFolder.Away;
        }

        return LibraryFiles.ReadManifest(list.FolderPath) is not { } manifest ? ListFolder.Away
            : manifest.Created != state.Folder ? ListFolder.Another
            : ReadMark(list.FolderPath) is not { } mark ? ListFolder.Away
            : mark == state.Mark ? ListFolder.Own
            : ListFolder.Copy;
    }

    /// <summary>The mark this computer left in the folder; empty without one, null when it cannot be read right now.</summary>
    private static string? ReadMark(string root)
    {
        try
        {
            var file = LibraryLayout.MirrorMarkFile(root, SettingsService.DeviceId());
            return File.Exists(file) ? LibraryFiles.FromJson<FolderMark>(File.ReadAllText(file))?.Mark ?? "" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Leaves a new mark in the folder, the one <c>mirror.json</c> then names.</summary>
    private static void LeaveMark(Library list, MirrorState state)
    {
        if (state.Folder is null || FolderOf(list, state) != ListFolder.Own)
        {
            return;
        }

        var mark = new FolderMark(Guid.NewGuid().ToString("N"), AppClock.Now);
        try
        {
            LibraryFiles.WriteJson(LibraryLayout.MirrorMarkFile(list.FolderPath, SettingsService.DeviceId()), mark);
            state.Mark = mark.Mark;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the folder keeps the one it has
        }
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

    /// <summary>The stamp of a file, empty when it is not there.</summary>
    private static string StampOf(string path) => new FileInfo(path) is { Exists: true } file ? FolderSource.StampOf(file) : "";

    // ---- Keys and mirror.json ----------------------------------------------------------------------------------------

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

    private static Type TypeOf(string collection) => collection switch
    {
        Projects => typeof(TaskProject),
        Labels => typeof(TaskLabel),
        Tasks => typeof(TaskItem),
        _ => typeof(ListSettings),
    };

    private static string StateFile(Guid libraryId) => Path.Combine(AppPaths.LibraryDirectory(libraryId), "mirror.json");

    /// <summary>What this computer knows of the cloud (the caller holds the gate).</summary>
    private static MirrorState Load(Library list)
    {
        var file = StateFile(list.Id);
        var stamp = StampOf(file);
        if (_state is { } current && _stateFile == file && (_isChanged || _stateStamp == stamp))
        {
            return current;
        }

        // (an older MatDo kept no times, and the hash of the text as each device wrote it: its versions are still the bases, but everything is read once more)
        var saved = stamp.Length == 0 ? null : LibraryFiles.FromJson<MirrorState>(File.ReadAllText(file));
        var state = saved ?? new MirrorState();
        state.IsComplete = saved is not null && saved.Records.Values.All(record => record.UpdatedAt is not null);
        foreach (var (key, record) in state.Records.Where(pair => pair.Value is { UpdatedAt: null, Data: not null }).ToList())
        {
            if (Read(SplitKey(key).Collection, record.Data!) is { } text)
            {
                state.Records[key] = record with { Hash = text.Hash, UpdatedAt = text.UpdatedAt };
            }
        }

        SetState(state, file, stamp);
        return state;
    }

    private static void SetState(MirrorState? state, string file, string stamp)
    {
        _state = state;
        _stateFile = file;
        _stateStamp = stamp;
        _isChanged = false;
        _seen = null;
        _paths = null;
        Sent.Clear();
    }

    private static void Remember(MirrorState state, string key, MirrorRecord record)
    {
        state.Records[key] = record;
        _isChanged = true;
    }

    /// <summary>
    /// One record as the cloud had it last: the hash, the text (the base of a merge) and the time of that version; and its file here, by path and stamp (no stamp:
    /// something else is in it).
    /// </summary>
    private sealed record MirrorRecord(string Hash, string Stamp, string Path, bool IsDeleted, string? Data, DateTimeOffset? UpdatedAt = null);

    /// <summary>What this computer leaves in the folder with every <see cref="Save"/> that has something new.</summary>
    private sealed record FolderMark(string Mark, DateTimeOffset At);

    private sealed record MirrorState
    {
        /// <summary>When the list file of the folder was made that all this belongs to (null: the folder has none yet).</summary>
        public DateTimeOffset? Folder { get; set; }

        /// <summary>The <see cref="FolderMark"/> this computer left there last (empty: none).</summary>
        public string Mark { get; set; } = "";

        public Dictionary<string, MirrorRecord> Records { get; init; } = new(StringComparer.Ordinal);

        /// <summary>Versions of the cloud that could not be taken over yet (a file in use, the drive away, a record of a newer MatDo).</summary>
        public Dictionary<string, SyncItemDto> Waiting { get; init; } = new(StringComparer.Ordinal);

        /// <summary>Everything the cloud had was read: what is not in here, the cloud does not have. Only such a state is saved and sent from.</summary>
        [JsonIgnore]
        public bool IsComplete { get; set; }
    }
}
