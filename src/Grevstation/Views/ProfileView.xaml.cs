using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Grevstation.Profiles;

namespace Grevstation.Views;

public partial class ProfileView : UserControl
{
    private ProfilePresentationSettings _presentation = ProfilePresentationSettings.Default;
    private Effect? _roleHeaderEffect;
    private SolidColorBrush _levelBandBrush = new(Color.FromRgb(125, 137, 156));
    private string? _currentGrevId;
    private LocalProfile? _tileProfile;
    private ProfileLevelProgress? _tileProgression;

    public event EventHandler? EditProfileRequested;

    public ProfileView()
    {
        InitializeComponent();
        ApplyPresentation(ProfilePresentationSettings.Default);
    }

    public void SetProfile(LocalProfile? profile, string? sessionStatus = null, bool canEdit = true)
    {
        _currentGrevId = profile?.GrevId;
        _tileProfile = profile;
        _tileProgression = null;
        _cloudLinked = false;
        SetCloudAccountData(null,false);
        SetProfileSpace(null, "Loading tiles…");
        EditTilesButton.IsEnabled = profile is not null && canEdit && !profile.IsBuiltInGuest;
        ApplyPresentation(ProfilePresentationSettings.Default);

        if (profile is null)
        {
            AvatarImage.Source = null;
            AvatarImage.Visibility = Visibility.Collapsed;
            AvatarText.Visibility = Visibility.Visible;
            AvatarText.Text = "?";
            DisplayNameText.Text = "No local profile";
            UsernameText.Text = "No local profile is available.";
            StatusMessageText.Text = string.Empty;
            BioText.Text = string.Empty;
            RoleText.Text = string.Empty;
            SessionText.Text = string.Empty;
            GrevIdText.Text = "—";
            CreatedText.Text = "—";
            RoleDescriptionText.Text = "—";
            PermissionsText.Text = "—";
            EditProfileButton.IsEnabled = false;
            ApplyRolePresentation(AccountRole.Guest);
            ShowStatsLoading("No profile activity available.");
            return;
        }

        AvatarImage.Source = ProfileAvatarCatalog.TryLoadCustomImage(profile);
        AvatarImage.Visibility = AvatarImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
        AvatarText.Visibility = AvatarImage.Source is null ? Visibility.Visible : Visibility.Collapsed;
        AvatarText.Text = ProfileAvatarCatalog.GetDisplayGlyph(profile.AvatarKey, profile.DisplayName);
        DisplayNameText.Text = profile.DisplayName;
        UsernameText.Text = $"@{profile.Username}";
        StatusMessageText.Text = string.IsNullOrWhiteSpace(profile.StatusMessage)
            ? "Add a headline from Edit Profile."
            : profile.StatusMessage;
        BioText.Text = string.IsNullOrWhiteSpace(profile.Bio)
            ? "No About text yet. Edit Profile to add one."
            : profile.Bio;
        RoleText.Text = profile.Role.ToString().ToUpperInvariant();
        SessionText.Text = sessionStatus ?? "Not currently signed in";
        GrevIdText.Text = profile.GrevId;
        CreatedText.Text = profile.CreatedAtUtc.ToLocalTime().ToString("d MMM yyyy");
        RoleDescriptionText.Text = AccountAuthorizationService.DescribeRole(profile.Role);
        PermissionsText.Text = AccountAuthorizationService.SummarizePermissions(profile.Role);
        EditProfileButton.IsEnabled = canEdit;
        ApplyRolePresentation(profile.Role);
        ShowStatsLoading("Reading Grevstation activity…");
    }

    public void SetPresentation(ProfilePresentationSettings settings) => ApplyPresentation(settings);

    private void ApplyPresentation(ProfilePresentationSettings settings)
    {
        _presentation = settings;
        ProfileAvatarShapeStyle.Apply(ProfileAvatarBorder, settings.AvatarShape, ProfileAvatarBorder.Width);
        ApplyCardFrame();
        var normalizedBanner = ProfileBannerCatalog.Normalize(settings.BannerKey);
        ProfileBannerGrid.Background = ProfileBannerCatalog.CreateBrush(normalizedBanner);
        ProfileBannerImage.Source = null;
        ProfileBannerImage.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(_currentGrevId) &&
            string.Equals(normalizedBanner, ProfileBannerCatalog.CustomKey, StringComparison.OrdinalIgnoreCase))
        {
            var source = ProfileBannerCatalog.TryLoadCustomImage(_currentGrevId, settings);
            if (source is not null)
            {
                ProfileBannerImage.Source = source;
                ProfileBannerImage.Visibility = Visibility.Visible;
            }
        }

        BannerLabelText.Text = settings.TileScene != ProfileTileScene.None
            ? $"{ProfileTileScenes.Choices.First(choice => choice.Scene == settings.TileScene).Name.ToUpperInvariant()} PROFILE BANNER"
            : string.Equals(normalizedBanner, ProfileBannerCatalog.CustomKey, StringComparison.OrdinalIgnoreCase)
            ? "CUSTOM PROFILE BANNER"
            : $"{ProfileBannerCatalog.Presets.First(preset => preset.Key == normalizedBanner).Name.ToUpperInvariant()} PROFILE BANNER";
        RefreshProfileTile();
    }

    /// <summary>Draws the player's profile tile in the header and its art as the page backdrop.</summary>
    private void RefreshProfileTile()
    {
        ProfileTileHost.Child = null;
        ProfileBackdropHost.Children.Clear();
        ProfileBannerArtHost.Children.Clear();
        var profile = _tileProfile;
        if (profile is null) return;

        var paths = new Grevstation.Storage.AppPaths();
        string? avatar = null;
        try { avatar = ProfileMediaDataUrl.TryRead(paths, profile.GrevId, profile.AvatarImageFile); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        var custom = string.Equals(ProfileBannerCatalog.Normalize(_presentation.BannerKey), ProfileBannerCatalog.CustomKey, StringComparison.OrdinalIgnoreCase);
        var card = new Grevstation.Online.GrevDadPublicCard(
            Theme: ProfileBannerCatalog.Normalize(_presentation.BannerKey),
            Frame: _presentation.CardFrame.ToString().ToLowerInvariant(),
            AvatarShape: _presentation.AvatarShape.ToString().ToLowerInvariant(),
            ShowUsername: _presentation.ShowUsername,
            ShowLevel: _presentation.ShowLevel,
            ShowXp: _presentation.ShowXp,
            ShowStatus: _presentation.ShowStatus,
            AvatarMedia: avatar,
            StatusMessage: profile.StatusMessage ?? "",
            Headline: profile.StatusMessage ?? "",
            Animation: ProfileTileAnimator.ToWire(_presentation.TileAnimation),
            Scene: ProfileTileScenes.ToWire(_presentation.TileScene))
        {
            LocalCoverFile = custom && !string.IsNullOrWhiteSpace(_presentation.BannerImageFile)
                ? System.IO.Path.Combine(paths.GetProfileRoot(profile.GrevId), System.IO.Path.GetFileName(_presentation.BannerImageFile))
                : null
        };
        var friend = new Grevstation.Online.GrevDadFriend(
            profile.GrevId, profile.Username, profile.DisplayName, false, DateTimeOffset.UtcNow,
            new Grevstation.Online.GrevDadPresence("online", "", "none", "", null, null),
            card,
            TotalXp: _tileProgression?.TotalXp ?? 0,
            Level: _tileProgression?.Level ?? 1);
        var tile = ProfileTileView.Create(friend, this, null, isSelf: true);
        tile.Margin = new Thickness(0);
        tile.Focusable = false;
        tile.IsHitTestVisible = false;
        ProfileTileHost.Child = tile;
        // The top of the profile is the tile enlarged: the same art, scene and animation.
        ProfileBannerArtHost.Children.Add(ProfileTileView.CreateArt(card, this, animate: true));
        // The backdrop is chosen separately: the banner art (no scene) or its own scene.
        var backdrop = card with { Scene = ProfileTileScenes.ToWire(_presentation.BackdropScene), Animation = "none" };
        ProfileBackdropHost.Children.Add(ProfileTileView.CreateArt(backdrop, this, animate: true));
    }

    private void ApplyRolePresentation(AccountRole role)
    {
        var roleBrush = (SolidColorBrush)FindResource(role switch
        {
            AccountRole.Admin => "AdminRoleBrush",
            AccountRole.Standard => "StandardRoleBrush",
            _ => "GuestRoleBrush"
        });

        ProfileHeaderCard.BorderBrush = roleBrush;
        ProfileAvatarBorder.BorderBrush = roleBrush;
        RoleText.Foreground = roleBrush;
        _roleHeaderEffect = role switch
        {
            AccountRole.Admin => new DropShadowEffect
            {
                Color = roleBrush.Color,
                BlurRadius = 18,
                ShadowDepth = 0,
                Opacity = 0.5
            },
            AccountRole.Standard => new DropShadowEffect
            {
                Color = roleBrush.Color,
                BlurRadius = 8,
                ShadowDepth = 0,
                Opacity = 0.18
            },
            _ => null
        };
        ApplyCardFrame();
    }

    private void ApplyCardFrame()
    {
        ProfileHeaderCard.BorderThickness = _presentation.CardFrame switch
        {
            ProfileCardFrame.Clean => new Thickness(0),
            ProfileCardFrame.Double => new Thickness(5),
            _ => new Thickness(2)
        };
        ProfileHeaderCard.Effect = _presentation.CardFrame == ProfileCardFrame.Role
            ? _roleHeaderEffect
            : PublicProfileCardStyle.FrameEffect(_presentation.CardFrame.ToString().ToLowerInvariant());
    }

    public void SetStats(ProfileStatsSnapshot stats)
    {
        var levelChanged = _tileProgression?.Level != stats.Progression.Level || _tileProgression?.TotalXp != stats.Progression.TotalXp;
        _tileProgression = stats.Progression;
        if (levelChanged) RefreshProfileTile();
        _levelBandBrush = GetLevelBandBrush(stats.Progression.Level);
        LevelText.Text = $"LEVEL {stats.Progression.Level}";
        LevelNumberText.Text = stats.Progression.Level.ToString();
        LevelText.Foreground = _levelBandBrush;
        LevelNumberText.Foreground = _levelBandBrush;
        LevelProgressBar.Foreground = _levelBandBrush;
        LevelBadgeBorder.BorderBrush = _levelBandBrush;
        BannerTierStrip.Fill = _levelBandBrush;
        LevelProgressBar.Value = stats.Progression.ProgressPercent;
        XpText.Text = $"{stats.Progression.XpIntoLevel:N0} / {stats.Progression.XpRequiredForNextLevel:N0} XP to next level  •  {stats.Progression.TotalXp:N0} total XP";
        TotalTimeText.Text = FormatDuration(stats.TotalTrackedSeconds);
        SessionsText.Text = stats.CompletedSessions.ToString("N0");
        AppsPlayedText.Text = stats.UniqueApps.ToString("N0");
        ActiveSessionsText.Text = stats.ActiveSessions.ToString("N0");

        LastActivityText.Text = stats.LastActivityAtUtc.HasValue
            ? FormatRelativeTime(stats.LastActivityAtUtc.Value)
            : "No tracked activity yet";
        ActivityStatusText.Text = stats.ActiveSessions > 0
            ? $"{stats.ActiveSessions} managed app{(stats.ActiveSessions == 1 ? string.Empty : "s")} currently contributing live tracked time."
            : "Completed Grevstation sessions are included in the profile totals.";

        SourcesPanel.Children.Clear();
        foreach (var source in stats.Sources)
        {
            SourcesPanel.Children.Add(CreateSourceCard(source));
        }
    }

    private UIElement CreateSourceCard(ProfileStatSourceSnapshot source)
    {
        var card = new Border
        {
            Padding = new Thickness(12),
            Margin = new Thickness(0, 4, 0, 0),
            Background = (Brush)FindResource("WindowBackgroundBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = $"{source.DisplayName}  •  {(source.IsConnected ? "CONNECTED" : "UNAVAILABLE")}",
            FontWeight = FontWeights.SemiBold,
            Foreground = source.IsConnected
                ? (Brush)FindResource("AccentBrush")
                : (Brush)FindResource("MutedBrush")
        });
        stack.Children.Add(new TextBlock
        {
            Text = source.IsConnected
                ? $"{FormatDuration(source.TotalSeconds)}  •  {source.CompletedSessions:N0} sessions  •  {source.UniqueApps:N0} apps"
                : source.Status,
            Margin = new Thickness(0, 5, 0, 0),
            FontSize = 12,
            Foreground = (Brush)FindResource("MutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        if (source.IsConnected)
        {
            stack.Children.Add(new TextBlock
            {
                Text = source.Status,
                Margin = new Thickness(0, 4, 0, 0),
                FontSize = 11,
                Foreground = (Brush)FindResource("MutedBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        card.Child = stack;
        return card;
    }

    public void ShowStatsError(string message) => ShowStatsLoading($"Profile activity unavailable: {message}");

    private void ShowStatsLoading(string message)
    {
        LevelText.Text = "LEVEL —";
        LevelNumberText.Text = "—";
        _levelBandBrush = new SolidColorBrush(Color.FromRgb(125, 137, 156));
        LevelText.Foreground = _levelBandBrush;
        LevelNumberText.Foreground = _levelBandBrush;
        LevelProgressBar.Foreground = _levelBandBrush;
        LevelBadgeBorder.BorderBrush = _levelBandBrush;
        BannerTierStrip.Fill = _levelBandBrush;
        LevelProgressBar.Value = 0;
        XpText.Text = message;
        TotalTimeText.Text = "—";
        SessionsText.Text = "—";
        AppsPlayedText.Text = "—";
        ActiveSessionsText.Text = "—";
        LastActivityText.Text = message;
        ActivityStatusText.Text = string.Empty;
        SourcesPanel.Children.Clear();
    }

    private static SolidColorBrush GetLevelBandBrush(int level)
    {
        var band = Math.Max(0, (level - 1) / 10);
        var hue = (195d + band * 47d) % 360d;
        var color = ColorFromHsv(hue, 0.68d, 0.95d);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color ColorFromHsv(double hue, double saturation, double value)
    {
        var chroma = value * saturation;
        var hPrime = hue / 60d;
        var x = chroma * (1d - Math.Abs(hPrime % 2d - 1d));
        var (r1, g1, b1) = hPrime switch
        {
            >= 0d and < 1d => (chroma, x, 0d),
            >= 1d and < 2d => (x, chroma, 0d),
            >= 2d and < 3d => (0d, chroma, x),
            >= 3d and < 4d => (0d, x, chroma),
            >= 4d and < 5d => (x, 0d, chroma),
            _ => (chroma, 0d, x)
        };
        var match = value - chroma;
        return Color.FromRgb(
            (byte)Math.Round((r1 + match) * 255d),
            (byte)Math.Round((g1 + match) * 255d),
            (byte)Math.Round((b1 + match) * 255d));
    }

    private static string FormatDuration(long seconds)
    {
        seconds = Math.Max(0, seconds);
        var duration = TimeSpan.FromSeconds(seconds);
        if (duration.TotalHours >= 100) return $"{duration.TotalHours:0} h";
        if (duration.TotalHours >= 1) return $"{duration.TotalHours:0.0} h";
        if (duration.TotalMinutes >= 1) return $"{duration.TotalMinutes:0} min";
        return $"{duration.TotalSeconds:0} sec";
    }

    private static string FormatRelativeTime(DateTimeOffset timestampUtc)
    {
        var local = timestampUtc.ToLocalTime();
        var age = DateTimeOffset.Now - local;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        if (age.TotalMinutes < 1) return "Just now";
        if (age.TotalHours < 1) return $"{Math.Max(1, (int)age.TotalMinutes)} min ago";
        if (age.TotalDays < 1) return $"{Math.Max(1, (int)age.TotalHours)} h ago";
        if (age.TotalDays < 7) return $"{Math.Max(1, (int)age.TotalDays)} d ago";
        return local.ToString("d MMM yyyy");
    }

    private void EditProfile_Click(object sender, RoutedEventArgs e) => EditProfileRequested?.Invoke(this, EventArgs.Empty);
}
