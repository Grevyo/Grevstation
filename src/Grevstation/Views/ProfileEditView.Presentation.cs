using System.IO;
using System.Windows;
using System.Windows.Controls;
using Grevstation.Online;
using Grevstation.Profiles;
using Grevstation.Storage;

namespace Grevstation.Views;

public partial class ProfileEditView
{
    private bool _presentationPreviewHooksAttached;
    private bool _tileAnimationButtonsBuilt;
    private bool _tileSceneButtonsBuilt;
    private bool _backdropButtonsBuilt;

    /// <summary>One button per pre-made tile animation; the chosen one carries a tick.</summary>
    private void UpdateTileAnimationButtons()
    {
        if (!_tileAnimationButtonsBuilt)
        {
            _tileAnimationButtonsBuilt = true;
            foreach (var choice in ProfileTileAnimator.Choices)
            {
                var button = new Button
                {
                    Tag = choice.Animation,
                    MinWidth = 132,
                    Height = 48,
                    Margin = new Thickness(3),
                    Padding = new Thickness(10, 4, 10, 4),
                    ToolTip = choice.Description
                };
                button.Click += (_, _) =>
                {
                    _selectedTileAnimation = choice.Animation;
                    UpdateCardOptionsPresentation();
                };
                TileAnimationButtonsPanel.Children.Add(button);
            }
        }
        foreach (var button in TileAnimationButtonsPanel.Children.OfType<Button>())
        {
            var animation = (ProfileTileAnimation)button.Tag;
            var name = ProfileTileAnimator.Choices.First(choice => choice.Animation == animation).Name;
            button.Content = animation == _selectedTileAnimation ? $"✓ {name}" : name;
        }
        UpdateTileSceneButtons();
    }

    /// <summary>One button per animated scene; picking one uses it as the tile art.</summary>
    private void UpdateTileSceneButtons()
    {
        if (!_tileSceneButtonsBuilt)
        {
            _tileSceneButtonsBuilt = true;
            foreach (var choice in ProfileTileScenes.Choices)
            {
                var button = new Button
                {
                    Tag = choice.Scene,
                    MinWidth = 150,
                    Height = 48,
                    Margin = new Thickness(3),
                    Padding = new Thickness(10, 4, 10, 4),
                    ToolTip = choice.Description
                };
                button.Click += (_, _) =>
                {
                    _selectedTileScene = choice.Scene;
                    UpdateCardOptionsPresentation();
                    StatusText.Text = choice.Scene == ProfileTileScene.None
                        ? "Scene off: your banner or picture is the tile art again."
                        : $"{choice.Name}: {choice.Description}. Save Profile to keep it.";
                };
                TileSceneButtonsPanel.Children.Add(button);
            }
        }
        foreach (var button in TileSceneButtonsPanel.Children.OfType<Button>())
        {
            var scene = (ProfileTileScene)button.Tag;
            var name = ProfileTileScenes.Choices.First(choice => choice.Scene == scene).Name;
            button.Content = scene == _selectedTileScene ? $"✓ {name}" : name;
        }
        UpdateBackdropButtons();
    }

    /// <summary>The profile page backdrop: the banner art, or any scene, chosen apart from the tile scene.</summary>
    private void UpdateBackdropButtons()
    {
        if (!_backdropButtonsBuilt)
        {
            _backdropButtonsBuilt = true;
            foreach (var choice in ProfileTileScenes.Choices)
            {
                var name = choice.Scene == ProfileTileScene.None ? "Banner art" : choice.Name;
                var button = new Button
                {
                    Tag = choice.Scene,
                    MinWidth = 150,
                    Height = 48,
                    Margin = new Thickness(3),
                    Padding = new Thickness(10, 4, 10, 4),
                    ToolTip = choice.Scene == ProfileTileScene.None ? "Your banner or picture, softly behind the page" : choice.Description
                };
                button.Click += (_, _) =>
                {
                    _selectedBackdropScene = choice.Scene;
                    UpdateBackdropButtons();
                    StatusText.Text = choice.Scene == ProfileTileScene.None
                        ? "Backdrop: your banner art. Save Profile to keep it."
                        : $"Backdrop: {choice.Name} plays behind your profile. Save Profile to keep it.";
                };
                BackdropButtonsPanel.Children.Add(button);
            }
        }
        foreach (var button in BackdropButtonsPanel.Children.OfType<Button>())
        {
            var scene = (ProfileTileScene)button.Tag;
            var name = scene == ProfileTileScene.None ? "Banner art" : ProfileTileScenes.Choices.First(choice => choice.Scene == scene).Name;
            button.Content = scene == _selectedBackdropScene ? $"✓ {name}" : name;
        }
    }

    /// <summary>Redraws the profile tile preview from the choices on screen, before saving.</summary>
    private void RefreshTilePreview()
    {
        if (_profile is null) { ProfileTilePreviewHost.Child = null; return; }
        string? avatar = null;
        string? localCover = null;
        var paths = new AppPaths();
        try
        {
            avatar = ProfileMediaDataUrl.TryRead(paths, _profile.GrevId, _profile.AvatarImageFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (string.Equals(_selectedBannerKey, ProfileBannerCatalog.CustomKey, StringComparison.OrdinalIgnoreCase))
        {
            localCover = _customBannerSourcePath ??
                         (string.IsNullOrWhiteSpace(_presentation.BannerImageFile)
                             ? null
                             : Path.Combine(paths.GetProfileRoot(_profile.GrevId), Path.GetFileName(_presentation.BannerImageFile)));
        }
        var card = new GrevDadPublicCard(
            Theme: _selectedBannerKey,
            Frame: _selectedCardFrame.ToString().ToLowerInvariant(),
            AvatarShape: _selectedAvatarShape.ToString().ToLowerInvariant(),
            ShowUsername: ShowUsernameCheck.IsChecked != false,
            ShowLevel: ShowLevelCheck.IsChecked != false,
            ShowXp: ShowXpCheck.IsChecked != false,
            ShowStatus: ShowStatusCheck.IsChecked != false,
            AvatarMedia: avatar,
            StatusMessage: StatusMessageTextBox.Text,
            Headline: StatusMessageTextBox.Text,
            Animation: ProfileTileAnimator.ToWire(_selectedTileAnimation),
            Scene: ProfileTileScenes.ToWire(_selectedTileScene)) { LocalCoverFile = localCover };
        var friend = new GrevDadFriend(
            _profile.GrevId,
            _profile.Username,
            string.IsNullOrWhiteSpace(DisplayNameTextBox.Text) ? _profile.DisplayName : DisplayNameTextBox.Text,
            false,
            DateTimeOffset.UtcNow,
            new GrevDadPresence("online", "", "none", "", null, null),
            card);
        var tile = ProfileTileView.Create(friend, this, null, isSelf: true);
        tile.Margin = new Thickness(0);
        tile.Focusable = false;
        tile.IsHitTestVisible = false;
        ProfileTilePreviewHost.Child = tile;
    }

    public void ApplyPresentationSettings(ProfilePresentationSettings settings)
    {
        _presentation = settings;
        _selectedBannerKey = ProfileBannerCatalog.Normalize(settings.BannerKey);
        _selectedCardFrame = settings.CardFrame;
        _selectedAvatarShape = settings.AvatarShape;
        _selectedTileAnimation = settings.TileAnimation;
        _selectedTileScene = settings.TileScene;
        _selectedBackdropScene = settings.BackdropScene;
        ApplyCardVisibility(settings.ShowUsername, settings.ShowLevel, settings.ShowXp, settings.ShowPlaytime, settings.ShowSessions, settings.ShowStatus);
        _customBannerSourcePath = null;
        UpdateBannerPresentation();
        UpdateCardOptionsPresentation();
        ApplyAvatarShapePreview();
        EnsurePresentationPreviewHooks();
    }

    private void EnsurePresentationPreviewHooks()
    {
        if (_presentationPreviewHooksAttached) return;
        _presentationPreviewHooksAttached = true;

        // The XAML AvatarShape_Click handler updates _selectedAvatarShape first; this second
        // handler then redraws the actual image border so Circle/Rounded/Square is visible before
        // the user saves rather than only after leaving and reopening the profile.
        CircleAvatarButton.Click += (_, _) => ApplyAvatarShapePreview();
        // The tile preview follows the visible-detail tick boxes as they change.
        foreach (var check in new CheckBox[] { ShowUsernameCheck, ShowLevelCheck, ShowXpCheck, ShowPlaytimeCheck, ShowSessionsCheck, ShowStatusCheck })
        {
            check.Checked += (_, _) => RefreshTilePreview();
            check.Unchecked += (_, _) => RefreshTilePreview();
        }
        RoundedAvatarButton.Click += (_, _) => ApplyAvatarShapePreview();
        SquareAvatarButton.Click += (_, _) => ApplyAvatarShapePreview();
    }

    private void ApplyAvatarShapePreview() =>
        ProfileAvatarShapeStyle.Apply(AvatarPreviewBorder, _selectedAvatarShape, AvatarPreviewBorder.Width);
}
