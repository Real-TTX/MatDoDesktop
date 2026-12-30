using MatCloud.Contract;

using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Core.Business;

public enum CloudState
{
    Off,
    Connecting,
    Online,
    Syncing,
    Offline,
    SignedOut,
}

/// <summary>What the cloud connection does right now (settings page, sidebar, tray).</summary>
public sealed record SyncStatus(CloudState State, string Message, DateTimeOffset? LastSync = null)
{
    public bool IsConnected => State is CloudState.Online or CloudState.Syncing or CloudState.Offline or CloudState.Connecting;
}

/// <summary>
/// The connection to MatCloud (the general sync, see <see cref="SyncContract"/>, app "do"): signing the device in (in the browser or with a password) and
/// out, and one background loop that keeps the lists the same on every device:
///   pull the changes of the account -> push what is newer here (list definitions without their passwords and tokens) -> ask whether the MatCloud has
///   MatDo's module (<see cref="CloudListMove"/>: then the list moves into MatDo once), else push the records of the MatCloud list -> long poll.
/// It reads before it sends, always: MatCloud only compares the time of whole records, so an old state of this computer would go over what others changed
/// meanwhile. A record changed here and elsewhere is merged first (<see cref="CloudRecordMirror"/>). Everything is read again, from the first revision, after a
/// sign-in and when the cloud knows less than this computer has read (its data was deleted, an older backup is back).
/// A local change wakes the loop at once (<see cref="Kick"/>), a change elsewhere ends the long poll. Without network the
/// loop waits and tries again (2 s, 4 s ... 60 s); a removed device (401) signs out.
/// </summary>
public static class CloudSyncService
{
    /// <summary>The cloud a sign-in starts with while none was used yet; a MatCloud of one's own is typed over it.</summary>
    public const string DefaultServerUrl = "https://matcloud.info";

    /// <summary>The addresses of matcloud.info: one cloud with the same accounts.</summary>
    private static readonly string[] PublicHosts = ["matcloud.info", "cloud.thixapps.de", "cloud.bymat.net"];

    private const int LongPollSeconds = 25;

    /// <summary>How often a round reads and sends until nothing is left (what is sent comes back, a push that lost is merged and sent again).</summary>
    private const int MaxPasses = 5;

    /// <summary>The pause when the rounds do not come to an end: something to send every time, or a cloud that is behind again and again.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(15);

    private static string NotConnected => T("Nicht verbunden", "Not connected");

    private static readonly object Gate = new();
    private static CancellationTokenSource? _stop;
    private static CancellationTokenSource _kick = new();
    private static Task? _loop;
    private static SyncStatus _status = new(CloudState.Off, NotConnected);

    /// <summary>Raised when <see cref="Status"/> changes (any thread).</summary>
    public static event EventHandler<SyncStatus>? StatusChanged;

    public static SyncStatus Status => _status;

    public static bool IsConnected => SettingsService.Get().Cloud.IsConnected;

    /// <summary>
    /// Signs this computer in at MatCloud in the browser (works with every account, also one of MatIdentity without a password): MatCloud
    /// answers a code, <paramref name="onCode"/> shows it, <paramref name="openAddress"/> opens the page where the person confirms it; then
    /// this waits until it is confirmed, refused or expired. Returns false when <paramref name="cancellationToken"/> ended the wait. The
    /// token that comes back is kept protected; then everything the account has is read, and what is newer here or missing there goes up.
    /// </summary>
    public static async Task<bool> ConnectInBrowserAsync(string serverUrl, string deviceName, Action<DeviceLinkStart> onCode, Action<string> openAddress,
        CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureCloudAllowed();
        var url = NormalizeServerUrl(serverUrl);
        deviceName = CheckDeviceName(deviceName);
        if (IsConnected)
        {
            await DisconnectAsync();
        }

        SetStatus(new SyncStatus(CloudState.Connecting, T("Warte auf die Bestätigung im Browser …", "Waiting for the confirmation in the browser …")));
        DeviceLoginResponse login;
        try
        {
            using var client = CloudClient.Create(url, null);
            var start = await client.StartLinkAsync(deviceName, cancellationToken);
            onCode(start);
            openAddress(start.VerificationUrl);
            login = await client.WaitForLinkAsync(start, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(new SyncStatus(CloudState.Off, NotConnected));
            return false;
        }
        catch (Exception exception) when (exception is CloudException or HttpRequestException or TaskCanceledException or UriFormatException or System.Text.Json.JsonException)
        {
            SetStatus(new SyncStatus(CloudState.Off, NotConnected));
            throw SignInFailed(exception, url);
        }

        await CompleteSignInAsync(url, login);
        return true;
    }

    /// <summary>
    /// Signs this computer in at MatCloud with the user name and password of a local account. The password is used once and never stored;
    /// the device token that comes back is kept protected. Then everything the account has is read, and what is newer here or missing there goes up.
    /// </summary>
    public static async Task ConnectAsync(string serverUrl, string userName, string password, string deviceName, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureCloudAllowed();
        var url = NormalizeServerUrl(serverUrl);
        if (string.IsNullOrWhiteSpace(userName))
        {
            throw new BusinessException(T("Bitte den Benutzernamen angeben.", "Please enter the user name."), nameof(CloudSettings.UserName));
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new BusinessException(T("Bitte das Passwort angeben.", "Please enter the password."), "Password");
        }

        deviceName = CheckDeviceName(deviceName);
        if (IsConnected)
        {
            await DisconnectAsync();
        }

        SetStatus(new SyncStatus(CloudState.Connecting, T("Verbinde …", "Connecting …")));
        DeviceLoginResponse login;
        try
        {
            using var client = CloudClient.Create(url, null);
            login = await client.LoginAsync(userName.Trim(), password, deviceName, cancellationToken);
        }
        catch (CloudException exception) when (exception.IsUnauthorized)
        {
            SetStatus(new SyncStatus(CloudState.Off, NotConnected));
            throw new BusinessException(T("Benutzername oder Passwort stimmen nicht.", "The user name or password is wrong."), "Password");
        }
        catch (Exception exception) when (exception is CloudException or HttpRequestException or TaskCanceledException or UriFormatException or System.Text.Json.JsonException)
        {
            SetStatus(new SyncStatus(CloudState.Off, NotConnected));
            throw SignInFailed(exception, url);
        }

        await CompleteSignInAsync(url, login);
    }

    /// <summary>
    /// At start: the sign-in MatLauncher left when it installed MatDo (<see cref="CloudHandoff"/>). While this computer is not connected,
    /// MatDo fetches its own token with it and is connected without the browser; the hand-over is removed when it was used or had expired, and
    /// kept when the cloud did not answer (the next start tries again). Returns the account it signed in with, or null. Never throws.
    /// </summary>
    public static async Task<string?> ConnectFromLauncherAsync(CancellationToken cancellationToken = default)
    {
        if (IsConnected || AccessPolicy.IsCloudDisabled)
        {
            CloudHandoff.Remove(CloudSyncItems.AppId);
            return null;
        }

        if (CloudHandoff.Find(CloudSyncItems.AppId) is not { } handoff)
        {
            return null;
        }

        string url;
        DeviceLoginResponse? login;
        try
        {
            url = NormalizeServerUrl(handoff.ServerUrl);
            using var client = CloudClient.Create(url, null);
            login = await client.RedeemHandoffAsync(handoff, cancellationToken);
        }
        catch (BusinessException)
        {
            CloudHandoff.Remove(CloudSyncItems.AppId);
            return null;
        }
        catch (Exception exception) when (exception is CloudException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.Warning($"The sign-in of MatLauncher could not be fetched ({exception.Message}); trying again at the next start");
            return null;
        }

        CloudHandoff.Remove(CloudSyncItems.AppId);
        if (login is null || IsConnected)
        {
            Log.Info("The sign-in of MatLauncher was used or had expired");
            return null;
        }

        await CompleteSignInAsync(url, login);
        Log.Info("Connected with the sign-in of MatLauncher");
        return login.Account.DisplayName.Length > 0 ? login.Account.DisplayName : login.Account.UserName;
    }

    /// <summary>Signs this computer out (the cloud forgets the device); connections and jobs stay on this computer.</summary>
    public static async Task DisconnectAsync()
    {
        var cloud = SettingsService.Get().Cloud;
        Stop();
        if (cloud.IsConnected && await Task.Run(() => ReadToken(cloud)) is { } token)
        {
            try
            {
                using var client = CloudClient.Create(cloud.ServerUrl, token);
                await client.LogoutAsync(CancellationToken.None);
            }
            catch (Exception exception) when (exception is CloudException or HttpRequestException or TaskCanceledException)
            {
                Log.Warning($"Logout at the cloud failed ({exception.Message}); signing out locally");
            }
        }

        Forget(cloud);
        SetStatus(new SyncStatus(CloudState.Off, NotConnected));
    }

    /// <summary>Starts the background loop when this computer is connected.</summary>
    /// <summary>The loop of the sync runs in the background (the tests sync themselves, one round at a time, with SyncOnceAsync).</summary>
    internal static bool RunsInBackground { get; set; } = true;

    public static void Start()
    {
        if (!RunsInBackground)
        {
            return;
        }

        var cloud = SettingsService.Get().Cloud;
        if (!cloud.IsConnected || AccessPolicy.IsCloudDisabled)
        {
            SetStatus(new SyncStatus(CloudState.Off, AccessPolicy.IsCloudDisabled ? T("Durch Richtlinie deaktiviert", "Turned off by policy") : NotConnected));
            return;
        }

        lock (Gate)
        {
            if (_loop is { IsCompleted: false })
            {
                return;
            }

            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _loop = Task.Run(() => RunAsync(token), token);
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _stop?.Cancel();
            _stop = null;
            _kick.Cancel();
        }

        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
        }

        _loop = null;
    }

    /// <summary>Something changed here (or the network is back): sync now instead of waiting.</summary>
    public static void Kick()
    {
        lock (Gate)
        {
            _kick.Cancel();
        }
    }

    /// <summary>The address as it is stored: http(s) ("https://" when it is missing), no trailing slash, no query.</summary>
    public static string NormalizeServerUrl(string serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            throw new BusinessException(T("Bitte die Adresse der Cloud angeben.", "Please enter the address of the cloud."), nameof(CloudSettings.ServerUrl));
        }

        try
        {
            return MatCloudClient.NormalizeServerUrl(serverUrl);
        }
        catch (UriFormatException)
        {
            throw new BusinessException(T("Das ist keine gültige Adresse (z. B. https://matcloud.info).", "That is not a valid address (e.g. https://matcloud.info)."), nameof(CloudSettings.ServerUrl));
        }
    }

    private static string CheckDeviceName(string deviceName)
    {
        deviceName = string.IsNullOrWhiteSpace(deviceName) ? AppInfo.MachineName : deviceName.Trim();
        if (deviceName.Length > CloudContract.MaxDeviceNameLength)
        {
            throw new BusinessException(F("Der Gerätename ist zu lang (höchstens {0} Zeichen).", "The device name is too long (at most {0} characters).", CloudContract.MaxDeviceNameLength), nameof(CloudSettings.DeviceName));
        }

        return deviceName;
    }

    /// <summary>A failed sign-in for the person: the message of MatCloud at its field, or "not reachable" at the address.</summary>
    private static BusinessException SignInFailed(Exception exception, string url) => exception is CloudException cloudException
        ? new BusinessException(cloudException.Message, FieldOf(cloudException.Field))
        : new BusinessException(F("Die MatCloud ist unter {0} nicht erreichbar.", "MatCloud cannot be reached at {0}.", url), nameof(CloudSettings.ServerUrl));

    /// <summary>A field MatCloud names ("deviceName") as the form here names it ("DeviceName"); the app itself has no field.</summary>
    private static string? FieldOf(string? field) =>
        string.IsNullOrEmpty(field) || field == "app" ? null : char.ToUpperInvariant(field[0]) + field[1..];

    /// <summary>
    /// Keeps the sign-in (the token protected, the account in the settings) and starts the loop: it reads everything the account has, then what is newer here or
    /// missing there goes up. In the same account this computer still knows the versions both had, so what was changed on both sides meanwhile is merged.
    /// </summary>
    private static Task CompleteSignInAsync(string url, DeviceLoginResponse login)
    {
        if (!IsSameAccount(SettingsService.Get().Cloud, url, login.Account.UserName) && CloudRecordMirror.CloudList() is { } list)
        {
            CloudRecordMirror.Forget(list.Id);
        }

        AppStore.MarkAllPending();
        var protectedToken = TokenStore.Save(AccountKey(url, login.Account.UserName), login.Token);
        SettingsService.UpdateCloud(_ => new CloudSettings
        {
            ServerUrl = url,
            UserName = login.Account.UserName,
            DisplayName = login.Account.DisplayName,
            DeviceName = login.Account.DeviceName,
            DeviceId = login.DeviceId,
            LastRevision = 0,
            ProtectedToken = protectedToken,
        });

        CloudListMove.SignedIn(url, login.Account.UserName);
        CloudListMove.AskSoon();
        LibraryService.EnsureCloudList();
        Log.Info($"Connected to {url} as device {login.DeviceId}");
        Start();
        return Task.CompletedTask;
    }

    /// <summary>The account used <paramref name="before"/> (it stays in the settings after signing out) is this one.</summary>
    internal static bool IsSameAccount(CloudSettings before, string serverUrl, string userName)
    {
        return before.UserName.Length > 0
            && before.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase)
            && IsSameServer(before.ServerUrl, serverUrl);
    }

    /// <summary>Two addresses of one MatCloud (the public one has several).</summary>
    internal static bool IsSameServer(string a, string b)
    {
        return ServerOf(a).Equals(ServerOf(b), StringComparison.OrdinalIgnoreCase);

        static string ServerOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && PublicHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase) ? DefaultServerUrl : url;
    }

    private static async Task RunAsync(CancellationToken stopToken)
    {
        var delay = TimeSpan.FromSeconds(2);
        long? latest = null; // what the last long poll answered
        var isBehind = false;
        while (!stopToken.IsCancellationRequested)
        {
            CancellationToken kickToken;
            lock (Gate)
            {
                if (_kick.IsCancellationRequested)
                {
                    _kick.Dispose();
                    _kick = new CancellationTokenSource();
                }

                kickToken = _kick.Token;
            }

            var cloud = SettingsService.Get().Cloud;
            var token = ReadToken(cloud);
            if (cloud.IsConnected && token is null && OperatingSystem.IsLinux() && await LinuxApp.WaitForKeyringAsync(stopToken,
                    () => SetStatus(new SyncStatus(CloudState.Offline, T("Schlüsselbund gesperrt – zum Entsperren die App neu starten", "Keyring locked – restart the app to unlock it"), _status.LastSync))))
            {
                continue; // still signed in: a computer that signs in without a password has a closed keyring
            }

            if (!cloud.IsConnected || token is null)
            {
                SignedOut(cloud, T("Der Zugang zur Cloud fehlt – bitte neu anmelden.", "The access to the cloud is missing – please sign in again."));
                return;
            }

            try
            {
                using var client = CloudClient.Create(cloud.ServerUrl, token);
                SetStatus(_status with { State = CloudState.Syncing, Message = T("Synchronisiere …", "Syncing …") });
                var known = latest;
                latest = null;
                var isSettled = await RoundAsync(client, cloud.ServerUrl, token, known, stopToken);
                SetStatus(new SyncStatus(CloudState.Online, T("Synchronisiert", "Synced"), DateTimeOffset.Now));
                delay = TimeSpan.FromSeconds(2);

                using var waitToken = CancellationTokenSource.CreateLinkedTokenSource(stopToken, kickToken);
                if (!isSettled)
                {
                    await Task.Delay(Pause, waitToken.Token);
                    continue;
                }

                var read = SettingsService.Get().Cloud.LastRevision;
                latest = (await client.WaitAsync(read, LongPollSeconds, waitToken.Token)).Latest;

                // behind although everything was just read again: not one round after the other
                if (latest < read && isBehind)
                {
                    await Task.Delay(Pause, waitToken.Token);
                }

                isBehind = latest < read;
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException) when (kickToken.IsCancellationRequested)
            {
                // a local change: next round right away
            }
            catch (CloudException exception) when (exception.IsUnauthorized)
            {
                SignedOut(cloud, T("Dieses Gerät wurde in der Cloud entfernt – bitte neu anmelden.", "This device was removed in the cloud – please sign in again."));
                return;
            }
            catch (Exception exception) when (exception is CloudException or HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Log.Warning($"Sync: {exception.GetType().Name}: {exception.Message}");
                SetStatus(new SyncStatus(CloudState.Offline, exception is CloudException ? exception.Message : T("Cloud nicht erreichbar – neuer Versuch folgt", "Cloud not reachable – trying again soon"), _status.LastSync));
                try
                {
                    using var waitToken = CancellationTokenSource.CreateLinkedTokenSource(stopToken, kickToken);
                    await Task.Delay(delay, waitToken.Token);
                }
                catch (OperationCanceledException) when (!stopToken.IsCancellationRequested)
                {
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            }
        }
    }

    /// <summary>Tests start disconnected.</summary>
    internal static void ResetForTests()
    {
        Stop();
        _status = new SyncStatus(CloudState.Off, NotConnected);
        CloudListMove.AskSoon();
    }

    /// <summary>One round without the long poll (tests).</summary>
    internal static async Task SyncOnceAsync(CancellationToken cancellationToken = default)
    {
        var cloud = SettingsService.Get().Cloud;
        var token = ReadToken(cloud) ?? throw new InvalidOperationException("This computer is not connected.");
        using var client = CloudClient.Create(cloud.ServerUrl, token);
        await RoundAsync(client, cloud.ServerUrl, token, null, cancellationToken);
    }

    /// <summary>
    /// pull the account's changes -> push what is newer here, again until nothing is left to send; false when it does not come to an end.
    /// <paramref name="latest"/> is the highest revision of the cloud when the long poll just told it. The records of the cloud list travel only while it is
    /// mirrored: a MatCloud with MatDo's module (<see cref="CloudListMove"/>) makes it a MatDo list there – after the pull, so what others changed is merged
    /// in before what is left here is replayed –, and the general sync keeps only <c>libraries</c>.
    /// </summary>
    private static async Task<bool> RoundAsync(CloudClient client, string serverUrl, string token, long? latest, CancellationToken cancellationToken)
    {
        // the cloud knows less than this computer has read, or this computer does not know what it read: everything again
        var read = SettingsService.Get().Cloud.LastRevision;
        if (read > 0 && (!CloudRecordMirror.HasReadEverything() || (latest ?? await client.GetLatestAsync(read, cancellationToken)) < read))
        {
            Log.Info($"Sync: reading everything again (read up to {read})");
            AppStore.MarkAllPending();
            SettingsService.UpdateCloud(cloud => cloud with { LastRevision = 0 });
        }

        try
        {
            for (var pass = 0; pass < MaxPasses; pass++)
            {
                await PullAsync(client, cancellationToken);
                var hasSentLists = await PushAsync(client, cancellationToken);
                var hasSentRecords = await MoveOrPushRecordsAsync(client, serverUrl, token, cancellationToken);
                if (!hasSentLists && !hasSentRecords)
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            CloudRecordMirror.Save();
        }
    }

    /// <summary>The records of the cloud list: into MatDo on a MatCloud with its module (once, then never again), else into the general sync; true when something was sent there.</summary>
    private static async Task<bool> MoveOrPushRecordsAsync(CloudClient client, string serverUrl, string token, CancellationToken cancellationToken)
    {
        if (await CloudListMove.CheckAsync(serverUrl, token, force: false, cancellationToken))
        {
            return false;
        }

        try
        {
            return await PushRecordsAsync(client, cancellationToken);
        }
        catch (CloudException exception) when (exception.IsForbidden)
        {
            // the MatCloud may have taken MatDo's module since the last question: then the records are MatDo's now
            if (!await CloudListMove.CheckAsync(serverUrl, token, force: true, cancellationToken))
            {
                throw;
            }

            return false;
        }
    }

    /// <summary>The changed definitions of lists; true when something was sent.</summary>
    private static async Task<bool> PushAsync(CloudClient client, CancellationToken cancellationToken)
    {
        var hasSent = false;
        for (var round = 0; round < 100; round++)
        {
            var pending = AppStore.Pending(SyncContract.MaxBatchSize);
            if (pending.Count == 0)
            {
                break;
            }

            var batch = new List<(PendingRow Row, SyncItemDto Item)>();
            long bytes = 0;
            foreach (var row in pending)
            {
                var item = CloudSyncItems.ToItem(row);
                if (item is null)
                {
                    MarkLocalOnly(row);
                    continue;
                }

                bytes += item.Data?.Length ?? 0;
                if (batch.Count > 0 && bytes > SyncContract.MaxPushBytes / 4)
                {
                    break;
                }

                batch.Add((row, item));
            }

            if (batch.Count == 0)
            {
                continue;
            }

            hasSent = true;
            try
            {
                var response = await client.PushAsync(new SyncPushRequest(batch.Select(entry => entry.Item).ToList()), cancellationToken);
                ApplyPushResults(response, batch);
            }
            catch (CloudException exception) when (exception.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                // the cloud refuses a whole push for one item it does not accept: one by one, the refused one stays here only
                foreach (var entry in batch)
                {
                    try
                    {
                        ApplyPushResults(await client.PushAsync(new SyncPushRequest([entry.Item]), cancellationToken), [entry]);
                    }
                    catch (CloudException single) when (single.StatusCode == System.Net.HttpStatusCode.BadRequest)
                    {
                        Log.Warning($"The cloud refused {entry.Row.Kind} {entry.Row.Id}: {single.Message}");
                        MarkLocalOnly(entry.Row);
                    }
                }
            }
        }

        return hasSent;
    }

    /// <summary>The changed records of the MatCloud list (CloudRecordMirror), in batches within the size of a push; true when something was sent.</summary>
    private static async Task<bool> PushRecordsAsync(CloudClient client, CancellationToken cancellationToken)
    {
        // (a push that lost is merged and sent again; when the cloud takes nothing three times, the next pass reads first)
        var hasSent = false;
        var refused = 0;
        for (var round = 0; round < 100 && refused < 3; round++)
        {
            var items = await Task.Run(() => CloudRecordMirror.PendingItems(SyncContract.MaxBatchSize), cancellationToken);
            if (items.Count == 0)
            {
                break;
            }

            var batch = new List<SyncItemDto>();
            long bytes = 0;
            foreach (var item in items)
            {
                bytes += item.Data?.Length ?? 0;
                if (batch.Count > 0 && bytes > SyncContract.MaxPushBytes / 2)
                {
                    break;
                }

                batch.Add(item);
            }

            hasSent = true;
            var response = await client.PushAsync(new SyncPushRequest(batch), cancellationToken);
            foreach (var result in response.Results)
            {
                if (batch.FirstOrDefault(item => item.Collection == result.Collection && item.Key == result.Key) is { } item)
                {
                    CloudRecordMirror.Pushed(item, result);
                }
            }

            refused = response.Results.Any(result => result.Applied) ? 0 : refused + 1;
        }

        return hasSent;
    }

    private static void ApplyPushResults(SyncPushResponse response, List<(PendingRow Row, SyncItemDto Item)> batch)
    {
        foreach (var result in response.Results)
        {
            var entry = batch.FirstOrDefault(candidate => candidate.Item.Collection == result.Collection && candidate.Item.Key == result.Key);
            if (entry.Item is null)
            {
                continue;
            }

            if (result.Applied || result.Current is null)
            {
                AppStore.SetSynced(CloudSyncItems.TableOf(entry.Row), entry.Row.Id, entry.Row.ClientUpdateDate);
            }
            else
            {
                // a newer change was there already: it wins here too
                CloudSyncItems.Apply(result.Current);
            }
        }
    }

    private static void MarkLocalOnly(PendingRow row)
    {
        AppStore.SetSyncState(CloudSyncItems.TableOf(row), row.Id, SyncState.LocalOnly);
    }

    /// <summary>
    /// Applies everything above the last revision. From the first one on (<c>LastRevision</c> 0) it counts as read only when all of it came: what is not in it, the
    /// cloud does not have.
    /// </summary>
    private static async Task PullAsync(CloudClient client, CancellationToken cancellationToken)
    {
        var since = SettingsService.Get().Cloud.LastRevision;
        var isWhole = since == 0;
        if (isWhole)
        {
            CloudRecordMirror.StartReading();
        }

        while (true)
        {
            var changes = await client.GetChangesAsync(since, SyncContract.MaxBatchSize, cancellationToken);
            foreach (var item in changes.Items.OrderBy(item => item.Collection == CloudSyncItems.Libraries ? -1 : CloudRecordMirror.Collections.ToList().IndexOf(item.Collection)).ThenBy(item => item.Revision))
            {
                CloudSyncItems.Apply(item);
            }

            var isLast = !changes.HasMore || changes.Items.Count == 0;
            if (isLast)
            {
                if (isWhole)
                {
                    CloudRecordMirror.FinishReading();
                }

                CloudRecordMirror.RetryWaiting();
            }

            // (first what came, then the revision: never the other way round)
            CloudRecordMirror.Save();
            var reached = isLast ? Math.Max(changes.Latest, since) : changes.Items.Max(item => item.Revision);
            if (reached > since && (isLast || !isWhole))
            {
                SettingsService.UpdateCloud(cloud => cloud with { LastRevision = Math.Max(cloud.LastRevision, reached) });
            }

            since = reached;
            if (isLast)
            {
                return;
            }
        }
    }

    /// <summary>The server and the device token of the cloud connection (empty and null when this computer is not connected): the MatCloud list on a MatCloud with MatDo's module speaks MatDo's app API with them.</summary>
    internal static (string ServerUrl, string? Token) Connection()
    {
        var cloud = SettingsService.Get().Cloud;
        return (cloud.IsConnected ? cloud.ServerUrl : "", ReadToken(cloud));
    }

    /// <summary>Linux: the device token lies in a closed keyring (<see cref="TokenStore.IsLocked"/>).</summary>
    internal static bool IsLocked => SettingsService.Get().Cloud is { IsConnected: true } cloud && TokenStore.IsLocked(AccountKey(cloud.ServerUrl, cloud.UserName));

    /// <summary>Linux: a closed keyring asks for its password before the token is read (<see cref="TokenStore.UnlockAsync"/>).</summary>
    internal static Task UnlockAsync() => SettingsService.Get().Cloud is { IsConnected: true } cloud ? TokenStore.UnlockAsync(AccountKey(cloud.ServerUrl, cloud.UserName)) : Task.CompletedTask;

    /// <summary>The MatCloud no longer knows the device token (a 401 of the MatCloud list on MatDo's module): signed out, as the loop does it.</summary>
    internal static void DeviceRemoved()
    {
        var cloud = SettingsService.Get().Cloud;
        if (cloud.IsConnected)
        {
            SignedOut(cloud, T("Dieses Gerät wurde in der Cloud entfernt – bitte neu anmelden.", "This device was removed in the cloud – please sign in again."));
            Kick();
        }
    }

    private static void SignedOut(CloudSettings cloud, string message)
    {
        Log.Warning($"Sync: signed out ({message})");
        Forget(cloud);
        SetStatus(new SyncStatus(CloudState.SignedOut, message));
    }

    private static void Forget(CloudSettings cloud)
    {
        if (cloud.ServerUrl.Length > 0)
        {
            TokenStore.Delete(AccountKey(cloud.ServerUrl, cloud.UserName));
        }

        SettingsService.UpdateCloud(current => new CloudSettings { ServerUrl = current.ServerUrl, UserName = current.UserName, DeviceName = current.DeviceName });
        AppStore.RemoveTombstones();
    }

    private static string? ReadToken(CloudSettings cloud) =>
        cloud.IsConnected ? TokenStore.Read(AccountKey(cloud.ServerUrl, cloud.UserName), cloud.ProtectedToken) : null;

    private static string AccountKey(string serverUrl, string userName) => $"{userName}@{serverUrl}";

    private static void SetStatus(SyncStatus status)
    {
        if (status == _status)
        {
            return;
        }

        _status = status;
        StatusChanged?.Invoke(null, status);
    }
}
