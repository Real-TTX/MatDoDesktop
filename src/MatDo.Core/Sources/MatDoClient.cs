using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatDo.Core.Files;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;
using MatDo.Core.Platform;

namespace MatDo.Core.Sources;

/// <summary>What <c>GET me</c> answers: the person, their day and keywords, what the server can.</summary>
public sealed record MatDoMe
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string? Email { get; init; }

    public string? TimeZone { get; init; }

    public string? Language { get; init; }

    public DateOnly? Today { get; init; }

    public Dictionary<string, List<string>>? Keywords { get; init; }

    public List<string> Features { get; init; } = [];
}

/// <summary>A deleted record of the change feed.</summary>
public sealed record MatDoDeleted(string Kind, string Id);

/// <summary>The change feed (<c>GET changes?since=</c>): the records changed after the cursor, the deleted ones, whether it is everything.</summary>
public sealed record MatDoChanges
{
    public bool Full { get; init; }

    public List<TaskProject> Projects { get; init; } = [];

    public List<TaskLabel> Labels { get; init; } = [];

    public List<TaskItem> Tasks { get; init; } = [];

    public ListSettings? Settings { get; init; }

    public List<MatDoDeleted> Deleted { get; init; } = [];

    public string Cursor { get; init; } = "";
}

/// <summary>The start of the sign-in of this computer in the browser (<c>POST device/start</c>).</summary>
public sealed record MatDoDeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

/// <summary>What <c>POST device/poll</c> gives once the person allowed this computer: its token (<c>mdo_…</c>) and whose it is.</summary>
public sealed record MatDoDeviceToken(string Token, string? AccountName);

/// <summary>What <c>POST parse</c> answers.</summary>
internal sealed record MatDoParse
{
    public string Content { get; init; } = "";

    public DateOnly? DueDate { get; init; }

    [System.Text.Json.Serialization.JsonConverter(typeof(ShortTimeConverter))]
    public TimeOnly? DueTime { get; init; }

    public int? DurationMinutes { get; init; }

    public string? Recurrence { get; init; }

    public string? RecurrenceText { get; init; }

    public int? Priority { get; init; }

    public string? ProjectId { get; init; }

    public string? ProjectName { get; init; }

    public string? SectionId { get; init; }

    public string? SectionName { get; init; }

    public List<string> Labels { get; init; } = [];

    public DateOnly? DeadlineDate { get; init; }

    public string? Description { get; init; }

    public List<MatDoMark> Marks { get; init; } = [];
}

internal sealed record MatDoMark(int Start, int Length, string Kind);

/// <summary>
/// An old key of a record MatCloud moved from its general sync into MatDo (<c>GET legacy-ids</c>): <c>kind</c> = <c>project</c>, <c>section</c>,
/// <c>label</c> or <c>task</c>, <c>old</c> = the key of the general sync, <c>id</c> = MatDo's id as a string.
/// </summary>
public sealed record MatDoLegacyId(string Kind, string Old, string Id);

/// <summary>
/// An error of MatDo's API (<c>{ "error", "message", "field" }</c>); MatCloud's own guard in front of MatDo's module answers <c>{ "message", "field" }</c>
/// (German) without <c>error</c>.
/// </summary>
internal sealed record MatDoError(string? Error, string? Message, string? Field);

/// <summary>
/// Where MatDo's app API answers and how a request is signed: a MatDo server (<c>/api/apps/v1</c>, its own device token <c>mdo_…</c>) or a MatCloud with
/// MatDo's module (<c>/api/v1/do</c>, the device token this computer has for MatCloud's app <c>do</c> and the header <c>X-MatCloud-Protocol: 1</c> on every
/// request; the sign-in is MatCloud's, there is no <c>device/start</c>).
/// </summary>
internal sealed record MatDoEndpoint(string ServerUrl, string? Token, string BasePath, IReadOnlyDictionary<string, string> Headers, bool IsMatCloud)
{
    /// <summary>A MatDo server with the token of its own sign-in.</summary>
    public static MatDoEndpoint Server(string serverUrl, string? token) =>
        new(serverUrl, token, MatDoClient.BasePath, new Dictionary<string, string>(), IsMatCloud: false);

    /// <summary>A MatCloud with MatDo's module, with the device token of the cloud connection.</summary>
    public static MatDoEndpoint MatCloud(string cloudUrl, string? token) => new(cloudUrl, token, MatDoClient.CloudBasePath,
        new Dictionary<string, string> { [global::MatCloud.Contract.CloudContract.ProtocolHeader] = global::MatCloud.Contract.CloudContract.ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        IsMatCloud: true);

    /// <summary>What a list says when the token is no longer known (401).</summary>
    public string SignedOutMessage => IsMatCloud ? MatDoClient.CloudSignedOutMessage : MatDoClient.SignedOutMessage;
}

/// <summary>MatDo does not know the record, or the person may not see it (404).</summary>
internal sealed class MatDoNotFoundException() : Exception("not found");

/// <summary>
/// The HTTP client of MatDo's API for apps (<c>/api/apps/v1</c>, docs/MATDO-API.md) with the token of this computer – or of the same API on a MatCloud with
/// MatDo's module (<see cref="MatDoEndpoint.MatCloud"/>: <c>/api/v1/do</c>, the cloud's device token, its protocol header). The bodies are MatDo's format
/// (<see cref="LibraryFiles.Options"/>). An unreachable server is a <see cref="StorageException"/> (<see cref="StorageErrorKind.Unreachable"/>), a token MatDo
/// does not know (401) one of <see cref="StorageErrorKind.Authentication"/>; what MatDo refuses is a <see cref="BusinessException"/> at its field.
/// </summary>
internal sealed class MatDoClient : IDisposable
{
    public const string BasePath = "/api/apps/v1";

    /// <summary>MatDo's app API on a MatCloud with MatDo's module (the same calls, bodies and change feed).</summary>
    public const string CloudBasePath = "/api/v1/do";

    /// <summary>The name of this app in MatDo's list of connected apps.</summary>
    public const string ClientId = "thixdo"; // the id the servers know this app by (MatPhoto, MatPaper, MatDo, MatBill, MatGate/MatDesk register it): it stays

    private readonly HttpClient _http;
    private readonly MatDoEndpoint _endpoint;

    private MatDoClient(HttpClient http, MatDoEndpoint endpoint)
    {
        _http = http;
        _endpoint = endpoint;
    }

    /// <summary>Lets the tests answer in place of a server.</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    public static MatDoClient Create(string serverUrl, string? token, TimeSpan? timeout = null) => Create(MatDoEndpoint.Server(serverUrl, token), timeout);

    public static MatDoClient Create(MatDoEndpoint endpoint, TimeSpan? timeout = null)
    {
        var handler = endpoint.IsMatCloud ? CloudClient.HandlerForTests?.Invoke() : HandlerForTests?.Invoke();
        var http = new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: true)
        {
            BaseAddress = new Uri(endpoint.ServerUrl.TrimEnd('/') + endpoint.BasePath + "/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"MatDo/{AppInfo.BuildNumber}");
        if (!string.IsNullOrEmpty(endpoint.Token))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.Token);
        }

        foreach (var (name, value) in endpoint.Headers)
        {
            http.DefaultRequestHeaders.Add(name, value);
        }

        return new MatDoClient(http, endpoint);
    }

    // ---- Sign-in -----------------------------------------------------------------------------------------------------

    /// <summary>Starts the sign-in of this computer: MatDo answers a code that the person confirms in the browser.</summary>
    public async Task<MatDoDeviceStart> StartDeviceSignInAsync(string deviceName, CancellationToken cancellationToken)
    {
        using var response = await PostAnonymousAsync("device/start", new { client = ClientId, deviceName }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            throw new StorageException(StorageErrorKind.Unknown, T("Dieser MatDo kennt die Anmeldung von Apps noch nicht – er braucht ein Update.", "This MatDo does not know the sign-in of apps yet – it needs an update."));
        }

        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorAsync(response, cancellationToken);
            throw new StorageException(StorageErrorKind.Unknown, error?.Message is { Length: > 0 } message ? $"MatDo: {message}" : F("MatDo hat die Anmeldung abgelehnt ({0}).", "MatDo refused the sign-in ({0}).", (int)response.StatusCode));
        }

        var start = await ReadAsync<MatDoDeviceStart>(response, cancellationToken);
        return string.IsNullOrEmpty(start.DeviceCode) || string.IsNullOrEmpty(start.VerificationUrl)
            ? throw new StorageException(StorageErrorKind.Unknown, T("Der Server hat etwas geantwortet, das diese App nicht lesen kann (ist es wirklich ein MatDo-Server?).", "The server answered something this app cannot read (is it really a MatDo server?)."))
            : start;
    }

    /// <summary>The token of this computer once the person allowed it in the browser; null while it waits (428).</summary>
    public async Task<MatDoDeviceToken?> PollDeviceSignInAsync(string deviceCode, CancellationToken cancellationToken)
    {
        using var response = await PostAnonymousAsync("device/poll", new { deviceCode }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.PreconditionRequired or HttpStatusCode.Accepted)
        {
            return null;
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return null; // asked too often: the next round
        }

        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorAsync(response, cancellationToken);
            throw new StorageException(StorageErrorKind.Authentication, error?.Error switch
            {
                "access_denied" => T("Die Anmeldung wurde in MatDo abgelehnt.", "The sign-in was refused in MatDo."),
                "expired_token" => T("Die Anmeldung ist abgelaufen oder schon erledigt. Bitte noch einmal.", "The sign-in has expired or is already done. Please try again."),
                _ when !string.IsNullOrWhiteSpace(error?.Message) => $"MatDo: {error.Message}",
                _ => T("Die Anmeldung wurde abgelehnt oder ist abgelaufen. Bitte noch einmal.", "The sign-in was refused or has expired. Please try again."),
            });
        }

        var token = await ReadAsync<MatDoDeviceToken>(response, cancellationToken);
        return token.Token?.StartsWith("mdo_", StringComparison.Ordinal) == true
            ? token
            : throw new StorageException(StorageErrorKind.Unknown, T("MatDo hat keinen gültigen Zugang geschickt.", "MatDo did not send a valid access key."));
    }

    // ---- Calls -------------------------------------------------------------------------------------------------------

    public Task<MatDoMe> MeAsync(CancellationToken cancellationToken) => SendAsync<MatDoMe>(HttpMethod.Get, "me", null, cancellationToken);

    /// <summary>The old keys of the records MatCloud moved from its general sync into MatDo (empty when nothing moved, and after 90 days).</summary>
    public Task<List<MatDoLegacyId>> LegacyIdsAsync(CancellationToken cancellationToken) =>
        SendAsync<List<MatDoLegacyId>>(HttpMethod.Get, "legacy-ids", null, cancellationToken);

    public Task<MatDoChanges> ChangesAsync(string? cursor, CancellationToken cancellationToken) =>
        SendAsync<MatDoChanges>(HttpMethod.Get, string.IsNullOrEmpty(cursor) ? "changes" : $"changes?since={Uri.EscapeDataString(cursor)}", null, cancellationToken);

    public Task<List<ProjectMember>> MembersAsync(string projectId, CancellationToken cancellationToken) =>
        SendAsync<List<ProjectMember>>(HttpMethod.Get, $"projects/{Uri.EscapeDataString(projectId)}/members", null, cancellationToken);

    public Task<MatDoParse> ParseAsync(string text, CancellationToken cancellationToken) =>
        SendAsync<MatDoParse>(HttpMethod.Post, "parse", new JsonObject { ["text"] = text }, cancellationToken);

    /// <summary>A call with a JSON body (or none) that answers a record.</summary>
    public Task<T> SendAsync<T>(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
        => SendAsync<T>(method, path, body?.ToJsonString(LibraryFiles.Options), cancellationToken);

    /// <summary>A call that answers a record or nothing (204): the JSON of the answer, null for none.</summary>
    public async Task<JsonElement?> SendForAnswerAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(Request(method, path, body?.ToJsonString(LibraryFiles.Options)), cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new StorageException(StorageErrorKind.Unknown, T("Der Server hat etwas geantwortet, das diese App nicht lesen kann (ist es wirklich ein MatDo-Server?).", "The server answered something this app cannot read (is it really a MatDo server?)."), ex);
        }
    }

    /// <summary>Sends the bytes of a file as an attachment of a task (<c>POST tasks/{id}/attachments?name=</c>); MatDo answers the task with its attachments.</summary>
    public async Task<TaskItem> UploadAttachmentAsync(string taskId, string name, Stream content, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"tasks/{Uri.EscapeDataString(taskId)}/attachments?name={Uri.EscapeDataString(name)}")
        {
            Content = new StreamContent(content),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await SendRawAsync(request, cancellationToken);
        return await ReadAsync<TaskItem>(response, cancellationToken);
    }

    /// <summary>The bytes of an attachment (<c>GET attachments/{id}</c>) into <paramref name="target"/> (written under another name first, then renamed).</summary>
    public async Task DownloadAttachmentAsync(string attachmentId, string target, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(new HttpRequestMessage(HttpMethod.Get, $"attachments/{Uri.EscapeDataString(attachmentId)}"), cancellationToken);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await response.Content.CopyToAsync(file, cancellationToken);
            }

            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>A call whose answer is not needed (204, or a record that the next change feed brings).</summary>
    public async Task SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(Request(method, path, body?.ToJsonString(LibraryFiles.Options)), cancellationToken);
    }

    /// <summary>
    /// The Server-Sent Events of MatDo (<c>GET events</c>): yields once per <c>event: changed</c> until the stream ends or <paramref name="cancellationToken"/>
    /// stops it (MatDo pings every 25 s).
    /// </summary>
    public async IAsyncEnumerable<string> EventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "events");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("MatDo ist nicht erreichbar ({0}).", "MatDo cannot be reached ({0}).", ex.Message), ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new StorageException(StorageErrorKind.Authentication, _endpoint.SignedOutMessage);
            }

            if (!response.IsSuccessStatusCode)
            {
                yield break;
            }

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    yield break;
                }

                if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    yield return line[6..].Trim();
                }
            }
        }
    }

    public void Dispose() => _http.Dispose();

    public static string SignedOutMessage => T("MatDo kennt dieses Gerät nicht mehr (abgemeldet oder getrennt). Melde die Liste unter „Listen“ wieder an.", "MatDo no longer knows this device (signed out or disconnected). Sign the list in again under “Lists”.");

    public static string CloudSignedOutMessage => T("Die MatCloud kennt dieses Gerät nicht mehr (abgemeldet oder entfernt). Melde MatDo unter Einstellungen › MatCloud wieder an.", "MatCloud no longer knows this device (signed out or removed). Sign MatDo in again under Settings › MatCloud.");

    private static HttpRequestMessage Request(HttpMethod method, string path, string? json)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, string? json, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(Request(method, path, json), cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return JsonSerializer.Deserialize<T>(text, LibraryFiles.Options) ?? throw new StorageException(StorageErrorKind.Unknown, CoreLanguage.T("MatDo hat eine leere Antwort geschickt.", "MatDo sent an empty answer."));
        }
        catch (JsonException ex)
        {
            throw new StorageException(StorageErrorKind.Unknown, CoreLanguage.T("Der Server hat etwas geantwortet, das diese App nicht lesen kann (ist es wirklich ein MatDo-Server?).", "The server answered something this app cannot read (is it really a MatDo server?)."), ex);
        }
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            using (request)
            {
                response = await _http.SendAsync(request, cancellationToken);
            }
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("MatDo ist nicht erreichbar ({0}).", "MatDo cannot be reached ({0}).", ex.Message), ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, T("MatDo antwortet nicht.", "MatDo does not answer."), ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var error = await ReadErrorAsync(response, cancellationToken);
            throw response.StatusCode switch
            {
                HttpStatusCode.NotFound => new MatDoNotFoundException(),
                HttpStatusCode.Unauthorized => new StorageException(StorageErrorKind.Authentication, _endpoint.SignedOutMessage),
                HttpStatusCode.Forbidden => new BusinessException(error?.Error == "forbidden" || string.IsNullOrWhiteSpace(error?.Message) ? T("Das darf in MatDo nur, wer das Team-Projekt verwaltet.", "In MatDo, only those who manage the team project may do this.") : error!.Message!),
                HttpStatusCode.TooManyRequests => new StorageException(StorageErrorKind.Unreachable, T("MatDo bremst: zu viele Anfragen. Gleich noch einmal.", "MatDo is slowing down: too many requests. Try again shortly.")),
                HttpStatusCode.InsufficientStorage => new BusinessException(German(error)),
                >= HttpStatusCode.InternalServerError => new StorageException(StorageErrorKind.Unreachable, F("MatDo hat einen Fehler ({0}).", "MatDo has an error ({0}).", (int)response.StatusCode)),
                _ => new BusinessException(German(error), FieldOf(error?.Field)),
            };
        }
    }

    private async Task<HttpResponseMessage> PostAnonymousAsync(string path, object body, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, path, JsonSerializer.Serialize(body, body.GetType(), LibraryFiles.Options));
        request.Headers.Authorization = null;
        try
        {
            return await _http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new StorageException(StorageErrorKind.Unreachable, F("MatDo ist nicht erreichbar ({0}).", "MatDo cannot be reached ({0}).", ex.Message), ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StorageException(StorageErrorKind.Unreachable, T("MatDo antwortet nicht.", "MatDo does not answer."), ex);
        }
    }

    private static async Task<MatDoError?> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return JsonSerializer.Deserialize<MatDoError>(await response.Content.ReadAsStringAsync(cancellationToken), LibraryFiles.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A field MatDo names (<c>content</c>) as the forms here name it (<c>Content</c>).</summary>
    private static string? FieldOf(string? field) => string.IsNullOrEmpty(field) ? null : char.ToUpperInvariant(field[0]) + field[1..];

    /// <summary>The refusals MatDo knows in German; any other one as MatDo wrote it (in the person's language).</summary>
    private static string German(MatDoError? error) => error?.Error switch
    {
        "inbox" => T("Den Eingang kann man nicht umbenennen, verschieben, archivieren oder löschen.", "The inbox cannot be renamed, moved, archived or deleted."),
        "cannot_reopen" => FolderSource.MovedSince,
        "invalid_body" => T("Der MatDo-Server hat die Anfrage nicht verstanden (ist diese App zu alt?).", "The MatDo server did not understand the request (is this app too old?)."),
        null when !string.IsNullOrWhiteSpace(error?.Message) => error!.Message!, // MatCloud's guard: { message, field }
        null => T("MatDo hat das abgelehnt.", "MatDo refused this."),
        _ when !string.IsNullOrWhiteSpace(error.Message) => error.Message!,
        _ => F("MatDo hat das abgelehnt ({0}).", "MatDo refused this ({0}).", error.Error),
    };
}
