namespace MatDo.Core.Models;

/// <summary>Where the tasks of a list live (docs/CONCEPT.md › Where a list lives).</summary>
public enum LibraryKind
{
    /// <summary>A folder of this computer, an external drive or a share the system has mounted already (<c>\\nas\buero</c>, <c>/Volumes/Buero</c>).</summary>
    Folder = 0,

    /// <summary>A share of a NAS over SMB with its own sign-in: MatDo connects it itself (Windows: a network connection, macOS: a mount).</summary>
    NetworkShare = 1,

    /// <summary>A MatDo server: the tasks stay there, MatDo reads and changes them through MatDo's app API (docs/MATDO-API.md).</summary>
    MatDo = 2,

    /// <summary>
    /// The ThixCloud list of the account (an account has one). On a MatCloud with MatDo's module it is a MatDo list there (<see cref="Library.IsOnMatCloud"/>:
    /// MatDo's app API at <c>&lt;cloud&gt;/api/v1/do</c> with the device token of the cloud); on an older MatCloud a folder on this computer in the format
    /// that the general sync keeps the same on every device, record by record (CloudRecordMirror). docs/FORMAT.md › ThixCloud.
    /// </summary>
    Cloud = 3,
}

/// <summary>
/// A list (a library of tasks): the place where the projects, labels and tasks of a person live – a folder of readable JSON files with the list's own
/// data in <c>.thixdo/</c> (docs/FORMAT.md), the ThixCloud or a MatDo server. The definition travels through the ThixCloud (without a password or token,
/// which stay protected on each computer).
/// </summary>
public sealed record Library
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    /// <summary><see cref="LibraryKind.Folder"/> and <see cref="LibraryKind.Cloud"/>: the folder (absolute path or UNC path).</summary>
    public string FolderPath { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the share as <c>\\server\share\path</c> or <c>smb://server/share/path</c>.</summary>
    public string ShareAddress { get; init; } = "";

    /// <summary><see cref="LibraryKind.NetworkShare"/>: the user name of the share (empty: as guest or with the sign-in of the system).</summary>
    public string UserName { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatDo"/>: the address of the MatDo server; <see cref="LibraryKind.Cloud"/>: the MatCloud once the list is MatDo's there.</summary>
    public string ServerUrl { get; init; } = "";

    /// <summary><see cref="LibraryKind.MatDo"/> and a cloud list on MatCloud: the account that signed this computer in (shown, not secret).</summary>
    public string AccountName { get; init; } = "";

    /// <summary>A password or a token is kept for it on this computer (never in the cloud).</summary>
    public bool HasSecret { get; init; }

    public DateTimeOffset CreateDate { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    /// <summary>
    /// The ThixCloud list is a MatDo list on the MatCloud (its module answered <c>GET /api/v1/do/me</c> and this computer moved its copy there once):
    /// no folder, no mirror – MatDo's app API at <see cref="ServerUrl"/>.
    /// </summary>
    public bool IsOnMatCloud => Kind == LibraryKind.Cloud && ServerUrl.Length > 0;

    /// <summary>The place in words (the folder, the share, the server).</summary>
    public string Address => Kind switch
    {
        LibraryKind.Cloud when IsOnMatCloud => ServerUrl,
        LibraryKind.Folder or LibraryKind.Cloud => FolderPath,
        LibraryKind.NetworkShare => ShareAddress,
        _ => ServerUrl,
    };
}

/// <summary>A library as the list of libraries shows it: the definition and what this computer knows about it now.</summary>
public sealed record LibrarySummary(Library Library, int TaskCount, DateTimeOffset? LastScan, bool IsCurrent);
