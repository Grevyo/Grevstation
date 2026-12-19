using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Grevstation.Online;
using Grevstation.Profiles;

namespace Grevstation.Views;

/// <summary>
/// Read-only full profile for a Grev.dad friend. It deliberately renders only the public card,
/// account progression, account-wide Grevstation totals and friend-visible activity returned by
/// the Grev.dad contract. Private per-app history, milestones and source details remain local.
/// </summary>
public partial class FriendProfileView : UserControl
{
    private bool _isSelfPreview;
    public event EventHandler? BackRequested;
    public event EventHandler? MessageRequested;
    public event EventHandler? BestFriendToggleRequested;
    public event Action<string>? FriendProfileRequested;
    public event Action<string>? LinkRequested;

    public FriendProfileView()
    {
        InitializeComponent();
        TileBoard.FriendRequested += userId => FriendProfileRequested?.Invoke(userId);
        TileBoard.LinkRequested += url => LinkRequested?.Invoke(url);
    }

    /// <summary>Their tiles and live widgets, as grev.dad resolved them for you.</summary>
    public void SetProfileSpace(ProfileSpace? space, string? status = null)
    {
        TileBoard.SetSpace(space);
        TilesStatusText.Text = status ?? string.Empty;
        TilesStatusText.Visibility = string.IsNullOrWhiteSpace(status) ? Visibility.Collapsed : Visibility.Visible;
        TilesHeadingText.Visibility = space is null && string.IsNullOrWhiteSpace(status) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetBestFriend(bool isBestFriend, bool canChange)
    {
        BestFriendButton.Visibility = canChange ? Visibility.Visible : Visibility.Collapsed;
        BestFriendButton.Content = isBestFriend ? "★ Best friend" : "☆ Add to best friends";
    }

    public void ShowStatus(string message)
    {
        ProfileStatusText.Text = message;
        ProfileStatusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BestFriend_Click(object sender, RoutedEventArgs e) => BestFriendToggleRequested?.Invoke(this, EventArgs.Empty);

    public void SetFriend(GrevDadFriend friend, bool isSelf = false)
    {
        _isSelfPreview = isSelf;
        ShowStatus(string.Empty);
        SetProfileSpace(null);
        SetBestFriend(false, canChange: false);
        MessageButton.Visibility = isSelf ? Visibility.Collapsed : Visibility.Visible;
        PreviewText.Text = isSelf
            ? "YOUR PROFILE TILE PREVIEW • LIVE ACCOUNT TOTALS ARE SUPPLIED BY GREV.DAD"
            : "YOUR PROFILE TILE PREVIEW";
        PreviewText.Visibility = isSelf ? Visibility.Visible : Visibility.Collapsed;
        var card = friend.PublicCard ?? new GrevDadPublicCard();

        ProfileAvatarShapeStyle.Apply(AvatarBorder, card.AvatarShape, AvatarBorder.Width);
        AvatarText.Text = string.IsNullOrWhiteSpace(friend.DisplayName) ? "?" : friend.DisplayName[..1].ToUpperInvariant();
        AvatarImage.Source = ProfileAvatarShapeStyle.TryLoadDataUrl(card.AvatarMedia);
        AvatarImage.Visibility = AvatarImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
        AvatarText.Visibility = AvatarImage.Source is null ? Visibility.Visible : Visibility.Collapsed;

        DisplayNameText.Text = friend.DisplayName;
        BioText.Text = string.IsNullOrWhiteSpace(card.Headline) ? card.Bio : $"{card.Headline}\n{card.Bio}".Trim();
        BioText.Visibility = string.IsNullOrWhiteSpace(BioText.Text) ? Visibility.Collapsed : Visibility.Visible;
        VerifiedText.Visibility = friend.IsVerified ? Visibility.Visible : Visibility.Collapsed;
        UsernameText.Text = card.ShowUsername ? $"@{friend.Username}" : string.Empty;
        UsernameText.Visibility = card.ShowUsername ? Visibility.Visible : Visibility.Collapsed;

        if (card.ShowStatus)
        {
            StatusText.Text = string.IsNullOrWhiteSpace(friend.Presence.ActivityText)
                ? (string.IsNullOrWhiteSpace(card.StatusMessage) ? friend.Presence.Availability : card.StatusMessage)
                : $"{friend.Presence.Availability} • {friend.Presence.ActivityText}";
            StatusText.Foreground = friend.Presence.Availability == "offline"
                ? (Brush)FindResource("MutedBrush")
                : (Brush)FindResource("AccentBrush");
            StatusText.Visibility = Visibility.Visible;
        }
        else
        {
            StatusText.Text = string.Empty;
            StatusText.Visibility = Visibility.Collapsed;
        }

        LevelXpCard.Visibility = card.ShowLevel || card.ShowXp ? Visibility.Visible : Visibility.Collapsed;
        LevelText.Text = card.ShowLevel
            ? (card.ShowXp ? $"Level {friend.Level}  •  {friend.TotalXp:N0} XP" : $"Level {friend.Level}")
            : $"{friend.TotalXp:N0} XP";

        // Only real friend payloads contain account-wide totals. The local self-preview is about
        // appearance/privacy and must not pretend an absent server projection means zero activity.
        PlayTimeCard.Visibility = !isSelf && card.ShowPlaytime ? Visibility.Visible : Visibility.Collapsed;
        PlayTimeText.Text = FormatDuration(card.TotalTrackedSeconds);
        SessionsCard.Visibility = !isSelf && card.ShowSessions ? Visibility.Visible : Visibility.Collapsed;
        SessionsText.Text = card.CompletedSessions.ToString("N0");

        RelationshipLabel.Text = isSelf ? "VIEW MODE" : "FRIENDS SINCE";
        FriendsSinceText.Text = isSelf
            ? "Public preview"
            : friend.FriendsSinceUtc.ToLocalTime().ToString("d MMM yyyy");

        HeaderCard.Background = PublicProfileCardStyle.Background(card);
        HeaderArtHost.Children.Clear();
        FriendBackdropHost.Children.Clear();
        HeaderArtHost.Children.Add(ProfileTileView.CreateArt(card, this, animate: true));
        var backdrop = card with { Scene = card.BackdropScene, Animation = "none" };
        FriendBackdropHost.Children.Add(ProfileTileView.CreateArt(backdrop, this, animate: true));
        HeaderCard.Effect = PublicProfileCardStyle.FrameEffect(card.Frame);
        HeaderCard.BorderThickness = card.Frame switch
        {
            "clean" => new Thickness(0),
            "double" => new Thickness(5),
            _ => new Thickness(2)
        };

        ActivityHeadingText.Visibility = isSelf ? Visibility.Collapsed : Visibility.Visible;
        ActivityPanel.Visibility = isSelf ? Visibility.Collapsed : Visibility.Visible;
        NoActivityText.Visibility = isSelf ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetActivity(IReadOnlyList<GrevDadActivityEvent> events)
    {
        ActivityPanel.Children.Clear();
        if (_isSelfPreview)
        {
            ActivityHeadingText.Visibility = Visibility.Collapsed;
            ActivityPanel.Visibility = Visibility.Collapsed;
            NoActivityText.Visibility = Visibility.Collapsed;
            return;
        }

        ActivityHeadingText.Visibility = Visibility.Visible;
        ActivityPanel.Visibility = Visibility.Visible;
        NoActivityText.Visibility = events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var activity in events)
        {
            ActivityPanel.Children.Add(CreateActivityRow(activity));
        }
    }

    private static string FormatDuration(long seconds)
    {
        seconds = Math.Max(0, seconds);
        var span = TimeSpan.FromSeconds(seconds);
        if (span.TotalHours >= 100) return $"{Math.Floor(span.TotalHours):N0} hours";
        if (span.TotalHours >= 1) return $"{Math.Floor(span.TotalHours):N0}h {span.Minutes}m";
        return $"{Math.Max(0, span.Minutes):N0} minutes";
    }

    private Border CreateActivityRow(GrevDadActivityEvent activity)
    {
        var verb = string.Equals(activity.Type, "app.started", StringComparison.OrdinalIgnoreCase)
            ? "Started"
            : string.Equals(activity.Type, "app.stopped", StringComparison.OrdinalIgnoreCase)
                ? "Stopped"
                : activity.Type;
        return new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 4, 0, 0),
            Background = (Brush)FindResource("WindowBackgroundBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = $"{verb} {activity.AppName}",
                        FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    },
                    new TextBlock
                    {
                        Text = activity.OccurredAtUtc.ToLocalTime().ToString("d MMM yyyy, h:mm tt"),
                        Margin = new Thickness(0, 4, 0, 0),
                        FontSize = 11,
                        Foreground = (Brush)FindResource("MutedBrush")
                    }
                }
            }
        };
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void Message_Click(object sender, RoutedEventArgs e) => MessageRequested?.Invoke(this, EventArgs.Empty);
}
