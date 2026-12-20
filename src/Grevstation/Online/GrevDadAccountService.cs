using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Grevstation.Profiles;
using Grevstation.Storage;

namespace Grevstation.Online;

/// <summary>
/// Owns every Grevstation ↔ Grev.dad network/account interaction. Local profile sign-in never
/// depends on this service: network failures become Offline snapshots and cached remote data.
/// Views and future social features consume this boundary rather than creating direct HTTP calls.
/// </summary>
public sealed partial class GrevDadAccountService : IDisposable
{
    public const int SupportedApiVersion = 1;

    private const string AccessCredentialSlot = "access";
    private const string PendingCredentialSlot = "pending";

    private readonly AppPaths _paths;
    private readonly WindowsCredentialSecretStore _secrets = new();
    private readonly HttpClient _http;
    private readonly JsonSerializerOptions _json = JsonDefaults.IndentedWeb;
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly Dictionary<string, GrevDadAccountSnapshot> _snapshots =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public GrevDadAccountService(AppPaths paths, Uri? baseUri = null)
    {
        _paths = paths;
        _http = GrevDadNetworkSupport.CreateHttpClient(
            baseUri,
            new Uri("https://grev.dad/", UriKind.Absolute),
            TimeSpan.FromSeconds(8));
    }

    public event Action<string, GrevDadAccountSnapshot>? SnapshotChanged;

    public Uri BaseUri => _http.BaseAddress!;

    public GrevDadAccountSnapshot GetLastSnapshot(string grevId)
    {
        ValidateGrevId(grevId);
        lock (_snapshots)
        {
            return _snapshots.TryGetValue(grevId, out var snapshot)
                ? snapshot
                : GrevDadAccountSnapshot.Unlinked;
        }
    }

    public async Task<GrevDadAccountSnapshot> LoadLocalStateAsync(
        string grevId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateGrevId(grevId);

        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            GrevDadLinkMetadata? metadata;
            string? accessToken;
            string? pendingSecret;
            try
            {
                metadata = await ReadMetadataAsync(grevId, cancellationToken);
                accessToken = _secrets.Read(grevId, AccessCredentialSlot);
                pendingSecret = _secrets.Read(grevId, PendingCredentialSlot);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
            {
                return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                    GrevDadConnectionState.Error,
                    null,
                    $"Grev.dad local link state could not be read safely: {ex.Message}",
                    null,
                    null));
            }

            if (!string.IsNullOrWhiteSpace(accessToken) && metadata is not null)
            {
                if (metadata.ApiVersion != SupportedApiVersion)
                {
                    return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                        GrevDadConnectionState.Error,
                        metadata.Account,
                        $"This linked account uses Grev.dad API {metadata.ApiVersion}; Grevstation supports API {SupportedApiVersion}.",
                        metadata.LastValidatedAtUtc,
                        metadata.TokenExpiresAtUtc));
                }

                var state = metadata.TokenExpiresAtUtc <= DateTimeOffset.UtcNow
                    ? GrevDadConnectionState.Expired
                    : GrevDadConnectionState.Linked;
                return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                    state,
                    metadata.Account,
                    state == GrevDadConnectionState.Expired ? "The Grev.dad device credential has expired." : null,
                    metadata.LastValidatedAtUtc,
                    metadata.TokenExpiresAtUtc));
            }

            if (!string.IsNullOrWhiteSpace(pendingSecret))
            {
                var pending = DeserializePendingCredential(pendingSecret);
                if (pending is not null && pending.ExpiresAtUtc > DateTimeOffset.UtcNow)
                {
                    return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                        GrevDadConnectionState.Linking,
                        metadata?.Account,
                        "Waiting for Grev.dad account approval or completion of the local link commit.",
                        metadata?.LastValidatedAtUtc,
                        metadata?.TokenExpiresAtUtc));
                }

                TryDeleteSecret(grevId, PendingCredentialSlot);
            }

            if (metadata is not null || !string.IsNullOrWhiteSpace(accessToken))
            {
                return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                    GrevDadConnectionState.Error,
                    metadata?.Account,
                    metadata is null
                        ? "A Grev.dad access credential exists but its local link metadata is missing. Grevstation will not guess that this GrevID is unlinked. Unlink/re-link the account to repair the local state."
                        : "Grev.dad link metadata exists but its Windows access credential is missing. Grevstation will not guess that this GrevID is unlinked. Unlink/re-link the account to repair the local state.",
                    metadata?.LastValidatedAtUtc,
                    metadata?.TokenExpiresAtUtc));
            }

            return PublishSnapshot(grevId, GrevDadAccountSnapshot.Unlinked);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task<GrevDadLinkStart> BeginLinkAsync(
        LocalProfile profile,
        string? deviceName = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        ValidateGrevId(profile.GrevId);

        var requestBody = new
        {
            grevId = profile.GrevId,
            username = profile.Username,
            displayName = profile.DisplayName,
            deviceName = string.IsNullOrWhiteSpace(deviceName)
                ? Environment.MachineName
                : deviceName.Trim()
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/grev-home/link/start")
        {
            Content = JsonContent.Create(requestBody, options: _json)
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<LinkStartApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        EnsureApiVersion(payload.ApiVersion);

        if (string.IsNullOrWhiteSpace(payload.LinkId) ||
            string.IsNullOrWhiteSpace(payload.DeviceCode) ||
            string.IsNullOrWhiteSpace(payload.UserCode) ||
            !Uri.TryCreate(payload.VerificationUri, UriKind.Absolute, out var verificationUri))
        {
            throw new InvalidDataException("Grev.dad returned an incomplete link request.");
        }

        var expiresAt = FromUnixSeconds(payload.ExpiresAt);
        var pending = new GrevDadPendingCredential(
            payload.LinkId,
            payload.DeviceCode,
            expiresAt,
            Math.Clamp(payload.IntervalSeconds, 2, 30));
        _secrets.Write(profile.GrevId, PendingCredentialSlot, JsonSerializer.Serialize(pending, _json));

        PublishSnapshot(profile.GrevId, new GrevDadAccountSnapshot(
            GrevDadConnectionState.Linking,
            null,
            "Approve this GrevID from Grev.dad to finish linking.",
            DateTimeOffset.UtcNow,
            null));

        return new GrevDadLinkStart(
            payload.LinkId,
            payload.UserCode,
            verificationUri,
            expiresAt,
            pending.PollIntervalSeconds);
    }

    public async Task<GrevDadLinkPollResult> PollLinkAsync(
        string grevId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateGrevId(grevId);
        var pendingSecret = _secrets.Read(grevId, PendingCredentialSlot);
        var pending = DeserializePendingCredential(pendingSecret);
        if (pending is null)
        {
            return new GrevDadLinkPollResult(
                GrevDadLinkPollState.Expired,
                null,
                "There is no active Grev.dad link request for this GrevID.");
        }

        if (pending.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            TryDeleteSecret(grevId, PendingCredentialSlot);
            PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Expired,
                null,
                "The Grev.dad link request expired.",
                null,
                null));
            return new GrevDadLinkPollResult(GrevDadLinkPollState.Expired, null, "The Grev.dad link request expired.");
        }

        using var request = CreateAuthorizedRequest(
            HttpMethod.Get,
            $"api/grev-home/link/status?id={Uri.EscapeDataString(pending.LinkId)}",
            pending.DeviceCode);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<LinkStatusApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);

        var state = payload.Status.ToLowerInvariant() switch
        {
            "pending" => GrevDadLinkPollState.Pending,
            "approved" => GrevDadLinkPollState.Approved,
            "denied" => GrevDadLinkPollState.Denied,
            "expired" => GrevDadLinkPollState.Expired,
            "revoked" => GrevDadLinkPollState.Revoked,
            _ => throw new InvalidDataException("Grev.dad returned an unknown link state.")
        };

        if (state == GrevDadLinkPollState.Pending)
        {
            PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Linking,
                null,
                "Waiting for Grev.dad account approval.",
                DateTimeOffset.UtcNow,
                null));
            return new GrevDadLinkPollResult(state, null, payload.Message);
        }

        if (state != GrevDadLinkPollState.Approved)
        {
            TryDeleteSecret(grevId, PendingCredentialSlot);
            var connectionState = state switch
            {
                GrevDadLinkPollState.Denied => GrevDadConnectionState.Unlinked,
                GrevDadLinkPollState.Expired => GrevDadConnectionState.Expired,
                _ => GrevDadConnectionState.Revoked
            };
            PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                connectionState,
                null,
                payload.Message,
                DateTimeOffset.UtcNow,
                null));
            return new GrevDadLinkPollResult(state, null, payload.Message);
        }

        if (payload.ApiVersion is null)
        {
            throw new InvalidDataException("Grev.dad omitted its API version from the approved link response.");
        }
        EnsureApiVersion(payload.ApiVersion.Value);
        if (payload.Account is null ||
            string.IsNullOrWhiteSpace(payload.AccessToken) ||
            payload.TokenExpiresAt is null)
        {
            throw new InvalidDataException("Grev.dad approved the link but did not return complete device credentials.");
        }
        EnsureAccountMatchesGrevId(grevId, payload.Account);

        var tokenExpiresAt = FromUnixSeconds(payload.TokenExpiresAt.Value);
        var metadata = new GrevDadLinkMetadata(
            payload.ApiVersion.Value,
            payload.Account,
            DateTimeOffset.UtcNow,
            tokenExpiresAt,
            DateTimeOffset.UtcNow);

        // Commit the non-secret authority first. If Credential Manager fails, the pending device
        // credential remains so the approved link can be polled again and completed without inventing
        // or losing account identity. Never leave an access token as the only evidence of a link.
        await WriteMetadataAsync(grevId, metadata, cancellationToken);
        _secrets.Write(grevId, AccessCredentialSlot, payload.AccessToken);
        _secrets.Delete(grevId, PendingCredentialSlot);
        await TryMergeCacheAsync(grevId, payload.Account, friends: null, activity: null, cancellationToken);

        PublishSnapshot(grevId, new GrevDadAccountSnapshot(
            GrevDadConnectionState.Linked,
            payload.Account,
            null,
            DateTimeOffset.UtcNow,
            tokenExpiresAt));
        return new GrevDadLinkPollResult(state, payload.Account, null);
    }

    public async Task<GrevDadAccountSnapshot> ValidateLinkedAccountAsync(
        string grevId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateGrevId(grevId);

        GrevDadLinkMetadata? metadata;
        string? token;
        try
        {
            metadata = await ReadMetadataAsync(grevId, cancellationToken);
            token = _secrets.Read(grevId, AccessCredentialSlot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Error,
                null,
                $"Grev.dad local link state could not be validated safely: {ex.Message}",
                null,
                null));
        }

        if (metadata is null && string.IsNullOrWhiteSpace(token))
        {
            return PublishSnapshot(grevId, GrevDadAccountSnapshot.Unlinked);
        }
        if (metadata is null || string.IsNullOrWhiteSpace(token))
        {
            return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Error,
                metadata?.Account,
                metadata is null
                    ? "A Grev.dad access credential exists but its local link metadata is missing. Grevstation will not guess that this GrevID is unlinked."
                    : "Grev.dad link metadata exists but its Windows access credential is missing. Grevstation will not guess that this GrevID is unlinked.",
                metadata?.LastValidatedAtUtc,
                metadata?.TokenExpiresAtUtc));
        }

        if (metadata.ApiVersion != SupportedApiVersion)
        {
            return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Error,
                metadata.Account,
                $"This linked account uses Grev.dad API {metadata.ApiVersion}; Grevstation supports API {SupportedApiVersion}.",
                metadata.LastValidatedAtUtc,
                metadata.TokenExpiresAtUtc));
        }

        if (metadata.TokenExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Expired,
                metadata.Account,
                "The Grev.dad device credential has expired. Link the account again.",
                metadata.LastValidatedAtUtc,
                metadata.TokenExpiresAtUtc));
        }

        try
        {
            using var request = CreateAuthorizedRequest(HttpMethod.Get, "api/grev-home/me", token);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                TryDeleteSecret(grevId, AccessCredentialSlot);
                TryDeleteMetadataFile(grevId);
                return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                    GrevDadConnectionState.Revoked,
                    metadata.Account,
                    "The Grev.dad link was revoked or is no longer valid.",
                    DateTimeOffset.UtcNow,
                    metadata.TokenExpiresAtUtc));
            }

            var payload = await GrevDadNetworkSupport.ReadJsonAsync<AccountApiResponse>(response, _json, cancellationToken);
            EnsureSuccessful(response, payload.Ok, payload.Message);
            EnsureApiVersion(payload.ApiVersion);
            if (payload.Account is null)
            {
                throw new InvalidDataException("Grev.dad returned no account for this linked device.");
            }
            EnsureAccountMatchesGrevId(grevId, payload.Account);

            var updated = metadata with
            {
                Account = payload.Account,
                LastValidatedAtUtc = DateTimeOffset.UtcNow
            };
            await WriteMetadataAsync(grevId, updated, cancellationToken);
            await TryMergeCacheAsync(grevId, payload.Account, friends: null, activity: null, cancellationToken);
            return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Linked,
                payload.Account,
                null,
                DateTimeOffset.UtcNow,
                metadata.TokenExpiresAtUtc));
        }
        catch (Exception ex) when (IsNetworkFailure(ex))
        {
            return PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Offline,
                metadata.Account,
                "Grev.dad is currently unavailable. Local Grevstation sign-in is unaffected.",
                metadata.LastValidatedAtUtc,
                metadata.TokenExpiresAtUtc));
        }
    }

    public async Task UnlinkAsync(
        string grevId,
        bool clearLocalIfOffline = true,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateGrevId(grevId);
        var token = _secrets.Read(grevId, AccessCredentialSlot);
        Exception? remoteFailure = null;

        if (!string.IsNullOrWhiteSpace(token))
        {
            try
            {
                using var request = CreateAuthorizedRequest(HttpMethod.Post, "api/grev-home/token/revoke", token);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode != HttpStatusCode.Unauthorized)
                {
                    var payload = await GrevDadNetworkSupport.ReadJsonAsync<ApiEnvelope>(response, _json, cancellationToken);
                    EnsureSuccessful(response, payload.Ok, payload.Message);
                }
            }
            catch (Exception ex) when (IsNetworkFailure(ex))
            {
                remoteFailure = ex;
                if (!clearLocalIfOffline)
                {
                    throw;
                }
            }
        }

        var cleanupFailures = new List<string>();
        TryDeleteLocalSecret(grevId, AccessCredentialSlot, "access credential", cleanupFailures);
        TryDeleteLocalSecret(grevId, PendingCredentialSlot, "pending link credential", cleanupFailures);
        TryDeleteLocalFile(GetMetadataFile(grevId), "link metadata", cleanupFailures);

        if (cleanupFailures.Count > 0)
        {
            var message =
                "Grev.dad unlink could not finish local cleanup: " + string.Join("; ", cleanupFailures) +
                ". Grevstation will not report this GrevID as cleanly unlinked until those local artifacts are removed.";
            PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Error,
                null,
                message,
                null,
                null));
            throw new InvalidOperationException(message);
        }

        PublishSnapshot(grevId, new GrevDadAccountSnapshot(
            GrevDadConnectionState.Unlinked,
            null,
            remoteFailure is null
                ? null
                : "Local link removed while Grev.dad was offline. The remote device token will expire or can be revoked from the site later.",
            null,
            null));
    }

    public async Task<IReadOnlyList<GrevDadFriend>> GetFriendsAsync(
        string grevId,
        bool allowCachedWhenOffline = true,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendAuthorizedAsync(grevId, HttpMethod.Get, "api/grev-home/friends", null, cancellationToken);
            var payload = await GrevDadNetworkSupport.ReadJsonAsync<FriendsApiResponse>(response, _json, cancellationToken);
            EnsureSuccessful(response, payload.Ok, payload.Message);
            var friends = (payload.Friends ?? Array.Empty<FriendApiPayload>())
                .Select(ToFriend)
                .ToArray();
            await TryMergeCacheAsync(grevId, account: null, friends, activity: null, cancellationToken);
            return friends;
        }
        catch (Exception ex) when (allowCachedWhenOffline && IsNetworkFailure(ex))
        {
            return (await ReadCacheAsync(grevId, cancellationToken)).Friends;
        }
    }

    public async Task<IReadOnlyList<GrevDadMemberSearchResult>> SearchMembersAsync(
        string grevId,
        string query,
        CancellationToken cancellationToken = default)
    {
        query = query.Trim();
        if (query.Length < 2)
        {
            return Array.Empty<GrevDadMemberSearchResult>();
        }

        using var response = await SendAuthorizedAsync(
            grevId,
            HttpMethod.Get,
            $"api/grev-home/users?q={Uri.EscapeDataString(query)}",
            null,
            cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<MemberSearchApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return payload.Users ?? Array.Empty<GrevDadMemberSearchResult>();
    }

    public async Task<GrevDadFriendRequestsSnapshot> GetFriendRequestsAsync(
        string grevId,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAuthorizedAsync(grevId, HttpMethod.Get, "api/grev-home/friend-requests", null, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<FriendRequestsApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return new GrevDadFriendRequestsSnapshot(
            (payload.Incoming ?? Array.Empty<FriendRequestApiPayload>()).Select(ToFriendRequest).ToArray(),
            (payload.Outgoing ?? Array.Empty<FriendRequestApiPayload>()).Select(ToFriendRequest).ToArray());
    }

    public async Task SendFriendRequestAsync(
        string grevId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await SendMutationAsync(grevId, HttpMethod.Post, "api/grev-home/friend-requests", new { userId }, cancellationToken);
    }

    public async Task<GrevDadFriendCodeResult> FindByFriendCodeAsync(
        string grevId,
        string friendCode,
        CancellationToken cancellationToken = default)
    {
        var normalized = friendCode.Trim().ToUpperInvariant();
        using var response = await SendAuthorizedAsync(grevId, HttpMethod.Get,
            $"api/grev-home/friends/lookup?code={Uri.EscapeDataString(normalized)}", null, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<FriendCodeLookupApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return payload.User ?? throw new InvalidDataException("Grev.dad returned no member for that friend code.");
    }

    public async Task<GrevDadPublicCard> SavePublicCardAsync(
        string grevId,
        GrevDadPublicCard card,
        CancellationToken cancellationToken = default)
    {
        // Display options only. Bio, headline, avatar and banner are the shared grev.dad identity
        // and travel through UpdateIdentityAsync, so saving card options from this PC can never
        // overwrite a picture or bio that was changed on the website.
        var options = new Dictionary<string, object?>
        {
            ["theme"] = card.Theme,
            ["frame"] = card.Frame,
            ["avatarShape"] = card.AvatarShape,
            ["showUsername"] = card.ShowUsername,
            ["showLevel"] = card.ShowLevel,
            ["showXp"] = card.ShowXp,
            ["showPlaytime"] = card.ShowPlaytime,
            ["showSessions"] = card.ShowSessions,
            ["showStatus"] = card.ShowStatus,
            ["statusMessage"] = card.StatusMessage,
            // Tile animation, tile/banner scene and profile backdrop, so friends see them too.
            ["animation"] = card.Animation,
            ["scene"] = card.Scene,
            ["backdropScene"] = card.BackdropScene
        };
        using var response = await SendAuthorizedAsync(grevId, HttpMethod.Put, "api/grev-home/public-card", new { card = options }, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<PublicCardApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return payload.Card ?? card;
    }

    public async Task<GrevDadInbox> GetInboxAsync(string grevId, CancellationToken cancellationToken = default)
    {
        using var response = await SendAuthorizedAsync(grevId, HttpMethod.Get, "api/grev-home/messages", null, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<GrevDadInbox>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return payload;
    }

    public async Task<GrevDadMessagePage> GetMessagesAsync(string grevId, string friendId, string? before = null, CancellationToken cancellationToken = default)
    {
        using var response = await SendAuthorizedAsync(grevId, HttpMethod.Get,
            $"api/grev-home/messages/{Uri.EscapeDataString(friendId)}" + (before is null ? "" : $"?before={Uri.EscapeDataString(before)}"), null, cancellationToken);
        var page = await GrevDadNetworkSupport.ReadJsonAsync<GrevDadMessagePage>(response, _json, cancellationToken);
        EnsureSuccessful(response, page.Ok, page.Message);
        return page;
    }

    public Task SendMessageAsync(string grevId, string friendId, string messageId, string body, CancellationToken cancellationToken = default) =>
        SendMutationAsync(grevId, HttpMethod.Post, $"api/grev-home/messages/{Uri.EscapeDataString(friendId)}", new { messageId, body }, cancellationToken);

    public Task MarkMessagesReadAsync(string grevId, string friendId, string messageId, CancellationToken cancellationToken = default) =>
        SendMutationAsync(grevId, HttpMethod.Post, $"api/grev-home/messages/{Uri.EscapeDataString(friendId)}/read", new { messageId }, cancellationToken);

    public async Task AcceptFriendRequestAsync(string grevId, string requestId, CancellationToken cancellationToken = default) =>
        await SendMutationAsync(grevId, HttpMethod.Post, $"api/grev-home/friend-requests/{Uri.EscapeDataString(requestId)}/accept", null, cancellationToken);

    public async Task DeclineFriendRequestAsync(string grevId, string requestId, CancellationToken cancellationToken = default) =>
        await SendMutationAsync(grevId, HttpMethod.Post, $"api/grev-home/friend-requests/{Uri.EscapeDataString(requestId)}/decline", null, cancellationToken);

    public async Task CancelFriendRequestAsync(string grevId, string requestId, CancellationToken cancellationToken = default) =>
        await SendMutationAsync(grevId, HttpMethod.Delete, $"api/grev-home/friend-requests/{Uri.EscapeDataString(requestId)}", null, cancellationToken);

    public async Task RemoveFriendAsync(string grevId, string userId, CancellationToken cancellationToken = default) =>
        await SendMutationAsync(grevId, HttpMethod.Delete, $"api/grev-home/friends/{Uri.EscapeDataString(userId)}", null, cancellationToken);

    public async Task<GrevDadPresence> UpdatePresenceAsync(
        string grevId,
        string availability,
        string activityType,
        string activityText,
        string statusText = "",
        int expiresInSeconds = 300,
        CancellationToken cancellationToken = default)
    {
        var body = new
        {
            availability,
            activityType,
            activityText,
            statusText,
            expiresInSeconds = Math.Clamp(expiresInSeconds, 60, 600)
        };
        using var response = await SendAuthorizedAsync(grevId, HttpMethod.Put, "api/grev-home/presence", body, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<PresenceApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return ToPresence(payload.Presence);
    }

    public async Task<IReadOnlyList<GrevDadActivityEvent>> GetActivityAsync(
        string grevId,
        int limit = 50,
        bool allowCachedWhenOffline = true,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 100);
        try
        {
            using var response = await SendAuthorizedAsync(grevId, HttpMethod.Get, $"api/grev-home/activity?limit={limit}", null, cancellationToken);
            var payload = await GrevDadNetworkSupport.ReadJsonAsync<ActivityApiResponse>(response, _json, cancellationToken);
            EnsureSuccessful(response, payload.Ok, payload.Message);
            var events = (payload.Events ?? Array.Empty<ActivityApiPayload>()).Select(ToActivity).ToArray();
            await TryMergeCacheAsync(grevId, account: null, friends: null, events, cancellationToken);
            return events;
        }
        catch (Exception ex) when (allowCachedWhenOffline && IsNetworkFailure(ex))
        {
            return (await ReadCacheAsync(grevId, cancellationToken)).Activity;
        }
    }

    public async Task PublishAppActivityAsync(
        string grevId,
        bool started,
        string appId,
        string appName,
        string detail = "",
        string visibility = "friends",
        CancellationToken cancellationToken = default)
    {
        await SendMutationAsync(
            grevId,
            HttpMethod.Post,
            "api/grev-home/activity",
            new
            {
                type = started ? "app.started" : "app.stopped",
                appId,
                appName,
                detail,
                visibility
            },
            cancellationToken);
    }

    public async Task CancelPendingLinkAsync(string grevId, CancellationToken cancellationToken = default)
    {
        ValidateGrevId(grevId);
        await Task.CompletedTask;
        _secrets.Delete(grevId, PendingCredentialSlot);

        var metadata = await ReadMetadataAsync(grevId, cancellationToken);
        var accessToken = _secrets.Read(grevId, AccessCredentialSlot);
        if (metadata is not null || !string.IsNullOrWhiteSpace(accessToken))
        {
            PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Error,
                metadata?.Account,
                "The pending link request was cancelled, but an existing/incomplete Grev.dad link remains. Use Unlink Grev.dad to remove it deliberately.",
                metadata?.LastValidatedAtUtc,
                metadata?.TokenExpiresAtUtc));
            return;
        }

        PublishSnapshot(grevId, GrevDadAccountSnapshot.Unlinked);
    }

    private async Task<HttpResponseMessage> SendAuthorizedAsync(
        string grevId,
        HttpMethod method,
        string relativeUri,
        object? body,
        CancellationToken cancellationToken)
    {
        ValidateGrevId(grevId);
        var token = _secrets.Read(grevId, AccessCredentialSlot);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("This GrevID is not linked to Grev.dad.");
        }

        var request = CreateAuthorizedRequest(method, relativeUri, token, body);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch
        {
            request.Dispose();
            throw;
        }
        request.Dispose();

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            TryDeleteSecret(grevId, AccessCredentialSlot);

            GrevDadLinkMetadata? metadata = null;
            try
            {
                metadata = await ReadMetadataAsync(grevId, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Server authority already established that the credential is not authorised. A
                // local metadata problem must not hide that revoked state from this shell session.
            }

            // Clear local link metadata too, not just the credential. Otherwise a cold read after
            // restart (LoadLocalStateAsync) sees metadata-without-credential and reports the
            // ambiguous "repair via unlink/re-link" Error state instead of the Revoked state this
            // session just correctly detected - a legitimately revoked link should just look
            // Unlinked on the next launch, not broken.
            TryDeleteMetadataFile(grevId);

            PublishSnapshot(grevId, new GrevDadAccountSnapshot(
                GrevDadConnectionState.Revoked,
                metadata?.Account,
                "The Grev.dad device link is no longer authorised.",
                DateTimeOffset.UtcNow,
                metadata?.TokenExpiresAtUtc));
            throw new InvalidOperationException("The Grev.dad device link is no longer authorised.");
        }

        return response;
    }

    private async Task SendMutationAsync(
        string grevId,
        HttpMethod method,
        string relativeUri,
        object? body,
        CancellationToken cancellationToken)
    {
        using var response = await SendAuthorizedAsync(grevId, method, relativeUri, body, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<ApiEnvelope>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
    }

    private HttpRequestMessage CreateAuthorizedRequest(
        HttpMethod method,
        string relativeUri,
        string token,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, relativeUri);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: _json);
        }
        return request;
    }

    private static void EnsureSuccessful(HttpResponseMessage response, bool ok, string? message)
    {
        if (response.IsSuccessStatusCode && ok)
        {
            return;
        }

        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(message)
                ? $"Grev.dad request failed with HTTP {(int)response.StatusCode}."
                : message);
    }

    private static bool IsNetworkFailure(Exception exception) =>
        exception is HttpRequestException or TaskCanceledException or TimeoutException;

    private void EnsureApiVersion(int version)
    {
        if (version != SupportedApiVersion)
        {
            throw new InvalidDataException(
                $"Grev.dad API {version} is not compatible with this Grevstation build (API {SupportedApiVersion}).");
        }
    }

    private static void EnsureAccountMatchesGrevId(string grevId, GrevDadRemoteAccount account)
    {
        if (!string.Equals(grevId, account.GrevId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Grev.dad returned an account linked to a different GrevID.");
        }
    }

    private GrevDadAccountSnapshot PublishSnapshot(string grevId, GrevDadAccountSnapshot snapshot)
    {
        lock (_snapshots)
        {
            _snapshots[grevId] = snapshot;
        }
        SnapshotChanged?.Invoke(grevId, snapshot);
        return snapshot;
    }

    private async Task<GrevDadLinkMetadata?> ReadMetadataAsync(string grevId, CancellationToken cancellationToken)
    {
        var path = GetMetadataFile(grevId);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var metadata = await JsonSerializer.DeserializeAsync<GrevDadLinkMetadata>(stream, _json, cancellationToken);
            if (metadata is null)
            {
                throw RecoverInvalidMetadata(path, "Grev.dad link metadata contained no usable record.");
            }
            if (metadata.ApiVersion <= 0 ||
                metadata.Account is null ||
                metadata.LinkedAtUtc == default ||
                metadata.TokenExpiresAtUtc == default ||
                !string.Equals(metadata.Account.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
            {
                throw RecoverInvalidMetadata(path, "Grev.dad link metadata failed local identity/structure validation.");
            }

            return metadata;
        }
        catch (JsonException ex)
        {
            throw RecoverInvalidMetadata(path, $"Grev.dad link metadata JSON could not be parsed: {ex.Message}");
        }
    }

    private InvalidDataException RecoverInvalidMetadata(string path, string reason)
    {
        if (!CorruptDataQuarantine.TryPreserve(_paths, path, "GrevDadLink", reason, out var preservedPath))
        {
            return new InvalidDataException(
                "Grevstation found invalid Grev.dad link metadata and could not preserve a recovery copy. The original file was left untouched and the link state is now ambiguous.");
        }

        return new InvalidDataException(
            $"Grevstation found invalid Grev.dad link metadata and preserved it for recovery at {preservedPath}. The link state is now incomplete and must not be treated as unlinked.");
    }

    private async Task WriteMetadataAsync(string grevId, GrevDadLinkMetadata metadata, CancellationToken cancellationToken)
    {
        var path = GetMetadataFile(grevId);
        await GrevDadNetworkSupport.WriteJsonAtomicallyAsync(path, metadata, _json, cancellationToken);
    }

    private async Task<GrevDadCachedData> ReadCacheAsync(string grevId, CancellationToken cancellationToken)
    {
        var path = GetCacheFile(grevId);
        if (!File.Exists(path))
        {
            return GrevDadCachedData.Empty;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<GrevDadCachedData>(stream, _json, cancellationToken)
                   ?? GrevDadCachedData.Empty;
        }
        catch (JsonException)
        {
            return GrevDadCachedData.Empty;
        }
        catch (IOException)
        {
            return GrevDadCachedData.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return GrevDadCachedData.Empty;
        }
    }

    private async Task TryMergeCacheAsync(
        string grevId,
        GrevDadRemoteAccount? account,
        IReadOnlyList<GrevDadFriend>? friends,
        IReadOnlyList<GrevDadActivityEvent>? activity,
        CancellationToken cancellationToken)
    {
        try
        {
            await MergeCacheAsync(grevId, account, friends, activity, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // This cache is explicitly disposable offline convenience data. A cache-write problem
            // must never turn a successful account/link/social API operation into a failed one.
        }
    }

    private async Task MergeCacheAsync(
        string grevId,
        GrevDadRemoteAccount? account,
        IReadOnlyList<GrevDadFriend>? friends,
        IReadOnlyList<GrevDadActivityEvent>? activity,
        CancellationToken cancellationToken)
    {
        var existing = await ReadCacheAsync(grevId, cancellationToken);
        var updated = new GrevDadCachedData(
            DateTimeOffset.UtcNow,
            account ?? existing.Account,
            friends ?? existing.Friends,
            activity ?? existing.Activity);
        var path = GetCacheFile(grevId);
        await GrevDadNetworkSupport.WriteJsonAtomicallyAsync(path, updated, _json, cancellationToken);
    }

    private string GetConnectionRoot(string grevId) =>
        Path.Combine(_paths.GetProfileConnections(grevId), "GrevDad");

    private string GetMetadataFile(string grevId) =>
        Path.Combine(GetConnectionRoot(grevId), "link.json");

    private string GetCacheFile(string grevId) =>
        Path.Combine(GetConnectionRoot(grevId), "cache.json");

    private static GrevDadPendingCredential? DeserializePendingCredential(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<GrevDadPendingCredential>(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GrevDadFriend ToFriend(FriendApiPayload item) => new(
        item.UserId,
        item.Username,
        item.DisplayName,
        item.IsVerified,
        FromUnixSeconds(item.FriendsSince),
        ToPresence(item.Presence),
        item.PublicCard,
        item.TotalXp,
        item.Level);

    private static GrevDadFriendRequest ToFriendRequest(FriendRequestApiPayload item) => new(
        item.Id,
        FromUnixSeconds(item.CreatedAt),
        item.User);

    private static GrevDadActivityEvent ToActivity(ActivityApiPayload item) => new(
        item.Id,
        new GrevDadFriendRequestUser(item.User.UserId, item.User.Username, item.User.DisplayName),
        item.Type,
        item.AppId,
        item.AppName,
        item.Detail,
        item.Visibility,
        FromUnixSeconds(item.OccurredAt));

    private static GrevDadPresence ToPresence(PresenceApiPayload? payload)
    {
        if (payload is null)
        {
            return new GrevDadPresence("offline", "", "none", "", null, null);
        }

        return new GrevDadPresence(
            payload.Availability,
            payload.StatusText,
            payload.ActivityType,
            payload.ActivityText,
            payload.ExpiresAt is null ? null : FromUnixSeconds(payload.ExpiresAt.Value),
            payload.UpdatedAt is null ? null : FromUnixSeconds(payload.UpdatedAt.Value));
    }

    private static DateTimeOffset FromUnixSeconds(long value) =>
        DateTimeOffset.FromUnixTimeSeconds(value);

    private static void ValidateGrevId(string grevId)
    {
        if (string.IsNullOrWhiteSpace(grevId) || grevId.Length > 58 || grevId[0] != 'G' ||
            grevId.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
        {
            throw new ArgumentException("Invalid GrevID.", nameof(grevId));
        }
    }

    private void TryDeleteSecret(string grevId, string slot)
    {
        try
        {
            _secrets.Delete(grevId, slot);
        }
        catch (Win32Exception)
        {
            // A stale credential is preferable to breaking local shell navigation. A later re-link
            // overwrites the slot and server-side revocation still protects the account.
        }
    }

    private void TryDeleteMetadataFile(string grevId)
    {
        try
        {
            var path = GetMetadataFile(grevId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort: a stale metadata file left behind here only means the next cold read
            // falls back to the pre-existing "repair via unlink/re-link" state, which is still safe.
        }
    }

    private void TryDeleteLocalSecret(
        string grevId,
        string slot,
        string label,
        ICollection<string> failures)
    {
        try
        {
            _secrets.Delete(grevId, slot);
        }
        catch (Win32Exception ex)
        {
            failures.Add($"{label}: {ex.Message}");
        }
    }

    private static void TryDeleteLocalFile(
        string path,
        string label,
        ICollection<string> failures)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add($"{label}: {ex.Message}");
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _http.Dispose();
        _stateGate.Dispose();
    }
}
