using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Grevstation.Dashboard;
using Grevstation.Notifications;
using Grevstation.Profiles;
using Grevstation.Sessions;
using Grevstation.Transfers;
using Grevstation.Presentation;
using Grevstation.Online;
using System.Windows.Media;

namespace Grevstation.Views;

public partial class DashboardView : UserControl
{
    public event EventHandler? LogoutRequested;
    public event EventHandler? ManageUsersRequested;
    public event EventHandler? InstalledAppsRequested;
    public event EventHandler? YourGamesRequested;
    public event EventHandler? AllGamesRequested;
    public event EventHandler? RunningAppsRequested;
    public event EventHandler? AppKillerRequested;
    public event EventHandler? SettingsRequested;
    public event Action<SettingsPage>? SettingsPageRequested;
    public event EventHandler? AdminConsoleRequested;
    public event EventHandler? FilesRequested;
    public event EventHandler? GrevDadRequested;
    public event EventHandler? WebBrowserRequested;
    public event EventHandler? StoreRequested;
    public event EventHandler? ActivityCenterRequested;
    public event Action<string>? ActivityAppRequested;
    public event Action<string>? TileSettingsRequested;
    public event EventHandler? FriendsRequested;
    public event EventHandler? MyProfileRequested;
    public event EventHandler? UsersControllersRequested;
    public event EventHandler? AddGameRequested;
    public event Action<string?>? BackgroundPreviewRequested;
    private IReadOnlyDictionary<string, ResolvedDashboardTile> _tilePresentations = new Dictionary<string, ResolvedDashboardTile>();
    private Button? _pendingTileButton;
    private string? _pendingTileId;
    private bool _pendingTileLongPress;
    private readonly Dictionary<Button, string?> _backgroundByButton = new();
    private DashboardDataSnapshot? _lastSnapshot;

    public DashboardView()
    {
        InitializeComponent();
        InitializeLayout();
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(Dashboard_GotKeyboardFocus), true);
        SetDashboardData(DashboardDataSnapshot.Empty);
        SetSystemActivity(NotificationSnapshot.Empty, TransferSnapshot.Empty);
    }

    private void Dashboard_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is not Button button) return;
        BackgroundPreviewRequested?.Invoke(_backgroundByButton.TryGetValue(button, out var background) ? background : null);
        OnLayoutFocus(button);
        // The scrolling row may be the tile's own carousel or, in a merged layout, the outer row
        // that holds every section; whichever scrolls horizontally keeps the focused tile in view.
        var carousel = FindAncestor<ScrollViewer>(button);
        while (carousel is not null && carousel.HorizontalScrollBarVisibility != ScrollBarVisibility.Hidden)
            carousel = FindAncestor<ScrollViewer>(carousel);
        if (carousel is null) return;
        button.BringIntoView(new Rect(-18,0,button.ActualWidth+36,button.ActualHeight));
        UpdateCarouselFade(carousel);
    }

    private void DashboardTile_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Button button)
            BackgroundPreviewRequested?.Invoke(_backgroundByButton.TryGetValue(button, out var background) ? background : null);
    }

    private static T? FindAncestor<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            child = VisualTreeHelper.GetParent(child);
            if (child is T match) return match;
        }
        return null;
    }

    // The wheel scrolls Home up and down wherever the pointer is; Shift + wheel slides the row under
    // the pointer sideways (as does a tilting wheel, which Windows reports as Shift + wheel).
    private static bool SidewaysWheel => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    private void Carousel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer carousel || carousel.ScrollableWidth <= 0 || !SidewaysWheel) return;
        carousel.ScrollToHorizontalOffset(carousel.HorizontalOffset-e.Delta);
        e.Handled=true;
    }

    // The outer Dashboard ScrollViewer nests horizontal app carousels (each their own ScrollViewer).
    // WPF's built-in ScrollViewer mouse-wheel handling does not reliably bubble a wheel event up
    // through a nested ScrollViewer to its ancestor, so vertical scrolling over anything outside a
    // carousel silently did nothing. Handle it explicitly here, the same way carousels already
    // handle their own horizontal scroll - but step aside when the pointer is actually over a
    // carousel so Carousel_PreviewMouseWheel still gets to scroll that carousel horizontally.
    private void Dashboard_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer outer) return;
        if (SidewaysWheel && e.OriginalSource is DependencyObject source &&
            FindAncestor<ScrollViewer>(source) is { ScrollableWidth: > 0 } nearest && nearest != outer)
        {
            return;
        }

        if (outer.ScrollableHeight <= 0) return;
        outer.ScrollToVerticalOffset(outer.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private void Carousel_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer carousel) UpdateCarouselFade(carousel);
    }

    private static void UpdateCarouselFade(ScrollViewer carousel)
    {
        var canGoLeft=carousel.HorizontalOffset>1;
        var canGoRight=carousel.HorizontalOffset<carousel.ScrollableWidth-1;
        carousel.OpacityMask=new LinearGradientBrush(new GradientStopCollection
        {
            new(canGoLeft?Colors.Transparent:Colors.Black,0),
            new(Colors.Black,canGoLeft?0.035:0),
            new(Colors.Black,canGoRight?0.965:1),
            new(canGoRight?Colors.Transparent:Colors.Black,1)
        },new Point(0,0),new Point(1,0));
    }

    public void SetSession(SessionContext session)
    {
        var primary = session.PrimaryUser;
        WelcomeText.Text = primary is null ? "Welcome" : $"Welcome, {primary.DisplayName}";
        AdminConsoleButton.Visibility = primary?.Role == AccountRole.Admin
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!session.HasSignedInUsers)
        {
            SessionUsersText.Text = "No active session";
            return;
        }

        var signedIn = string.Join(", ", session.SignedInUsers.Select(user =>
            user.IsPrimary ? $"★ {user.DisplayName}" : user.DisplayName));
        SessionUsersText.Text = session.SignedInUsers.Count == 1
            ? $"Signed in: {signedIn}"
            : $"{session.SignedInUsers.Count} players signed in: {signedIn}";
    }

    public void SetRunningCount(int runningCount)
    {
        RunningCountText.Text = $"{runningCount} active";
        RenderDashboardTiles();
    }

    public void SetDashboardData(DashboardDataSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _lastSnapshot = snapshot;

        ActivitySummaryText.Text = snapshot.AppsPlayed == 0
            ? "No completed app sessions recorded for this account yet."
            : $"{FormatDuration(snapshot.TotalPlaytimeSeconds)} total  •  {snapshot.TotalSessions} session{(snapshot.TotalSessions == 1 ? string.Empty : "s")}  •  {snapshot.AppsPlayed} app{(snapshot.AppsPlayed == 1 ? string.Empty : "s")} played";

        _backgroundByButton.Clear();
        if (snapshot.ContinueApp is { } continueApp)
        {
            ContinueButton.Visibility = Visibility.Visible;
            ContinueButton.Tag = continueApp.AppId;
            ContinueButton.Padding = new Thickness(0, 0, 0, 0);
            ContinueButton.Content = CreateActivityTile(ContinueButton, continueApp);
            ApplyTileMetrics(ContinueButton);
            ShellTileMotion.Attach(ContinueButton);
            _backgroundByButton[ContinueButton] = GetDashboardBackground(continueApp);
        }
        else
        {
            ContinueButton.Visibility = Visibility.Collapsed;
            ContinueButton.Tag = null;
            ContinueButton.Content = null;
        }

        var focusedRecentIndex = ShellTileMotion.FocusedIndex(RecentAppsPanel);
        foreach (var old in RecentAppsPanel.Children.OfType<Button>()) _tileTitles.Remove(old);
        RecentAppsPanel.Children.Clear();
        var recentItems = snapshot.RecentlyUsed
            .Where(item => snapshot.ContinueApp is null ||
                           !string.Equals(item.AppId, snapshot.ContinueApp.AppId, StringComparison.OrdinalIgnoreCase))
            .Take(3)
            .ToArray();

        foreach (var item in recentItems)
        {
            var button = CreateRecentAppButton(item);
            ShellTileMotion.Attach(button);
            _backgroundByButton[button] = GetDashboardBackground(item);
            RecentAppsPanel.Children.Add(button);
        }

        ShellTileMotion.PlayRevealIfChanged(RecentAppsPanel, string.Join("|", recentItems.Select(item => item.AppId)));
        ShellTileMotion.RestoreFocus(RecentAppsPanel, focusedRecentIndex);

        _recentAvailable = snapshot.AppsPlayed > 0;
        RefreshSections();
    }

    private static string? GetDashboardBackground(DashboardAppActivity item) =>
        item.Presentation?.HeroMediaPath ?? item.Presentation?.TileMediaPath;

    public void SetSystemActivity(NotificationSnapshot notifications, TransferSnapshot transfers)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(transfers);

        var parts = new List<string>();
        if (notifications.UnreadCount > 0)
        {
            parts.Add($"{notifications.UnreadCount} unread");
        }
        if (transfers.ActiveCount > 0)
        {
            parts.Add($"{transfers.ActiveCount} downloading");
        }
        if (transfers.QueuedCount > 0)
        {
            parts.Add($"{transfers.QueuedCount} queued");
        }
        if (transfers.FailedCount > 0)
        {
            parts.Add($"{transfers.FailedCount} failed");
        }

        ActivityCenterDetailText.Text = parts.Count == 0
            ? "Notifications and downloads"
            : string.Join("  •  ", parts);
        RenderDashboardTiles();
    }

    public void SetTilePresentations(IReadOnlyDictionary<string, ResolvedDashboardTile> presentations)
    {
        // Home refreshes these on every visit. Rebuilding identical tiles re-decoded their art and
        // replaced every tile's content mid-transition, so only a real change re-renders.
        if (_tilesRendered && SamePresentations(_tilePresentations, presentations)) return;
        _tilePresentations = presentations;
        RenderDashboardTiles();
        _tilesRendered = true;
    }

    private bool _tilesRendered;

    private static bool SamePresentations(
        IReadOnlyDictionary<string, ResolvedDashboardTile> current,
        IReadOnlyDictionary<string, ResolvedDashboardTile> next) =>
        current.Count == next.Count &&
        next.All(pair => current.TryGetValue(pair.Key, out var existing) && existing == pair.Value);

    public event Action<GrevDadFriend>? FriendProfileRequested;
    public void SetFriends(bool available, IReadOnlyList<GrevDadFriend> friends, bool offline)
    {
        _friendsAvailable = available;
        var focusedFriendIndex = ShellTileMotion.FocusedIndex(FriendsPanel);
        foreach (var old in FriendsPanel.Children.OfType<Button>()) _tileTitles.Remove(old);
        FriendsPanel.Children.Clear();
        RefreshSections();
        if (!available) return;
        var online = friends.Count(friend => !string.Equals(friend.Presence.Availability, "offline", StringComparison.OrdinalIgnoreCase));
        FriendsSummaryText.Text = offline ? $"Offline • {friends.Count} cached" : $"{online} online • {friends.Count} total";
        var allFriendsButton = new Button
        {
            Style = (Style)FindResource("DashboardTileStyle"),
            Padding = new Thickness(0),
            ToolTip = $"Open friends, requests and friend code • {friends.Count} total"
        };
        allFriendsButton.Content = CreateTileContent(allFriendsButton, "All Friends", "builtin://dashboard/friends", null, "#335EA8");
        ApplyTileMetrics(allFriendsButton);
        allFriendsButton.Click += Friends_Click;
        ShellTileMotion.Attach(allFriendsButton);
        FriendsPanel.Children.Add(allFriendsButton);

        foreach (var friend in friends
                     .OrderByDescending(item => !string.Equals(item.Presence.Availability, "offline", StringComparison.OrdinalIgnoreCase))
                     .ThenByDescending(item => item.Presence.UpdatedAtUtc ?? DateTimeOffset.MinValue)
                     .ThenBy(item => item.DisplayName))
        {
            // CreateFriendCard already attaches ShellTileMotion.
            var friendButton = FriendsView.CreateFriendCard(friend, this, selected => FriendProfileRequested?.Invoke(selected));
            _tileTitles[friendButton] = friend.DisplayName;
            FriendsPanel.Children.Add(friendButton);
            ApplyTileMetrics(friendButton, keepSize: true);
        }

        // Friends refresh in the background; only a changed friend list replays the reveal.
        ShellTileMotion.PlayRevealIfChanged(FriendsPanel, string.Join("|", friends.Select(friend => friend.UserId).Order()));
        ShellTileMotion.RestoreFocus(FriendsPanel, focusedFriendIndex);
    }

    public bool BeginControllerTilePress()
    {
        if (Keyboard.FocusedElement is not Button { Tag: string tileId } button ||
            !DashboardTileCatalog.All.Any(item => item.Id == tileId)) return false;
        _pendingTileButton = button;
        _pendingTileId = tileId;
        _pendingTileLongPress = false;
        return true;
    }

    public void HandleControllerTileLongPress()
    {
        if (_pendingTileButton is null || _pendingTileId is null) return;
        _pendingTileLongPress = true;
        TileSettingsRequested?.Invoke(_pendingTileId);
    }

    public void CompleteControllerTilePress()
    {
        var button = _pendingTileButton;
        var longPress = _pendingTileLongPress;
        _pendingTileButton = null; _pendingTileId = null; _pendingTileLongPress = false;
        if (!longPress) button?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public void CancelControllerTilePress()
    {
        _pendingTileButton = null; _pendingTileId = null; _pendingTileLongPress = false;
    }

    public bool SuppressPendingTileClick(object sender) => sender == _pendingTileButton;

    private void RenderDashboardTiles()
    {
        RenderDashboardTile(MyProfileButton, "my-profile", DashboardTileCatalog.Get("my-profile").Detail);
        RenderDashboardTile(UsersControllersButton, "users-controllers", DashboardTileCatalog.Get("users-controllers").Detail);
        RenderDashboardTile(YourGamesButton, "your-games", GamesSummaryText.Text);
        RenderDashboardTile(AllGamesButton, "all-games", DashboardTileCatalog.Get("all-games").Detail);
        RenderDashboardTile(AddGameButton, "add-game", DashboardTileCatalog.Get("add-game").Detail);
        RenderDashboardTile(InstalledAppsButton, "installed-apps", DashboardTileCatalog.Get("installed-apps").Detail);
        RenderDashboardTile(StoreButton, "grev-store", DashboardTileCatalog.Get("grev-store").Detail);
        RenderDashboardTile(FilesButton, "files", DashboardTileCatalog.Get("files").Detail);
        RenderDashboardTile(GrevDadButton, "grev-dad", DashboardTileCatalog.Get("grev-dad").Detail);
        RenderDashboardTile(WebBrowserButton, "web-browser", DashboardTileCatalog.Get("web-browser").Detail);
        RenderDashboardTile(RunningAppsButton, "running-apps", RunningCountText.Text);
        RenderDashboardTile(ActivityCenterButton, "activity-center", ActivityCenterDetailText.Text);
        RenderDashboardTile(AppKillerButton, "app-killer", DashboardTileCatalog.Get("app-killer").Detail);
        RenderDashboardTile(SettingsButton, "settings", DashboardTileCatalog.Get("settings").Detail);
        RenderDashboardTile(SettingsAccountButton, "settings-account", DashboardTileCatalog.Get("settings-account").Detail);
        RenderDashboardTile(SettingsControllerButton, "settings-controller", DashboardTileCatalog.Get("settings-controller").Detail);
        RenderDashboardTile(SettingsAudioButton, "settings-audio", DashboardTileCatalog.Get("settings-audio").Detail);
        RenderDashboardTile(SettingsDisplayButton, "settings-display", DashboardTileCatalog.Get("settings-display").Detail);
        RenderDashboardTile(SettingsConnectionsButton, "settings-connections", DashboardTileCatalog.Get("settings-connections").Detail);
        RenderDashboardTile(SettingsSystemButton, "settings-system", DashboardTileCatalog.Get("settings-system").Detail);
        RenderDashboardTile(SettingsGameScanButton, "settings-game-scan", DashboardTileCatalog.Get("settings-game-scan").Detail);
        RenderDashboardTile(SettingsThemeButton, "settings-theme", DashboardTileCatalog.Get("settings-theme").Detail);
        RenderDashboardTile(SettingsPowerButton, "settings-power", DashboardTileCatalog.Get("settings-power").Detail);
        RenderDashboardTile(SettingsUpdatesButton, "settings-updates", DashboardTileCatalog.Get("settings-updates").Detail);
        RenderDashboardTile(SettingsSystemFilesButton, "settings-system-files", DashboardTileCatalog.Get("settings-system-files").Detail);
        RenderDashboardTile(AdminConsoleButton, "admin-console", DashboardTileCatalog.Get("admin-console").Detail);
    }

    /// <summary>
    /// Replays the carousel reveal when Home becomes the active route. Tiles themselves are not
    /// rebuilt, so this is presentation only: with the reveal setting off it simply leaves every
    /// tile fully visible.
    /// </summary>
    public void PlayEntranceAnimation()
    {
        ShellTileMotion.PlayReveal(new Panel[] { AccountCarouselPanel, GamesCarouselPanel, AppsCarouselPanel, ContentCarouselPanel, SystemCarouselPanel, SettingsCarouselPanel, PcCarouselPanel }
            .SelectMany(panel => panel.Children.OfType<FrameworkElement>())
            .Where(tile => tile.Visibility == Visibility.Visible));
    }

    private void RenderDashboardTile(Button button, string id, string detail)
    {
        ShellTileMotion.Attach(button);
        var definition = DashboardTileCatalog.Get(id);
        var tile = _tilePresentations.TryGetValue(id, out var resolved) ? resolved : new ResolvedDashboardTile(id, definition.Name, detail, definition.Color, null, definition.IconAsset, false);
        button.Padding = new Thickness(0);
        button.Content = CreateTileContent(button, tile.DisplayName, tile.IconAsset, tile.TileMediaPath, tile.TileColor);
        ApplyTileMetrics(button);
        button.ToolTip = $"{tile.DisplayName} • {detail} • Hold A or right-click for appearance settings";
    }

    private void DashboardTile_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is Button { Tag: string tileId }) { e.Handled = true; TileSettingsRequested?.Invoke(tileId); }
    }

    public void ShowStatus(string message)
    {
        DashboardStatusText.Text = message;
        DashboardStatusText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private Button CreateRecentAppButton(DashboardAppActivity item)
    {
        var button = new Button
        {
            Style = (Style)FindResource("DashboardTileStyle"),
            Tag = item.AppId,
            IsEnabled = item.CanLaunch,
            ToolTip = item.CanLaunch
                ? null
                : item.IsInstalled
                    ? item.AvailabilityMessage ?? "This app is not available to the current Primary User."
                    : "This app is no longer installed."
        };

        button.Padding = new Thickness(0, 0, 0, 0);
        button.Content = CreateActivityTile(button, item);
        ApplyTileMetrics(button);
        button.Click += ActivityApp_Click;
        return button;
    }

    private FrameworkElement CreateActivityTile(Button button, DashboardAppActivity item)
    {
        var presentation = item.Presentation;
        var displayName = presentation?.DisplayName ?? item.AppName;
        if (!string.IsNullOrWhiteSpace(presentation?.TileMediaPath))
        {
            var fullTile = CreateTileContent(button, displayName, null, presentation.TileMediaPath, presentation.TileColor);
            var fullGrid = new Grid();
            fullGrid.Children.Add(fullTile);
            AddGameConsoleLogo(fullGrid, item);
            fullGrid.Children.Add(CreateLastPlayedTimestamp(item));
            return fullGrid;
        }

        var tile = CreateTileContent(
            button,
            displayName,
            item.AppId.StartsWith("game.", StringComparison.OrdinalIgnoreCase)
                ? null
                : presentation?.TileMediaPath ?? presentation?.IconPath,
            null,
            presentation?.TileColor);
        var grid = new Grid();
        grid.Children.Add(tile);
        AddGameConsoleLogo(grid, item);
        grid.Children.Add(CreateLastPlayedTimestamp(item));
        return grid;
    }

    private static void AddGameConsoleLogo(Grid grid, DashboardAppActivity item)
    {
        if (item.Game is not null)
        {
            grid.Children.Add(GameArtworkFactory.CreateConsoleMark(item.Game, item.CanLaunch));
        }
    }

    private static FrameworkElement CreateLastPlayedTimestamp(DashboardAppActivity item)
    {
        return new TextBlock
        {
            Text = item.LastPlayedAtUtc.ToLocalTime().ToString("d MMM yyyy  HH:mm"),
            Margin = new Thickness(8, 6, 8, 0),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = System.Windows.Media.Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 4,
                ShadowDepth = 1,
                Opacity = 0.95
            }
        };
    }

    private void ActivityApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string appId } && !string.IsNullOrWhiteSpace(appId))
        {
            ActivityAppRequested?.Invoke(appId);
        }
    }

    private static string FormatDuration(long totalSeconds)
    {
        var duration = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{(int)duration.TotalMinutes}m";
        }

        return "<1m";
    }

    private static string FormatLastPlayed(DateTimeOffset playedAtUtc)
    {
        var local = playedAtUtc.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        if (local.Date == today)
        {
            return $"today {local:HH:mm}";
        }

        if (local.Date == today.AddDays(-1))
        {
            return $"yesterday {local:HH:mm}";
        }

        return local.ToString("d MMM yyyy");
    }

    private void ManageUsers_Click(object sender, RoutedEventArgs e) =>
        ManageUsersRequested?.Invoke(this, EventArgs.Empty);

    private void InstalledApps_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, InstalledAppsRequested);

    private void YourGames_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, YourGamesRequested);

    private void AllGames_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, AllGamesRequested);

    private void RunningApps_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, RunningAppsRequested);

    private void ActivityCenter_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, ActivityCenterRequested);

    private void AppKiller_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, AppKillerRequested);

    private void Settings_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, SettingsRequested);

    private void SettingsPage_Click(object sender, RoutedEventArgs e)
    {
        if (SuppressPendingTileClick(sender) || sender is not Button { Tag: string id }) return;
        var page = SettingsView.ResolveSettingsPage(id);
        if (page.HasValue) SettingsPageRequested?.Invoke(page.Value);
    }

    private void MyProfile_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, MyProfileRequested);

    private void UsersControllers_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, UsersControllersRequested);

    private void AddGame_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, AddGameRequested);

    private void AdminConsole_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, AdminConsoleRequested);

    private void Files_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, FilesRequested);

    private void Store_Click(object sender, RoutedEventArgs e) =>
        InvokeUnlessPending(sender, StoreRequested);

    private void GrevDad_Click(object sender, RoutedEventArgs e) => InvokeUnlessPending(sender,GrevDadRequested);
    private void WebBrowser_Click(object sender, RoutedEventArgs e) => InvokeUnlessPending(sender,WebBrowserRequested);

    private void InvokeUnlessPending(object sender, EventHandler? handler)
    {
        if (!SuppressPendingTileClick(sender)) handler?.Invoke(this, EventArgs.Empty);
    }

    private void Logout_Click(object sender, RoutedEventArgs e) =>
        LogoutRequested?.Invoke(this, EventArgs.Empty);

    private void Friends_Click(object sender, RoutedEventArgs e) => FriendsRequested?.Invoke(this, EventArgs.Empty);
}
