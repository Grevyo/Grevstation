using System.IO;
using System.Windows;
using Grevstation.Input;
using Grevstation.Navigation;
using Grevstation.Profiles;
using Grevstation.Views;

namespace Grevstation;

public partial class MainWindow
{
    private readonly ProfileTileEditorView _profileTileEditorView = new();
    private ProfileTileService? _profileTileService;
    private ProfileEditRequest? _profileEditDraftBeforeTiles;
    private string? _profileTileMediaGrevId;
    private bool _profileTilesIntegrationReady;

    private void InitializeProfileTilesIntegration()
    {
        if (_profileTilesIntegrationReady) return;
        _profileTilesIntegrationReady = true;
        _profileTileService = new ProfileTileService(_paths);

        _profileEditView.InitializeProfileTilesEditorLink();
        _profileEditView.ProfileTilesRequested += (_, _) => _ = OpenProfileTilesAsync();
        _profileView.EditTilesRequested += (_, _) => _ = OpenProfileTilesAsync(fromProfilePage: true);

        // A sync brought this profile's name, headline, bio, pictures or card options over from grev.dad.
        _grevDad.LocalIdentityChanged += grevId => Dispatcher.BeginInvoke(new Action(async () =>
        {
            _profiles = await _profileService.GetProfilesAsync();
            if (!string.Equals(GetProfileTarget()?.GrevId, grevId, StringComparison.OrdinalIgnoreCase)) return;
            if (_navigation.Current == Route.ProfileView)
            {
                var presentation = await new ProfilePresentationSettingsService(_paths).GetAsync(grevId);
                RenderProfileTarget();
                _profileView.SetPresentation(presentation);
            }
            else if (_navigation.Current == Route.ProfileEdit && !_profileEditView.IsKeyboardOpen) RenderProfileEditor();
        }));
        _profileTileEditorView.BackRequested += (_, _) => _navigation.GoBack();
        _profileTileEditorView.SaveRequested += tiles => _ = SaveProfileTilesAsync(tiles);
        _profileTileEditorView.ChooseMediaRequested += (_, _) => OpenProfileTileMediaPicker();
        _profilePhotoPickerView.PhotoSelected += SelectProfileTileMedia;

        // ControllerInputService already has a proper app-input mode. While Profile Tiles is open,
        // D-Pad/A/B and X/Y/View arrive here instead of also going through the shell's generic focus
        // navigator, which avoids the double-input bug the original unwired view would have caused.
        _controllerInput.AppControlPressed += input =>
        {
            if (_navigation.Current != Route.ProfileTiles) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _profileTileEditorView.IsControllerActive = true;
                var action = input.Control switch
                {
                    AppControllerControl.DPadUp => InputAction.Up,
                    AppControllerControl.DPadDown => InputAction.Down,
                    AppControllerControl.DPadLeft => InputAction.Left,
                    AppControllerControl.DPadRight => InputAction.Right,
                    AppControllerControl.A => InputAction.Accept,
                    AppControllerControl.B => InputAction.Back,
                    _ => (InputAction?)null
                };
                if (action.HasValue) HandleProfileTileInput(action.Value, input.ControllerIndex);
                else _profileTileEditorView.HandleExtendedControl(input.Control);
            }));
        };

        _navigation.RouteChanged += route =>
        {
            if (route == Route.ProfileTiles)
            {
                _controllerInput.AppInputMode = true;
                RouteHost.Content = _profileTileEditorView;
                FocusRouteSoon();

                // Returning from the tile media picker via Cancel leaves the selection untouched.
                // Clear the picker-purpose marker so a later normal profile-photo picker has the
                // correct wording again.
                if (_profileTileMediaGrevId is not null)
                {
                    _profileTileMediaGrevId = null;
                    _profilePhotoPickerView.SetPurpose("Choose Profile Photo", "profile photo");
                }
            }
            else
            {
                if (_controllerInput.AppInputMode && route != Route.GrevDadWeb) _controllerInput.AppInputMode = false;
                if (route == Route.ProfileEdit && _profileEditDraftBeforeTiles is not null)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_navigation.Current != Route.ProfileEdit || _profileEditDraftBeforeTiles is null) return;
                        _profileEditView.RestoreDraft(_profileEditDraftBeforeTiles);
                        _profileEditDraftBeforeTiles = null;
                    }));
                }
            }

            if (route == Route.ProfileEdit)
            {
                var profile = GetProfileTarget();
                var actor = _session.PrimaryUser;
                var canEdit = profile is not null && actor?.GrevId is not null &&
                    AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, profile.GrevId);
                _profileEditView.SetProfileTilesEditorContext(profile, canEdit);
            }
        };

        _session.Changed += (_, _) =>
        {
            var grevId = _session.PrimaryUser?.GrevId;
            if (!string.IsNullOrWhiteSpace(grevId))
            {
                _ = _grevDad.SyncProfileTilesNowAsync(grevId);
                _ = _grevDad.SyncIdentityQuietlyAsync(grevId);
            }
        };
    }

    // Unlike most InputAction consumers in this file, the return value here was never actually
    // read by its only caller - every branch ended in "return true" regardless of what happened,
    // which reads as meaningful but is not. This is deliberately void: the two things that matter
    // (the editor handling its own input; an unconsumed Back leaving the route) both already act
    // through their own side effects, so there is nothing left for a caller to branch on.
    private void HandleProfileTileInput(InputAction action, int? controllerIndex)
    {
        if (_navigation.Current != Route.ProfileTiles) return;
        _profileTileEditorView.IsControllerActive = controllerIndex.HasValue;
        if (_profileTileEditorView.HandleInput(action)) return;
        if (action == InputAction.Back) _navigation.GoBack();
    }

    private async Task OpenProfileTilesAsync(bool fromProfilePage = false)
    {
        var profile = GetProfileTarget();
        var actor = _session.PrimaryUser;
        var service = _profileTileService;
        if (profile is null || actor?.GrevId is null || service is null ||
            !AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, profile.GrevId)) return;

        // Opened from Edit Profile, its unsaved draft is restored when the editor closes.
        _profileEditDraftBeforeTiles = fromProfilePage ? null : _profileEditView.CaptureDraft();

        // Pull a newer cloud layout before opening. An empty local timestamp loses to a real cloud
        // timestamp, so this is also the fresh-install restore path after relinking Grevstation.
        if (string.Equals(actor.GrevId, profile.GrevId, StringComparison.OrdinalIgnoreCase))
        {
            await _grevDad.SyncProfileTilesNowAsync(profile.GrevId);
        }

        try
        {
            var layout = await service.GetAsync(profile.GrevId);
            // grev.dad keeps a 4 x 6 slot for the profile card; tiles placed there would be
            // refused by the website editor, so the controller editor treats it as occupied.
            var document = _grevDad.GetCachedProfileDocument(profile.GrevId);
            var cardSlot = document?.Preferences is { } preferences
                ? new ProfileSpace([], new Dictionary<string, ProfileWidgetView>(), new Dictionary<string, string>(), null, null, preferences.CardX, preferences.CardY).CardSlot
                : null;
            // A profile that has never been arranged starts from the same starter tiles grev.dad shows.
            _profileTileEditorView.Load(ProfileStarterLayout.TilesOrStarter(layout), service.GetMediaRoot(profile.GrevId), cardSlot);
            _navigation.Navigate(Route.ProfileTiles);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _profileEditView.ShowStatus($"Could not open your profile board: {ex.Message}");
        }
    }

    private async Task SaveProfileTilesAsync(IReadOnlyList<ProfileTile> tiles)
    {
        var profile = GetProfileTarget();
        var actor = _session.PrimaryUser;
        var service = _profileTileService;
        if (profile is null || actor?.GrevId is null || service is null ||
            !AccountAuthorizationService.CanEditProfile(actor.Role, actor.GrevId, profile.GrevId)) return;

        try
        {
            await service.SaveAsync(profile.GrevId, tiles);
            _profileTileEditorView.MarkSaved();
            var synced = string.Equals(actor.GrevId, profile.GrevId, StringComparison.OrdinalIgnoreCase) &&
                         await _grevDad.SyncProfileTilesNowAsync(profile.GrevId);
            _profileTileEditorView.ShowStatus(synced
                ? "Profile board saved and synced with Grev.dad."
                : "Profile board saved locally. Grev.dad will sync when the linked account is available.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _profileTileEditorView.ShowStatus(ex.Message);
        }
    }

    private void OpenProfileTileMediaPicker()
    {
        var profile = GetProfileTarget();
        if (profile is null || _navigation.Current != Route.ProfileTiles) return;
        _profileTileMediaGrevId = profile.GrevId;
        _profilePhotoCurrentPath = null;
        _profilePhotoPickerView.SetPurpose("Choose Tile Picture / GIF", "profile tile");
        ShowProfilePhotoHome();
        _navigation.Navigate(Route.ProfilePhotoPicker);
    }

    private async void SelectProfileTileMedia(string path)
    {
        var grevId = _profileTileMediaGrevId;
        var service = _profileTileService;
        if (string.IsNullOrWhiteSpace(grevId) || service is null) return;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new IOException("That image could not be found.");
            if (info.Length > ProfileTileGrid.MaxBackgroundMediaBytes)
                throw new InvalidOperationException("Tile pictures and GIFs must be no more than 1.4 MB.");

            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp"))
                throw new InvalidOperationException("Choose a PNG, JPG, JPEG, BMP or GIF image.");

            var mediaRoot = service.GetMediaRoot(grevId);
            Directory.CreateDirectory(mediaRoot);
            var fileName = $"tile-{Guid.NewGuid():N}{extension}";
            var target = Path.Combine(mediaRoot, fileName);
            File.Copy(path, target, overwrite: false);

            if (!_profileTileEditorView.SetActiveMedia(fileName))
            {
                File.Delete(target);
                throw new InvalidOperationException("The selected tile is no longer available.");
            }

            _profileTileMediaGrevId = null;
            _profilePhotoPickerView.SetPurpose("Choose Profile Photo", "profile photo");
            _navigation.GoBack();
            _profileTileEditorView.ShowStatus($"Selected {Path.GetFileName(path)}. Save to keep and sync it.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _profilePhotoPickerView.ShowError(ex.Message);
        }
    }
}
