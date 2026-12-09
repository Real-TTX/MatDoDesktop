using System.Text.Json;
using ThixDo.Core.Files;
using ThixDo.Core.Models;

namespace ThixDo.Core.Infrastructure;

/// <summary>How far a scan or an export is.</summary>
public sealed record WorkProgress(int Done, int Total, string Current)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
}

/// <summary>What a scan found.</summary>
public sealed record ScanResult(int Added, int Changed, int Removed, int Failed, int Total)
{
    public static readonly ScanResult None = new(0, 0, 0, 0, 0);

    public bool HasChanges => Added + Changed + Removed > 0;
}

/// <summary>One record as the index knows it: the record, where it lies in the list, and the stamp of its file when it was read.</summary>
public sealed record IndexEntry(ITaskRecord Record, string Path, string Stamp);

/// <summary>
/// What this computer knows about the open list: every record with its path – a cache, made again from the files at any time (a MatDo list: from
/// its change feed). It lives in memory and in <c>index.json</c> of the list's folder on this computer, so a list with thousands of tasks opens at
/// once and the scan reads only the files that changed. Nothing of it is ever written into the list.
/// </summary>
public sealed class LibraryIndex
{
    private const int CacheVersion = 3;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, IndexEntry> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _state = [];
    private readonly string? _cacheFile;
    private ListSettings _settings = ListSettings.Default;
    private string _settingsStamp = "";
    private long _version;

    public LibraryIndex(string? cacheFile)
    {
        _cacheFile = cacheFile;
        Load();
    }

    /// <summary>Grows with every change of the index: the pages compare it to know whether to draw again.</summary>
    public long Version => Interlocked.Read(ref _version);

    public ListSettings Settings
    {
        get
        {
            lock (_gate)
            {
                return _settings;
            }
        }
    }

    public string SettingsStamp
    {
        get
        {
            lock (_gate)
            {
                return _settingsStamp;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _byId.Count;
            }
        }
    }

    public IReadOnlyList<T> All<T>()
        where T : ITaskRecord
    {
        lock (_gate)
        {
            return [.. _byId.Values.Select(entry => entry.Record).OfType<T>()];
        }
    }

    public T? Find<T>(string id)
        where T : class, ITaskRecord
    {
        lock (_gate)
        {
            return _byId.TryGetValue(Key(KindOf(typeof(T)), id), out var entry) ? entry.Record as T : null;
        }
    }

    /// <summary>A record by its kind and id (ids are unique per kind: MatDo numbers its projects, labels and tasks apart).</summary>
    public IndexEntry? Entry(RecordKind kind, string id)
    {
        lock (_gate)
        {
            return _byId.GetValueOrDefault(Key(kind, id));
        }
    }

    public IndexEntry? Entry(ITaskRecord record) => Entry(KindOf(record), record.Id);

    public IndexEntry? EntryAt(string path)
    {
        lock (_gate)
        {
            return _byPath.TryGetValue(path, out var id) ? _byId.GetValueOrDefault(id) : null;
        }
    }

    /// <summary>Every path the index knows with the stamp of its file.</summary>
    public IReadOnlyDictionary<string, string> Stamps()
    {
        lock (_gate)
        {
            return _byPath.ToDictionary(pair => pair.Key, pair => _byId[pair.Value].Stamp, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Puts a record in (or over the one with its id, wherever that lay).</summary>
    public void Put(ITaskRecord record, string path, string stamp)
    {
        lock (_gate)
        {
            var key = Key(KindOf(record), record.Id);
            if (_byId.TryGetValue(key, out var old))
            {
                _byPath.Remove(old.Path);
            }

            if (_byPath.TryGetValue(path, out var other) && other != key)
            {
                _byId.Remove(other);
            }

            _byId[key] = new IndexEntry(record, path, stamp);
            _byPath[path] = key;
            _version++;
        }
    }

    public void RemovePath(string path)
    {
        lock (_gate)
        {
            if (_byPath.Remove(path, out var id))
            {
                _byId.Remove(id);
                _version++;
            }
        }
    }

    public void Remove(ITaskRecord record) => Remove(KindOf(record), record.Id);

    public void Remove(RecordKind kind, string id)
    {
        lock (_gate)
        {
            if (_byId.Remove(Key(kind, id), out var entry))
            {
                _byPath.Remove(entry.Path);
                _version++;
            }
        }
    }

    /// <summary>Replaces everything (a MatDo list's full change feed).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _byId.Clear();
            _byPath.Clear();
            _version++;
        }
    }

    public void PutSettings(ListSettings settings, string stamp)
    {
        lock (_gate)
        {
            _settings = settings;
            _settingsStamp = stamp;
            _version++;
        }
    }

    public string? GetState(string key)
    {
        lock (_gate)
        {
            return _state.GetValueOrDefault(key);
        }
    }

    public void SetState(string key, string? value)
    {
        lock (_gate)
        {
            if (value is null)
            {
                _state.Remove(key);
            }
            else
            {
                _state[key] = value;
            }
        }
    }

    /// <summary>Keeps the index on this computer (index.json, atomically); a cache that cannot be written is only slower next time.</summary>
    public void Save()
    {
        if (_cacheFile is null)
        {
            return;
        }

        CacheFile cache;
        lock (_gate)
        {
            cache = new CacheFile
            {
                Version = CacheVersion,
                Settings = _settings,
                SettingsStamp = _settingsStamp,
                State = new Dictionary<string, string>(_state),
                Entries = [.. _byId.Values.Select(entry => new CacheEntry(KindOf(entry.Record), entry.Path, entry.Stamp, JsonSerializer.SerializeToElement(entry.Record, entry.Record.GetType(), LibraryFiles.Options)))],
            };
        }

        try
        {
            LibraryFiles.WriteJson(_cacheFile, cache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Index cache could not be written: {ex.Message}");
        }
    }

    public static RecordKind KindOf(ITaskRecord record) => record switch
    {
        TaskProject => RecordKind.Project,
        TaskLabel => RecordKind.Label,
        _ => RecordKind.Task,
    };

    public static RecordKind KindOf(Type type) => type == typeof(TaskProject) ? RecordKind.Project : type == typeof(TaskLabel) ? RecordKind.Label : RecordKind.Task;

    private static string Key(RecordKind kind, string id) => $"{(int)kind}:{id}";

    public static Type TypeOf(RecordKind kind) => kind switch
    {
        RecordKind.Project => typeof(TaskProject),
        RecordKind.Label => typeof(TaskLabel),
        _ => typeof(TaskItem),
    };

    private void Load()
    {
        if (_cacheFile is null || LibraryFiles.ReadJson<CacheFile>(_cacheFile) is not { Version: CacheVersion } cache)
        {
            return;
        }

        _settings = cache.Settings ?? ListSettings.Default;
        _settingsStamp = cache.SettingsStamp;
        foreach (var (key, value) in cache.State)
        {
            _state[key] = value;
        }

        foreach (var entry in cache.Entries)
        {
            try
            {
                if (entry.Record.Deserialize(TypeOf(entry.Kind), LibraryFiles.Options) is ITaskRecord record && !_byId.ContainsKey(Key(entry.Kind, record.Id)))
                {
                    _byId[Key(entry.Kind, record.Id)] = new IndexEntry(record, entry.Path, entry.Stamp);
                    _byPath[entry.Path] = Key(entry.Kind, record.Id);
                }
            }
            catch (JsonException)
            {
                // the scan reads that file again
            }
        }
    }

    private sealed record CacheEntry(RecordKind Kind, string Path, string Stamp, JsonElement Record);

    private sealed record CacheFile
    {
        public int Version { get; init; }

        public ListSettings? Settings { get; init; }

        public string SettingsStamp { get; init; } = "";

        public Dictionary<string, string> State { get; init; } = [];

        public List<CacheEntry> Entries { get; init; } = [];
    }
}
