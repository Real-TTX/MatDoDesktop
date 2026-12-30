using System.Globalization;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Platform;
using MatDo.Core.Sources;

namespace MatDo.Core.Business;

/// <summary>What the open library is doing.</summary>
public enum LibraryState
{
    /// <summary>No library is open (none defined, or none chosen).</summary>
    None = 0,
    Opening = 1,
    Scanning = 2,
    Ready = 3,

    /// <summary>The place cannot be reached (NAS off, server away): the index still shows what it knew.</summary>
    Offline = 4,
}

public sealed record LibraryStatus(LibraryState State, string Message, WorkProgress? Progress = null);

/// <summary>What a person enters for a list (the page Liste). A password or token of null keeps the one that is saved.</summary>
public sealed record LibraryInput
{
    public Guid? Id { get; init; }

    public string Name { get; init; } = "";

    public LibraryKind Kind { get; init; }

    public string FolderPath { get; init; } = "";

    public string ShareAddress { get; init; } = "";

    public string UserName { get; init; } = "";

    public string? Password { get; init; }

    public string ServerUrl { get; init; } = "";

    /// <summary>The token of this computer in MatDo (<c>mdo_…</c>): what the sign-in in the browser gave (<see cref="LibraryService.WaitForMatDoSignInAsync"/>).</summary>
    public string? Token { get; init; }

    public string AccountName { get; init; } = "";
}

/// <summary>
/// The lists of this computer and the one that is open. Opening a list connects to its place, brings the index up to date (scan) and then looks for changes
/// of other computers every few seconds (<see cref="AppSettings.WatchIntervalSeconds"/>; a MatDo list: its change feed every 30 s and at once on its events)
/// and scans the whole list again every two minutes. The definitions travel through the MatCloud (without passwords and tokens).
/// </summary>
public static class LibraryService
{
    private static readonly TimeSpan FullScanInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ServerPollInterval = TimeSpan.FromSeconds(30);
    private static readonly Lock Gate = new();
    private static readonly SemaphoreSlim ScanGate = new(1, 1);
    private static LibrarySession? _session;
    private static LibraryStatus _status = new(LibraryState.None, T("Keine Liste geöffnet", "No list open"));

    /// <summary>Another library was opened or the open one was closed (any thread).</summary>
    public static event EventHandler? CurrentChanged;

    /// <summary>Records of the open library changed (a scan, another computer, a change here) (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>The list of libraries changed (saved, deleted, from the cloud) (any thread).</summary>
    public static event EventHandler? ListChanged;

    public static event EventHandler<LibraryStatus>? StatusChanged;

    public static LibraryStatus Status => _status;

    public static Library? Current => _session?.Library;

    /// <summary>The open list keeps how long a task takes (a MatDo before the timeline does not): its pages offer the length and the timeline of Heute.</summary>
    public static bool PlansDays => Session?.Source.PlansDays ?? false;

    public static bool CanWrite => _session?.Source.CanWrite == true;

    /// <summary>The open list is a MatDo server (it parses, checks off and keeps the history itself).</summary>
    public static bool IsServer => _session?.Source.IsServer == true;

    /// <summary>Why the open list cannot be changed (read only, signed out), null when it can.</summary>
    public static string? ReadOnlyReason => _session?.Source.ReadOnlyReason;

    /// <summary>The folder of the open list on this computer (null for MatDo).</summary>
    public static string? CurrentRoot => _session?.Source.Root;

    /// <summary>Grows with every change of the open library's index.</summary>
    public static long Version => _session?.Index.Version ?? 0;

    public static IReadOnlyList<Library> List() => AppStore.LoadLibraries();

    public static Library? Find(Guid id) => AppStore.FindLibrary(id, out var isDeleted) is { } library && !isDeleted ? library : null;

    /// <summary>The libraries with what this computer knows of them (the number of records of the open one, the last scan).</summary>
    public static IReadOnlyList<LibrarySummary> Summaries()
    {
        var current = _session;
        return [.. List().Select(library =>
        {
            if (current?.Library.Id == library.Id)
            {
                var lastScan = DateTimeOffset.TryParse(current.Index.GetState("last-scan"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : (DateTimeOffset?)null;
                return new LibrarySummary(library, current.Index.All<TaskItem>().Count(task => !task.IsCompleted), lastScan, true);
            }

            return new LibrarySummary(library, -1, null, false);
        })];
    }

    /// <summary>The folder the cloud list gets on this computer (Dokumente/MatDo/&lt;name&gt;).</summary>
    public static string DefaultCloudFolder(string name) => Path.Combine(
        AppPaths.HasOverride ? Path.Combine(AppPaths.DataDirectory, "Listen") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MatDo"),
        Files.LibraryLayout.SafeName(name.Trim().Length == 0 ? "MatCloud" : name.Trim(), "liste"));

    // ---- Create, change, delete ------------------------------------------------------------------------------------

    public static Library Save(LibraryInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureLibraryKindAllowed(input.Kind);
        var existing = input.Id is { } id ? Find(id) ?? throw new BusinessException(T("Diese Liste gibt es nicht mehr.", "This list no longer exists.")) : null;
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Gib der Liste einen Namen.", "Give the list a name."), nameof(LibraryInput.Name));
        }

        if (name.Length > 80)
        {
            throw new BusinessException(T("Der Name ist zu lang (höchstens 80 Zeichen).", "The name is too long (at most 80 characters)."), nameof(LibraryInput.Name));
        }

        if (List().Any(library => library.Id != existing?.Id && library.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Eine Liste „{0}“ gibt es schon.", "A list “{0}” already exists.", name), nameof(LibraryInput.Name));
        }

        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException(T("Diese Art von Liste gibt es nicht.", "This kind of list does not exist."), nameof(LibraryInput.Kind));
        }

        if (existing is not null && existing.Kind != input.Kind)
        {
            throw new BusinessException(T("Die Art einer Liste lässt sich nicht ändern. Lege eine neue an.", "The kind of a list cannot be changed. Create a new one."), nameof(LibraryInput.Kind));
        }

        var folder = input.FolderPath.Trim();
        var share = input.ShareAddress.Trim();
        var server = input.ServerUrl.Trim().TrimEnd('/');
        string? secret = null;
        switch (input.Kind)
        {
            case LibraryKind.Folder:
                if (!Path.IsPathFullyQualified(folder))
                {
                    throw new BusinessException(T("Wähle einen Ordner (ein vollständiger Pfad, z. B. D:\\Büro oder \\\\nas\\buero).", "Choose a folder (a full path, e.g. D:\\Office or \\\\nas\\office)."), nameof(LibraryInput.FolderPath));
                }

                if (!Directory.Exists(folder))
                {
                    throw new BusinessException(F("Den Ordner „{0}“ gibt es nicht oder er ist nicht erreichbar.", "The folder “{0}” does not exist or cannot be reached.", folder), nameof(LibraryInput.FolderPath));
                }

                break;
            case LibraryKind.Cloud:
                AccessPolicy.EnsureCloudAllowed();
                if (!CloudSyncService.IsConnected)
                {
                    throw new BusinessException(T("Verbinde MatDo zuerst mit der MatCloud (Einstellungen › MatCloud).", "Connect MatDo to MatCloud first (Settings › MatCloud)."), nameof(LibraryInput.Kind));
                }

                if (existing is null && List().Any(library => library.Kind == LibraryKind.Cloud))
                {
                    throw new BusinessException(T("Ein Konto hat eine MatCloud-Liste – sie ist schon da.", "An account has one MatCloud list – it is already here."), nameof(LibraryInput.Kind));
                }

                if (existing is { IsOnMatCloud: true })
                {
                    folder = ""; // a MatDo list on the MatCloud: no folder of its own any more
                    break;
                }

                folder = folder.Length == 0 ? existing?.FolderPath ?? DefaultCloudFolder(name) : folder;
                if (existing is not null && !string.Equals(Path.GetFullPath(folder), Path.GetFullPath(existing.FolderPath), StringComparison.OrdinalIgnoreCase))
                {
                    // the cloud knows which files this computer sent from that folder: another folder would look like everything deleted
                    throw new BusinessException(T("Der Ordner der MatCloud-Liste lässt sich nicht ändern. Entferne die Liste auf diesem Computer und lege sie mit dem neuen Ordner wieder an.", "The folder of the MatCloud list cannot be changed. Remove the list on this computer and add it again with the new folder."), nameof(LibraryInput.FolderPath));
                }
                if (!Path.IsPathFullyQualified(folder))
                {
                    throw new BusinessException(T("Wähle einen Ordner auf diesem Computer für die Kopie der Liste.", "Choose a folder on this computer for the copy of the list."), nameof(LibraryInput.FolderPath));
                }

                break;
            case LibraryKind.NetworkShare:
                if (NetworkShares.Parse(share) is null)
                {
                    throw new BusinessException(T("Gib die Freigabe als \\\\server\\freigabe\\ordner oder smb://server/freigabe/ordner an.", "Enter the share as \\\\server\\share\\folder or smb://server/share/folder."), nameof(LibraryInput.ShareAddress));
                }

                secret = input.Password;
                break;
            case LibraryKind.MatDo:
                if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    throw new BusinessException(T("Gib die Adresse von MatDo an (https://…).", "Enter the address of MatDo (https://…)."), nameof(LibraryInput.ServerUrl));
                }

                if (existing is null && string.IsNullOrWhiteSpace(input.Token))
                {
                    throw new BusinessException(SignInFirst, nameof(LibraryInput.Token));
                }

                if (input.Token is { Length: > 0 } token && !token.Trim().StartsWith("mdo_", StringComparison.Ordinal))
                {
                    throw new BusinessException(T("Ein Zugang von MatDo beginnt mit „mdo_“.", "An access key of MatDo starts with “mdo_”."), nameof(LibraryInput.Token));
                }

                secret = input.Token?.Trim();
                break;
        }

        var now = AppClock.Now;
        var library = new Library
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            Name = name,
            Kind = input.Kind,
            FolderPath = input.Kind is LibraryKind.Folder or LibraryKind.Cloud ? folder : "",
            ShareAddress = input.Kind == LibraryKind.NetworkShare ? share : "",
            UserName = input.Kind == LibraryKind.NetworkShare ? input.UserName.Trim() : "",
            ServerUrl = input.Kind == LibraryKind.MatDo ? server : existing is { IsOnMatCloud: true } ? existing.ServerUrl : "",
            AccountName = input.Kind == LibraryKind.MatDo ? input.AccountName.Trim() : existing is { IsOnMatCloud: true } ? existing.AccountName : "",
            HasSecret = secret is not null ? secret.Length > 0 : existing?.HasSecret ?? false,
            CreateDate = existing?.CreateDate ?? now,
            UpdateDate = now,
        };

        var protectedSecret = secret is null ? null : secret.Length == 0 ? "" : TokenStore.Save(SecretAccount(library.Id), secret);
        AppStore.SaveLibrary(library, protectedSecret);
        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
        return library;
    }

    /// <summary>Removes a list from this computer and the cloud. The tasks and everything in the list's folder stay where they are.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var library = Find(id) ?? throw new BusinessException(T("Diese Liste gibt es nicht mehr.", "This list no longer exists."));
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: CloudSyncService.IsConnected);
        ForgetIndex(id);
        if (SettingsService.Get().CurrentLibraryId == library.Id)
        {
            SettingsService.Remember(settings => settings with { CurrentLibraryId = null });
        }

        ListChanged?.Invoke(null, EventArgs.Empty);
        CloudSyncService.Kick();
    }

    // ---- MatDo -----------------------------------------------------------------------------------------------------

    private static string SignInFirst => T("Melde diesen Computer bei MatDo an: „Im Browser anmelden“.", "Sign this computer in to MatDo: “Sign in in the browser”.");

    /// <summary>
    /// Starts the sign-in of this computer in MatDo: MatDo answers a code; the person opens <see cref="MatDoDeviceStart.VerificationUrl"/> in the browser
    /// (signed in to MatDo as always) and allows this computer for their account. No key is copied by hand.
    /// </summary>
    public static async Task<MatDoDeviceStart> StartMatDoSignInAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var url = CheckMatDoUrl(serverUrl);
        using var client = MatDoClient.Create(url, null);
        try
        {
            return await client.StartDeviceSignInAsync(AppInfo.MachineName, cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message, nameof(LibraryInput.ServerUrl));
        }
    }

    /// <summary>Waits until the person allowed this computer in the browser (or it expired, or they said no) and returns its token.</summary>
    public static async Task<MatDoDeviceToken> WaitForMatDoSignInAsync(string serverUrl, MatDoDeviceStart start, CancellationToken cancellationToken = default)
    {
        using var client = MatDoClient.Create(CheckMatDoUrl(serverUrl), null);
        var until = DateTime.UtcNow.AddSeconds(Math.Max(30, start.ExpiresIn));
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(SignInPollInterval ?? TimeSpan.FromSeconds(Math.Clamp(start.Interval, 1, 10)), cancellationToken);
            try
            {
                if (await client.PollDeviceSignInAsync(start.DeviceCode, cancellationToken) is { } token)
                {
                    return token;
                }
            }
            catch (StorageException ex) when (ex.Kind == StorageErrorKind.Unreachable)
            {
                // a short break of the network: ask again
            }
            catch (StorageException ex)
            {
                throw new BusinessException(ex.Message, nameof(LibraryInput.Token));
            }
        }

        throw new BusinessException(T("Die Anmeldung ist abgelaufen. Bitte noch einmal.", "The sign-in has expired. Please try again."), nameof(LibraryInput.Token));
    }

    /// <summary>Tests ask without the pause of MatDo's interval.</summary>
    internal static TimeSpan? SignInPollInterval { get; set; }

    /// <summary>Asks a MatDo server with a token who the person is (its app API answers and the token is valid).</summary>
    public static async Task<MatDoMe> CheckMatDoAsync(string serverUrl, string token, CancellationToken cancellationToken = default)
    {
        var url = CheckMatDoUrl(serverUrl);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new BusinessException(SignInFirst, nameof(LibraryInput.Token));
        }

        using var client = MatDoClient.Create(url, token.Trim());
        try
        {
            return await client.MeAsync(cancellationToken);
        }
        catch (StorageException ex)
        {
            throw new BusinessException(ex.Message, ex.Kind == StorageErrorKind.Unreachable ? nameof(LibraryInput.ServerUrl) : nameof(LibraryInput.Token));
        }
    }

    /// <summary>MatDo's web UI of a MatDo list (its start page at the server address; on the MatCloud <c>&lt;cloud&gt;/Do/</c>); null for the other kinds.</summary>
    public static string? WebUrl(Library library) => library.Kind == LibraryKind.MatDo ? WebUrl(library.ServerUrl)
        : library.IsOnMatCloud && WebUrl(library.ServerUrl) is { } cloud ? cloud + "Do/" // MatDo's pages on the MatCloud
        : null;

    /// <summary>The page of a task of the open MatDo list in MatDo's web UI (<c>&lt;server&gt;/Tasks/Edit?id=47</c>); null elsewhere and for a task MatDo does not know yet.</summary>
    public static string? WebUrlOf(TaskItem task)
        => Current is { } library && WebUrl(library) is { } server && task.Id.Length > 0 && task.Id.All(char.IsAsciiDigit) ? $"{server}Tasks/Edit?id={task.Id}" : null;

    /// <summary>MatDo's web UI at an address as typed (the form before saving); null while it is no http(s) address.</summary>
    public static string? WebUrl(string serverUrl)
    {
        var url = serverUrl.Trim().TrimEnd('/');
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https") && uri.Host.Length > 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? url + "/"
            : null;
    }

    private static string CheckMatDoUrl(string serverUrl)
    {
        AccessPolicy.EnsureLibraryKindAllowed(LibraryKind.MatDo);
        var url = serverUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new BusinessException(T("Gib die Adresse von MatDo an (https://…).", "Enter the address of MatDo (https://…)."), nameof(LibraryInput.ServerUrl));
        }

        return url;
    }

    // ---- Open, scan, watch -----------------------------------------------------------------------------------------

    /// <summary>
    /// Opens a library (null: the one of last time, else the first) and starts the scan and the watching in the background. False when there is no library;
    /// a place that cannot be reached leaves the library open with what its index knows (<see cref="LibraryState.Offline"/>).
    /// </summary>
    public static async Task<bool> OpenAsync(Guid? id = null, CancellationToken cancellationToken = default)
    {
        var libraries = List();
        var wanted = id ?? SettingsService.Get().CurrentLibraryId;
        var library = libraries.FirstOrDefault(item => item.Id == wanted) ?? libraries.FirstOrDefault();
        if (library is null)
        {
            Close();
            return false;
        }

        AccessPolicy.EnsureLibraryKindAllowed(library.Kind);
        if (library.HasSecret || library.IsOnMatCloud)
        {
            await (library.IsOnMatCloud ? CloudSyncService.UnlockAsync() : TokenStore.UnlockAsync(SecretAccount(library.Id))); // Linux: a closed keyring asks for its password first, and the window goes on meanwhile
        }

        if (_session?.Library.Id == library.Id && _session.Library == library)
        {
            return true;
        }

        Close();
        var isLocked = library.IsOnMatCloud ? CloudSyncService.IsLocked : library.HasSecret && TokenStore.IsLocked(SecretAccount(library.Id)); // nobody opened it: whatever the server says, nobody was signed out
        var source = CreateSource(library);
        var session = new LibrarySession(library, source);
        lock (Gate)
        {
            _session = session;
        }

        SettingsService.Remember(settings => settings with { CurrentLibraryId = library.Id });
        SetStatus(new LibraryStatus(LibraryState.Opening, F("„{0}“ wird geöffnet …", "Opening “{0}” …", library.Name)));
        CurrentChanged?.Invoke(null, EventArgs.Empty);

        try
        {
            source.RemoteChanged += (_, _) => _ = PollQuietlyAsync(session);
            source.SignedOut += (_, _) =>
            {
                if (library.Kind == LibraryKind.Cloud && !isLocked)
                {
                    // the token of the MatCloud list is the device token of the cloud: the connection is signed out, as the MatCloud page shows
                    CloudSyncService.DeviceRemoved();
                }

                if (ReferenceEquals(_session, session))
                {
                    SetStatus(new LibraryStatus(LibraryState.Offline, isLocked ? KeyringLocked : source.ReadOnlyReason ?? MatDoClient.SignedOutMessage));
                    Changed?.Invoke(null, EventArgs.Empty);
                }
            };
            await source.OpenAsync(session.Index, cancellationToken);
            SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, isLocked ? KeyringLocked : ex.Message));
        }

        Changed?.Invoke(null, EventArgs.Empty);
        if (WatchesInBackground)
        {
            _ = Task.Run(() => WatchAsync(session), CancellationToken.None);
        }
        return true;
    }

    /// <summary>Closes the open library (the index stays for the next time).</summary>
    public static void Close()
    {
        LibrarySession? session;
        lock (Gate)
        {
            session = _session;
            _session = null;
        }

        if (session is null)
        {
            return;
        }

        session.Index.Save();
        session.Dispose();
        SetStatus(new LibraryStatus(LibraryState.None, T("Keine Liste geöffnet", "No list open")));
        CurrentChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Checks the whole library now (new, changed and removed files); a scan that runs already is waited for first.</summary>
    public static async Task<ScanResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        var session = RequireSession();
        await ScanGate.WaitAsync(cancellationToken);
        try
        {
            if (!ReferenceEquals(_session, session))
            {
                return ScanResult.None; // another library was opened meanwhile
            }

            if (_status.State == LibraryState.Offline)
            {
                await session.Source.OpenAsync(session.Index, cancellationToken);
            }

            var progress = new Progress<WorkProgress>(step => SetStatus(new LibraryStatus(LibraryState.Scanning,
                step.Total > 0 ? F("{0} von {1} Dateien gelesen", "{0} of {1} files read", Format.Count(step.Done), Format.Count(step.Total)) : T("Liste wird geprüft …", "Checking the list …"), step)));
            if (session.Index.Count == 0)
            {
                SetStatus(new LibraryStatus(LibraryState.Scanning, T("Liste wird gelesen …", "Reading the list …")));
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Stopping);
            var result = await session.Source.ScanAsync(session.Index, progress, linked.Token);
            if (ReferenceEquals(_session, session))
            {
                SetStatus(new LibraryStatus(LibraryState.Ready, Ready(session)));
                if (result.HasChanges)
                {
                    Changed?.Invoke(null, EventArgs.Empty);
                }
            }

            return result;
        }
        catch (StorageException ex)
        {
            SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
            throw new BusinessException(ex.Message);
        }
        catch (OperationCanceledException) when (session.Stopping.IsCancellationRequested)
        {
            return ScanResult.None;
        }
        finally
        {
            ScanGate.Release();
        }
    }

    /// <summary>Looks for changes of other computers now (the watch loop does it every few seconds); true when something changed.</summary>
    public static async Task<bool> PollAsync(CancellationToken cancellationToken = default)
    {
        var session = RequireSession();
        if (!await session.Source.PollAsync(session.Index, cancellationToken))
        {
            return false;
        }

        RaiseChanged();
        return true;
    }

    /// <summary>The loop of an open list: the first scan, then the journals of other computers (MatDo: its change feed), a full scan now and then.</summary>
    private static async Task WatchAsync(LibrarySession session)
    {
        var lastFullScan = DateTimeOffset.MinValue;
        try
        {
            await TryScanAsync();
            lastFullScan = AppClock.UtcNow;
            while (!session.Stopping.IsCancellationRequested)
            {
                var interval = session.Source.IsServer ? ServerPollInterval : TimeSpan.FromSeconds(Math.Max(3, SettingsService.Get().WatchIntervalSeconds));
                await Task.Delay(interval, session.Stopping);
                if (AppClock.UtcNow - lastFullScan > FullScanInterval || _status.State == LibraryState.Offline)
                {
                    await TryScanAsync();
                    lastFullScan = AppClock.UtcNow;
                    continue;
                }

                try
                {
                    if (await session.Source.PollAsync(session.Index, session.Stopping))
                    {
                        RaiseChanged();
                    }
                }
                catch (StorageException ex)
                {
                    SetStatus(new LibraryStatus(LibraryState.Offline, ex.Message));
                }
                catch (IOException ex)
                {
                    Log.Warning($"Watching {session.Library.Id}: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // closed
        }
        catch (ObjectDisposedException)
        {
            // closed while it looked
        }

        async Task TryScanAsync()
        {
            try
            {
                if (ReferenceEquals(_session, session))
                {
                    await ScanAsync(session.Stopping);
                }
            }
            catch (BusinessException)
            {
                // offline: the status says it
            }
        }
    }

    /// <summary>
    /// An open library is watched (first scan, journals of other computers, full scans). The core tests scan themselves: a first scan of the loop that
    /// starts late on a slow machine would otherwise take the files a test is about to scan for.
    /// </summary>
    internal static bool WatchesInBackground { get; set; } = true;

    /// <summary>MatDo told that something changed: the change feed now (no faster than the events come).</summary>
    private static async Task PollQuietlyAsync(LibrarySession session)
    {
        try
        {
            if (ReferenceEquals(_session, session) && await session.Source.PollAsync(session.Index, session.Stopping))
            {
                RaiseChanged();
            }
        }
        catch (Exception ex) when (ex is StorageException or BusinessException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            // the watch loop tries again
        }
    }

    // ---- For the other services and the cloud ----------------------------------------------------------------------

    internal static LibrarySession RequireSession() => _session ?? throw new BusinessException(T("Es ist keine Liste geöffnet.", "No list is open."));

    internal static LibrarySession? Session => _session;

    /// <summary>Tells the pages that the list of lists changed (the cloud list moved into MatDo).</summary>
    internal static void RaiseListChanged() => ListChanged?.Invoke(null, EventArgs.Empty);

    /// <summary>Tells the views that records changed (after a change of this computer).</summary>
    internal static void RaiseChanged()
    {
        RefreshReady();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The count in the status of a ready library follows what the library holds now.</summary>
    private static void RefreshReady()
    {
        if (_session is { } session && _status.State == LibraryState.Ready && Ready(session) is var text && text != _status.Message)
        {
            SetStatus(new LibraryStatus(LibraryState.Ready, text));
        }
    }

    /// <summary>
    /// The MatCloud list of the account on this computer: made when this computer connects to the cloud (an account has one; its records come from the
    /// cloud into the folder <see cref="DefaultCloudFolder"/>).
    /// </summary>
    internal static void EnsureCloudList()
    {
        if (List().Any(library => library.Kind == LibraryKind.Cloud))
        {
            return;
        }

        var now = AppClock.Now;
        AppStore.SaveLibrary(new Library
        {
            Id = Guid.NewGuid(),
            Name = "MatCloud",
            Kind = LibraryKind.Cloud,
            FolderPath = DefaultCloudFolder("MatCloud"),
            CreateDate = now,
            UpdateDate = now,
        }, null, SyncState.LocalOnly);
        ListChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>A library from the cloud (newer than the one here): saved without touching the secret of this computer.</summary>
    internal static void ApplyRemote(Library library)
    {
        var existing = AppStore.FindLibrary(library.Id, out _);

        // a cloud library keeps the folder this computer chose for its copy
        var local = library.Kind == LibraryKind.Cloud
            ? library with { FolderPath = existing?.FolderPath is { Length: > 0 } mine ? mine : DefaultCloudFolder(library.Name) }
            : library;
        AppStore.SaveLibrary(local with { HasSecret = existing?.HasSecret ?? false }, null, SyncState.Synced);
        ListChanged?.Invoke(null, EventArgs.Empty);
        if (_session?.Library.Id == library.Id)
        {
            _ = OpenAsync(library.Id);
        }
    }

    internal static void ApplyRemoteDelete(Guid id)
    {
        if (_session?.Library.Id == id)
        {
            Close();
        }

        TokenStore.Delete(SecretAccount(id));
        AppStore.DeleteLibrary(id, AppClock.Now, keepTombstone: false);
        ForgetIndex(id);
        ListChanged?.Invoke(null, EventArgs.Empty);
    }

    private static ITaskSource CreateSource(Library library)
    {
        if (library.IsOnMatCloud)
        {
            // the MatCloud list on a MatCloud with MatDo's module: MatDo's app API there, with the device token of the cloud connection
            var (cloudUrl, cloudToken) = CloudSyncService.Connection();
            return new MatDoSource(library, MatDoEndpoint.MatCloud(cloudUrl.Length > 0 ? cloudUrl : library.ServerUrl, cloudToken));
        }

        var secret = library.HasSecret ? TokenStore.Read(SecretAccount(library.Id), AppStore.ReadProtectedSecret(library.Id)) : null;
        return library.Kind == LibraryKind.MatDo
            ? new MatDoSource(library, secret)
            : new FolderSource(library, SettingsService.DeviceId(), AppInfo.MachineName, secret);
    }

    private static string Ready(LibrarySession session)
    {
        var count = session.Index.All<TaskItem>().Count(task => !task.IsCompleted);
        return count == 1 ? T("1 offene Aufgabe", "1 open task") : F("{0} offene Aufgaben", "{0} open tasks", Format.Count(count));
    }

    private static void ForgetIndex(Guid id)
    {
        try
        {
            var directory = AppPaths.LibraryDirectory(id);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Index of {id} could not be removed: {ex.Message}");
        }
    }

    private static string SecretAccount(Guid id) => $"library:{id:N}";

    private static string KeyringLocked => T("Schlüsselbund gesperrt – zum Entsperren die App neu starten", "Keyring locked – restart the app to unlock it");

    private static void SetStatus(LibraryStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(null, status);
    }
}
