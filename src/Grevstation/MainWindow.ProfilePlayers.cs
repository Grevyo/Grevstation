using System.IO;
using System.Windows;
using System.Windows.Threading;
using Grevstation.Navigation;
using Grevstation.Profiles;
using Grevstation.Runtime;
using Grevstation.Sessions;
using Grevstation.Views;

namespace Grevstation;

public partial class MainWindow
{
    private readonly ProfilePlayersView _profilePlayersView = new();
    private readonly ProfileView _profileView = new();
    private readonly ProfileEditView _profileEditView = new();
    private readonly ProfilePhotoPickerView _profilePhotoPickerView = new();
    private ProfileStatsService? _profileStatsService;
    private string? _profileTargetGrevId;
    private string? _profilePhotoCurrentPath;
    private ProfileEditRequest? _profileEditDraftBeforePhotoPicker;
    private Route? _profileKeyboardModalRoute;
    private bool _profilePlayersIntegrationReady;
    private string? _profileDeleteArmedGrevId;
    private DateTimeOffset _profileDeleteArmedUntilUtc;
    private DateTimeOffset _removeAllAccountsArmedUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _startFreshArmedUntilUtc = DateTimeOffset.MinValue;

    private void InitializeProfilePlayersIntegration()
    {
        if (_profilePlayersIntegrationReady) return;

        _profilePlayersIntegrationReady = true;
        _profileStatsService = new ProfileStatsService(new IProfileStatsSource[]
        {
            new GrevstationProfileStatsSource(new PlaytimeService(_paths))
        });

        _navigation.RouteChanged += HandleProfileRouteChanged;
        _session.Changed += (_, _) => Dispatcher.BeginInvoke(new Action(RefreshProfilePlayerViews));
        _controllerInput.ConnectionChanged += _ => Dispatcher.BeginInvoke(new Action(RefreshProfilePlayerViews));

        _profilePlayersView.ViewProfileRequested += OpenProfileView;
        _profilePlayersView.EditProfileRequested += OpenProfileEditor;
        _profilePlayersView.AddPlayerRequested += (_, _) => OpenAdditionalPlayerLogin();
        _profilePlayersView.LogoutRequested += (_, _) => Logout();
        _profilePlayersView.SignOutPlayerRequested += SignOutPlayer;
        _profilePlayersView.SetPrimaryRequested += SetPrimaryFromProfileMenu;
        _profilePlayersView.AssignControllerRequested += AssignControllerFromProfileMenu;
        _profilePlayersView.UnassignControllerRequested += UnassignControllerFromProfileMenu;
        _profilePlayersView.DeleteProfileRequested += grevId => _ = DeleteProfileAsync(grevId);
        _profilePlayersView.RemoveAllAccountsRequested += (_, _) => _ = RemoveAllAccountsAsync();

        ProfileQuickMenu.ViewProfileRequested += OpenProfileViewFromQuickMenu;
        ProfileQuickMenu.SetPrimaryRequested += SetPrimaryFromProfileMenu;
        ProfileQuickMenu.SignOutPlayerRequested += SignOutPlayer;
        ProfileQuickMenu.AssignControllerRequested += AssignControllerFromProfileMenu;
        ProfileQuickMenu.UnassignControllerRequested += UnassignControllerFromProfileMenu;
        ProfileQuickMenu.AddPlayerRequested += (_, _) => OpenAdditionalPlayerLoginFromQuickMenu();
        ProfileQuickMenu.ManagePlayersRequested += (_, _) => OpenFullProfilePlayersFromQuickMenu();
        ProfileQuickMenu.CloseRequested += (_, _) => ClosePowerMenu();

        _profileView.EditProfileRequested += (_, _) => OpenProfileEditorForTarget();
        _profileEditView.SaveRequested += request => _ = SaveProfileEditAsync(request);
        _profileEditView.ChooseCustomPhotoRequested += (_, _) => OpenProfilePhotoPicker();
        _profileEditView.KeyboardOpened += (_, _) => ProfileKeyboardOpened(Route.ProfileEdit);
        _profileEditView.KeyboardClosed += (_, _) => ProfileKeyboardClosed(Route.ProfileEdit);
        _profileEditView.SetPasswordRequested += (grevId, password) => _ = SetProfilePasswordAsync(grevId, password);
        _profileEditView.RemovePasswordRequested += grevId => _ = RemoveProfilePasswordAsync(grevId);
        _createProfileView.KeyboardOpened += (_, _) => ProfileKeyboardOpened(Route.CreateProfile);
        _createProfileView.KeyboardClosed += (_, _) => ProfileKeyboardClosed(Route.CreateProfile);

        _profilePhotoPickerView.HomeRequested += (_, _) => ShowProfilePhotoHome();
        _profilePhotoPickerView.UpRequested += (_, _) => NavigateProfilePhotoUp();
        _profilePhotoPickerView.CancelRequested += (_, _) => _navigation.GoBack();
        _profilePhotoPickerView.NavigateRequested += NavigateProfilePhotoPath;
        _profilePhotoPickerView.PhotoSelected += SelectProfilePhoto;
    }

    private async Task SetProfilePasswordAsync(string grevId, string password)
    {
        try
        {
            var actor = _session.PrimaryUser;
            if (actor is null || !AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, grevId))
                throw new InvalidOperationException("You are not allowed to change this profile password.");
            await _profileService.SetControllerPasswordAsync(grevId, password);
            _profiles = await _profileService.GetProfilesAsync();
            _profileEditView.SetProfile(_profiles.Single(profile => profile.GrevId == grevId), canChangeRole: _session.PrimaryUser?.Role == AccountRole.Admin);
            _profileEditView.ShowStatus("Controller password saved securely. It will be required at Who's Playing.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { _profileEditView.ShowStatus(ex.Message); }
    }

    private async Task RemoveProfilePasswordAsync(string grevId)
    {
        try
        {
            var actor = _session.PrimaryUser;
            if (actor is null || !AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, grevId))
                throw new InvalidOperationException("You are not allowed to remove this profile password.");
            await _profileService.ClearControllerPasswordAsync(grevId);
            _profiles = await _profileService.GetProfilesAsync();
            _profileEditView.SetProfile(_profiles.Single(profile => profile.GrevId == grevId), canChangeRole: _session.PrimaryUser?.Role == AccountRole.Admin);
            _profileEditView.ShowStatus("Controller password removed.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { _profileEditView.ShowStatus(ex.Message); }
    }

    private async Task DeleteProfileAsync(string grevId)
    {
        var actor = _session.PrimaryUser;
        var target = _profiles.FirstOrDefault(profile =>
            string.Equals(profile.GrevId, grevId, StringComparison.OrdinalIgnoreCase));
        if (actor is null || target is null ||
            !AccountAuthorizationService.Allows(actor.Role, AccountPermission.ManageProfiles))
        {
            _profilePlayersView.ShowStatus("Only the Primary Admin can delete local profiles.");
            return;
        }
        if (_session.SignedInUsers.Any(user =>
            string.Equals(user.GrevId, grevId, StringComparison.OrdinalIgnoreCase)))
        {
            _profilePlayersView.ShowStatus("Sign this profile out before deleting it.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (!string.Equals(_profileDeleteArmedGrevId, grevId, StringComparison.OrdinalIgnoreCase) ||
            now > _profileDeleteArmedUntilUtc)
        {
            _profileDeleteArmedGrevId = grevId;
            _profileDeleteArmedUntilUtc = now.AddSeconds(10);
            _profilePlayersView.ShowStatus($"Delete {target.DisplayName}? Select Delete Profile again within 10 seconds to confirm.");
            return;
        }

        _profileDeleteArmedGrevId = null;
        _profileDeleteArmedUntilUtc = DateTimeOffset.MinValue;
        try
        {
            await _profileService.DeleteAsync(grevId);
            _profiles = await _profileService.GetProfilesAsync();
            RefreshSessionSurfaces();
            RefreshProfilePlayerViews();
            _profilePlayersView.ShowStatus($"{target.DisplayName} was removed. Its files were moved to Data\\DeletedProfiles for recovery.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _profilePlayersView.ShowStatus(ex.Message);
        }
    }

    /// <summary>Start fresh (Admin only, two presses within 10 seconds): signs everyone out, moves
    /// every local account to Data\DeletedProfiles and returns to an empty login screen, where the
    /// next account created becomes the Admin. Refused while an app is running, because running
    /// apps write into their players' account folders.</summary>
    private async Task RemoveAllAccountsAsync()
    {
        var actor = _session.PrimaryUser;
        if (actor is null || !AccountAuthorizationService.Allows(actor.Role, AccountPermission.ManageProfiles))
        {
            _profilePlayersView.ShowStatus("Only an Admin can remove all accounts.");
            return;
        }
        if (_runtimeSessions.GetActiveSessions().Count > 0)
        {
            DisarmRemoveAllAccounts();
            _profilePlayersView.ShowStatus("Close every running app first: running apps are still using players' account folders.");
            return;
        }

        var count = _profiles.Count(profile => !profile.IsBuiltInGuest);
        var now = DateTimeOffset.UtcNow;
        if (now > _removeAllAccountsArmedUntilUtc)
        {
            _removeAllAccountsArmedUntilUtc = now.AddSeconds(10);
            _profilePlayersView.SetRemoveAllAccountsArmed(true);
            _profilePlayersView.ShowStatus(
                $"Remove all {count} local account{(count == 1 ? string.Empty : "s")}, including {actor.DisplayName}? Select Remove All Accounts again within 10 seconds to confirm.");
            return;
        }

        DisarmRemoveAllAccounts();
        await RemoveEveryAccountAsync();
    }

    /// <summary>
    /// Start Fresh from Who's Playing, with nobody signed in and no account to pick. When any Admin
    /// has a controller password, any one Admin's password is required (Remove All is otherwise a
    /// way around everyone's passwords); when none has, the account could be signed into freely
    /// anyway, so pressing twice within 10 seconds is enough. Removed accounts are kept in
    /// Data\DeletedProfiles, as with Remove All Accounts.
    /// </summary>
    private async Task StartFreshFromLoginAsync(string? password)
    {
        if (_session.HasSignedInUsers) return;
        if (_runtimeSessions.GetActiveSessions().Count > 0)
        {
            DisarmStartFresh();
            _loginView.ShowStatus("Close every running app first: running apps are still using players' account folders.");
            return;
        }

        var accounts = _profiles.Where(profile => !profile.IsBuiltInGuest).ToList();
        if (accounts.Count == 0)
        {
            _loginView.ShowStatus("There are no local accounts to remove.");
            return;
        }

        var protectedAdmins = accounts.Where(profile => profile.Role == AccountRole.Admin && profile.HasControllerPassword).ToList();
        if (protectedAdmins.Count > 0)
        {
            if (password is null)
            {
                _loginView.ShowStatus($"Start Fresh removes all {accounts.Count} local account{(accounts.Count == 1 ? string.Empty : "s")}. Enter any Admin's password to confirm.");
                _loginView.RequestStartFreshPassword();
                return;
            }
            if (!protectedAdmins.Any(admin => _profileService.VerifyControllerPassword(admin, password)))
            {
                _loginView.ShowStatus("That isn't an Admin password. No accounts were removed.");
                return;
            }
        }
        else
        {
            var now = DateTimeOffset.UtcNow;
            if (now > _startFreshArmedUntilUtc)
            {
                _startFreshArmedUntilUtc = now.AddSeconds(10);
                _loginView.SetStartFreshArmed(true);
                _loginView.ShowStatus($"Remove all {accounts.Count} local account{(accounts.Count == 1 ? string.Empty : "s")}? Select Remove All again within 10 seconds to confirm.");
                return;
            }
        }

        DisarmStartFresh();
        await RemoveEveryAccountAsync();
    }

    private void DisarmStartFresh()
    {
        _startFreshArmedUntilUtc = DateTimeOffset.MinValue;
        _loginView.SetStartFreshArmed(false);
    }

    /// <summary>Signs everyone out and moves every local account to Data\DeletedProfiles.</summary>
    private async Task RemoveEveryAccountAsync()
    {
        // Signed-in players must be gone before their folders move, so nothing keeps writing to them.
        Logout();
        _profileTargetGrevId = null;
        try
        {
            var result = await _profileService.RemoveAllAccountsAsync();
            _profiles = await _profileService.GetProfilesAsync();
            RefreshSessionSurfaces();
            _loginView.ShowStatus(result.RemovedCount == 0
                ? "There were no local accounts to remove."
                : $"Removed {result.RemovedCount} account{(result.RemovedCount == 1 ? string.Empty : "s")}. Create Account to set up the first Admin. The old accounts are in {result.ArchiveFolder}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _profiles = await _profileService.GetProfilesAsync();
            RefreshSessionSurfaces();
            _loginView.ShowStatus(ex.Message);
        }
    }

    private void DisarmRemoveAllAccounts()
    {
        _removeAllAccountsArmedUntilUtc = DateTimeOffset.MinValue;
        _profilePlayersView.SetRemoveAllAccountsArmed(false);
    }

    private void HandleProfileRouteChanged(Route route)
    {
        switch (route)
        {
            case Route.ProfilePlayers:
                DisarmRemoveAllAccounts();
                RefreshProfilePlayerViews();
                RouteHost.Content = _profilePlayersView;
                break;
            case Route.ProfileView:
                RenderProfileTarget();
                RouteHost.Content = _profileView;
                break;
            case Route.ProfileEdit:
                RenderProfileEditor();
                if (_profileEditDraftBeforePhotoPicker is not null)
                {
                    _profileEditView.RestoreDraft(_profileEditDraftBeforePhotoPicker);
                    _profileEditDraftBeforePhotoPicker = null;
                }
                RouteHost.Content = _profileEditView;
                break;
            case Route.ProfilePhotoPicker:
                RouteHost.Content = _profilePhotoPickerView;
                break;
        }
    }

    private void FocusRouteSoon() => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(FocusFirstButton));

    private void RefreshProfilePlayerViews()
    {
        if (!_profilePlayersIntegrationReady) return;
        _profilePlayersView.SetState(_session, _controllers, _profiles);
        if (PowerMenuOverlay.Visibility == Visibility.Visible && ProfileQuickMenuCard.Visibility == Visibility.Visible)
        {
            ProfileQuickMenu.SetState(_session, _controllers, _profiles);
        }
        if (_navigation.Current == Route.ProfileView) RenderProfileTarget();
        else if (_navigation.Current == Route.ProfileEdit && !_profileEditView.IsKeyboardOpen) RenderProfileEditor();
    }

    private void RefreshProfileQuickMenu()
    {
        if (!_profilePlayersIntegrationReady) return;
        ProfileQuickMenu.SetState(_session, _controllers, _profiles);
    }

    private void ShellProfileMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_session.HasSignedInUsers || IsStoreModalOpen || IsPowerMenuOpen) return;

        _profileTargetGrevId = _session.PrimaryUser?.GrevId;
        RefreshProfileQuickMenu();
        ResetHeaderPowerConfirmation();
        _headerFlyoutReturnButton = ProfileBubbleButton;
        PowerMenuCard.Visibility = Visibility.Collapsed;
        ProfileQuickMenuCard.Visibility = Visibility.Visible;
        ShellInteractionHost.IsEnabled = false;
        PowerMenuOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(ProfileQuickMenu.FocusInitial));
    }

    private void OpenFullProfilePlayersFromQuickMenu()
    {
        ClosePowerMenu(returnFocusToHeader: false);
        _profileTargetGrevId = _session.PrimaryUser?.GrevId;
        RefreshProfilePlayerViews();
        _navigation.Navigate(Route.ProfilePlayers);
    }

    private void OpenAdditionalPlayerLoginFromQuickMenu()
    {
        ClosePowerMenu(returnFocusToHeader: false);
        OpenAdditionalPlayerLogin();
    }

    private void OpenProfileViewFromQuickMenu(Guid sessionUserId)
    {
        ClosePowerMenu(returnFocusToHeader: false);
        OpenProfileView(sessionUserId);
    }

    private void OpenProfileView(Guid sessionUserId)
    {
        var user = FindSessionUser(sessionUserId);
        if (user?.GrevId is null) return;
        _profileTargetGrevId = user.GrevId;
        RenderProfileTarget();
        _navigation.Navigate(Route.ProfileView);
    }

    private void OpenProfileEditor(Guid sessionUserId)
    {
        var user = FindSessionUser(sessionUserId);
        if (user?.GrevId is null) return;
        _profileTargetGrevId = user.GrevId;
        OpenProfileEditorForTarget();
    }

    private void OpenProfileEditorForTarget()
    {
        var profile = GetProfileTarget();
        var actor = _session.PrimaryUser;
        if (profile is null || actor?.GrevId is null || !AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, profile.GrevId)) return;
        RenderProfileEditor();
        _navigation.Navigate(Route.ProfileEdit);
        // Show anything changed on grev.dad since the last sync (the editor refreshes if it pulls).
        _ = _grevDad.SyncIdentityQuietlyAsync(profile.GrevId);
    }

    private void OpenAdditionalPlayerLogin()
    {
        var actor = _session.PrimaryUser;
        if (actor is null || !AccountAuthorizationService.Allows(actor.Role, AccountPermission.ManagePlayers)) return;
        OpenSessionLobby();
    }

    private void SignOutPlayer(Guid sessionUserId)
    {
        var actor = _session.PrimaryUser;
        var target = FindSessionUser(sessionUserId);
        if (actor is null || target is null) return;
        var canManageOthers = AccountAuthorizationService.Allows(actor.Role, AccountPermission.ManagePlayers);
        if (actor.SessionId != target.SessionId && !canManageOthers) return;

        _session.SignOut(sessionUserId);
        if (!_session.HasSignedInUsers)
        {
            ClosePowerMenu(returnFocusToHeader: false);
            _profileTargetGrevId = null;
            _navigation.Reset(Route.Login);
            return;
        }

        _profileTargetGrevId = _session.PrimaryUser?.GrevId;
    }

    private void SetPrimaryFromProfileMenu(Guid sessionUserId)
    {
        var actor = _session.PrimaryUser;
        if (actor is null || !AccountAuthorizationService.Allows(actor.Role, AccountPermission.ChangePrimaryUser)) return;
        _session.SetPrimary(sessionUserId);
        _profileTargetGrevId = _session.PrimaryUser?.GrevId;
    }

    private void AssignControllerFromProfileMenu(PlayerControllerAssignmentRequest request)
    {
        var actor = _session.PrimaryUser;
        var target = FindSessionUser(request.SessionUserId);
        if (!CanManageController(actor, target)) return;
        _session.AssignController(request.ControllerIndex, request.SessionUserId);
    }

    private void UnassignControllerFromProfileMenu(PlayerControllerAssignmentRequest request)
    {
        var actor = _session.PrimaryUser;
        var target = FindSessionUser(request.SessionUserId);
        if (!CanManageController(actor, target)) return;
        _session.UnassignController(request.ControllerIndex, request.SessionUserId);
    }

    private static bool CanManageController(SessionUser? actor, SessionUser? target)
    {
        if (actor is null || target is null || !AccountAuthorizationService.Allows(actor.Role, AccountPermission.AssignControllers)) return false;
        return actor.SessionId == target.SessionId || AccountAuthorizationService.Allows(actor.Role, AccountPermission.ManagePlayers);
    }

    private async Task SaveProfileEditAsync(ProfileEditRequest request)
    {
        var actor = _session.PrimaryUser;
        var profile = _profiles.FirstOrDefault(candidate => string.Equals(candidate.GrevId, request.GrevId, StringComparison.OrdinalIgnoreCase));
        if (actor?.GrevId is null || profile is null || !AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, profile.GrevId))
        {
            _profileEditView.ShowStatus("The current Primary User is not allowed to edit that profile.");
            return;
        }

        var requestedRole = AccountAuthorizationService.Allows(actor.Role, AccountPermission.ManageRoles) ? request.Role : profile.Role;
        try
        {
            var updated = await _profileService.UpdateProfileAsync(
                profile.GrevId,
                request.DisplayName,
                request.AvatarKey,
                requestedRole,
                customAvatarSourcePath: request.CustomAvatarSourcePath,
                bio: request.Bio,
                statusMessage: request.StatusMessage);
            _profiles = await _profileService.GetProfilesAsync();
            _session.UpdateDisplayName(updated.GrevId, updated.DisplayName);
            _session.UpdateRole(updated.GrevId, updated.Role);
            _profileTargetGrevId = updated.GrevId;
            RenderProfileEditor();
            _profileEditView.ShowStatus($"Saved {updated.DisplayName}. Username @{updated.Username} and GrevID were not changed.");
            RefreshSessionSurfaces();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _profileEditView.ShowStatus(ex.Message);
        }
    }

    private void OpenProfilePhotoPicker()
    {
        var draft = _profileEditView.CaptureDraft();
        if (draft is null) return;
        _profileEditDraftBeforePhotoPicker = draft;
        _profilePhotoCurrentPath = null;
        ShowProfilePhotoHome();
        _navigation.Navigate(Route.ProfilePhotoPicker);
    }

    private void ShowProfilePhotoHome()
    {
        _profilePhotoCurrentPath = null;
        try
        {
            var locations = _fileSystem.GetHomeLocations(_paths.Root)
                .Where(location => location.Name is not "Test Area" and not "Grevstation Data")
                .ToArray();
            _profilePhotoPickerView.ShowHome(locations);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _profilePhotoPickerView.ShowError(ex.Message);
        }
    }

    private void NavigateProfilePhotoPath(string path)
    {
        try
        {
            var entries = _fileSystem.GetEntries(path);
            _profilePhotoCurrentPath = path;
            _profilePhotoPickerView.ShowDirectory(path, entries, _fileSystem.GetParent(path) is not null);
            FocusRouteSoon();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _profilePhotoPickerView.ShowError(ex.Message);
        }
    }

    private void NavigateProfilePhotoUp()
    {
        if (string.IsNullOrWhiteSpace(_profilePhotoCurrentPath))
        {
            ShowProfilePhotoHome();
            return;
        }
        var parent = _fileSystem.GetParent(_profilePhotoCurrentPath);
        if (parent is null) ShowProfilePhotoHome();
        else NavigateProfilePhotoPath(parent);
    }

    private void SelectProfilePhoto(string path)
    {
        if (_profileEditDraftBeforePhotoPicker is null) return;
        _profileEditDraftBeforePhotoPicker = _profileEditDraftBeforePhotoPicker with
        {
            AvatarKey = ProfileAvatarCatalog.CustomKey,
            CustomAvatarSourcePath = path
        };
        _navigation.GoBack();
        _profileEditView.ShowStatus($"Selected {Path.GetFileName(path)}. Save Profile to copy it into this GrevID.");
    }

    private void ProfileKeyboardOpened(Route route)
    {
        if (_navigation.Current != route || _profileKeyboardModalRoute.HasValue) return;
        _navigation.PushCurrentBackEntry();
        _profileKeyboardModalRoute = route;
    }

    private void ProfileKeyboardClosed(Route route)
    {
        if (_profileKeyboardModalRoute != route) return;
        _navigation.DiscardBackEntry(route);
        _profileKeyboardModalRoute = null;
        if (route == Route.CreateProfile)
        {
            _createProfileView.RestoreControllerFocusAfterKeyboard();
        }
        else
        {
            FocusRouteSoon();
        }
    }

    private void RenderProfileTarget()
    {
        var profile = GetProfileTarget();
        var actor = _session.PrimaryUser;
        var targetSessionUser = profile is null ? null : _session.SignedInUsers.FirstOrDefault(user => string.Equals(user.GrevId, profile.GrevId, StringComparison.OrdinalIgnoreCase));
        var sessionStatus = targetSessionUser is null ? "Not currently signed in" : BuildProfileSessionStatus(targetSessionUser);
        var canEdit = profile is not null && actor?.GrevId is not null && AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, profile.GrevId);
        _profileView.SetProfile(profile, sessionStatus, canEdit);

        if (profile is not null)
        {
            _ = LoadProfileStatsAsync(profile.GrevId);
        }
    }

    private async Task LoadProfileStatsAsync(string grevId)
    {
        var statsService = _profileStatsService;
        if (statsService is null) return;

        try
        {
            var stats = await statsService.GetAsync(grevId, _runtimeSessions.GetActiveSessions());
            var cloud = await Grevstation.Online.GrevDadAccountDataStore.ReadAsync(_paths,grevId);
            var local = await new Grevstation.Runtime.PlaytimeService(_paths).GetLocalForGrevIdAsync(grevId);
            var own = cloud?.Sources.FirstOrDefault(s=>string.Equals(s.GrevId,grevId,StringComparison.OrdinalIgnoreCase));
            var pending = local.Apps.Values.Sum(a=>a.TotalSeconds) > (own?.TotalSeconds ?? 0) ||
                local.Apps.Values.Sum(a=>a.SessionCount) > (own?.CompletedSessions ?? 0);
            if (_navigation.Current != Route.ProfileView ||
                !string.Equals(GetProfileTarget()?.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _profileView.SetStats(stats);
            _profileView.SetCloudAccountData(cloud,pending);

            // The profile's tile grid: grev.dad's live widgets when linked, this PC's otherwise.
            if (GetProfileTarget() is { } target)
            {
                var space = await _grevDad.LoadProfileSpaceAsync(target, stats);
                if (_navigation.Current == Route.ProfileView &&
                    string.Equals(GetProfileTarget()?.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
                {
                    _profileView.SetProfileSpace(space, space.Source);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (_navigation.Current == Route.ProfileView &&
                string.Equals(GetProfileTarget()?.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
            {
                _profileView.ShowStatsError(ex.Message);
            }
        }
    }

    private void RenderProfileEditor()
    {
        var profile = GetProfileTarget();
        var actor = _session.PrimaryUser;
        if (profile is null || actor?.GrevId is null) return;
        if (!AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, profile.GrevId)) return;
        _profileEditView.SetProfile(profile, AccountAuthorizationService.Allows(actor.Role, AccountPermission.ManageRoles));
    }

    private string BuildProfileSessionStatus(SessionUser user)
    {
        var controllers = _session.GetControllersForUser(user.SessionId);
        var controllerText = controllers.Count == 0 ? "No controller" : string.Join(", ", controllers.Select(index => $"Controller {index + 1}"));
        return $"Signed in  •  {controllerText}{(user.IsPrimary ? "  •  Primary User" : string.Empty)}";
    }

    private LocalProfile? GetProfileTarget()
    {
        var grevId = _profileTargetGrevId ?? _session.PrimaryUser?.GrevId;
        if (string.IsNullOrWhiteSpace(grevId)) return null;
        return _profiles.FirstOrDefault(profile => string.Equals(profile.GrevId, grevId, StringComparison.OrdinalIgnoreCase));
    }

    private SessionUser? FindSessionUser(Guid sessionUserId) => _session.SignedInUsers.FirstOrDefault(user => user.SessionId == sessionUserId);
}
