namespace MatDo.Core.Models;

/// <summary>
/// A file hung on a task as the pages show it (docs/ATTACHMENTS.md). In a folder list it is a file of <c>Anhänge/&lt;task id&gt;/</c> – <see cref="Id"/> is its file
/// name there; in a MatDo list it is an attachment of the server (<see cref="Id"/> its id, the bytes at <c>attachments/{id}</c>). <see cref="AddedBy"/> names who
/// added it where the list knows it; <see cref="CanRemove"/> is false for another person's attachment in MatDo (only one's own can be removed there).
/// </summary>
public sealed record AttachedFile(string TaskId, string Id, string Name, long Size, DateTimeOffset AddedAt, string? AddedBy = null, bool CanRemove = true);

/// <summary>A file that was not attached, and why (too large, a program, unreadable …).</summary>
public sealed record RefusedFile(string Name, string Reason);

/// <summary>What happened to the files given to <c>AttachmentService.AddFilesAsync</c>: the ones that fit are attached, the others named with their reason.</summary>
public sealed record AttachResult(IReadOnlyList<AttachedFile> Added, IReadOnlyList<RefusedFile> Refused);
