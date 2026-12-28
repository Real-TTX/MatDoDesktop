using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace MatDo.Core.Files;

/// <summary>The description of a list in its own folder (<c>.thixdo/library.json</c>): another computer that opens the folder knows it is the same list.</summary>
public sealed record LibraryManifest
{
    public Guid Id { get; init; }

    public string Name { get; init; } = "";

    public int FormatVersion { get; init; } = LibraryLayout.FormatVersion;

    public DateTimeOffset Created { get; init; }

    /// <summary>The program that made it (<c>MatDo 0.1.12-20261202</c>).</summary>
    public string CreatedBy { get; init; } = "";
}

/// <summary>Reads and writes the JSON files of a list: indented and readable (UTF-8, umlauts as they are), written atomically.</summary>
public static class LibraryFiles
{
    /// <summary>
    /// The JSON of every file of a list, of the cloud items and of MatDo's app API: camelCase, enums as their names, dates as yyyy-MM-dd. The records
    /// (MatDo.Domain) take their source-generated contracts (<see cref="RecordJsonContext"/>, the same JSON as <see cref="RecordFormat.Options"/>),
    /// everything else of this app the reflection-based ones.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = JsonTypeInfoResolver.Combine(RecordJsonContext.Default, new DefaultJsonTypeInfoResolver()),
    };

    public static LibraryManifest? ReadManifest(string root) => ReadJson<LibraryManifest>(LibraryLayout.ManifestFile(root));

    public static void WriteManifest(string root, LibraryManifest manifest)
    {
        Directory.CreateDirectory(LibraryLayout.DataDirectory(root));
        WriteJson(LibraryLayout.ManifestFile(root), manifest);
        HideDataFolder(root);
    }

    /// <summary>The value of a JSON file; null when it is not there or cannot be read (a broken file is left out, never repaired here).</summary>
    public static T? ReadJson<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Writes a file atomically: into a file of its own beside it, then moved over the old one (a reader on another computer never sees half a file).</summary>
    public static void WriteJson<T>(string path, T value) => WriteBytes(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Options) + "\n"));

    public static void WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllBytes(temporary, bytes);

            // who looks for changes knows a file by its size and its time: two versions within one tick of the clock (up to 16 ms) must not look the same
            var (before, now) = (File.GetLastWriteTimeUtc(path), File.GetLastWriteTimeUtc(temporary));
            if (before >= now && before - now < TimeSpan.FromSeconds(1))
            {
                File.SetLastWriteTimeUtc(temporary, before.AddMilliseconds(10));
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the old file is in use: who tries again and again leaves nothing behind
            File.Delete(temporary);
            throw;
        }
    }

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? FromJson<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public static object? FromJson(string json, Type type)
    {
        try
        {
            return JsonSerializer.Deserialize(json, type, Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The data folder is hidden on Windows too (a dot hides it on macOS and on the NAS).</summary>
    private static void HideDataFolder(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var info = new DirectoryInfo(LibraryLayout.DataDirectory(root));
            info.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // only cosmetic
        }
    }
}
