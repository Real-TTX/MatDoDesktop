using System.Globalization;
using System.Text;
using MatDo.Core.Models;

namespace MatDo.Core.Files;

/// <summary>
/// Where a folder list keeps what (docs/FORMAT.md › Folder lists). Every record is a JSON file named after what it is, so a person finds a task with the
/// Explorer or the Finder:
/// <code>
/// Projekte/Haus und Garten.json                      a project with its sections
/// Aufgaben/Haus und Garten/Rasen mähen.json          an open task, in the folder of its project (a sub-task beside its parent)
/// Aufgaben/Haus und Garten/Rasen mähen 7c0a1b.json   a second open task of the same name: the start of its id
/// Erledigt/2026/2026-12-09 Rasen mähen.json          a completed task
/// Labels/wichtig.json                                a label
/// Einstellungen.json                                 the settings (keywords)
/// .thixdo/library.json                               the list: id, name, created, formatVersion
/// .thixdo/journal/&lt;device&gt;.jsonl                  what each computer did (each computer writes only its own file)
/// .thixdo/trash/&lt;yyyy-MM-dd HHmmss&gt;/…             what was deleted, in its old place
/// </code>
/// The identity of a record is the id inside the file, never its name or folder.
/// </summary>
public static class LibraryLayout
{
    /// <summary>The hidden folder of the list's own data.</summary>
    public const string DataFolder = ".thixdo";

    /// <summary>The version of the format (MatDo.Domain <see cref="RecordFormat.FormatVersion"/>).</summary>
    public const int FormatVersion = RecordFormat.FormatVersion;

    public const string SettingsFileName = "Einstellungen.json";

    public const string ProjectsFolder = "Projekte";

    public const string TasksFolder = "Aufgaben";

    public const string CompletedFolder = "Erledigt";

    public const string LabelsFolder = "Labels";

    /// <summary>The task folder of a task whose project is not (or no longer) in the list.</summary>
    public const string NoProjectFolder = "Ohne Projekt";

    public const string RecordExtension = ".json";

    /// <summary>The longest name of a file (without its extension): a share and an old Windows keep paths short.</summary>
    public const int MaxNameLength = 90;

    public static string DataDirectory(string root) => Path.Combine(root, DataFolder);

    public static string ManifestFile(string root) => Path.Combine(root, DataFolder, "library.json");

    public static string JournalDirectory(string root) => Path.Combine(root, DataFolder, "journal");

    public static string TrashDirectory(string root) => Path.Combine(root, DataFolder, "trash");

    public static string SettingsFile(string root) => Path.Combine(root, SettingsFileName);

    /// <summary>The folders a scan reads, each with the kind of its records.</summary>
    public static IReadOnlyList<(string Folder, RecordKind Kind)> RecordFolders { get; } =
    [
        (ProjectsFolder, RecordKind.Project),
        (LabelsFolder, RecordKind.Label),
        (TasksFolder, RecordKind.Task),
        (CompletedFolder, RecordKind.Task),
    ];

    /// <summary>
    /// The path of a record in the list (<c>Aufgaben/Haus und Garten/Rasen mähen.json</c>), without the suffix a second record of the same name gets.
    /// <paramref name="projectName"/> names the project of a task (null: the project is not in the list).
    /// </summary>
    public static string PathOf(ITaskRecord record, Func<string, string?> projectName) => record switch
    {
        TaskProject project => Join(ProjectsFolder, SafeName(project.Name, project.Id)) + RecordExtension,
        TaskLabel label => Join(LabelsFolder, SafeName(label.Name, label.Id)) + RecordExtension,
        TaskItem { IsCompleted: true } task => Join(Join(CompletedFolder, Year(CompletedDay(task))), SafeName($"{Iso(CompletedDay(task))} {task.Content}", task.Id)) + RecordExtension,
        TaskItem task => Join(TaskFolderOf(projectName(task.ProjectId), task.ProjectId), SafeName(task.Content, task.Id)) + RecordExtension,
        _ => throw new ArgumentException($"no place for {record.GetType().Name}", nameof(record)),
    };

    /// <summary>The folder of the open tasks of a project (<c>Aufgaben/Haus und Garten</c>).</summary>
    public static string TaskFolderOf(string? projectName, string projectId)
        => Join(TasksFolder, projectName is null ? NoProjectFolder : SafeName(projectName, projectId));

    /// <summary>The same path with the start of the id: the name of a second record that would get the same name.</summary>
    public static string UniquePathOf(ITaskRecord record, Func<string, string?> projectName)
    {
        var path = PathOf(record, projectName);
        return path[..^RecordExtension.Length] + " " + ShortId(record.Id) + RecordExtension;
    }

    /// <summary>The first six letters or digits of an id (<c>7c0a1b</c>).</summary>
    public static string ShortId(string id)
    {
        var letters = new string(id.Where(char.IsLetterOrDigit).ToArray());
        return letters.Length == 0 ? "x" : letters.Length <= 6 ? letters : letters[..6];
    }

    /// <summary>The kind of the records in a top folder of the list, null for any other path.</summary>
    public static RecordKind? KindOf(string libraryPath) => libraryPath.Split('/')[0] switch
    {
        ProjectsFolder => RecordKind.Project,
        LabelsFolder => RecordKind.Label,
        TasksFolder or CompletedFolder => RecordKind.Task,
        _ => null,
    };

    /// <summary>A path of the list (<c>a/b/c.json</c>) on this computer.</summary>
    public static string ToLocal(string root, string libraryPath) =>
        libraryPath.Length == 0 ? root : Path.Combine(root, libraryPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A path on this computer as a path of the list (<c>/</c>, relative to the top).</summary>
    public static string ToLibrary(string root, string localPath) =>
        Path.GetRelativePath(root, localPath).Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/') is var relative && relative == "." ? "" : relative;

    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    public static string ParentOf(string libraryPath)
    {
        var slash = libraryPath.LastIndexOf('/');
        return slash < 0 ? "" : libraryPath[..slash];
    }

    public static string NameOf(string libraryPath)
    {
        var slash = libraryPath.LastIndexOf('/');
        return slash < 0 ? libraryPath : libraryPath[(slash + 1)..];
    }

    /// <summary>
    /// A name that every file system takes: no <c>/ \ : * ? " &lt; &gt; |</c>, no control characters, no dot or space at the end, at most
    /// <see cref="MaxNameLength"/> characters; empty becomes the start of the id.
    /// </summary>
    public static string SafeName(string text, string id)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormC))
        {
            builder.Append(char.IsControl(character) || "/\\:*?\"<>|".Contains(character) ? ' ' : character);
        }

        var name = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength];
        }

        name = name.TrimEnd('.', ' ').TrimStart('.');
        return name.Length == 0 ? ShortId(id) : name;
    }

    private static DateOnly CompletedDay(TaskItem task) => DateOnly.FromDateTime((task.CompletedAt ?? task.UpdatedAt).Date);

    private static string Year(DateOnly date) => date.Year.ToString("0000", CultureInfo.InvariantCulture);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
