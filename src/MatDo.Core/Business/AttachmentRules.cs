using MatDo.Core.Files;

namespace MatDo.Core.Business;

/// <summary>
/// The limits of attachments (docs/ATTACHMENTS.md › Limits): the size of a file, how many a task carries, and no programs or scripts – a list shared on a
/// NAS should not hand programs from one computer to the next. Only rules here; <see cref="AttachmentService"/> checks them before it writes.
/// </summary>
public static class AttachmentRules
{
    /// <summary>The largest file a task takes: 25 MB.</summary>
    public const long MaxBytes = 25L * 1024 * 1024;

    /// <summary>The most attachments of one task.</summary>
    public const int MaxPerTask = 50;

    /// <summary>The extensions of programs and scripts (Windows, macOS, Linux, Java, Android): never attached, never opened.</summary>
    public static IReadOnlySet<string> ProgramExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta",
        ".cpl", ".msc", ".lnk", ".url", ".reg", ".dll", ".sys", ".jar", ".app", ".pkg", ".dmg", ".command", ".sh", ".appimage", ".apk",
    };

    /// <summary>True for a program or a script by its name.</summary>
    public static bool IsProgram(string name) => ProgramExtensions.Contains(Path.GetExtension(name.TrimEnd('.', ' ')));

    /// <summary>Why a file cannot be attached (null: it can): <paramref name="attached"/> is how many the task carries already.</summary>
    public static string? Check(string name, long size, int attached)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return T("Die Datei hat keinen Namen.", "The file has no name.");
        }

        if (IsProgram(name))
        {
            return T("Programme und Skripte lassen sich nicht anhängen.", "Programs and scripts cannot be attached.");
        }

        if (size > MaxBytes)
        {
            return F("Die Datei ist zu groß ({0}, höchstens {1}).", "The file is too large ({0}, at most {1}).", Format.Bytes(size), Format.Bytes(MaxBytes));
        }

        if (attached >= MaxPerTask)
        {
            return F("Eine Aufgabe trägt höchstens {0} Anhänge.", "A task carries at most {0} attachments.", MaxPerTask);
        }

        return null;
    }

    /// <summary>The name a file gets in the list (<see cref="LibraryLayout.SafeFileName"/>).</summary>
    public static string NameInList(string name) => LibraryLayout.SafeFileName(name);
}
