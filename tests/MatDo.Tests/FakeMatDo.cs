using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatDo.Core.Business;
using MatDo.Core.Files;
using MatDo.Core.Models;

namespace MatDo.Tests;

/// <summary>
/// MatDo's app API in memory, after docs/MATDO-API.md: the sign-in in the browser (device/start, device/poll; a test approves or denies the code),
/// <c>me</c>, the change feed with a cursor (full, incremental, deleted, full again when the person sees other projects), projects with sections, labels,
/// tasks (a <c>clientId</c> twice gives the same task), the quick add and the parse of the server, check-offs with MatDo's rules, comments, members of a
/// team project, 401 for a token MatDo no longer knows. <see cref="IsOffline"/> makes it unreachable.
/// </summary>
internal sealed class FakeMatDo : HttpMessageHandler
{
    public const string Server = "https://do.example.com";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Code, bool Approved, bool Denied, bool Fetched)> _devices = [];
    private readonly HashSet<string> _tokens = [];
    private readonly Dictionary<string, string> _clientIds = [];
    private readonly List<(long Revision, string Kind, string Id)> _deleted = [];
    private long _revision = 100;
    private long _nextId = 1;
    private string _visibleStamp = "a";

    public FakeMatDo()
    {
        var inbox = new TaskProject { Id = NextId(), Name = "Inbox", IsInbox = true, Color = "#246fe0", Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
        Projects[inbox.Id] = inbox;
    }

    public Dictionary<string, TaskProject> Projects { get; } = [];

    public Dictionary<string, TaskLabel> Labels { get; } = [];

    public Dictionary<string, TaskItem> Tasks { get; } = [];

    /// <summary>Every request as "METHOD path".</summary>
    public List<string> Requests { get; } = [];

    /// <summary>The clientIds MatDo has seen (a task made with one; the same again gives the same task).</summary>
    public IReadOnlyCollection<string> ClientIds => _clientIds.Keys;

    /// <summary>The bodies of the PATCH requests (what a change sent).</summary>
    public List<JsonObject> Patches { get; } = [];

    /// <summary>The network is away: every call fails as if the server could not be reached.</summary>
    public bool IsOffline { get; set; }

    /// <summary>The network breaks after this many more calls (once): a move or a queue interrupted in the middle.</summary>
    public int? FailAfterCalls { get; set; }

    /// <summary>A MatDo without attachments (<c>me</c> does not name the feature).</summary>
    public bool WithoutAttachments { get; set; }

    /// <summary>A MatDo before the timeline: it keeps no length of a task (<c>me</c> does not name the feature <c>duration</c>).</summary>
    public bool WithoutDurations { get; set; }

    /// <summary>The bytes of the attachments by their ids.</summary>
    public Dictionary<string, byte[]> Files { get; } = [];

    /// <summary>An older MatDo without the app API (device/start answers 404).</summary>
    public bool WithoutAppApi { get; set; }

    public string Inbox => Projects.Values.Single(project => project.IsInbox).Id;

    /// <summary>The person allows this device in the browser.</summary>
    public void Approve(string userCode) => SetDevice(userCode, approved: true);

    public void Deny(string userCode) => SetDevice(userCode, approved: false);

    public string? LastUserCode
    {
        get
        {
            lock (_gate)
            {
                return _devices.Values.LastOrDefault().Code;
            }
        }
    }

    /// <summary>A token as the sign-in gives it (for tests that start signed in).</summary>
    public string IssueToken()
    {
        lock (_gate)
        {
            var token = "mdo_" + Guid.NewGuid().ToString("N");
            _tokens.Add(token);
            return token;
        }
    }

    /// <summary>The device was removed in MatDo (Einstellungen › Verbundene Apps › Trennen): its token answers 401.</summary>
    public void RevokeAll()
    {
        lock (_gate)
        {
            _tokens.Clear();
        }
    }

    /// <summary>The person sees other projects now (a team shared one): the next change feed is full.</summary>
    public void ChangeVisibleProjects()
    {
        lock (_gate)
        {
            _visibleStamp += "b";
        }
    }

    /// <summary>A change made in MatDo's own pages (another device): a new revision.</summary>
    public TaskItem ChangeElsewhere(string taskId, Func<TaskItem, TaskItem> change)
    {
        lock (_gate)
        {
            return Tasks[taskId] = Stamp(change(Tasks[taskId]));
        }
    }

    public TaskItem AddElsewhere(string content, string? projectId = null, DateOnly? due = null)
    {
        lock (_gate)
        {
            var task = Stamp(new TaskItem { Id = NextId(), Content = content, ProjectId = projectId ?? Inbox, DueDate = due, CreatedAt = DateTimeOffset.UtcNow, Source = "Webhook" });
            Tasks[task.Id] = task;
            return task;
        }
    }

    public void DeleteElsewhere(string taskId)
    {
        lock (_gate)
        {
            Tasks.Remove(taskId);
            _deleted.Add((++_revision, "task", taskId));
        }
    }

    public TaskProject AddTeamProject(string name)
    {
        lock (_gate)
        {
            var project = new TaskProject { Id = NextId(), Name = name, Color = "#299438", TeamId = "7", TeamName = "Familie", Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
            Projects[project.Id] = project;
            return project;
        }
    }

    /// <summary>
    /// MatCloud's import of a record of the general sync (MatDesign docs/PRODUCT-MODULES.md section 5): it gets MatDo's own id (its sections and comments
    /// too); the caller gave its references MatDo's ids already. The inbox goes into MatDo's inbox. Returns the record as MatDo keeps it.
    /// </summary>
    public TaskProject Import(TaskProject project)
    {
        lock (_gate)
        {
            var sections = project.Sections.Select(section => section with { Id = NextId() }).ToList();
            var imported = project.IsInbox
                ? Projects[Inbox] with { Sections = [.. Projects[Inbox].Sections, .. sections] }
                : project with { Id = NextId(), Sections = sections };
            imported = imported with { Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
            Projects[imported.Id] = imported;
            return imported;
        }
    }

    /// <inheritdoc cref="Import(TaskProject)"/>
    public TaskLabel Import(TaskLabel label)
    {
        lock (_gate)
        {
            var imported = label with { Id = (Labels.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
            Labels[imported.Id] = imported;
            return imported;
        }
    }

    /// <inheritdoc cref="Import(TaskProject)"/>
    public TaskItem Import(TaskItem task)
    {
        lock (_gate)
        {
            var imported = Stamp(task with { Id = NextId(), Comments = [.. task.Comments.Select(comment => comment with { Id = NextId() })] });
            Tasks[imported.Id] = imported;
            return imported;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsOffline)
        {
            throw new HttpRequestException("Der Server ist nicht erreichbar (Test).");
        }

        var path = request.RequestUri!.AbsolutePath;
        if (!path.StartsWith("/api/apps/v1/", StringComparison.Ordinal))
        {
            return Answer(HttpStatusCode.NotFound, new { error = "not_found" });
        }

        return await AnswerAsync(request, path["/api/apps/v1/".Length..], signedIn: null, cancellationToken);
    }

    /// <summary>
    /// A call of the app API (<paramref name="path"/> after its base). <paramref name="signedIn"/>: the host checked the token itself (a MatCloud with MatDo's
    /// module: its device token; there is no device sign-in there), else MatDo checks its own <c>mdo_…</c> tokens.
    /// </summary>
    public async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, string path, bool? signedIn, CancellationToken cancellationToken)
    {
        if (IsOffline)
        {
            throw new HttpRequestException("Der Server ist nicht erreichbar (Test).");
        }

        if (FailAfterCalls is { } left)
        {
            FailAfterCalls = left > 0 ? left - 1 : null;
            if (left == 0)
            {
                throw new HttpRequestException("Die Verbindung ist abgebrochen (Test).");
            }
        }

        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var bytes = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var body = bytes is null || request.Content!.Headers.ContentType?.MediaType == "application/octet-stream" ? null : JsonNode.Parse(bytes) as JsonObject;
        lock (_gate)
        {
            Requests.Add($"{request.Method} {path}");
            if (signedIn is null && path.StartsWith("device/", StringComparison.Ordinal))
            {
                return Device(path, body!);
            }

            if (signedIn == false || (signedIn is null && (request.Headers.Authorization?.Parameter is not { } token || !_tokens.Contains(token))))
            {
                return Answer(HttpStatusCode.Unauthorized, new { error = "unauthorized", message = "Not signed in." });
            }

            var parts = path.Split('/');
            var method = request.Method.Method;
            return (method, parts) switch
            {
                ("GET", ["me"]) => Answer(HttpStatusCode.OK, new { id = "1", name = "Anna", email = "anna@example.com", timeZone = "Europe/Berlin", language = "de",
                    today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd"), keywords = new { project = new[] { "Projekt" }, label = new[] { "Label" }, priority = new[] { "Priorität" } },
                    features = new[] { "quick", "parse", "teams", "comments", "events" }.Concat(WithoutAttachments ? [] : ["attachments"]).Concat(WithoutDurations ? [] : ["duration"]).ToArray() }),
                ("GET", ["changes"]) => Changes(query["since"]),
                ("POST", ["projects"]) => SaveProject(body!, null),
                ("PATCH", ["projects", var id]) => Projects.ContainsKey(id) ? SaveProject(body!, id) : NotFound(),
                ("DELETE", ["projects", var id]) => DeleteProject(id),
                ("POST", ["projects", var id, "sections"]) => AddSection(id, body!),
                ("PATCH", ["sections", var id]) => ChangeSection(id, body!, delete: false),
                ("DELETE", ["sections", var id]) => ChangeSection(id, null, delete: true),
                ("GET", ["projects", var id, "members"]) => Projects.TryGetValue(id, out var team) && team.TeamId is not null
                    ? Answer(HttpStatusCode.OK, new[] { new { id = "1", name = "Anna" }, new { id = "2", name = "Ben" } })
                    : NotFound(),
                ("POST", ["labels"]) => SaveLabel(body!, null),
                ("PATCH", ["labels", var id]) => Labels.ContainsKey(id) ? SaveLabel(body!, id) : NotFound(),
                ("DELETE", ["labels", var id]) => Labels.Remove(id) ? Deleted("label", id) : NotFound(),
                ("POST", ["tasks"]) => CreateTask(body!),
                ("POST", ["tasks", "quick"]) => Quick(body!),
                ("POST", ["tasks", "reorder"]) => Reorder(body!),
                ("POST", ["parse"]) => Parse(body!),
                ("PATCH", ["tasks", var id]) => Tasks.ContainsKey(id) ? PatchTask(id, body!) : NotFound(),
                ("POST", ["tasks", var id, "complete"]) => Tasks.ContainsKey(id) ? Complete(id) : NotFound(),
                ("POST", ["tasks", var id, "reopen"]) => Tasks.ContainsKey(id) ? Reopen(id) : NotFound(),
                ("DELETE", ["tasks", var id]) => Tasks.ContainsKey(id) ? DeleteTask(id) : NotFound(),
                ("POST", ["tasks", var id, "comments"]) => Tasks.ContainsKey(id) ? Comment(id, body!) : NotFound(),
                ("DELETE", ["tasks", var id, "comments", var commentId]) => Tasks.ContainsKey(id) ? Uncomment(id, commentId) : NotFound(),
                ("POST", ["tasks", var id, "attachments"]) => Tasks.ContainsKey(id) ? Attach(id, query["name"] ?? "", bytes ?? [], "1", "Anna") : NotFound(),
                ("GET", ["attachments", var id]) => Files.TryGetValue(id, out var file) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) } : NotFound(),
                ("DELETE", ["attachments", var id]) => Unattach(id),
                _ => NotFound(),
            };
        }
    }

    // ---- Sign-in ---------------------------------------------------------------------------------------------------

    private HttpResponseMessage Device(string path, JsonObject body)
    {
        if (WithoutAppApi)
        {
            return NotFound();
        }

        if (path == "device/start")
        {
            if ((string?)body["client"] != "thixdo")
            {
                return Answer(HttpStatusCode.UnprocessableEntity, new { error = "client", message = "Unknown client.", field = "client" });
            }

            var deviceCode = Guid.NewGuid().ToString("N");
            var userCode = $"WXYZ-{_devices.Count + 1:D4}";
            _devices[deviceCode] = (userCode, false, false, false);
            return Answer(HttpStatusCode.OK, new { deviceCode, userCode, verificationUrl = $"{Server}/Account/Apps/Link?code={userCode}", interval = 1, expiresIn = 600 });
        }

        var code = (string?)body["deviceCode"] ?? "";
        if (!_devices.TryGetValue(code, out var device) || device.Fetched)
        {
            return Answer(HttpStatusCode.BadRequest, new { error = "expired_token" });
        }

        if (device.Denied)
        {
            return Answer(HttpStatusCode.BadRequest, new { error = "access_denied" });
        }

        if (!device.Approved)
        {
            return Answer((HttpStatusCode)428, new { error = "authorization_pending" });
        }

        _devices[code] = device with { Fetched = true };
        var token = "mdo_" + Guid.NewGuid().ToString("N");
        _tokens.Add(token);
        return Answer(HttpStatusCode.OK, new { token, accountName = "Anna" });
    }

    private void SetDevice(string userCode, bool approved)
    {
        lock (_gate)
        {
            var key = _devices.First(pair => pair.Value.Code == userCode).Key;
            _devices[key] = _devices[key] with { Approved = approved, Denied = !approved };
        }
    }

    // ---- Feed --------------------------------------------------------------------------------------------------------

    private HttpResponseMessage Changes(string? since)
    {
        var cursor = $"{_revision}:{_visibleStamp}";
        var parts = since?.Split(':');
        if (parts is not [var number, var stamp] || !long.TryParse(number, out var revision) || stamp != _visibleStamp)
        {
            return Answer(HttpStatusCode.OK, new
            {
                full = true,
                projects = Projects.Values,
                labels = Labels.Values,
                tasks = Tasks.Values,
                settings = new { id = "settings", keywords = new { project = new[] { "Projekt" } } },
                deleted = Array.Empty<object>(),
                cursor,
            });
        }

        return Answer(HttpStatusCode.OK, new
        {
            full = false,
            projects = Projects.Values.Where(project => project.Revision > revision),
            labels = Labels.Values.Where(label => label.Revision > revision),
            tasks = Tasks.Values.Where(task => task.Revision > revision),
            deleted = _deleted.Where(entry => entry.Revision > revision).Select(entry => new { kind = entry.Kind, id = entry.Id }),
            cursor,
        });
    }

    // ---- Projects, sections, labels ----------------------------------------------------------------------------------

    private HttpResponseMessage SaveProject(JsonObject body, string? id)
    {
        var project = id is null ? new TaskProject { Id = NextId(), Color = "#808080" } : Projects[id];
        project = Apply(project, body);
        if (project.Name.Trim().Length == 0)
        {
            return Answer(HttpStatusCode.UnprocessableEntity, new { error = "name", message = "Bitte einen Namen angeben.", field = "name" });
        }

        project = project with { Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
        Projects[project.Id] = project;
        return Answer(id is null ? HttpStatusCode.Created : HttpStatusCode.OK, project);
    }

    private HttpResponseMessage DeleteProject(string id)
    {
        if (!Projects.TryGetValue(id, out var project))
        {
            return NotFound();
        }

        if (project.IsInbox)
        {
            return Answer(HttpStatusCode.Conflict, new { error = "inbox", message = "The inbox cannot be deleted." });
        }

        Projects.Remove(id);
        foreach (var task in Tasks.Values.Where(task => task.ProjectId == id).ToList())
        {
            Tasks.Remove(task.Id);
            _deleted.Add((++_revision, "task", task.Id));
        }

        return Deleted("project", id);
    }

    private HttpResponseMessage AddSection(string projectId, JsonObject body)
    {
        if (!Projects.TryGetValue(projectId, out var project))
        {
            return NotFound();
        }

        var section = new ProjectSection { Id = NextId(), Name = (string?)body["name"] ?? "", SortOrder = project.Sections.Count };
        project = project with { Sections = [.. project.Sections, section], Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
        Projects[projectId] = project;
        return Answer(HttpStatusCode.Created, project);
    }

    private HttpResponseMessage ChangeSection(string sectionId, JsonObject? body, bool delete)
    {
        var project = Projects.Values.FirstOrDefault(candidate => candidate.Sections.Any(section => section.Id == sectionId));
        if (project is null)
        {
            return NotFound();
        }

        var sections = delete
            ? project.Sections.Where(section => section.Id != sectionId).ToList()
            : project.Sections.Select(section => section.Id == sectionId ? section with { Name = (string?)body!["name"] ?? section.Name, SortOrder = (int?)body["sortOrder"] ?? section.SortOrder } : section).ToList();
        project = project with { Sections = sections, Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
        Projects[project.Id] = project;
        if (delete)
        {
            foreach (var task in Tasks.Values.Where(task => task.SectionId == sectionId).ToList())
            {
                Tasks[task.Id] = Stamp(task with { SectionId = null });
            }
        }

        return Answer(HttpStatusCode.OK, project);
    }

    private HttpResponseMessage SaveLabel(JsonObject body, string? id)
    {
        // MatDo numbers every table on its own: label 1 and project 1 are two things
        var label = id is null ? new TaskLabel { Id = (Labels.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) } : Labels[id];
        label = Apply(label, body) with { Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow };
        Labels[label.Id] = label;
        return Answer(id is null ? HttpStatusCode.Created : HttpStatusCode.OK, label);
    }

    // ---- Tasks -------------------------------------------------------------------------------------------------------

    private HttpResponseMessage CreateTask(JsonObject body)
    {
        var clientId = (string?)body["clientId"];
        if (clientId is not null && _clientIds.TryGetValue(clientId, out var known))
        {
            return Answer(HttpStatusCode.OK, Tasks[known]);
        }

        body.Remove("clientId");
        var task = Apply(new TaskItem(), body);
        if (task.Content.Trim().Length == 0)
        {
            return Answer(HttpStatusCode.UnprocessableEntity, new { error = "content", message = "Bitte einen Namen angeben.", field = "content" });
        }

        task = Stamp(task with { Id = NextId(), ProjectId = task.ProjectId.Length > 0 ? task.ProjectId : Inbox, CreatedAt = DateTimeOffset.UtcNow, Source = "App" });
        Tasks[task.Id] = task;
        if (clientId is not null)
        {
            _clientIds[clientId] = task.Id;
        }

        return Answer(HttpStatusCode.Created, task);
    }

    private HttpResponseMessage Quick(JsonObject body)
    {
        var clientId = (string?)body["clientId"];
        if (clientId is not null && _clientIds.TryGetValue(clientId, out var known))
        {
            return Answer(HttpStatusCode.OK, Tasks[known]);
        }

        var parse = QuickAddParser.Parse((string?)body["text"], Context());
        var project = parse.Project is { } name ? Projects.Values.FirstOrDefault(candidate => candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id : null;
        var task = Stamp(new TaskItem
        {
            Id = NextId(),
            Content = parse.Title,
            ProjectId = project ?? (string?)body["projectId"] ?? Inbox,
            DueDate = parse.DueDate ?? (body["dueDate"] is { } due ? DateOnly.Parse((string)due!) : null),
            DueTime = parse.DueTime ?? (parse.DueDate is null && body["dueDate"] is not null && body["dueTime"] is { } at ? TimeOnly.Parse((string)at!) : null),
            DurationMinutes = parse.DurationMinutes,
            Recurrence = parse.Recurrence,
            RecurrenceText = parse.RecurrenceText,
            Priority = parse.Priority ?? 4,
            CreatedAt = DateTimeOffset.UtcNow,
            Source = "App",
        });
        Tasks[task.Id] = task;
        if (clientId is not null)
        {
            _clientIds[clientId] = task.Id;
        }

        return Answer(HttpStatusCode.Created, task);
    }

    private HttpResponseMessage Parse(JsonObject body)
    {
        var parse = QuickAddParser.Parse((string?)body["text"], Context());
        return Answer(HttpStatusCode.OK, new
        {
            content = parse.Title,
            dueDate = parse.DueDate,
            dueTime = parse.DueTime?.ToString("HH:mm"),
            durationMinutes = parse.DurationMinutes,
            recurrence = parse.Recurrence,
            recurrenceText = parse.RecurrenceText,
            priority = parse.Priority,
            projectName = parse.Project,
            labels = parse.Labels,
            marks = parse.Tokens.Select(token => new { start = token.Start, length = token.Length, kind = token.Kind.ToString().ToLowerInvariant() }),
        });
    }

    private HttpResponseMessage PatchTask(string id, JsonObject body)
    {
        Patches.Add((JsonObject)body.DeepClone());
        var before = Tasks[id];
        var task = Stamp(Apply(before, body));
        Tasks[id] = task;
        if (task.ProjectId != before.ProjectId)
        {
            foreach (var child in TaskRules.DescendantsOf(id, Tasks.Values))
            {
                Tasks[child.Id] = Stamp(child with { ProjectId = task.ProjectId, SectionId = null });
            }
        }

        return Answer(HttpStatusCode.OK, task);
    }

    private HttpResponseMessage Complete(string id)
    {
        var changed = TaskRules.Complete(Tasks[id], [.. Tasks.Values], DateOnly.FromDateTime(DateTime.Today), DateTimeOffset.Now, "Anna");
        foreach (var task in changed)
        {
            Tasks[task.Id] = Stamp(task);
        }

        return Answer(HttpStatusCode.OK, Tasks[id]);
    }

    private HttpResponseMessage Reopen(string id)
    {
        if (TaskRules.Reopen(Tasks[id]) is not { } reopened)
        {
            return Answer(HttpStatusCode.Conflict, new { error = "not_completed", message = "The task is open." });
        }

        Tasks[id] = Stamp(reopened);
        return Answer(HttpStatusCode.OK, Tasks[id]);
    }

    private HttpResponseMessage DeleteTask(string id)
    {
        foreach (var child in TaskRules.DescendantsOf(id, Tasks.Values))
        {
            Tasks.Remove(child.Id);
            _deleted.Add((++_revision, "task", child.Id));
        }

        Tasks.Remove(id);
        return Deleted("task", id);
    }

    private HttpResponseMessage Reorder(JsonObject body)
    {
        var ids = body["ids"]!.AsArray().Select(node => (string)node!).ToList();
        for (var position = 0; position < ids.Count; position++)
        {
            if (Tasks.TryGetValue(ids[position], out var task))
            {
                Tasks[task.Id] = Stamp(task with { SortOrder = position });
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Comment(string id, JsonObject body)
    {
        var task = Tasks[id];
        Tasks[id] = Stamp(task with { Comments = [.. task.Comments, new TaskComment { Id = NextId(), Author = "Anna", Text = (string?)body["text"] ?? "", CreatedAt = DateTimeOffset.UtcNow }] });
        return Answer(HttpStatusCode.Created, Tasks[id]);
    }

    private HttpResponseMessage Uncomment(string id, string commentId)
    {
        var task = Tasks[id];
        Tasks[id] = Stamp(task with { Comments = [.. task.Comments.Where(comment => comment.Id != commentId)] });
        return Answer(HttpStatusCode.OK, Tasks[id]);
    }

    /// <summary>An attachment as MatDo makes it: a program is refused (422 name), the task answers with it.</summary>
    private HttpResponseMessage Attach(string taskId, string name, byte[] bytes, string byId, string by)
    {
        if (AttachmentRules.IsProgram(name))
        {
            return Answer(HttpStatusCode.UnprocessableEntity, new { error = "invalid", message = "Programme und Skripte lassen sich nicht anhängen.", field = "name" });
        }

        AttachAs(taskId, name, bytes, byId, by);
        return Answer(HttpStatusCode.Created, Tasks[taskId]);
    }

    /// <summary>An attachment of someone (another member of a team: <paramref name="byId"/> other than "1").</summary>
    public string AttachAs(string taskId, string name, byte[] bytes, string byId, string by)
    {
        lock (_gate)
        {
            var id = NextId();
            Files[id] = bytes;
            var task = Tasks[taskId];
            var attachment = new TaskAttachment { Id = id, Name = name, Size = bytes.LongLength, ContentType = "application/octet-stream", CreatedAt = DateTimeOffset.UtcNow, CreatedBy = by, CreatedById = byId };
            Tasks[taskId] = Stamp(task with { Attachments = [.. task.Attachments ?? [], attachment] });
            return id;
        }
    }

    private HttpResponseMessage Unattach(string attachmentId)
    {
        var task = Tasks.Values.FirstOrDefault(item => (item.Attachments ?? []).Any(attachment => attachment.Id == attachmentId));
        if (task is null)
        {
            return NotFound();
        }

        if (task.Attachments!.Single(attachment => attachment.Id == attachmentId).CreatedById != "1")
        {
            return Answer(HttpStatusCode.Forbidden, new { error = "forbidden", message = "Einen Anhang entfernt nur, wer ihn angehängt hat." });
        }

        Files.Remove(attachmentId);
        Tasks[task.Id] = Stamp(task with { Attachments = [.. task.Attachments!.Where(attachment => attachment.Id != attachmentId)] });
        return Answer(HttpStatusCode.OK, Tasks[task.Id]);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------------

    private ParseContext Context() => new()
    {
        Today = DateOnly.FromDateTime(DateTime.Today),
        Now = TimeOnly.FromDateTime(DateTime.Now),
        Projects = [.. Projects.Values.Where(project => !project.IsInbox).Select(project => project.Name)],
        Labels = [.. Labels.Values.Select(label => label.Name)],
        Keywords = new Dictionary<KeywordKind, IReadOnlyList<string>> { [KeywordKind.Project] = ["Projekt"] },
    };

    /// <summary>The fields of a body over a record (only those it carries; <c>null</c> clears).</summary>
    private static T Apply<T>(T record, JsonObject body)
        where T : class
    {
        var node = (JsonObject)JsonSerializer.SerializeToNode(record, LibraryFiles.Options)!;
        foreach (var (key, value) in body)
        {
            node[key] = value?.DeepClone();
        }

        return node.Deserialize<T>(LibraryFiles.Options)!;
    }

    private TaskItem Stamp(TaskItem task) => task with { Revision = ++_revision, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "MatDo" };

    private HttpResponseMessage Deleted(string kind, string id)
    {
        _deleted.Add((++_revision, kind, id));
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private string NextId() => (_nextId++).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static HttpResponseMessage NotFound() => Answer(HttpStatusCode.NotFound, new { error = "not_found", message = "Not found." });

    private static HttpResponseMessage Answer(HttpStatusCode status, object value) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(value, value.GetType(), LibraryFiles.Options), Encoding.UTF8, "application/json"),
    };
}
