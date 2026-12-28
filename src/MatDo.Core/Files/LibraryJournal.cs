using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatDo.Core.Files;

/// <summary>What a computer did with a record of a list.</summary>
public enum JournalChange
{
    /// <summary>A record was made or changed (its file was written).</summary>
    Saved,

    /// <summary>A record got another name or folder (<see cref="JournalEntry.From"/> → <see cref="JournalEntry.Path"/>): renamed, another project, completed.</summary>
    Moved,

    /// <summary>A record went into the trash.</summary>
    Deleted,

    /// <summary>A task was checked off (a repeating one moved to its next date).</summary>
    Completed,

    /// <summary>The newest check-off of a task was taken back.</summary>
    Reopened,
}

/// <summary>One line of a journal – also the history of a record ("Erledigt am 09.12.2026 auf ANNA-PC").</summary>
public sealed record JournalEntry
{
    [JsonPropertyName("t")]
    public DateTimeOffset Time { get; init; }

    [JsonPropertyName("c")]
    [JsonConverter(typeof(JsonStringEnumConverter<JournalChange>))]
    public JournalChange Change { get; init; }

    [JsonPropertyName("p")]
    public string Path { get; init; } = "";

    [JsonPropertyName("f")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? From { get; init; }

    /// <summary>The id of the record.</summary>
    [JsonPropertyName("i")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }

    /// <summary>What happened in words, for the history and for people who read the file ("Erledigt, nächster Termin 16.12.").</summary>
    [JsonPropertyName("s")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Summary { get; init; }

    /// <summary>The computer that wrote the line (its name, for people who read the file).</summary>
    [JsonPropertyName("d")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Device { get; init; }
}

/// <summary>
/// The journals of a list (<c>.thixdo/journal/&lt;device&gt;.jsonl</c>): every computer appends one line per change to its OWN file, so no two computers
/// ever write the same file (a share has no locks one can trust). The others read the lines they have not read yet and look at those records again – that is
/// how a change on one computer shows on every other one within seconds. The files are the truth; the journal says where to look and is the history.
/// </summary>
public static class LibraryJournal
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Lock WriteLock = new();

    /// <summary>The journal of this computer in a list.</summary>
    public static string FileOf(string root, Guid deviceId) => Path.Combine(LibraryLayout.JournalDirectory(root), deviceId.ToString("N") + ".jsonl");

    /// <summary>Appends changes to the journal of this computer.</summary>
    public static void Append(string root, Guid deviceId, IEnumerable<JournalEntry> entries)
    {
        var text = new StringBuilder();
        foreach (var entry in entries)
        {
            text.Append(JsonSerializer.Serialize(entry, Options)).Append('\n');
        }

        if (text.Length == 0)
        {
            return;
        }

        lock (WriteLock)
        {
            Directory.CreateDirectory(LibraryLayout.JournalDirectory(root));
            File.AppendAllText(FileOf(root, deviceId), text.ToString(), new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// The lines of the other computers' journals after the offsets this computer has read (per file name: bytes), and the new offsets. Only whole lines are
    /// read: a line another computer is writing right now is read next time.
    /// </summary>
    public static (IReadOnlyList<JournalEntry> Entries, IReadOnlyDictionary<string, long> Offsets) ReadNew(string root, Guid deviceId, IReadOnlyDictionary<string, long> offsets)
    {
        var entries = new List<JournalEntry>();
        var newOffsets = new Dictionary<string, long>(offsets, StringComparer.OrdinalIgnoreCase);
        var directory = LibraryLayout.JournalDirectory(root);
        if (!Directory.Exists(directory))
        {
            return (entries, newOffsets);
        }

        var own = deviceId.ToString("N") + ".jsonl";
        foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl"))
        {
            var name = Path.GetFileName(file);
            if (name.Equals(own, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var offset = offsets.TryGetValue(name, out var known) ? known : 0;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length < offset)
                {
                    offset = 0; // the file was replaced: read it again
                }

                if (stream.Length == offset)
                {
                    continue;
                }

                stream.Position = offset;
                var buffer = new byte[stream.Length - offset];
                stream.ReadExactly(buffer);
                var end = Array.LastIndexOf(buffer, (byte)'\n');
                if (end < 0)
                {
                    continue;
                }

                foreach (var line in Encoding.UTF8.GetString(buffer, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<JournalEntry>(line, Options) is { } entry)
                        {
                            entries.Add(entry);
                        }
                    }
                    catch (JsonException)
                    {
                        // a broken line is skipped
                    }
                }

                newOffsets[name] = offset + end + 1;
            }
            catch (IOException)
            {
                // the share is away for a moment: next time
            }
        }

        entries.Sort((a, b) => a.Time.CompareTo(b.Time));
        return (entries, newOffsets);
    }

    /// <summary>Every line of every computer about one record (its id), oldest first: the history of the record.</summary>
    public static IReadOnlyList<JournalEntry> HistoryOf(string root, string id)
    {
        var entries = new List<JournalEntry>();
        var directory = LibraryLayout.JournalDirectory(root);
        if (!Directory.Exists(directory))
        {
            return entries;
        }

        var key = "\"" + id + "\"";
        foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl"))
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (!line.Contains(key, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        if (JsonSerializer.Deserialize<JournalEntry>(line, Options) is { Id: { } entryId } entry && entryId == id)
                        {
                            entries.Add(entry);
                        }
                    }
                    catch (JsonException)
                    {
                        // a broken line is skipped
                    }
                }
            }
            catch (IOException)
            {
                // the share is away for a moment: the history is shorter this time
            }
        }

        entries.Sort((a, b) => a.Time.CompareTo(b.Time));
        return entries;
    }

    /// <summary>When the records that went into the trash were deleted (the last time each), by id; removed attachments are not in it.</summary>
    public static IReadOnlyDictionary<string, DateTimeOffset> Deletions(string root)
    {
        var deletions = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var directory = LibraryLayout.JournalDirectory(root);
        if (!Directory.Exists(directory))
        {
            return deletions;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl"))
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (!line.Contains("\"" + nameof(JournalChange.Deleted) + "\"", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    try
                    {
                        if (JsonSerializer.Deserialize<JournalEntry>(line, Options) is { Change: JournalChange.Deleted, Id: { } id } entry && !LibraryLayout.IsAttachmentPath(entry.Path)
                            && (!deletions.TryGetValue(id, out var known) || entry.Time > known))
                        {
                            deletions[id] = entry.Time;
                        }
                    }
                    catch (JsonException)
                    {
                        // a broken line is skipped
                    }
                }
            }
            catch (IOException)
            {
                // the share is away for a moment: nobody knows then
            }
        }

        return deletions;
    }
}
