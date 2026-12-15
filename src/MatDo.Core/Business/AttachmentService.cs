using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Platform;

namespace MatDo.Core.Business;

/// <summary>
/// The attachments of a task (docs/ATTACHMENTS.md): list, attach files (chosen, dropped, pasted) or a picture from the clipboard, open, save a copy, remove.
/// Every rule is checked here (<see cref="AttachmentRules"/>, the list writable, the list takes attachments at all); the source of the list keeps the files.
/// </summary>
public static class AttachmentService
{
    /// <summary>Why the open list takes no attachments (null when it does): the MatCloud list and MatDo lists, or no list open.</summary>
    public static string? UnavailableReason => LibraryService.Session is { } session
        ? session.Source.AttachmentsUnavailableReason
        : T("Keine Liste geöffnet.", "No list is open.");

    /// <summary>The attachments of a task, oldest first; empty for a new task or a list without attachments.</summary>
    public static async Task<IReadOnlyList<AttachedFile>> ListAsync(TaskItem task, CancellationToken cancellationToken = default)
    {
        if (LibraryService.Session is not { } session || task.Id.Length == 0 || session.Source.AttachmentsUnavailableReason is not null)
        {
            return [];
        }

        try
        {
            return await session.Source.AttachmentsAsync(session.Index, task.Id, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StorageException)
        {
            Log.Warning($"Attachments of {task.Id}: {ex.GetType().Name}");
            return [];
        }
    }

    /// <summary>
    /// Attaches files of this computer (the dialog, a drop, Explorer's / Finder's clipboard): the ones that fit, one after the other; the others come back
    /// in <see cref="AttachResult.Refused"/> with their reason. A list that takes no attachments, a new task or a read-only list throw.
    /// </summary>
    public static async Task<AttachResult> AddFilesAsync(TaskItem task, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        var session = Writable(task);
        var count = (await session.Source.AttachmentsAsync(session.Index, task.Id, cancellationToken)).Count;
        var added = new List<AttachedFile>();
        var refused = new List<RefusedFile>();
        foreach (var path in paths.Distinct(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path.TrimEnd('/', '\\'));
            if (Directory.Exists(path))
            {
                refused.Add(new RefusedFile(name, T("Ordner lassen sich nicht anhängen – nur Dateien.", "Folders cannot be attached – only files.")));
                continue;
            }

            if (!File.Exists(path))
            {
                refused.Add(new RefusedFile(name, T("Die Datei gibt es nicht mehr.", "The file no longer exists.")));
                continue;
            }

            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
                if (AttachmentText.Check(name, stream.Length, count) is { } reason)
                {
                    refused.Add(new RefusedFile(name, reason));
                    continue;
                }

                added.Add(await TaskService.ChangeAsync(session, () => session.Source.AddAttachmentAsync(session.Index, task, name, stream, cancellationToken), cancellationToken));
                count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Attach {task.Id}: {ex.GetType().Name}");
                refused.Add(new RefusedFile(name, T("Die Datei lässt sich nicht lesen oder nicht in die Liste schreiben.", "The file cannot be read or written into the list.")));
            }
        }

        return new AttachResult(added, refused);
    }

    /// <summary>A picture from the clipboard (a screenshot) as <c>Bild 2026-12-15 081500.png</c>.</summary>
    public static async Task<AttachedFile> AddPictureAsync(TaskItem task, byte[] png, CancellationToken cancellationToken = default)
    {
        var session = Writable(task);
        var name = $"{T("Bild", "Picture")} {AppClock.Now:yyyy-MM-dd HHmmss}.png";
        var count = (await session.Source.AttachmentsAsync(session.Index, task.Id, cancellationToken)).Count;
        if (AttachmentText.Check(name, png.LongLength, count) is { } reason)
        {
            throw new BusinessException(reason);
        }

        using var stream = new MemoryStream(png, writable: false);
        return await TaskService.ChangeAsync(session, () => session.Source.AddAttachmentAsync(session.Index, task, name, stream, cancellationToken), cancellationToken);
    }

    /// <summary>Moves an attachment into the trash of the list.</summary>
    public static Task RemoveAsync(AttachedFile attachment, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        EnsureAvailable(session);
        if (!attachment.CanRemove)
        {
            throw new BusinessException(T("Einen Anhang entfernt nur, wer ihn angehängt hat.", "Only the person who added an attachment can remove it."));
        }

        return TaskService.ChangeAsync(session, async () =>
        {
            await session.Source.RemoveAttachmentAsync(session.Index, attachment, cancellationToken);
            return true;
        }, cancellationToken);
    }

    /// <summary>Opens an attachment with the system's program for it; never a program or a script (save it and look at it first).</summary>
    public static async Task OpenAsync(AttachedFile attachment, CancellationToken cancellationToken = default)
    {
        if (AttachmentRules.IsProgram(attachment.Name))
        {
            throw new BusinessException(T("MatDo öffnet keine Programme oder Skripte. Speichere die Datei und prüfe sie, bevor du sie startest.",
                "MatDo does not open programs or scripts. Save the file and check it before you start it."));
        }

        var session = LibraryService.RequireSession();
        var file = await session.Source.LocalFileOfAsync(attachment, cancellationToken);
        FileSystemActions.Open(file);
    }

    /// <summary>A copy of an attachment at <paramref name="target"/> (Speichern unter …; an existing file there is replaced – the dialog asked).</summary>
    public static async Task SaveCopyAsync(AttachedFile attachment, string target, CancellationToken cancellationToken = default)
    {
        var session = LibraryService.RequireSession();
        var file = await session.Source.LocalFileOfAsync(attachment, cancellationToken);
        try
        {
            await Task.Run(() => File.Copy(file, target, overwrite: true), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("„{0}“ lässt sich dort nicht speichern.", "“{0}” cannot be saved there.", attachment.Name));
        }
    }

    private static LibrarySession Writable(TaskItem task)
    {
        var session = LibraryService.RequireSession();
        EnsureAvailable(session);
        session.EnsureWritable();
        if (task.Id.Length == 0 || session.Index.Find<TaskItem>(task.Id) is null)
        {
            throw new BusinessException(T("Speichere die Aufgabe zuerst – dann kannst du Dateien anhängen.", "Save the task first – then you can attach files."));
        }

        return session;
    }

    private static void EnsureAvailable(LibrarySession session)
    {
        if (session.Source.AttachmentsUnavailableReason is { } reason)
        {
            throw new BusinessException(reason);
        }
    }
}
