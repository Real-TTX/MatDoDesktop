using System.Globalization;
using System.Net.Http.Headers;
using MatCloud.Contract;

namespace MatDo.Core.Infrastructure;

/// <summary>
/// The HTTP calls of MatDo to MatCloud: a thin wrapper around <see cref="MatCloudClient"/> (the copied contract) for the sign-in, the account
/// and the general sync (<see cref="SyncContract"/>, app <see cref="CloudApps.Do"/>). One instance per server and token. Only
/// <see cref="Business.CloudSyncService"/> uses it. Errors are <see cref="CloudException"/> of the contract.
/// </summary>
internal sealed class CloudClient : IDisposable
{
    private readonly MatCloudClient _client;

    private CloudClient(string serverUrl, string? token) =>
        _client = new MatCloudClient(serverUrl, token, UserAgent, HandlerForTests?.Invoke());

    /// <summary>Tests talk to an in-memory server.</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    /// <summary>"MatDo/0.1.42-20261115 (Windows)": the cloud shows the version with the device.</summary>
    public static string UserAgent => $"MatDo/{Token(AppInfo.Version)} ({Token(AppInfo.PlatformName)})";

    public static CloudClient Create(string serverUrl, string? token) => new(serverUrl, token);

    public Task<DeviceLoginResponse> LoginAsync(string userName, string password, string deviceName, CancellationToken cancellationToken) =>
        _client.LoginAsync(new DeviceLoginRequest(userName, password, deviceName, AppInfo.PlatformName, AppInfo.Version, CloudApps.Do), cancellationToken);

    public Task<DeviceLinkStart> StartLinkAsync(string deviceName, CancellationToken cancellationToken) =>
        _client.StartLinkAsync(new DeviceLinkRequest(deviceName, AppInfo.PlatformName, AppInfo.Version, CloudApps.Do), cancellationToken);

    public Task<DeviceLoginResponse> WaitForLinkAsync(DeviceLinkStart start, CancellationToken cancellationToken) =>
        _client.WaitForLinkAsync(start, cancellationToken);

    public Task<DeviceLoginResponse?> RedeemHandoffAsync(DeviceHandoff handoff, CancellationToken cancellationToken) =>
        _client.RedeemHandoffAsync(handoff, cancellationToken);

    public Task LogoutAsync(CancellationToken cancellationToken) => _client.LogoutAsync(cancellationToken);

    public Task<SyncChangeSet> GetChangesAsync(long since, int limit, CancellationToken cancellationToken) =>
        _client.GetChangesAsync(since, limit, cancellationToken);

    public Task<WaitResult> WaitAsync(long since, int timeoutSeconds, CancellationToken cancellationToken) =>
        _client.WaitAsync(since, timeoutSeconds, cancellationToken);

    /// <summary>
    /// The highest revision of the cloud now, for a computer that has read up to <paramref name="read"/>: a long poll that says to have read one less answers
    /// at once (only a cloud that is behind by exactly one lets it wait a second).
    /// </summary>
    public async Task<long> GetLatestAsync(long read, CancellationToken cancellationToken) =>
        (await _client.WaitAsync(Math.Max(0, read - 1), 1, cancellationToken)).Latest;

    public Task<SyncPushResponse> PushAsync(SyncPushRequest request, CancellationToken cancellationToken) =>
        _client.PushAsync(request, cancellationToken);

    public void Dispose() => _client.Dispose();

    /// <summary>Only what a User-Agent header allows (letters, digits, '.', '-', '_').</summary>
    private static string Token(string text)
    {
        var token = new string(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-').ToArray()).Trim('-');
        return token.Length > 0 ? token : "unknown";
    }
}
