using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Grevstation.Games;
using Grevstation.Presentation;
using Grevstation.Sessions;

namespace Grevstation.Views;

public partial class InstalledLibraryView
{
    private IReadOnlyList<GameLibraryEntry> _games = Array.Empty<GameLibraryEntry>();
    private IReadOnlySet<string> _yourGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private GamesTab _gamesTab = GamesTab.YourGames;
    private string? _gamesOwnerGrevId;
    private string? _pendingFocusGameId;
    private bool _gameUiInitialized;

    public event EventHandler? AddGameRequested;
    public event Action<GameLibraryEntry>? GameLaunchRequested;
    public event Action<GameLibraryEntry>? GameSettingsRequested;
    public event Action<GameLibraryEntry>? YourGamesToggleRequested;

    public GamesTab GamesTab => _gamesTab;

    public bool IsInYourGames(GameLibraryEntry game) => _yourGameIds.Contains(game.GameId);

    /// <summary>The games the Primary User picked for Your Games. All Games lists every game found
    /// on this PC and marks these with a tick. Controller focus stays on the same game.</summary>
    public void SetYourGames(IReadOnlySet<string> gameIds)
    {
        _yourGameIds = gameIds ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RenderGames();
    }

    /// <summary>Your Games (the player's picks) or All Games (everything found on this PC).</summary>
    public void ShowGamesTab(GamesTab tab)
    {
        _gamesTab = tab;
        if (tab == GamesTab.YourGames && _gameShow == GameShowFilter.NotInYourGames) _gameShow = GameShowFilter.All;
        ApplyPageChrome();
        RenderGames();
    }

    private void YourGamesTab_Click(object sender, RoutedEventArgs e) => ShowGamesTab(GamesTab.YourGames);

    private void AllGamesTab_Click(object sender, RoutedEventArgs e) => ShowGamesTab(GamesTab.AllGames);

    /// <summary>The games the current tab draws from, before the filters.</summary>
    private IReadOnlyList<GameLibraryEntry> TabGames() =>
        _gamesTab == GamesTab.YourGames ? _games.Where(IsInYourGames).ToArray() : _games;

    public void InitializeGameLibraryUi()
    {
        if (_gameUiInitialized)
        {
            return;
        }

        _gameUiInitialized = true;

        // InstalledLibraryView owns the existing app filter. Render the game layer after that
        // filter has updated so Games/All can independently show or hide the two tile surfaces
        // without changing the established installed-app rendering contract in this first pass.
        RoutedEventHandler refresh = (_, _) => Dispatcher.BeginInvoke(new Action(RenderGames));
        AllFilterButton.Click += refresh;
        AppsFilterButton.Click += refresh;
        EmulatorsFilterButton.Click += refresh;
        ToolsFilterButton.Click += refresh;
    }

    public void SetGames(IReadOnlyList<GameLibraryEntry> games, SessionUser? primaryUser)
    {
        _games = games ?? Array.Empty<GameLibraryEntry>();
        _gamesOwnerGrevId = primaryUser?.GrevId;
        AddGameButton.IsEnabled = primaryUser?.GrevId is not null;
        AddGameButton.ToolTip = primaryUser?.GrevId is null
            ? "A persistent Primary GrevID is required to add games."
            : "Add an individual game to this GrevID's library.";
        RenderGames();
    }

    public void ShowGameStatus(string message) => StatusText.Text = message;

    private void RenderGames()
    {
        // Rebuilding the tiles drops the focused one; remember which game had focus (or opened the
        // action menu) so the controller stays on it after a favourite moves it to the front. A
        // refocus still queued from an earlier render counts too: a library refresh renders twice
        // in a row (favourites, then games), and the second must not lose the first one's game.
        string? focusedGameId = null;
        if (Keyboard.FocusedElement is Button { Tag: GameLibraryEntry focusedGame } focusedTile && GamesPanel.Children.Contains(focusedTile))
        {
            focusedGameId = focusedGame.GameId;
        }
        else if (_actionMenuOriginButton?.Tag is GameLibraryEntry originGame)
        {
            focusedGameId = originGame.GameId;
        }
        else
        {
            focusedGameId = _pendingFocusGameId;
        }
        GamesPanel.Children.Clear();
        if (_page != LibraryPage.Games)
        {
            return;
        }

        UpdateGameFilterButtons();
        GamesEyebrowText.Text = _gamesTab == GamesTab.YourGames ? "YOUR GAMES" : "ALL GAMES";
        GamesSubtitleText.Text = _gamesTab == GamesTab.YourGames
            ? "The games you added to your library"
            : "Every game Grevstation found on this PC • add the ones you want to Your Games";
        var tabGames = TabGames();
        var shown = FilterAndSortGames(tabGames);
        NoGamesText.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoGamesText.Text = _games.Count == 0
            ? "No games found on this PC yet. Use Add Game to add one, or set up your games folders in Settings."
            : tabGames.Count == 0
                ? "Your Games is empty. Go Home and open All Games, then hold A (or right-click) on a game and choose Add to Your Games."
                : "No games match these filters. Clear filters shows them all again.";
        GamesCountText.Text = tabGames.Count == 0
            ? ""
            : shown.Count == tabGames.Count
                ? $"{tabGames.Count} game{(tabGames.Count == 1 ? string.Empty : "s")}"
                : $"{shown.Count} of {tabGames.Count} games";

        // Big libraries (1,400+ games) are built in stages: the first screens now, the rest in small
        // batches behind input, so opening My Games never blocks. Cover art loads off the UI thread
        // for tiles near the screen only (InstalledLibraryView.GameArt.cs).
        ResetGameArt();
        var generation = ++_gameRenderGeneration;
        var focusIndex = focusedGameId is null
            ? -1
            : shown.ToList().FindIndex(game => string.Equals(game.GameId, focusedGameId, StringComparison.OrdinalIgnoreCase));
        var firstBatch = Math.Min(shown.Count, Math.Max(InitialGameTiles, focusIndex + 1));
        Button? refocus = null;
        for (var index = 0; index < firstBatch; index++)
        {
            var button = AddGameTile(shown[index]);
            if (index == focusIndex) refocus = button;
        }
        if (firstBatch < shown.Count) QueueGameTiles(shown, firstBatch, generation);
        ScheduleGameArtRefresh();

        if (refocus is not null)
        {
            if (_actionMenuOriginButton?.Tag is GameLibraryEntry)
            {
                _actionMenuOriginButton = refocus;
            }

            if (AppActionOverlay.Visibility != Visibility.Visible)
            {
                // Resolve the tile when focus is applied, not now: a later render may already have
                // replaced this one.
                var gameId = focusedGameId!;
                _pendingFocusGameId = gameId;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!string.Equals(_pendingFocusGameId, gameId, StringComparison.OrdinalIgnoreCase)) return;
                    _pendingFocusGameId = null;
                    GamesPanel.Children.OfType<Button>()
                        .FirstOrDefault(tile => tile.Tag is GameLibraryEntry current &&
                                                string.Equals(current.GameId, gameId, StringComparison.OrdinalIgnoreCase))
                        ?.Focus();
                }), System.Windows.Threading.DispatcherPriority.Input);
            }
        }

        StatusText.Text = _games.Count == 0
            ? "No games have been added for this GrevID yet."
            : _gamesTab == GamesTab.YourGames
                ? $"{tabGames.Count} of {_games.Count} games on this PC are in Your Games. A/Enter plays • hold A or right-click a game for more."
                : $"{_games.Count} game{(_games.Count == 1 ? string.Empty : "s")} found on this PC. Hold A or right-click a game to add it to Your Games.";
    }

    private const int InitialGameTiles = 48;
    private const int GameTileBatch = 40;
    private int _gameRenderGeneration;

    private void QueueGameTiles(IReadOnlyList<GameLibraryEntry> shown, int start, int generation)
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (generation != _gameRenderGeneration || _page != LibraryPage.Games) return;
            var end = Math.Min(shown.Count, start + GameTileBatch);
            for (var index = start; index < end; index++) AddGameTile(shown[index]);
            if (end < shown.Count) QueueGameTiles(shown, end, generation);
            ScheduleGameArtRefresh();
        }));
    }

    private Button AddGameTile(GameLibraryEntry game)
    {
        var available = GameLibraryService.IsSourceAvailable(game);
        var tileColor = GameArtworkFactory.GetTileColor(game);
        FrameworkElement tile;
        if (string.IsNullOrWhiteSpace(game.TileMediaPath))
        {
            var emulatorPackage = _storeCatalog.Find(game.Platform == GamePlatform.PlayStation2 ? "pcsx2" : "retroarch");
            tile = AppArtworkFactory.CreateTile(game.DisplayName, emulatorPackage?.Presentation.IconAsset, tileColor);
        }
        else
        {
            tile = CreateLazyArtTile(game.TileMediaPath, tileColor);
        }

        var content = new Grid();
        content.Children.Add(tile);
        content.Children.Add(GameArtworkFactory.CreateConsoleMark(game, available));
        if (_gamesTab == GamesTab.AllGames && IsInYourGames(game))
        {
            content.Children.Add(CreateYourGamesBadge(game));
        }

        var button = new Button
        {
            Style = (Style)FindResource("SharpTileButtonStyle"),
            Width = DefaultThemeMetrics.AppTileWidth,
            Height = DefaultThemeMetrics.AppTileHeight,
            Margin = new Thickness(8),
            Padding = new Thickness(0),
            Tag = game,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = content,
            ToolTip = available
                ? $"Open {game.DisplayName} through {GameLibraryService.GetPlatformDisplayName(game.Platform)} emulation."
                : $"The saved game file is unavailable: {game.SourcePath}"
        };
        ShellTileMotion.Attach(button);
        button.Click += Game_Click;
        button.PreviewMouseRightButtonUp += Game_RightClick;
        GamesPanel.Children.Add(button);
        return button;
    }

    private void Game_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is Button { Tag: GameLibraryEntry game } button)
        {
            e.Handled = true;
            button.Focus();
            OpenGameActionMenu(game, button);
        }
    }

    private void OpenGameActionMenu(GameLibraryEntry game, Button originButton)
    {
        CancelControllerAppPress();
        _actionMenuGame = game;
        _actionMenuEntry = null;
        _actionMenuOriginButton = originButton;
        _pendingForceKillSessionId = null;
        AppActionTitleText.Text = game.DisplayName;
        AppActionStateText.Text = $"{GameLibraryService.GetPlatformDisplayName(game.Platform)} game • Open launches it through its emulator.";
        AppActionOpenButton.Visibility = Visibility.Visible;
        AppActionYourGamesButton.Visibility = Visibility.Visible;
        AppActionYourGamesButton.IsEnabled = _gamesOwnerGrevId is not null;
        AppActionYourGamesButton.Content = IsInYourGames(game) ? "－ Remove from Your Games" : "＋ Add to Your Games";
        AppActionSettingsButton.Visibility = Visibility.Visible;
        AppActionSwitchButton.Visibility = Visibility.Collapsed;
        AppActionRestartButton.Visibility = Visibility.Collapsed;
        AppActionCloseButton.Visibility = Visibility.Collapsed;
        AppActionForceKillButton.Visibility = Visibility.Collapsed;
        AppActionAppKillerButton.Visibility = Visibility.Collapsed;
        AppActionRunningAppsButton.Visibility = Visibility.Collapsed;
        AppActionStoreButton.Visibility = Visibility.Collapsed;
        AppActionOverlay.Visibility = Visibility.Visible;
        FocusFirstActionButton();
        ActionMenuOpened?.Invoke(this, EventArgs.Empty);
    }

    private void AppActionYourGames_Click(object sender, RoutedEventArgs e)
    {
        if (_actionMenuGame is not null)
        {
            YourGamesToggleRequested?.Invoke(_actionMenuGame);
        }
    }

    /// <summary>A tick in the tile corner the console mark is not using: this game is in Your Games.</summary>
    private FrameworkElement CreateYourGamesBadge(GameLibraryEntry game)
    {
        var markOnRight = game.ConsoleLogoPosition is GameConsoleLogoPosition.TopRight;
        return new TextBlock
        {
            Text = "✓",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("AccentBrush"),
            Margin = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = markOnRight ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.95 }
        };
    }

    private void Game_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GameLibraryEntry game })
        {
            return;
        }

        StatusText.Text = GameLibraryService.IsSourceAvailable(game)
            ? $"Starting {game.DisplayName} through {GameLibraryService.GetPlatformDisplayName(game.Platform)}…"
            : $"Game file missing: {game.SourcePath}";
        GameLaunchRequested?.Invoke(game);
    }

    private void AddGame_Click(object sender, RoutedEventArgs e) =>
        AddGameRequested?.Invoke(this, EventArgs.Empty);
}
