namespace MatDo.Core.Business;

/// <summary>
/// The limits of attachments in words: the rules are MatDo.Domain's (<see cref="AttachmentRules"/>: 25 MB a file, 50 a task, no programs or scripts – the
/// same for a folder list and a MatDo server), the sentences this app's.
/// </summary>
public static class AttachmentText
{
    /// <summary>Why a file cannot be attached (null: it can): <paramref name="attached"/> is how many the task carries already.</summary>
    public static string? Check(string name, long size, int attached) => AttachmentRules.Check(name, size, attached) is { } problem ? Message(problem) : null;

    /// <summary>A problem of the domain as the sentence the page shows.</summary>
    public static string Message(AttachmentProblem problem) => problem switch
    {
        AttachmentProblem.Program => T("Programme und Skripte lassen sich nicht anhängen.", "Programs and scripts cannot be attached."),
        AttachmentProblem.TooLarge => F("Die Datei ist zu groß (höchstens {0}).", "The file is too large (at most {0}).", Format.Bytes(AttachmentRules.MaxBytes)),
        AttachmentProblem.TooMany => F("Eine Aufgabe trägt höchstens {0} Anhänge.", "A task carries at most {0} attachments.", AttachmentRules.MaxPerTask),
        AttachmentProblem.Empty => T("Die Datei ist leer.", "The file is empty."),
        AttachmentProblem.Quota => T("Für diese Datei ist in MatDo kein Platz mehr (deine Anhänge belegen schon fast alles).", "There is no room left in MatDo for this file (your attachments take up almost everything)."),
        _ => T("Die Datei hat keinen Namen.", "The file has no name."),
    };
}
