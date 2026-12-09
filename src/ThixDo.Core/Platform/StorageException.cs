namespace ThixDo.Core.Platform;

/// <summary>Why the place of a list cannot be used.</summary>
public enum StorageErrorKind
{
    Unknown = 0,

    /// <summary>The server, the share or the folder cannot be reached (offline, wrong address).</summary>
    Unreachable = 1,

    /// <summary>The user name or the password is wrong.</summary>
    Authentication = 2,

    /// <summary>Signed in, but not allowed to read or write there.</summary>
    AccessDenied = 3,
}

/// <summary>The place of a list (a folder, a share, a MatDo server) cannot be used; the message is German and meant for the user.</summary>
public sealed class StorageException(StorageErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public StorageErrorKind Kind { get; } = kind;
}
