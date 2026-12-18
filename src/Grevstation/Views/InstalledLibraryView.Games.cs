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
    private IReadOnlySet<string> _favouriteGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private string? _gamesOwnerGrevId;
    private string? _pendingFocusGameId;
    private bool _gameUiInitialized;

    public event EventHandler? AddGameRequested;
    public event Action<GameLibraryEntry>? GameLaunchRequested;
    public event Action<GameLibraryEntry>? GameSettingsRequested;
    public event Action<GameLibraryEntry>? GameFavouriteToggleRequested;

    public bool IsFavouriteGame(GameLibraryEntry game) => _favouriteGameIds.Contains(game.GameId);

    /// <summary>The Primary User's starred library games: they sort to the front of My Games and
    /// carry a star. Controller focus stays on the same game when its tile moves.</summary>
    public void SetFavouriteGames(IReadOnlySet<string> gameIds)
    {
        _favouriteGameIds = gameIds ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RenderGames();
    }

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
        var shown = FilterAndSortGames(_games);
        NoGamesText.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoGamesText.Text = _games.Count == 0
            ? "No individual games added yet. Use Add Game to add one."
            : "No games match these filters. Clear filters shows them all again.";
        GamesCountText.Text = _games.Count == 0
            ? ""
            : shown.Count == _games.Count
                ? $"{_games.Count} game{(_games.Count == 1 ? string.Empty : "s")}"
                : $"{shown.Count} of {_games.Count} games";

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
            : $"{_games.Count} game{(_games.Count == 1 ? string.Empty : "s")} in this GrevID's library. A/Enter plays • hold A or right-click a game for more.";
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
        if (IsFavouriteGame(game))
        {
            content.Children.Add(CreateFavouriteBadge(game));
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
        AppActionFavouriteButton.Visibility = Visibility.Visible;
        AppActionFavouriteButton.IsEnabled = _gamesOwnerGrevId is not null;
        AppActionFavouriteButton.Content = IsFavouriteGame(game) ? "★ Unfavourite" : "☆ Favourite";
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

    private void AppActionFavourite_Click(object sender, RoutedEventArgs e)
    {
        if (_actionMenuGame is not null)
        {
            GameFavouriteToggleRequested?.Invoke(_actionMenuGame);
        }
    }

    /// <summary>A star in the tile corner the console mark is not using.</summary>
    private static FrameworkElement CreateFavouriteBadge(GameLibraryEntry game)
    {
        var markOnRight = game.ConsoleLogoPosition is GameConsoleLogoPosition.TopRight;
        return new TextBlock
        {
            Text = "★",
            FontSize = 22,
            Foreground = Brushes.Gold,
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
