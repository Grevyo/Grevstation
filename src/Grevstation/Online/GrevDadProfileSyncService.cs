using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Grevstation.Profiles;
using Grevstation.Runtime;
using Grevstation.Storage;

namespace Grevstation.Online;

public sealed record GrevDadSyncedProgression(
    long GrevstationTotalXp,
    int GrevstationLevel,
    long GrevDadTotalXp,
    int GrevDadLevel,
    DateTimeOffset SyncedAtUtc,
    bool HasMoreHistory);

internal sealed record GrevDadProfileSyncCursor(
    int SchemaVersion,
    long HistoryThroughSequence,
    DateTimeOffset? LastSuccessfulSyncAtUtc);

internal sealed record GrevDadSyncApiProgression(
    long TotalXp,
    int Level,
    long TotalTrackedSeconds,
    int CompletedSessions,
    int UniqueApps);

internal sealed record GrevDadSyncApiHomeResult(
    long TotalXp,
    int Level,
    long TotalTrackedSeconds,
    int CompletedSessions,
    int UniqueApps,
    long? UpdatedAt);

internal sealed record GrevDadSyncApiSiteResult(
    long TotalXp,
    int Level,
    long? UpdatedAt);

internal sealed record GrevDadSyncApiResponse(
    bool Ok,
    string? Message,
    int ApiVersion,
    long? AcceptedThroughSequence,
    // grev.dad's sync API still names this section "grevHome"; keep the wire name stable.
    [property: System.Text.Json.Serialization.JsonPropertyName("grevHome")] GrevDadSyncApiHomeResult? Grevstation,
    GrevDadSyncApiSiteResult? GrevDad);

// TileType/BackgroundType/MediaFit/MediaOverlay/FontFamily travel as the same lowercase strings
// grev.dad's own JSON uses ('text','link','media','stat', ...), not the C# enum names - _json is
// JsonDefaults.IndentedWeb, which has no string-enum converter, so ProfileTileKind etc. are mapped
// to/from these strings by hand in ToWireTile/FromWireTile rather than serialized directly.
public sealed record GrevDadProfileTileWire(
    string TileId, string TileType, int X, int Y, int Width, int Height,
    string? Title, string? Body, string? LinkLabel, string? LinkUrl, string? StatValue,
    string BackgroundType, string BackgroundPrimary, string BackgroundSecondary, int BackgroundAngle,
    string? BackgroundMedia, string MediaFit, string MediaOverlay,
    string TextColour, string BorderColour, string FontFamily,
    string? Widget = null, GrevDadWidgetConfigWire? WidgetConfig = null);

public sealed record GrevDadWidgetConfigWire(int? Count = null);

internal sealed record GrevDadProfileTilesResponse(
    bool Ok, string? Message, int ApiVersion, IReadOnlyList<GrevDadProfileTileWire>? Tiles, long? UpdatedAt);

/// <summary>
/// Optional background bridge from local GrevID-owned data to Grev.dad. The source of truth stays
/// local: completed history is replayable and Grevstation progression is uploaded only as a snapshot.
/// GrevDadAccountService remains authoritative for link validity and revocation state; this worker
/// only transports local profile data after that account authority confirms the device link.
/// </summary>
public sealed class GrevDadProfileSyncService : IDisposable
{
    private const int SchemaVersion = 1;
    private const int StatisticsRevision = 2;
    private const string AccessCredentialSlot = "access";
    private const int BatchSize = 100;
    private const int MaximumBatchesPerRun = 10;

    private readonly AppPaths _paths;
    private readonly SessionHistoryService _history;
    private readonly PlaytimeService _playtime;
    private readonly ProfileService _profileService;
    private readonly ProfileTileService _tiles;
    private readonly GrevDadAccountService _accounts;
    private readonly GrevDadPrivacySettingsService _privacy;
    private readonly WindowsCredentialSecretStore _secrets = new();
    private readonly HttpClient _http;
    private readonly JsonSerializerOptions _json = JsonDefaults.IndentedWeb;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _profileGates =
        new(StringComparer.OrdinalIgnoreCase);
    // Separate from _profileGates (progression/history sync) rather than sharing it: tile sync and
    // progression sync are independent concerns, and serialising them together would make one wait
    // on the other with no benefit. SyncProfileTilesAsync can be triggered from three independent
    // places (session start, opening the tile editor, saving it) with no natural ordering between
    // them, so without a gate two concurrent calls can both read the same "local vs remote" stamps,
    // both decide to push (harmless but wasteful), or a pull's multi-step write (media files, then
    // the layout JSON) can interleave with a concurrent push reading a half-written local state.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tileGates =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public GrevDadProfileSyncService(
        AppPaths paths,
        SessionHistoryService history,
        ProfileService profileService,
        GrevDadAccountService accounts,
        GrevDadPrivacySettingsService privacy,
        Uri? baseUri = null)
    {
        _paths = paths;
        _history = history;
        _profileService = profileService;
        _accounts = accounts;
        _privacy = privacy;
        _playtime = new PlaytimeService(paths);
        _tiles = new ProfileTileService(paths);
        _http = GrevDadNetworkSupport.CreateHttpClient(
            baseUri,
            new Uri("https://grev.dad/", UriKind.Absolute),
            TimeSpan.FromSeconds(10));
    }

    public async Task<GrevDadSyncedProgression?> SyncAsync(
        string grevId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var gate = _profileGates.GetOrAdd(grevId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var account = await _accounts.ValidateLinkedAccountAsync(grevId, cancellationToken);
            if (account.State != GrevDadConnectionState.Linked)
            {
                return null;
            }

            var token = _secrets.Read(grevId, AccessCredentialSlot);
            if (string.IsNullOrWhiteSpace(token))
            {
                return null;
            }

            var cursor = await ReadCursorAsync(grevId, cancellationToken);
            // Revision 2 deliberately removes the historical Steam/Discord launcher totals that
            // were accumulated while those always-running launchers were idle. Their foreground-
            // only tracking remains enabled for new sessions.
            await _playtime.RemoveLegacyLauncherAggregatesAsync(grevId, cancellationToken);
            var local = await _playtime.GetLocalForGrevIdAsync(grevId,cancellationToken);
            var totalSeconds = local.Apps.Values.Sum(a=>a.TotalSeconds);
            var completedSessions = local.Apps.Values.Sum(a=>a.SessionCount);
            var xp = GrevstationProgressionPolicy.CalculateXp(totalSeconds,completedSessions,local.Apps.Count);
            var progression = new GrevDadSyncApiProgression(xp,GrevstationProgressionPolicy.CalculateLevel(xp).Level,
                totalSeconds,completedSessions,local.Apps.Count);
            var profile = (await _profileService.GetProfilesAsync(cancellationToken))
                .First(p=>string.Equals(p.GrevId,grevId,StringComparison.OrdinalIgnoreCase));
            var privacy = await _privacy.GetAsync(grevId, cancellationToken);
            GrevDadSyncApiResponse? lastResponse = null;
            var sentAnyRequest = false;

            for (var batchIndex = 0; batchIndex < MaximumBatchesPerRun; batchIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<LocalSessionHistoryEntry> sessions = privacy.ShareSessionHistory
                    ? await _history.ReadAfterAsync(
                        grevId,
                        cursor.HistoryThroughSequence,
                        BatchSize,
                        cancellationToken)
                    : Array.Empty<LocalSessionHistoryEntry>();

                if (sessions.Count == 0 && sentAnyRequest)
                {
                    break;
                }

                lastResponse = await SendBatchAsync(
                    grevId,
                    token,
                    progression,
                    local,
                    profile.CreatedAtUtc,
                    sessions,
                    privacy.HistoryVisibility,
                    cancellationToken);
                sentAnyRequest = true;

                if (sessions.Count > 0)
                {
                    var expectedThrough = sessions.Max(session => session.Sequence);
                    if (lastResponse.AcceptedThroughSequence is null ||
                        lastResponse.AcceptedThroughSequence.Value < expectedThrough)
                    {
                        throw new InvalidDataException("Grev.dad did not acknowledge the complete Grevstation history batch.");
                    }

                    // The remote service may already know later sequence numbers after a safe local
                    // cursor replay, but it must never be allowed to make this machine skip local
                    // journal entries that were not part of the batch we actually sent.
                    cursor = cursor with
                    {
                        HistoryThroughSequence = Math.Max(
                            cursor.HistoryThroughSequence,
                            expectedThrough),
                        LastSuccessfulSyncAtUtc = DateTimeOffset.UtcNow
                    };
                    await WriteCursorAsync(grevId, cursor, cancellationToken);
                }
                else
                {
                    cursor = cursor with { LastSuccessfulSyncAtUtc = DateTimeOffset.UtcNow };
                    await WriteCursorAsync(grevId, cursor, cancellationToken);
                    break;
                }

                if (sessions.Count < BatchSize)
                {
                    break;
                }
            }

            using (var restoreRequest = new HttpRequestMessage(HttpMethod.Get,"api/grev-home/account-data"))
            {
                restoreRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",token);
                using var restoreResponse = await _http.SendAsync(restoreRequest,cancellationToken);
                restoreResponse.EnsureSuccessStatusCode();
                var data = await restoreResponse.Content.ReadFromJsonAsync<GrevDadAccountData>(_json,cancellationToken)
                    ?? throw new InvalidDataException("Empty cloud account response.");
                if (data.UserId != account.Account?.UserId) throw new InvalidDataException("Cloud account identity mismatch.");
                await GrevDadAccountDataStore.SaveAsync(_paths,grevId,data,cancellationToken);
            }

            if (lastResponse?.Grevstation is null || lastResponse.GrevDad is null)
            {
                return null;
            }

            var hasMoreHistory = privacy.ShareSessionHistory &&
                                 (await _history.ReadAfterAsync(
                                     grevId,
                                     cursor.HistoryThroughSequence,
                                     1,
                                     cancellationToken)).Count > 0;

            return new GrevDadSyncedProgression(
                lastResponse.Grevstation.TotalXp,
                lastResponse.Grevstation.Level,
                lastResponse.GrevDad.TotalXp,
                lastResponse.GrevDad.Level,
                DateTimeOffset.UtcNow,
                hasMoreHistory);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Bidirectional profile tile sync (docs/profile-tile-sync.md on the grev.dad side has the full
    /// design). Last-write-wins by timestamp: whichever side's tiles were saved more recently is
    /// downloaded/uploaded wholesale, no per-tile merge. A fresh install's local layout has no
    /// UpdatedAtUtc, which always loses to a real cloud timestamp - the same call restores a
    /// profile's tile layout after reinstalling and re-linking as keeps it in sync day to day.
    ///
    /// Not wired to any automatic trigger - callers (e.g. after the tile editor closes, or
    /// alongside SyncAsync's own progression sync) decide when this runs.
    /// </summary>
    public async Task SyncProfileTilesAsync(string grevId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var account = await _accounts.ValidateLinkedAccountAsync(grevId, cancellationToken);
        if (account.State != GrevDadConnectionState.Linked) return;
        var token = _secrets.Read(grevId, AccessCredentialSlot);
        if (string.IsNullOrWhiteSpace(token)) return;

        var gate = _tileGates.GetOrAdd(grevId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var local = await _tiles.GetAsync(grevId, cancellationToken);
            var remote = await FetchProfileTilesAsync(token, cancellationToken);
            var remoteTiles = remote.Tiles ?? [];
            var remoteStamp = remote.UpdatedAt ?? 0;
            var currentAccountUserId = account.Account?.UserId;

            // Unlink deliberately leaves the local tile layout on disk (see ProfileTileLayout's
            // SyncedAccountUserId doc comment) - if a *different* grev.dad account was linked since
            // this layout was last confirmed, its timestamp belongs to that other account and must
            // never be trusted to win a "local is newer, push it" comparison against the account
            // that is actually linked now. Treated as if local has no comparable state at all: pull
            // whatever the current account actually has, the same as a genuinely fresh install.
            var localBelongsToCurrentAccount =
                local.SyncedAccountUserId is null || local.SyncedAccountUserId == currentAccountUserId;
            var localStamp = localBelongsToCurrentAccount ? local.UpdatedAtUtc?.ToUnixTimeSeconds() ?? 0 : 0;

            if (remoteStamp > localStamp)
            {
                var mediaRoot = _tiles.GetMediaRoot(grevId);
                var pulled = new List<ProfileTile>(remoteTiles.Count);
                foreach (var wire in remoteTiles)
                {
                    string? mediaFile = null;
                    if (!string.IsNullOrWhiteSpace(wire.BackgroundMedia))
                    {
                        mediaFile = await ProfileTileMediaConverter.SaveFromDataUrlAsync(mediaRoot, wire.BackgroundMedia, cancellationToken);
                    }
                    pulled.Add(FromWireTile(wire, mediaFile));
                }
                await _tiles.SaveAsync(
                    grevId, pulled, DateTimeOffset.FromUnixTimeSeconds(remoteStamp),
                    syncedAccountUserId: currentAccountUserId, setSyncedAccountUserId: true,
                    cancellationToken: cancellationToken);
            }
            else if (localStamp > remoteStamp)
            {
                var mediaRoot = _tiles.GetMediaRoot(grevId);
                var wireTiles = local.Tiles
                    .Select(tile => ToWireTile(tile, ProfileTileMediaConverter.ReadAsDataUrl(mediaRoot, tile.BackgroundMediaFile)))
                    .ToArray();
                await PushProfileTilesAsync(token, wireTiles, cancellationToken);
                // Confirmed as belonging to the current account by successfully pushing under its
                // token - stamp it so a later sync can trust this layout's timestamp again.
                await _tiles.SaveAsync(
                    grevId, local.Tiles, local.UpdatedAtUtc,
                    syncedAccountUserId: currentAccountUserId, setSyncedAccountUserId: true,
                    cancellationToken: cancellationToken);
            }
            // Equal (including both empty) - nothing to do.
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<GrevDadProfileTilesResponse> FetchProfileTilesAsync(string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/grev-home/profile-tiles");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        var payload = await ReadProfileTilesResponseAsync(response, cancellationToken);
        return payload;
    }

    private async Task PushProfileTilesAsync(
        string token, IReadOnlyList<GrevDadProfileTileWire> tiles, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/grev-home/profile-tiles")
        {
            Content = JsonContent.Create(new { tiles }, options: _json)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        await ReadProfileTilesResponseAsync(response, cancellationToken);
    }

    private async Task<GrevDadProfileTilesResponse> ReadProfileTilesResponseAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        GrevDadProfileTilesResponse payload;
        try
        {
            payload = await response.Content.ReadFromJsonAsync<GrevDadProfileTilesResponse>(_json, cancellationToken)
                      ?? throw new InvalidDataException("Grev.dad returned an empty profile tile sync response.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Grev.dad returned an incompatible profile tile sync response.", ex);
        }
        if (!response.IsSuccessStatusCode || !payload.Ok)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(payload.Message)
                    ? $"Grev.dad profile tile sync failed with HTTP {(int)response.StatusCode}."
                    : payload.Message);
        }
        if (payload.ApiVersion != GrevDadAccountService.SupportedApiVersion)
        {
            throw new InvalidDataException(
                $"Grev.dad profile tile sync API {payload.ApiVersion} is not compatible with Grevstation API {GrevDadAccountService.SupportedApiVersion}.");
        }
        return payload;
    }

    internal static GrevDadProfileTileWire ToWireTile(ProfileTile tile, string? backgroundMediaDataUrl) => new(
        tile.TileId, tile.Kind.ToString().ToLowerInvariant(), tile.X, tile.Y, tile.Width, tile.Height,
        tile.Title, tile.Body, tile.LinkLabel, tile.LinkUrl, tile.StatValue,
        tile.BackgroundType.ToString().ToLowerInvariant(), tile.BackgroundPrimary, tile.BackgroundSecondary, tile.BackgroundAngle,
        backgroundMediaDataUrl, tile.MediaFit.ToString().ToLowerInvariant(), tile.MediaOverlay.ToString().ToLowerInvariant(),
        tile.TextColour, tile.BorderColour, tile.FontFamily.ToString().ToLowerInvariant(),
        tile.Widget is { } widget ? ProfileWidgets.ToWire(widget) : null,
        tile.Widget is null ? null : new GrevDadWidgetConfigWire(tile.WidgetCount));

    internal static ProfileTile FromWireTile(GrevDadProfileTileWire wire, string? backgroundMediaFile) => new(
        wire.TileId,
        Enum.Parse<ProfileTileKind>(wire.TileType, ignoreCase: true),
        wire.X, wire.Y, wire.Width, wire.Height,
        wire.Title, wire.Body, wire.LinkLabel, wire.LinkUrl, wire.StatValue,
        Enum.Parse<ProfileTileBackgroundType>(wire.BackgroundType, ignoreCase: true),
        wire.BackgroundPrimary, wire.BackgroundSecondary, wire.BackgroundAngle,
        backgroundMediaFile,
        Enum.Parse<ProfileTileMediaFit>(wire.MediaFit, ignoreCase: true),
        Enum.Parse<ProfileTileMediaOverlay>(wire.MediaOverlay, ignoreCase: true),
        wire.TextColour, wire.BorderColour,
        Enum.Parse<ProfileTileFontFamily>(wire.FontFamily, ignoreCase: true),
        ProfileWidgets.FromWire(wire.Widget),
        ProfileWidgets.FromWire(wire.Widget) is null ? null : wire.WidgetConfig?.Count);

    private async Task<GrevDadSyncApiResponse> SendBatchAsync(
        string grevId,
        string token,
        GrevDadSyncApiProgression progression,
        PlaytimeSnapshot local,
        DateTimeOffset profileCreatedAt,
        IReadOnlyList<LocalSessionHistoryEntry> sessions,
        string historyVisibility,
        CancellationToken cancellationToken)
    {
        var visibility = string.Equals(historyVisibility, "friends", StringComparison.OrdinalIgnoreCase)
            ? "friends"
            : "private";
        var body = new
        {
            statisticsRevision = StatisticsRevision,
            progression,
            profileCreatedAt = profileCreatedAt.ToUnixTimeSeconds(),
            apps = local.Apps.Values.Select(a=>new {a.AppId,a.AppName,a.TotalSeconds,a.SessionCount,
                lastPlayedAt=a.LastPlayedAtUtc.ToUnixTimeSeconds()}).ToArray(),
            sessions = sessions.Select(session => new
            {
                sessionId = session.SessionId,
                sequence = session.Sequence,
                appId = session.AppId,
                appName = session.AppName,
                contentId = session.ContentId,
                contentName = session.ContentName,
                startedAt = session.StartedAtUtc.ToUnixTimeSeconds(),
                endedAt = session.EndedAtUtc.ToUnixTimeSeconds(),
                durationSeconds = session.DurationSeconds,
                outcome = session.Outcome,
                failureMessage = session.FailureMessage,
                visibility
            }).ToArray()
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/grev-home/sync")
        {
            Content = JsonContent.Create(body, options: _json)
        };
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            try
            {
                await _accounts.ValidateLinkedAccountAsync(grevId, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or InvalidDataException)
            {
            }

            throw new InvalidOperationException("The Grev.dad device link is no longer authorised.");
        }

        GrevDadSyncApiResponse payload;
        try
        {
            payload = await response.Content.ReadFromJsonAsync<GrevDadSyncApiResponse>(_json, cancellationToken)
                      ?? throw new InvalidDataException("Grev.dad returned an empty sync response.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Grev.dad returned an incompatible sync response.", ex);
        }

        if (!response.IsSuccessStatusCode || !payload.Ok)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(payload.Message)
                    ? $"Grev.dad sync failed with HTTP {(int)response.StatusCode}."
                    : payload.Message);
        }
        if (payload.ApiVersion != GrevDadAccountService.SupportedApiVersion)
        {
            throw new InvalidDataException(
                $"Grev.dad sync API {payload.ApiVersion} is not compatible with Grevstation API {GrevDadAccountService.SupportedApiVersion}.");
        }

        return payload;
    }

    private async Task<GrevDadProfileSyncCursor> ReadCursorAsync(
        string grevId,
        CancellationToken cancellationToken)
    {
        var path = GetCursorFile(grevId);
        if (!File.Exists(path))
        {
            return new GrevDadProfileSyncCursor(SchemaVersion, 0, null);
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var cursor = await JsonSerializer.DeserializeAsync<GrevDadProfileSyncCursor>(stream, _json, cancellationToken);
            if (cursor is null)
            {
                return RecoverCursorOrThrow(path, "Sync cursor contained no usable value.");
            }
            if (cursor.SchemaVersion > SchemaVersion)
            {
                throw new InvalidDataException(
                    $"Grev.dad sync cursor schema {cursor.SchemaVersion} is newer than this Grevstation build supports ({SchemaVersion}). The existing cursor was left untouched.");
            }
            if (cursor.SchemaVersion != SchemaVersion || cursor.HistoryThroughSequence < 0)
            {
                return RecoverCursorOrThrow(
                    path,
                    $"Sync cursor used unsupported schema/value (schema={cursor.SchemaVersion}, sequence={cursor.HistoryThroughSequence}).");
            }

            return cursor;
        }
        catch (JsonException ex)
        {
            return RecoverCursorOrThrow(
                path,
                $"Sync cursor JSON could not be parsed: {ex.Message}");
        }
    }

    private GrevDadProfileSyncCursor RecoverCursorOrThrow(string path, string reason)
    {
        if (!CorruptDataQuarantine.TryPreserve(
                _paths,
                path,
                "GrevDadSyncCursor",
                reason,
                out _))
        {
            throw new InvalidDataException(
                "Grevstation found an invalid Grev.dad sync cursor but could not preserve a recovery copy. Sync stopped without changing the cursor.");
        }

        // Session IDs are server-idempotent, so replaying from sequence 0 after a successfully
        // preserved malformed cursor is safe and avoids skipping any local history.
        return new GrevDadProfileSyncCursor(SchemaVersion, 0, null);
    }

    private async Task WriteCursorAsync(
        string grevId,
        GrevDadProfileSyncCursor cursor,
        CancellationToken cancellationToken) =>
        await GrevDadNetworkSupport.WriteJsonAtomicallyAsync(GetCursorFile(grevId), cursor, _json, cancellationToken);

    private string GetCursorFile(string grevId) =>
        Path.Combine(_paths.GetProfileConnections(grevId), "GrevDad", "sync.json");

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        foreach (var gate in _profileGates.Values)
        {
            gate.Dispose();
        }
        _profileGates.Clear();
        foreach (var gate in _tileGates.Values)
        {
            gate.Dispose();
        }
        _tileGates.Clear();
    }
}
