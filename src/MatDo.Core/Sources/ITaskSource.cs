using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Core.Sources;

/// <summary>What the quick add sends: the text and the defaults of the page (they lose against the text, as in MatDo's dialog).</summary>
public sealed record QuickAddRequest(string Text, string? ProjectId = null, string? SectionId = null, string? ParentId = null, DateOnly? DueDate = null, string? LabelId = null, TimeOnly? DueTime = null);

/// <summary>A member of a MatDo team project (for the assignee).</summary>
public sealed record ProjectMember(string Id, string Name);

/// <summary>A mark of the quick add in the text: where it stands and what it is (<see cref="TokenKind"/>).</summary>
public sealed record QuickAddMark(int Start, int Length, TokenKind Kind);

/// <summary>What the parser reads from a quick add text, for the live marks and the preview chips.</summary>
public sealed record QuickAddPreview
{
    public string Content { get; init; } = "";

    public DateOnly? DueDate { get; init; }

    public TimeOnly? DueTime { get; init; }

    /// <summary>How long the task takes, in minutes ("30 Min.", "9–10:30").</summary>
    public int? DurationMinutes { get; init; }

    public string? Recurrence { get; init; }

    public string? RecurrenceText { get; init; }

    public int? Priority { get; init; }

    public string? ProjectName { get; init; }

    public string? SectionName { get; init; }

    public IReadOnlyList<string> Labels { get; init; } = [];

    public DateOnly? DeadlineDate { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<QuickAddMark> Marks { get; init; } = [];
}

/// <summary>
/// Where the records of a list live and how MatDo reaches them: a folder (this computer, a drive, a NAS share, the local copy of the MatCloud list) or a
/// MatDo server. The business layer talks only to this; it checks every rule before, the source keeps what it was given (a MatDo server checks again and
/// follows its own rules of checking off).
/// </summary>
internal interface ITaskSource : IDisposable
{
    Library Library { get; }

    /// <summary>The folder of the list on this computer (a folder list), null for MatDo.</summary>
    string? Root { get; }

    /// <summary>Whether records can be changed (a read-only share, a list of a newer MatDo, a signed-out MatDo list).</summary>
    bool CanWrite { get; }

    /// <summary>The server parses, checks off and keeps the history itself (MatDo); MatDo only asks.</summary>
    bool IsServer { get; }

    /// <summary>The list keeps how long a task takes and the time of one occurrence (the timeline of Heute): every folder list; a MatDo server that says so.</summary>
    bool PlansDays { get; }

    /// <summary>The person of this computer in a MatDo list (the assignee of a team task taken into the day); null elsewhere.</summary>
    string? PersonId { get; }

    /// <summary>Why the list cannot be written (null when it can): read only, signed out.</summary>
    string? ReadOnlyReason { get; }

    /// <summary>Connects (mounts the share, checks the server) and makes the list's own folder and its inbox when it is new.</summary>
    Task OpenAsync(LibraryIndex index, CancellationToken cancellationToken);

    /// <summary>Brings the index up to date with the whole list.</summary>
    Task<ScanResult> ScanAsync(LibraryIndex index, IProgress<WorkProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Takes what other computers changed since the last call (their journals, MatDo's change feed); true when something changed.</summary>
    Task<bool> PollAsync(LibraryIndex index, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a record: a new one (<paramref name="original"/> null), or a change of <paramref name="original"/> – when the list has another revision now,
    /// the save merges per field (<see cref="TaskRules.Merge{T}"/>). Returns the record as saved and puts it into the index.
    /// </summary>
    Task<T> SaveAsync<T>(LibraryIndex index, T record, T? original, string summary, CancellationToken cancellationToken)
        where T : class, ITaskRecord;

    /// <summary>Moves a record into the trash of the list (a task with its sub-tasks; a project with its tasks).</summary>
    Task DeleteAsync(LibraryIndex index, ITaskRecord record, CancellationToken cancellationToken);

    /// <summary>Checks a task off (<see cref="TaskRules.Complete"/>, the server's rules in MatDo) and returns it as it is now.</summary>
    Task<TaskItem> CompleteAsync(LibraryIndex index, TaskItem task, CancellationToken cancellationToken);

    /// <summary>Takes back the newest check-off.</summary>
    Task<TaskItem> ReopenAsync(LibraryIndex index, TaskItem task, CancellationToken cancellationToken);

    /// <summary>The order of tasks within one list (the ids in their new order).</summary>
    Task ReorderAsync(LibraryIndex index, IReadOnlyList<string> taskIds, CancellationToken cancellationToken);

    Task<TaskItem> AddCommentAsync(LibraryIndex index, TaskItem task, string text, string author, CancellationToken cancellationToken);

    Task<TaskItem> DeleteCommentAsync(LibraryIndex index, TaskItem task, string commentId, CancellationToken cancellationToken);

    /// <summary>Why the list takes no attachments (null when it does): the MatCloud list does not carry them yet, nor a MatDo server without the feature (docs/ATTACHMENTS.md).</summary>
    string? AttachmentsUnavailableReason { get; }

    /// <summary>The attachments of a task, oldest first (empty where the list has none).</summary>
    Task<IReadOnlyList<AttachedFile>> AttachmentsAsync(LibraryIndex index, string taskId, CancellationToken cancellationToken);

    /// <summary>Attaches the bytes of <paramref name="content"/> as <paramref name="name"/> (made safe; a taken name gets a number); the rules were checked before.</summary>
    Task<AttachedFile> AddAttachmentAsync(LibraryIndex index, TaskItem task, string name, Stream content, CancellationToken cancellationToken);

    /// <summary>Moves an attachment into the trash of the list.</summary>
    Task RemoveAttachmentAsync(LibraryIndex index, AttachedFile attachment, CancellationToken cancellationToken);

    /// <summary>The file of an attachment on this computer, to open or copy.</summary>
    Task<string> LocalFileOfAsync(AttachedFile attachment, CancellationToken cancellationToken);

    /// <summary>The settings (keywords) of the list; MatDo keeps them itself (read only here).</summary>
    Task<ListSettings> SaveSettingsAsync(LibraryIndex index, ListSettings settings, CancellationToken cancellationToken);

    /// <summary>The quick add of the server (MatDo: its parser, the person's keywords); null when MatDo parses itself.</summary>
    Task<TaskItem?> QuickAddAsync(LibraryIndex index, QuickAddRequest request, CancellationToken cancellationToken);

    /// <summary>What the server's parser reads (MatDo); null when MatDo parses itself.</summary>
    Task<QuickAddPreview?> ParseAsync(string text, CancellationToken cancellationToken);

    /// <summary>The members of a team project (MatDo); empty elsewhere.</summary>
    Task<IReadOnlyList<ProjectMember>> MembersAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>The server told that something changed elsewhere (MatDo's events): the list looks at its change feed now.</summary>
    event EventHandler? RemoteChanged;

    /// <summary>The server no longer knows this computer (401): the list is signed out.</summary>
    event EventHandler? SignedOut;

    /// <summary>The history of a record (the journals of every computer; MatDo: none here, the check-offs of the task are its history).</summary>
    IReadOnlyList<JournalEntry> HistoryOf(string id);
}
