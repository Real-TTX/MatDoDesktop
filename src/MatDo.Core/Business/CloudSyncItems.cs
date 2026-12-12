using System.Text.Json;
using MatCloud.Contract;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Core.Business;

/// <summary>
/// MatDo's items in the general sync of MatCloud (app <see cref="AppId"/>, docs/FORMAT.md › ThixCloud): collection "libraries" (key = the GUID, data =
/// the definition of a folder, NAS or MatDo list – never the password or the token, which stay on each computer; the ThixCloud list itself is not in it)
/// and the records of the ThixCloud list (<see cref="CloudRecordMirror"/>) while it is mirrored – on a MatCloud with MatDo's module the list is MatDo's there
/// (<see cref="CloudListMove"/>) and <c>libraries</c> is the only collection. Deleting is a tombstone. The last writer wins by UpdatedAt (MatCloud's rule).
/// </summary>
internal static class CloudSyncItems
{
    /// <summary>MatDo's app id in MatCloud.</summary>
    public const string AppId = CloudApps.Do;

    public const string Libraries = "libraries";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The table of a pending row.</summary>
    public static string TableOf(PendingRow row) => row.Kind;

    /// <summary>The item for a pending row (null when the row is gone meanwhile or too large for the cloud).</summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = Libraries, Key = row.Id.ToString("D"), UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        if (AppStore.FindLibrary(row.Id, out _) is { Kind: LibraryKind.Cloud })
        {
            return null; // the ThixCloud list is the account's own: its records travel, not its definition
        }

        var data = LibraryData(row.Id);
        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = Libraries, Key = row.Id.ToString("D"), Data = data, UpdatedAt = row.ClientUpdateDate };
    }

    /// <summary>Applies an item of the cloud here (when it is newer than what this computer has).</summary>
    public static void Apply(SyncItemDto item)
    {
        if (CloudRecordMirror.Collections.Contains(item.Collection))
        {
            CloudRecordMirror.Apply(item);
            return;
        }

        if (item.Collection != Libraries || !Guid.TryParse(item.Key, out var id))
        {
            return;
        }

        var local = AppStore.ClientUpdateDate(AppStore.LibraryTable, id);
        if (local is { } known && known >= item.UpdatedAt)
        {
            return;
        }

        try
        {
            if (item.IsDeleted || item.Data is null)
            {
                if (local is not null)
                {
                    LibraryService.ApplyRemoteDelete(id);
                }

                return;
            }

            var data = JsonSerializer.Deserialize<LibraryDto>(item.Data, Json) ?? throw new JsonException("empty");
            if (!Enum.IsDefined(data.Kind) || data.Kind == LibraryKind.Cloud)
            {
                return; // a kind of a newer MatDo: it stays in the cloud until this computer knows it
            }

            LibraryService.ApplyRemote(new Library
            {
                Id = id,
                Name = data.Name,
                Kind = data.Kind,
                FolderPath = data.FolderPath ?? "",
                ShareAddress = data.ShareAddress ?? "",
                UserName = data.UserName ?? "",
                ServerUrl = data.ServerUrl ?? "",
                AccountName = data.AccountName ?? "",
                CreateDate = data.CreateDate ?? item.UpdatedAt,
                UpdateDate = item.UpdatedAt,
            });
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NotSupportedException)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read ({exception.GetType().Name})");
        }
    }

    private static string? LibraryData(Guid id)
    {
        var library = AppStore.FindLibrary(id, out var isDeleted);
        if (library is null || isDeleted)
        {
            return null;
        }

        // the folder of a cloud library is this computer's own choice: the others choose theirs
        var folder = library.Kind == LibraryKind.Cloud ? null : library.FolderPath;
        return JsonSerializer.Serialize(new LibraryDto(library.Name, library.Kind, folder, library.ShareAddress, library.UserName, library.ServerUrl,
            library.AccountName, library.CreateDate), Json);
    }

    private sealed record LibraryDto(string Name, LibraryKind Kind, string? FolderPath, string? ShareAddress, string? UserName, string? ServerUrl,
        string? AccountName, DateTimeOffset? CreateDate);
}
