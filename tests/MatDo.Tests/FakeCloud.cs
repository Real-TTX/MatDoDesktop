using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MatCloud.Contract;
using MatDo.Core.Files;

namespace MatDo.Tests;

/// <summary>
/// MatCloud in memory, after the rules of <see cref="CloudContract"/> and <see cref="SyncContract"/>: the sign-in with a
/// password and in the browser (a code that a test approves or denies), the account, and the general sync of MatDo – one
/// revision counter, tombstones, the last writer wins by UpdatedAt (a delete too), the long poll. Another device changes records
/// with <see cref="ChangeElsewhere"/>, the data can be deleted and an older backup restored. Enough to test the desktop side.
/// </summary>
internal sealed class FakeCloud : HttpMessageHandler
{
    public const string UserName = "anna";
    public const string DisplayName = "Anna Berger";
    public const string Password = "geheim-123";

    private readonly object _gate = new();
    private readonly Dictionary<string, (long Id, string Name)> _devices = [];
    private readonly Dictionary<string, Link> _links = [];
    private long _revision;
    private long _lastDeviceId;

    /// <summary>Every item of the account by collection and key (tombstones included).</summary>
    public Dictionary<(string Collection, string Key), SyncItemDto> Items { get; } = [];

    /// <summary>The user agents of every request (the cloud shows the version with the device).</summary>
    public List<string> UserAgents { get; } = [];

    /// <summary>The administrator switched MatDo off: every call of a device answers 403.</summary>
    public bool IsAppSwitchedOff { get; set; }

    public long Revision => _revision;

    /// <summary>
    /// The cloud has MatDo's module (MatDesign docs/PRODUCT-MODULES.md): MatDo's app API under <c>/api/v1/do</c> with the device tokens of this cloud (the
    /// protocol header on every request); the first such request of the account moves its items of <c>projects</c>, <c>labels</c>, <c>tasks</c> and
    /// <c>settings</c> into MatDo (<see cref="LegacyIds"/> keeps their old keys), and pushes into those collections answer 403 from then on.
    /// Without it every <c>/api/v1/do</c> call answers <see cref="ModuleUnknown"/> (an older MatCloud).
    /// </summary>
    public FakeMatDo? MatDo { get; set; }

    /// <summary>The account's items were moved into MatDo (at its first request to <c>/api/v1/do</c>).</summary>
    public bool IsImported { get; private set; }

    /// <summary>What <c>GET /api/v1/do/legacy-ids</c> answers: (kind, old key, MatDo's id).</summary>
    public List<(string Kind, string Old, string Id)> LegacyIds { get; } = [];

    /// <summary>Every request to MatDo's module as "METHOD path" (after <c>/api/v1/do/</c>).</summary>
    public List<string> ModuleRequests { get; } = [];

    /// <summary>What the long poll answers: the highest revision there is (0: nothing) – lower than before when the data was deleted or an older backup is back.</summary>
    public long Latest
    {
        get
        {
            lock (_gate)
            {
                return IsAlwaysBehind || Items.Count == 0 ? 0 : Items.Values.Max(item => item.Revision);
            }
        }
    }

    /// <summary>A cloud whose long poll names a revision below what a device has read, every time.</summary>
    public bool IsAlwaysBehind { get; set; }

    /// <summary>Every item a device sent, in order (also what was refused).</summary>
    public List<SyncItemDto> Pushed { get; } = [];

    /// <summary>How many requests of the sync came in: reading, sending and waiting.</summary>
    public int Requests { get; private set; }

    /// <summary>The space of the plan is used up: every push answers 507.</summary>
    public bool IsFull { get; set; }

    /// <summary>A cloud that takes nothing and names what it has instead, every time.</summary>
    public bool IsRefusing { get; set; }

    /// <summary>The most items one answer has: with a small number, reading takes several requests.</summary>
    public int PageSize { get; set; } = SyncContract.MaxBatchSize;

    /// <summary>The network breaks off when this many more answers were read (once).</summary>
    public int? BreaksOffAfter { get; set; }

    /// <summary>What happens while the next push is on its way: after the device read the cloud and its own files, before the cloud takes it (once).</summary>
    public Func<Task>? DuringNextPush { get; set; }

    /// <summary>The live items of a collection as the cloud has them.</summary>
    public List<SyncItemDto> Live(string collection)
    {
        lock (_gate)
        {
            return Items.Values.Where(item => item.Collection == collection && !item.IsDeleted).ToList();
        }
    }

    /// <summary>Another device changes a record of the cloud (or makes it); <paramref name="at"/> is what its clock says.</summary>
    public void ChangeElsewhere(string collection, string key, DateTimeOffset at, Action<JsonObject> change)
    {
        lock (_gate)
        {
            var record = Items.TryGetValue((collection, key), out var current) && current.Data is { } data ? JsonNode.Parse(data)!.AsObject() : new JsonObject { ["id"] = key };
            change(record);
            record["revision"] = (record["revision"]?.GetValue<long>() ?? 0) + 1;
            record["updatedAt"] = at.ToString("O", CultureInfo.InvariantCulture);
            record["updatedBy"] = "Annas iPhone";
            Store(new SyncItemDto { Collection = collection, Key = key, Data = record.ToJsonString(), UpdatedAt = at }, "Annas iPhone");
        }
    }

    /// <summary>Another device deletes a record of the cloud.</summary>
    public void DeleteElsewhere(string collection, string key, DateTimeOffset at)
    {
        lock (_gate)
        {
            Store(new SyncItemDto { Collection = collection, Key = key, UpdatedAt = at, IsDeleted = true }, "Annas iPhone");
        }
    }

    /// <summary>The person deleted the data of MatDo in MatCloud: the items are gone for good (no tombstones), the devices are signed out.</summary>
    public void DeleteData()
    {
        lock (_gate)
        {
            Items.Clear();
            _devices.Clear();
        }
    }

    /// <summary>What the cloud has now, for <see cref="Restore"/>.</summary>
    public IReadOnlyList<SyncItemDto> Backup()
    {
        lock (_gate)
        {
            return [.. Items.Values];
        }
    }

    /// <summary>An older backup of the cloud is back: its items, and the revisions go on from there.</summary>
    public void Restore(IReadOnlyList<SyncItemDto> backup)
    {
        lock (_gate)
        {
            Items.Clear();
            foreach (var item in backup)
            {
                Items[(item.Collection, item.Key)] = item;
            }

            _revision = backup.Count == 0 ? 0 : backup.Max(item => item.Revision);
        }
    }

    /// <summary>The code of the last sign-in started in the browser.</summary>
    public string? LastCode
    {
        get
        {
            lock (_gate)
            {
                return _links.Values.LastOrDefault()?.Code;
            }
        }
    }

    /// <summary>The person confirms the code in the browser (signed in as <see cref="UserName"/>).</summary>
    public void Approve(string code) => SetLinkState(code, DeviceLinkState.Approved);

    /// <summary>MatLauncher on this computer asks for a sign-in of MatDo (already confirmed); returns the poll token it leaves for MatDo.</summary>
    public string LeaveHandoff(string deviceName)
    {
        lock (_gate)
        {
            var link = new Link("HAND-OVER", deviceName, Guid.NewGuid().ToString("D")) { State = DeviceLinkState.Approved };
            _links[link.PollToken] = link;
            return link.PollToken;
        }
    }

    /// <summary>The person refuses the code in the browser.</summary>
    public void Deny(string code) => SetLinkState(code, DeviceLinkState.Denied);

    /// <summary>Every device was removed in the browser: their tokens answer 401 from now on.</summary>
    public void RemoveAllDevices()
    {
        lock (_gate)
        {
            _devices.Clear();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        lock (_gate)
        {
            UserAgents.Add(request.Headers.UserAgent.ToString());
        }

        if (!request.Headers.TryGetValues(CloudContract.ProtocolHeader, out var protocol) || protocol.Single() != "1")
        {
            return Json(HttpStatusCode.BadRequest, new ApiError("Protokoll fehlt."));
        }

        switch (path)
        {
            case CloudContract.DeviceLogin:
            {
                var login = (await request.Content!.ReadFromJsonAsync<DeviceLoginRequest>(CloudContract.Json, cancellationToken))!;
                if (login.App != CloudApps.Do)
                {
                    return Json(HttpStatusCode.BadRequest, new ApiError("Unbekannte App.", "app"));
                }

                return login.UserName != UserName || login.Password != Password
                    ? Json(HttpStatusCode.Unauthorized, new ApiError("Benutzername oder Passwort stimmen nicht."))
                    : Json(HttpStatusCode.OK, NewDevice(login.DeviceName));
            }

            case CloudContract.DeviceLink:
            {
                var start = (await request.Content!.ReadFromJsonAsync<DeviceLinkRequest>(CloudContract.Json, cancellationToken))!;
                lock (_gate)
                {
                    var code = $"CODE-{_links.Count + 1:D4}";
                    var link = new Link(code, start.DeviceName, Guid.NewGuid().ToString("D"));
                    _links[link.PollToken] = link;
                    var baseUrl = request.RequestUri.GetLeftPart(UriPartial.Authority);
                    return Json(HttpStatusCode.OK, new DeviceLinkStart(code, $"{baseUrl}{CloudContract.ConnectPage}?code={code}", link.PollToken, 600, 1));
                }
            }

            case CloudContract.DeviceLinkPoll:
            {
                var poll = (await request.Content!.ReadFromJsonAsync<DeviceLinkPollRequest>(CloudContract.Json, cancellationToken))!;
                lock (_gate)
                {
                    if (!_links.TryGetValue(poll.PollToken, out var link) || link.IsFetched)
                    {
                        return Json(HttpStatusCode.OK, new DeviceLinkPollResponse(DeviceLinkState.Expired));
                    }

                    if (link.State != DeviceLinkState.Approved)
                    {
                        return Json(HttpStatusCode.OK, new DeviceLinkPollResponse(link.State));
                    }

                    link.IsFetched = true;
                    return Json(HttpStatusCode.OK, new DeviceLinkPollResponse(DeviceLinkState.Approved, NewDevice(link.DeviceName)));
                }
            }
        }

        (long Id, string Name) device;
        lock (_gate)
        {
            var token = request.Headers.Authorization?.Parameter;
            if (token is null || !_devices.TryGetValue(token, out device))
            {
                return Json(HttpStatusCode.Unauthorized, new ApiError("Dieses Gerät ist nicht (mehr) angemeldet."));
            }

            if (IsAppSwitchedOff)
            {
                return Json(HttpStatusCode.Forbidden, new ApiError("MatDo ist in dieser Cloud ausgeschaltet."));
            }

            if (path == CloudContract.DeviceLogout)
            {
                _devices.Remove(token);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }

        if (path.StartsWith(ModuleBase, StringComparison.Ordinal))
        {
            return await ModuleAsync(request, path[ModuleBase.Length..], cancellationToken);
        }

        switch (path)
        {
            case CloudContract.Account:
                return Json(HttpStatusCode.OK, new AccountInfo(UserName, DisplayName, device.Name, CloudApps.Do, "test"));

            case SyncContract.Wait:
            {
                // as MatCloud: at once when the highest revision is another one than the device knows (a lower one, too), else as soon as it changes
                var since = long.Parse(query["since"] ?? "0", CultureInfo.InvariantCulture);
                var until = DateTime.UtcNow.AddSeconds(Math.Clamp(int.Parse(query["timeout"] ?? "25", CultureInfo.InvariantCulture), 1, 30));
                CountRequest();
                while (Latest == since && DateTime.UtcNow < until)
                {
                    await Task.Delay(10, cancellationToken);
                }

                return Json(HttpStatusCode.OK, new WaitResult(Latest));
            }

            case SyncContract.Changes:
            {
                var since = long.Parse(query["since"] ?? "0", CultureInfo.InvariantCulture);
                var limit = Math.Clamp(int.Parse(query["limit"] ?? "100", CultureInfo.InvariantCulture), 1, SyncContract.MaxBatchSize);
                CountRequest();
                lock (_gate)
                {
                    if (BreaksOffAfter is { } left)
                    {
                        BreaksOffAfter = left > 0 ? left - 1 : null;
                        if (left == 0)
                        {
                            throw new HttpRequestException("The network is gone.");
                        }
                    }

                    var newer = Items.Values.Where(item => item.Revision > since).OrderBy(item => item.Revision).ToList();
                    var items = newer.Take(Math.Min(limit, PageSize)).ToList();
                    return Json(HttpStatusCode.OK, new SyncChangeSet(items, items.Count > 0 ? items[^1].Revision : since, newer.Count > items.Count));
                }
            }

            case SyncContract.Push:
            {
                var push = (await request.Content!.ReadFromJsonAsync<SyncPushRequest>(CloudContract.Json, cancellationToken))!;
                CountRequest();
                if (Validate(push) is { } problem)
                {
                    return Json(HttpStatusCode.BadRequest, problem);
                }

                if (IsImported && push.Items.Any(item => item.Collection != "libraries"))
                {
                    return Json(HttpStatusCode.Forbidden, new ApiError("Bitte die App aktualisieren: MatDo-Listen liegen jetzt in MatDo."));
                }

                if (DuringNextPush is { } meanwhile)
                {
                    DuringNextPush = null;
                    await meanwhile();
                }

                lock (_gate)
                {
                    Pushed.AddRange(push.Items);
                    if (IsFull)
                    {
                        return Json(HttpStatusCode.InsufficientStorage, new ApiError("Dein Speicher ist voll.", "quota"));
                    }

                    var results = new List<SyncPushResult>();
                    foreach (var item in push.Items)
                    {
                        if (Items.TryGetValue((item.Collection, item.Key), out var current) && (IsRefusing || current.UpdatedAt > item.UpdatedAt))
                        {
                            results.Add(new SyncPushResult(item.Collection, item.Key, current.Revision, false, current));
                            continue;
                        }

                        results.Add(new SyncPushResult(item.Collection, item.Key, Store(item, device.Name).Revision, true));
                    }

                    return Json(HttpStatusCode.OK, new SyncPushResponse(results, _revision));
                }
            }

            default:
                return Json(HttpStatusCode.NotFound, new ApiError("Nicht gefunden."));
        }
    }

    /// <summary>What a MatCloud without the module answers: 401 as the real one before the module (0.1.237, whatever the token), or 404.</summary>
    public HttpStatusCode ModuleUnknown { get; set; } = HttpStatusCode.Unauthorized;

    private const string ModuleBase = "/api/v1/do/";

    /// <summary>MatDo's module: 404 without it; the import at the first request; <c>legacy-ids</c> here, every other call MatDo's.</summary>
    private async Task<HttpResponseMessage> ModuleAsync(HttpRequestMessage request, string path, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ModuleRequests.Add($"{request.Method} {path}");
        }

        if (MatDo is not { } matDo)
        {
            return Json(ModuleUnknown, new ApiError("Nicht gefunden."));
        }

        lock (_gate)
        {
            if (!IsImported)
            {
                Import(matDo);
            }

            if (path == "legacy-ids")
            {
                return Json(HttpStatusCode.OK, LegacyIds.Select(entry => new { kind = entry.Kind, old = entry.Old, id = entry.Id }).ToList());
            }
        }

        return await matDo.AnswerAsync(request, path, signedIn: true, cancellationToken);
    }

    /// <summary>The move of the account's items into MatDo (PRODUCT-MODULES.md section 5): new ids, references mapped, the old keys kept; tombstones stay.</summary>
    private void Import(FakeMatDo matDo)
    {
        IsImported = true;
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        string? Map(string kind, string? old) => old is not null && ids.TryGetValue($"{kind}/{old}", out var id) ? id : null;
        void Remember(string kind, string old, string id)
        {
            ids[$"{kind}/{old}"] = id;
            LegacyIds.Add((kind, old, id));
        }

        foreach (var item in Live("projects"))
        {
            var project = LibraryFiles.FromJson<TaskProject>(item.Data!)!;
            var imported = matDo.Import(project);
            Remember("project", item.Key, imported.Id);
            foreach (var (section, position) in project.Sections.Select((section, position) => (section, position)))
            {
                Remember("section", section.Id, imported.Sections[imported.Sections.Count - project.Sections.Count + position].Id);
            }
        }

        foreach (var item in Live("labels"))
        {
            Remember("label", item.Key, matDo.Import(LibraryFiles.FromJson<TaskLabel>(item.Data!)!).Id);
        }

        var tasks = Live("tasks").Select(item => LibraryFiles.FromJson<TaskItem>(item.Data!)!).ToList();
        while (tasks.Count > 0)
        {
            var ready = tasks.Where(task => task.ParentId is null || tasks.All(other => other.Id != task.ParentId)).ToList();
            foreach (var task in ready.Count > 0 ? ready : [tasks[0]])
            {
                tasks.Remove(task);
                var imported = matDo.Import(task with
                {
                    ProjectId = Map("project", task.ProjectId) ?? matDo.Inbox,
                    SectionId = Map("section", task.SectionId),
                    ParentId = Map("task", task.ParentId),
                    Labels = [.. task.Labels.Select(label => Map("label", label)).OfType<string>()],
                });
                Remember("task", task.Id, imported.Id);
            }
        }
    }

    /// <summary>Stores an item with the next revision (the caller holds the gate).</summary>
    private SyncItemDto Store(SyncItemDto item, string source)
    {
        var stored = item with
        {
            Data = item.IsDeleted ? null : item.Data,
            ContentHash = item.IsDeleted ? null : item.ContentHash,
            Source = source,
            Revision = ++_revision,
        };
        Items[(item.Collection, item.Key)] = stored;
        return stored;
    }

    private void CountRequest()
    {
        lock (_gate)
        {
            Requests++;
        }
    }

    private static ApiError? Validate(SyncPushRequest push)
    {
        if (push.Items.Count > SyncContract.MaxBatchSize)
        {
            return new ApiError("Zu viele Einträge.", "items");
        }

        for (var i = 0; i < push.Items.Count; i++)
        {
            var item = push.Items[i];
            if (!SyncContract.IsValidCollection(item.Collection) || !SyncContract.IsValidKey(item.Key))
            {
                return new ApiError("Sammlung oder Schlüssel ungültig.", $"items[{i}].key");
            }

            if ((!item.IsDeleted && item.Data is null) || item.Data?.Length > SyncContract.MaxDataLength)
            {
                return new ApiError("Inhalt fehlt oder ist zu groß.", $"items[{i}].data");
            }
        }

        return push.Items.GroupBy(item => (item.Collection, item.Key)).Any(group => group.Count() > 1) ? new ApiError("Doppelt.", "items") : null;
    }

    private DeviceLoginResponse NewDevice(string deviceName)
    {
        lock (_gate)
        {
            var token = Guid.NewGuid().ToString("N");
            var id = ++_lastDeviceId;
            _devices[token] = (id, deviceName);
            return new DeviceLoginResponse(token, id, new AccountInfo(UserName, DisplayName, deviceName, CloudApps.Do, "test"));
        }
    }

    private void SetLinkState(string code, DeviceLinkState state)
    {
        lock (_gate)
        {
            _links.Values.Single(link => link.Code == code).State = state;
        }
    }

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T body) =>
        new(status) { Content = JsonContent.Create(body, options: CloudContract.Json) };

    private sealed class Link(string code, string deviceName, string pollToken)
    {
        public string Code { get; } = code;

        public string DeviceName { get; } = deviceName;

        public string PollToken { get; } = pollToken;

        public DeviceLinkState State { get; set; } = DeviceLinkState.Pending;

        public bool IsFetched { get; set; }
    }
}
