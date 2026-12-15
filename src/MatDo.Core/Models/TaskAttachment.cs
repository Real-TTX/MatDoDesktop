namespace MatDo.Core.Models;

/// <summary>
/// A file hung on a task (docs/ATTACHMENTS.md). In a folder list it is a file of <c>Anhänge/&lt;task id&gt;/</c> – <see cref="Id"/> is its file name there; a later
/// MatDo server would give its own id.
/// </summary>
public sealed record TaskAttachment(string TaskId, string Id, string Name, long Size, DateTimeOffset AddedAt);

/// <summary>A file that was not attached, and why (too large, a program, unreadable …).</summary>
public sealed record RefusedFile(string Name, string Reason);

/// <summary>What happened to the files given to <c>AttachmentService.AddFilesAsync</c>: the ones that fit are attached, the others named with their reason.</summary>
public sealed record AttachResult(IReadOnlyList<TaskAttachment> Added, IReadOnlyList<RefusedFile> Refused);
