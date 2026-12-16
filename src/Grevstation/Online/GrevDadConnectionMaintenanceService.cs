using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Grevstation.Profiles;
using Grevstation.Storage;

namespace Grevstation.Online;

public sealed record GrevDadServerCapabilities(
    bool Linking,
    bool DeviceTokens,
    bool TokenRotation,
    bool PerDeviceRevocation,
    bool LinkMetadataSync,
    bool Friends,
    bool FriendRequests,
    bool Presence,
    bool Activity,
    bool SessionHistory,
    bool ProgressionSync,
    bool ContentIdentity,
    bool OfflineHistoryReplay,
    bool StalePresenceReplay,
    bool ProfileTileSync = false,
    bool Messaging = false,
    bool CloudSaves = false,
    bool PlayInvites = false);

public sealed record GrevDadServerLimits(
    int LinkRequestSeconds,
    int TokenLifetimeSeconds,
    int TokenRotationOverlapSeconds,
    int PresenceMinSeconds,
    int PresenceMaxSeconds,
    int SyncBatchSessions,
    long CloudSaveMaxBytes = 0);

public sealed record GrevDadCapabilitiesSnapshot(
    int ApiVersion,
    bool Optional,
    string Environment,
    GrevDadServerCapabilities Capabilities,
    GrevDadServerLimits Limits,
    DateTimeOffset RetrievedAtUtc);

internal sealed record GrevDadCapabilitiesApiResponse(
    bool Ok,
    int ApiVersion,
    bool Optional,
    string Environment,
    GrevDadServerCapabilities Capabilities,
    GrevDadServerLimits Limits,
    string? Message);

internal sealed record GrevDadRotateTokenApiResponse(
    bool Ok,
    int ApiVersion,
    string? AccessToken,
    long? TokenExpiresAt,
    long? PreviousTokenValidUntil,
    string? Message);

/// <summary>
/// Maintains an optional Grev.dad device link after it already exists. This layer performs public
/// capability negotiation, local-link metadata reconciliation and safe credential rotation, but it
/// never participates in local Grevstation login or entitlement decisions. GrevDadAccountService
/// remains the account-state authority.
/// </summary>
public sealed class GrevDadConnectionMaintenanceService : IDisposable
{
    private const string AccessCredentialSlot = "access";
    private static readonly TimeSpan CapabilityCacheLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan RotationWindow = TimeSpan.FromDays(14);

    private readonly AppPaths _paths;
    private readonly GrevDadAccountService _accounts;
    private readonly WindowsCredentialSecretStore _secrets = new();
    private readonly HttpClient _http;
    private readonly JsonSerializerOptions _json = JsonDefaults.IndentedWeb;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private GrevDadCapabilitiesSnapshot? _capabilities;
    private bool _disposed;

    public GrevDadConnectionMaintenanceService(
        AppPaths paths,
        GrevDadAccountService accounts,
        Uri? baseUri = null)
    {
        _paths = paths;
        _accounts = accounts;
        _http = GrevDadNetworkSupport.CreateHttpClient(baseUri, accounts.BaseUri, TimeSpan.FromSeconds(8));
    }

    public GrevDadCapabilitiesSnapshot? LastCapabilities => _capabilities;

    public async Task<GrevDadCapabilitiesSnapshot> GetCapabilitiesAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var cached = _capabilities;
        if (!forceRefresh && cached is not null &&
            DateTimeOffset.UtcNow - cached.RetrievedAtUtc < CapabilityCacheLifetime)
        {
            return cached;
        }

        using var response = await _http.GetAsync("api/grev-home/capabilities", cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<GrevDadCapabilitiesApiResponse>(response, _json, cancellationToken);
        if (!response.IsSuccessStatusCode || !payload.Ok)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(payload.Message)
                    ? $"Grev.dad capability negotiation failed with HTTP {(int)response.StatusCode}."
                    : payload.Message);
        }
        if (payload.ApiVersion != GrevDadAccountService.SupportedApiVersion)
        {
            throw new InvalidDataException(
                $"Grev.dad API {payload.ApiVersion} is not compatible with this Grevstation build (API {GrevDadAccountService.SupportedApiVersion}).");
        }
        if (!payload.Optional)
        {
            throw new InvalidDataException("Grev.dad reported an incompatible contract: the Grevstation integration must remain optional.");
        }

        var snapshot = new GrevDadCapabilitiesSnapshot(
            payload.ApiVersion,
            payload.Optional,
            payload.Environment,
            payload.Capabilities,
            payload.Limits,
            DateTimeOffset.UtcNow);
        _capabilities = snapshot;
        return snapshot;
    }

    public async Task<bool> MaintainLinkedProfileAsync(
        LocalProfile profile,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;
        await _gate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var local = await _accounts.LoadLocalStateAsync(profile.GrevId, token);
            if (local.State is not (GrevDadConnectionState.Linked or GrevDadConnectionState.Offline))
            {
                return false;
            }

            GrevDadCapabilitiesSnapshot capabilities;
            try
            {
                capabilities = await GetCapabilitiesAsync(false, token);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException)
            {
                token.ThrowIfCancellationRequested();
                if (_capabilities is null)
                {
                    return false;
                }
                capabilities = _capabilities;
            }

            var validated = await _accounts.ValidateLinkedAccountAsync(profile.GrevId, token);
            if (validated.State != GrevDadConnectionState.Linked)
            {
                return false;
            }

            if (validated.TokenExpiresAtUtc is { } expiresAt &&
                expiresAt - DateTimeOffset.UtcNow <= RotationWindow &&
                capabilities.Capabilities.TokenRotation)
            {
                await RotateCredentialAsync(profile.GrevId, token);
            }

            if (capabilities.Capabilities.LinkMetadataSync)
            {
                await ReconcileLocalIdentityAsync(profile, token);
            }

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReconcileLocalIdentityAsync(
        LocalProfile profile,
        CancellationToken cancellationToken)
    {
        var token = _secrets.Read(profile.GrevId, AccessCredentialSlot);
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Put, "api/grev-home/link/metadata")
        {
            Content = JsonContent.Create(new
            {
                grevId = profile.GrevId,
                localUsername = profile.Username,
                localDisplayName = profile.DisplayName
            }, options: _json)
        };
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _accounts.ValidateLinkedAccountAsync(profile.GrevId, cancellationToken);
            return;
        }

        var payload = await GrevDadNetworkSupport.ReadJsonAsync<ApiEnvelope>(response, _json, cancellationToken);
        if (!response.IsSuccessStatusCode || !payload.Ok)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(payload.Message)
                    ? $"Grev.dad link metadata reconciliation failed with HTTP {(int)response.StatusCode}."
                    : payload.Message);
        }
        if (payload.ApiVersion is not null && payload.ApiVersion != GrevDadAccountService.SupportedApiVersion)
        {
            throw new InvalidDataException("Grev.dad returned an incompatible link metadata response.");
        }
    }

    private async Task RotateCredentialAsync(string grevId, CancellationToken cancellationToken)
    {
        var currentToken = _secrets.Read(grevId, AccessCredentialSlot);
        if (string.IsNullOrWhiteSpace(currentToken))
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/grev-home/token/rotate");
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", currentToken);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _accounts.ValidateLinkedAccountAsync(grevId, cancellationToken);
            return;
        }

        var payload = await GrevDadNetworkSupport.ReadJsonAsync<GrevDadRotateTokenApiResponse>(response, _json, cancellationToken);
        if (!response.IsSuccessStatusCode || !payload.Ok ||
            string.IsNullOrWhiteSpace(payload.AccessToken) || payload.TokenExpiresAt is null)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(payload.Message)
                    ? "Grev.dad did not return a complete rotated device credential."
                    : payload.Message);
        }
        if (payload.ApiVersion != GrevDadAccountService.SupportedApiVersion)
        {
            throw new InvalidDataException("Grev.dad returned a rotated credential for an incompatible API version.");
        }

        var newExpiry = DateTimeOffset.FromUnixTimeSeconds(payload.TokenExpiresAt.Value);

        // Persist the new credential first. The server keeps the previous token valid during its
        // overlap window, and stale local expiry metadata merely causes another safe maintenance
        // attempt. The reverse ordering could leave long-lived metadata pointing at an old token.
        _secrets.Write(grevId, AccessCredentialSlot, payload.AccessToken);
        await UpdateLocalTokenExpiryAsync(grevId, newExpiry, cancellationToken);
        await _accounts.LoadLocalStateAsync(grevId, cancellationToken);
    }

    private async Task UpdateLocalTokenExpiryAsync(
        string grevId,
        DateTimeOffset tokenExpiresAtUtc,
        CancellationToken cancellationToken)
    {
        var path = GetMetadataFile(grevId);
        if (!File.Exists(path))
        {
            throw new InvalidDataException("The Grev.dad device credential exists but its local link metadata is missing.");
        }

        GrevDadLinkMetadata metadata;
        try
        {
            await using var input = File.OpenRead(path);
            metadata = await JsonSerializer.DeserializeAsync<GrevDadLinkMetadata>(input, _json, cancellationToken)
                       ?? throw new InvalidDataException("The local Grev.dad link metadata is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The local Grev.dad link metadata is damaged.", ex);
        }

        var updated = metadata with
        {
            TokenExpiresAtUtc = tokenExpiresAtUtc,
            LastValidatedAtUtc = DateTimeOffset.UtcNow
        };
        await GrevDadNetworkSupport.WriteJsonAtomicallyAsync(path, updated, _json, cancellationToken);
    }

    private string GetMetadataFile(string grevId) =>
        Path.Combine(_paths.GetProfileConnections(grevId), "GrevDad", "link.json");

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // MainWindow owns this service for the lifetime of the process. Cancel outstanding network
        // maintenance, but do not dispose HttpClient/Semaphore underneath an async operation whose
        // finally block may still need them while WPF is completing shutdown.
        _shutdown.Cancel();
    }
}
