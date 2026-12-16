using Grevstation.Games.PlayTogether;

namespace Grevstation.Online;

/// <summary>A "Play together" invite as grev.dad describes it to one of the two players.</summary>
public sealed record GrevDadPlayInvite(
    string Id,
    string Role,
    string FriendUserId,
    string FriendName,
    string System,
    string Platform,
    string GameTitle,
    string GameKey,
    string Core,
    string CoreKey,
    string EmulatorVersion,
    string Status,
    RetroArchJoin? Join,
    long CreatedAt,
    long ExpiresAt)
{
    public bool IsHost => Role == "host";
}

/// <summary>What both consoles must have in common: fingerprints only, never a file or its path.</summary>
public sealed record PlayInviteGame(string Platform, string GameTitle, string GameKey, string Core, string CoreKey, string EmulatorVersion);

internal sealed record PlayInvitesApiResponse(bool Ok, string? Message, IReadOnlyList<GrevDadPlayInvite>? Invites);
internal sealed record PlayInviteApiResponse(bool Ok, string? Message, GrevDadPlayInvite? Invite);

public sealed partial class GrevDadAccountService
{
    private const string PlayInvitesPath = "api/grev-home/play/invites";

    public async Task<IReadOnlyList<GrevDadPlayInvite>> GetPlayInvitesAsync(string grevId, CancellationToken cancellationToken = default)
    {
        using var response = await SendAuthorizedAsync(grevId, HttpMethod.Get, PlayInvitesPath, null, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<PlayInvitesApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return payload.Invites ?? Array.Empty<GrevDadPlayInvite>();
    }

    public Task<GrevDadPlayInvite> GetPlayInviteAsync(string grevId, string inviteId, CancellationToken cancellationToken = default) =>
        CallPlayInviteAsync(grevId, HttpMethod.Get, $"/{Uri.EscapeDataString(inviteId)}", null, cancellationToken);

    public Task<GrevDadPlayInvite> SendPlayInviteAsync(string grevId, string friendUserId, PlayInviteGame game, CancellationToken cancellationToken = default) =>
        CallPlayInviteAsync(grevId, HttpMethod.Post, "", new
        {
            inviteId = Guid.NewGuid().ToString(),
            userId = friendUserId,
            system = PlayTogetherRules.RetroArchSystem,
            platform = game.Platform,
            gameTitle = game.GameTitle,
            gameKey = game.GameKey,
            core = game.Core,
            coreKey = game.CoreKey,
            emulatorVersion = game.EmulatorVersion
        }, cancellationToken);

    /// <summary>action is "accept", "decline" or "cancel".</summary>
    public Task<GrevDadPlayInvite> AnswerPlayInviteAsync(string grevId, string inviteId, string action, CancellationToken cancellationToken = default) =>
        CallPlayInviteAsync(grevId, HttpMethod.Post, $"/{Uri.EscapeDataString(inviteId)}/{action}", null, cancellationToken);

    public Task<GrevDadPlayInvite> SharePlayJoinAsync(string grevId, string inviteId, RetroArchJoin join, CancellationToken cancellationToken = default) =>
        CallPlayInviteAsync(grevId, HttpMethod.Post, $"/{Uri.EscapeDataString(inviteId)}/ready",
            new { join = new { relay = join.Relay, session = join.Session } }, cancellationToken);

    private async Task<GrevDadPlayInvite> CallPlayInviteAsync(string grevId, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendAuthorizedAsync(grevId, method, PlayInvitesPath + path, body, cancellationToken);
        var payload = await GrevDadNetworkSupport.ReadJsonAsync<PlayInviteApiResponse>(response, _json, cancellationToken);
        EnsureSuccessful(response, payload.Ok, payload.Message);
        return payload.Invite ?? throw new InvalidDataException("Grev.dad returned an incomplete invite.");
    }
}

public sealed partial class GrevDadCoordinator
{
    /// <summary>The account service when this profile is linked and grev.dad offers invites; otherwise null.</summary>
    public async Task<GrevDadAccountService?> GetPlayServiceAsync(string grevId, CancellationToken cancellationToken = default)
    {
        if (_grevDadAccounts is not { } accounts || _grevDadMaintenance is not { } maintenance) return null;
        if (accounts.GetLastSnapshot(grevId).State != GrevDadConnectionState.Linked) return null;
        return (await maintenance.GetCapabilitiesAsync(false, cancellationToken)).Capabilities.PlayInvites ? accounts : null;
    }
}
