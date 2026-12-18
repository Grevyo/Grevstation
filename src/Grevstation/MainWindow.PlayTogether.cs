using System.Windows;
using System.Windows.Threading;
using Grevstation.Games;
using Grevstation.Games.PlayTogether;
using Grevstation.Navigation;
using Grevstation.Online;
using Grevstation.Views;

namespace Grevstation;

/// <summary>
/// Play together. grev.dad passes the invite between two friends; each console then checks it has
/// the same game and core, and RetroArch connects the two through its own relay.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan PlayStepInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RoomTimeout = TimeSpan.FromSeconds(60);

    private sealed record OnlineGame(Guid SessionId, string GrevId, string InviteId, string FriendName, bool IsHost, RetroArchRelayBridge? Bridge);
    private sealed record OnlineGameReady(PlayInviteGame Details, string CorePath);

    private readonly PlayTogetherView _playTogetherView = new();
    private readonly DispatcherTimer _playInviteTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private GameLibraryEntry? _playGame;
    private GrevDadPlayInvite? _promptedInvite;
    private CancellationTokenSource? _playStep;
    private OnlineGame? _onlineGame;
    private string? _playOwnerGrevId;
    private bool _playInvitePollActive;

    private bool IsPlayInvitePromptOpen => PlayInvitePromptOverlay.Visibility == Visibility.Visible;

    private void InitializePlayTogether()
    {
        _gameSettingsView.PlayTogetherRequested += (_, _) => _ = OpenPlayTogetherAsync(_gameSettingsEntry);
        _playTogetherView.BackRequested += (_, _) => _navigation.GoBack();
        _playTogetherView.FriendChosen += friend => _ = HostGameAsync(friend);
        _playInviteTimer.Tick += (_, _) => _ = CheckPlayInvitesAsync();
        _playInviteTimer.Start();
        _playOwnerGrevId = _session.PrimaryUser?.GrevId;
        _navigation.RouteChanged += route =>
        {
            if (route == Route.PlayTogether) RouteHost.Content = _playTogetherView;
            else _playStep?.Cancel(); // Leaving the screen while waiting withdraws the invite.
        };
        _session.Changed += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            // An invite belongs to one profile; never leave it up for the next person. A second
            // player signing in changes nothing.
            if (_playOwnerGrevId == _session.PrimaryUser?.GrevId) return;
            _playOwnerGrevId = _session.PrimaryUser?.GrevId;
            _playStep?.Cancel();
            ClosePlayInvitePrompt();
            _promptedInvite = null;
            if (_navigation.Current == Route.PlayTogether) _navigation.GoBack();
        }));
        _runtimeSessions.SessionEnded += snapshot => Dispatcher.BeginInvoke(new Action(() => EndOnlineGame(snapshot.LaunchSessionId)));
        Closed += (_, _) =>
        {
            _playInviteTimer.Stop();
            _playStep?.Cancel();
            _onlineGame?.Bridge?.Dispose();
        };
    }

    private async Task OpenPlayTogetherAsync(GameLibraryEntry? game)
    {
        var grevId = _session.PrimaryUser?.GrevId;
        if (game is null || grevId is null) return;
        _playGame = game;
        _navigation.Navigate(Route.PlayTogether);
        _playTogetherView.ShowStep($"Play {game.DisplayName} together", "Finding your friends…", "Done");
        await ShowPlayFriendsAsync(game, grevId);
    }

    private async Task ShowPlayFriendsAsync(GameLibraryEntry game, string grevId, string? note = null)
    {
        try
        {
            if (await _grevDad.GetPlayServiceAsync(grevId) is not { } service)
            {
                _playTogetherView.ShowStep($"Play {game.DisplayName} together",
                    "Link this profile to grev.dad to invite friends. If it is already linked, check the internet connection.", "Done");
                return;
            }
            var friends = await service.GetFriendsAsync(grevId, allowCachedWhenOffline: false);
            if (_navigation.Current == Route.PlayTogether && _playGame == game && _playStep is null && grevId == _session.PrimaryUser?.GrevId)
                _playTogetherView.ShowFriends(game.DisplayName, friends, note);
        }
        catch (Exception ex) when (IsPlayFailure(ex))
        {
            _playTogetherView.ShowStep($"Play {game.DisplayName} together", note ?? DescribePlayFailure(ex), "Done");
        }
    }

    // ---- Host ---------------------------------------------------------------------------------

    private async Task HostGameAsync(GrevDadFriend friend)
    {
        var grevId = _session.PrimaryUser?.GrevId;
        if (_playGame is not { } game || grevId is null || BeginPlayStep() is not { } step) return;
        var token = step.Token;
        GrevDadAccountService? service = null;
        GrevDadPlayInvite? invite = null;
        RetroArchRelayBridge? bridge = null;
        string? problem = null;
        try
        {
            _playTogetherView.ShowStep($"Inviting {friend.DisplayName}", "Getting your game ready…", "Cancel");
            service = await _grevDad.GetPlayServiceAsync(grevId, token)
                      ?? throw new InvalidOperationException("Play together needs a linked grev.dad account.");
            var ready = await PrepareOnlineGameAsync(game, grevId, token);
            invite = await service.SendPlayInviteAsync(grevId, friend.UserId, ready.Details, token);
            _playTogetherView.ShowStatus($"Waiting for {friend.DisplayName} to answer. The game starts as soon as they accept.");
            invite = await WaitForInviteAsync(service, grevId, invite, "pending", token);
            if (invite.Status != "accepted") throw new InvalidOperationException(DescribeEnded(invite));

            _playTogetherView.ShowStatus($"{friend.DisplayName} is in. Connecting…");
            var relay = await RetroArchRelay.FindNearestAsync(cancellationToken: token);
            bridge = new RetroArchRelayBridge(relay);
            var online = RetroArchNetplay.PrepareHost(OnlineFolder(grevId), ready.CorePath, PlayerName(), bridge.LocalPort);
            await PrepareCloudSaveForLaunchAsync(grevId, "retroarch", "RetroArch");
            token.ThrowIfCancellationRequested();
            await LaunchOnlineGameAsync(game, grevId, online, invite, bridge);

            string session;
            try { session = await bridge.Session.WaitAsync(RoomTimeout); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            { throw new InvalidOperationException("RetroArch could not open an online room, so your friend was not connected."); }
            await service.SharePlayJoinAsync(grevId, invite.Id, new RetroArchJoin(relay.Name, session));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await WithdrawInviteAsync(service, grevId, invite, "cancel");
        }
        catch (Exception ex) when (IsPlayFailure(ex))
        {
            problem = DescribePlayFailure(ex);
            await WithdrawInviteAsync(service, grevId, invite, "cancel");
        }
        finally
        {
            // Once the game is running the bridge belongs to it, and closes with it.
            if (_onlineGame?.Bridge != bridge) bridge?.Dispose();
            EndPlayStep(step);
        }

        if (problem is null) return;
        // This screen is hidden behind a game that did start, so leave a note for afterwards too.
        if (_onlineGame is not null) await ReportPlayProblemAsync(grevId, problem);
        else await ShowPlayFriendsAsync(game, grevId, problem);
    }

    // ---- Guest --------------------------------------------------------------------------------

    private async Task CheckPlayInvitesAsync()
    {
        var grevId = _session.PrimaryUser?.GrevId;
        if (_playInvitePollActive || grevId is null || (!IsVisible && !_backgroundMode) || _playStep is not null || _onlineGame is not null) return;
        _playInvitePollActive = true;
        try
        {
            if (await _grevDad.GetPlayServiceAsync(grevId) is not { } service) return;
            var waiting = (await service.GetPlayInvitesAsync(grevId))
                .FirstOrDefault(invite => !invite.IsHost && invite.Status == "pending" && invite.System == PlayTogetherRules.RetroArchSystem);
            if (grevId != _session.PrimaryUser?.GrevId) return;
            if (_backgroundMode)
            {
                // Off screen: a tray notification now, the real prompt once the shell is back.
                if (waiting is not null && waiting.Id != _promptedInvite?.Id) NotifyPlayInviteInBackground(waiting);
                return;
            }
            if (IsPlayInvitePromptOpen)
            {
                // Withdrawn, expired or replaced while it was on screen.
                if (waiting?.Id != _promptedInvite?.Id) ClosePlayInvitePrompt();
                return;
            }
            // An answer to the last one may still be on its way to grev.dad.
            if (waiting is not null && waiting.Id != _promptedInvite?.Id && CanShowPlayInvitePrompt()) ShowPlayInvitePrompt(waiting);
        }
        catch (Exception ex) when (IsPlayFailure(ex)) { } // Checked again in a few seconds.
        finally { _playInvitePollActive = false; }
    }

    private bool CanShowPlayInvitePrompt() =>
        IsVisible && !IsUpdatePromptOpen && !IsStoreModalOpen && !IsPowerMenuOpen && !_overlayWindow.IsOpen && !_startupIntroPlaying &&
        !_storeInstallBusy && !_gameLaunchInProgress && _playStep is null && _onlineGame is null &&
        GetOpenControllerKeyboard() is null &&
        _navigation.Current is not (Route.FirstRunSetup or Route.Login or Route.CreateProfile);

    private void ShowPlayInvitePrompt(GrevDadPlayInvite invite)
    {
        _promptedInvite = invite;
        PlayInvitePromptTitle.Text = $"{invite.FriendName} wants to play";
        PlayInvitePromptBody.Text = $"Play {invite.GameTitle} together now? You need your own copy of the game.";
        ShellInteractionHost.IsEnabled = false;
        PlayInvitePromptOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() => PlayInviteAcceptButton.Focus()), DispatcherPriority.Input);
    }

    private void ClosePlayInvitePrompt()
    {
        if (!IsPlayInvitePromptOpen) return;
        PlayInvitePromptOverlay.Visibility = Visibility.Collapsed;
        ShellInteractionHost.IsEnabled = true;
        RestoreFocusAfterUpdatePrompt();
    }

    private void PlayInviteAccept_Click(object sender, RoutedEventArgs e)
    {
        ClosePlayInvitePrompt();
        if (_promptedInvite is { } invite) _ = JoinGameAsync(invite);
    }

    private void PlayInviteDecline_Click(object sender, RoutedEventArgs e) => DeclinePlayInvite();

    private void DeclinePlayInvite()
    {
        ClosePlayInvitePrompt();
        if (_promptedInvite is { } invite && _session.PrimaryUser?.GrevId is { } grevId)
            _ = CloseInviteAsync(grevId, invite.Id, "decline");
    }

    private async Task JoinGameAsync(GrevDadPlayInvite invite)
    {
        var grevId = _session.PrimaryUser?.GrevId;
        if (grevId is null || BeginPlayStep() is not { } step) return;
        var token = step.Token;
        var title = $"Playing {invite.GameTitle} with {invite.FriendName}";
        GrevDadAccountService? service = null;
        try
        {
            _navigation.Navigate(Route.PlayTogether);
            _playTogetherView.ShowStep(title, "Looking for your copy of the game…", "Cancel");
            service = await _grevDad.GetPlayServiceAsync(grevId, token)
                      ?? throw new InvalidOperationException("Play together needs a linked grev.dad account.");
            var game = await FindMatchingGameAsync(invite, grevId, token)
                       ?? throw new InvalidOperationException(
                           $"Your library doesn't have the same copy of {invite.GameTitle}. Both players need the same version of the game.");
            var ready = await PrepareOnlineGameAsync(game, grevId, token);
            if (ready.Details.EmulatorVersion != invite.EmulatorVersion)
                throw new InvalidOperationException("You and your friend have different RetroArch versions. Update Grevstation and RetroArch on both, then try again.");
            if (ready.Details.Core != invite.Core || ready.Details.CoreKey != invite.CoreKey)
                throw new InvalidOperationException("Your emulator core and your friend's are different builds. Ask them to send the invite again.");

            invite = await service.AnswerPlayInviteAsync(grevId, invite.Id, "accept", token);
            _playTogetherView.ShowStatus($"Waiting for {invite.FriendName}'s game to open…");
            invite = await WaitForInviteAsync(service, grevId, invite, "accepted", token);
            if (invite is not { Status: "ready", Join: { } join }) throw new InvalidOperationException(DescribeEnded(invite));

            var online = RetroArchNetplay.PrepareGuest(OnlineFolder(grevId), ready.CorePath, PlayerName(), join);
            token.ThrowIfCancellationRequested();
            await LaunchOnlineGameAsync(game, grevId, online, invite, bridge: null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await WithdrawInviteAsync(service, grevId, invite, "decline");
        }
        catch (Exception ex) when (IsPlayFailure(ex))
        {
            _playTogetherView.ShowStep(title, DescribePlayFailure(ex), "Done");
            await WithdrawInviteAsync(service, grevId, invite, "decline");
        }
        finally { EndPlayStep(step); }
    }

    private async Task<GameLibraryEntry?> FindMatchingGameAsync(GrevDadPlayInvite invite, string grevId, CancellationToken token)
    {
        if (_gameLibraryService is not { } library || !Enum.TryParse<GamePlatform>(invite.Platform, out var platform) ||
            !PlayTogetherRules.IsSupported(platform)) return null;
        var games = (await library.GetForProfileAsync(grevId, token))
            .Where(game => game.Platform == platform && GameLibraryService.IsSourceAvailable(game))
            // The likeliest match first; names can differ, so every game of this system is tried.
            .OrderByDescending(game => string.Equals(game.DisplayName, invite.GameTitle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return await Task.Run(() =>
        {
            foreach (var game in games)
            {
                token.ThrowIfCancellationRequested();
                try { if (GameFingerprint.Compute(game.SourcePath, platform) == invite.GameKey) return game; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            }
            return null;
        }, token);
    }

    // ---- Shared -------------------------------------------------------------------------------

    private async Task<OnlineGameReady> PrepareOnlineGameAsync(GameLibraryEntry game, string grevId, CancellationToken token)
    {
        var core = PlayTogetherRules.CoreFor(game.Platform)
                   ?? throw new InvalidOperationException($"{GameLibraryService.GetPlatformDisplayName(game.Platform)} games can't be played together yet.");
        var retroArch = FindProfileApp(await _installedApps.GetInstalledForUserAsync(grevId), "retroarch", grevId)
                        ?? throw new InvalidOperationException("Install RetroArch from Grev Store first, then try again.");
        await MoveRetroArchSavesAsync(retroArch);
        var corePath = await new RetroArchCoreService().EnsureOnlineCoreAsync(
            retroArch.BinaryRoot, core, new Progress<string>(_playTogetherView.ShowStatus), token);
        var (gameKey, coreKey) = await Task.Run(() =>
            (GameFingerprint.Compute(game.SourcePath, game.Platform), GameFingerprint.Compute(corePath, game.Platform)), token);
        return new OnlineGameReady(
            new PlayInviteGame(game.Platform.ToString(), game.DisplayName, gameKey, core, coreKey, retroArch.Manifest.Version), corePath);
    }

    /// <summary>Asks grev.dad every few seconds until the invite moves on from this status.</summary>
    private static async Task<GrevDadPlayInvite> WaitForInviteAsync(
        GrevDadAccountService service, string grevId, GrevDadPlayInvite invite, string whileStatus, CancellationToken token)
    {
        // grev.dad decides when an invite has expired; this only stops a wait that can't reach it.
        var giveUp = DateTimeOffset.UtcNow.AddMinutes(12);
        while (invite.Status == whileStatus)
        {
            if (DateTimeOffset.UtcNow > giveUp) return invite with { Status = "expired" };
            await Task.Delay(PlayStepInterval, token);
            try { invite = await service.GetPlayInviteAsync(grevId, invite.Id, token); }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !token.IsCancellationRequested) { }
        }
        return invite;
    }

    private async Task LaunchOnlineGameAsync(GameLibraryEntry game, string grevId, RetroArchNetplay online, GrevDadPlayInvite invite, RetroArchRelayBridge? bridge)
    {
        if (_gameLaunchInProgress) throw new InvalidOperationException("Another game is starting. Try again in a moment.");
        _gameLaunchInProgress = true;
        try
        {
            var entry = _gameLaunchResolver.Resolve(game, await _installedApps.GetInstalledForUserAsync(grevId), grevId, online);
            var launched = await _runtimeSessions.LaunchAsync(entry, _session, keepShellHiddenWhileRunning: true);
            _foregroundLaunchSessionId = launched.LaunchSessionId;
            _onlineGame = new OnlineGame(launched.LaunchSessionId, grevId, invite.Id, invite.FriendName, invite.IsHost, bridge);
            _playTogetherView.ShowStep($"Playing with {invite.FriendName}", $"{game.DisplayName} is running.", "Done");
            UpdateRuntimeSurfaces();
            Hide();
        }
        finally { _gameLaunchInProgress = false; }
    }

    private void EndOnlineGame(Guid sessionId)
    {
        if (_onlineGame is not { } online || online.SessionId != sessionId) return;
        _onlineGame = null;
        online.Bridge?.Dispose();
        if (_navigation.Current == Route.PlayTogether)
            _playTogetherView.ShowStep("Game over", $"Your game with {online.FriendName} has ended.", "Done");
        // Close the room on grev.dad too, so nobody tries to join a game that has gone.
        _ = CloseInviteAsync(online.GrevId, online.InviteId, online.IsHost ? "cancel" : "decline");
    }

    private async Task CloseInviteAsync(string grevId, string inviteId, string action)
    {
        try
        {
            if (await _grevDad.GetPlayServiceAsync(grevId) is { } service)
                await service.AnswerPlayInviteAsync(grevId, inviteId, action);
        }
        catch (Exception ex) when (IsPlayFailure(ex)) { } // It runs out by itself.
    }

    private Task WithdrawInviteAsync(GrevDadAccountService? service, string grevId, GrevDadPlayInvite? invite, string action) =>
        service is null || invite is null || invite.Status is "declined" or "cancelled" or "expired"
            ? Task.CompletedTask
            : CloseInviteAsync(grevId, invite.Id, action);

    private async Task ReportPlayProblemAsync(string grevId, string message)
    {
        try { await PublishActivityNotificationAsync(Notifications.NotificationSeverity.Warning, "Play together", "Online game problem", message, grevId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private string PlayerName() => _session.PrimaryUser?.DisplayName ?? "Player";

    private string OnlineFolder(string grevId) => Path.Combine(_paths.GetProfileAppDataRoot(grevId, "retroarch"), "Online");

    private CancellationTokenSource? BeginPlayStep() =>
        _playStep is null && _onlineGame is null ? _playStep = new CancellationTokenSource() : null;

    private void EndPlayStep(CancellationTokenSource step)
    {
        if (_playStep == step) _playStep = null;
        step.Dispose();
    }

    private static string DescribeEnded(GrevDadPlayInvite invite) => invite.Status switch
    {
        "declined" => $"{invite.FriendName} can't play right now.",
        "cancelled" => $"{invite.FriendName} cancelled the game.",
        _ when invite.IsHost => $"{invite.FriendName} didn't answer in time.",
        _ => $"{invite.FriendName}'s game didn't open in time."
    };

    private static string DescribePlayFailure(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException ? "grev.dad could not be reached. Check the internet connection and try again." : ex.Message;

    private static bool IsPlayFailure(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException or InvalidDataException
            or UnauthorizedAccessException or Win32Exception;
}
