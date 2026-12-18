using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Grevstation.Games;

namespace Grevstation.Views;

/// <summary>How My Games is ordered.</summary>
public enum GameSortOrder
{
    FavouritesFirst,
    NameAToZ,
    RecentlyAdded,
    Platform
}

/// <summary>Which games My Games shows besides the name and platform filters.</summary>
public enum GameShowFilter
{
    All,
    Favourites,
    ReadyToPlay
}

/// <summary>
/// My Games filters. Every filter is a button that steps through its choices with A, and the name
/// search opens the controller keyboard, so the whole row works without a mouse or keyboard.
/// </summary>
public partial class InstalledLibraryView
{
    private string _gameSearch = string.Empty;
    private GamePlatform? _gamePlatform;
    private GameShowFilter _gameShow = GameShowFilter.All;
    private GameSortOrder _gameSort = GameSortOrder.FavouritesFirst;

    public string GameSearch => _gameSearch;
    public GamePlatform? GamePlatformFilter => _gamePlatform;
    public GameShowFilter GameShow => _gameShow;
    public GameSortOrder GameSort => _gameSort;

    private void InitializeGameFilters()
    {
        GameSearchKeyboard.Completed += value =>
        {
            SetGameSearch(value);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => GameSearchButton.Focus()));
        };
        GameSearchKeyboard.Cancelled += (_, _) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => GameSearchButton.Focus()));
    }

    /// <summary>Shows only games whose name contains <paramref name="text"/> (any case).</summary>
    public void SetGameSearch(string? text)
    {
        _gameSearch = (text ?? string.Empty).Trim();
        RenderGames();
    }

    /// <summary>The platforms the player actually has games for, in display-name order.</summary>
    public IReadOnlyList<GamePlatform> AvailableGamePlatforms() =>
        _games.Select(game => game.Platform)
            .Distinct()
            .OrderBy(GameLibraryService.GetPlatformDisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    /// <summary>The games My Games shows, after the search, platform and show filters, in the
    /// chosen order.</summary>
    public IReadOnlyList<GameLibraryEntry> FilterAndSortGames(IEnumerable<GameLibraryEntry> games)
    {
        var filtered = games.Where(game =>
            (_gameSearch.Length == 0 ||
             game.DisplayName.Contains(_gameSearch, StringComparison.CurrentCultureIgnoreCase) ||
             (game.ScrapeTitle?.Contains(_gameSearch, StringComparison.CurrentCultureIgnoreCase) ?? false)) &&
            (_gamePlatform is null || game.Platform == _gamePlatform) &&
            _gameShow switch
            {
                GameShowFilter.Favourites => IsFavouriteGame(game),
                GameShowFilter.ReadyToPlay => GameLibraryService.IsSourceAvailable(game),
                _ => true
            });

        // OrderBy is stable, so ties keep the library's own order.
        return (_gameSort switch
        {
            GameSortOrder.NameAToZ => filtered.OrderBy(game => game.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            GameSortOrder.RecentlyAdded => filtered.OrderByDescending(game => game.AddedAtUtc),
            GameSortOrder.Platform => filtered
                .OrderBy(game => GameLibraryService.GetPlatformDisplayName(game.Platform), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(game => game.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered.OrderBy(game => !IsFavouriteGame(game))
        }).ToArray();
    }

    private void UpdateGameFilterButtons()
    {
        // A platform the player no longer has games for would hide everything with no way to see why.
        if (_gamePlatform is { } platform && !_games.Any(game => game.Platform == platform)) _gamePlatform = null;

        GameSearchButton.Content = _gameSearch.Length == 0 ? "🔍 Search: Any name" : $"🔍 Search: “{_gameSearch}”";
        GamePlatformButton.Content = _gamePlatform is { } chosen
            ? $"Platform: {GameLibraryService.GetPlatformDisplayName(chosen)}"
            : "Platform: All";
        GameShowButton.Content = _gameShow switch
        {
            GameShowFilter.Favourites => "Show: ★ Favourites",
            GameShowFilter.ReadyToPlay => "Show: Ready to play",
            _ => "Show: All games"
        };
        GameSortButton.Content = _gameSort switch
        {
            GameSortOrder.NameAToZ => "Sort: A to Z",
            GameSortOrder.RecentlyAdded => "Sort: Recently added",
            GameSortOrder.Platform => "Sort: Platform",
            _ => "Sort: Favourites first"
        };
        MarkActive(GameSearchButton, _gameSearch.Length > 0);
        MarkActive(GamePlatformButton, _gamePlatform is not null);
        MarkActive(GameShowButton, _gameShow != GameShowFilter.All);
        MarkActive(GameSortButton, _gameSort != GameSortOrder.FavouritesFirst);
        GameClearFiltersButton.IsEnabled = _gameSearch.Length > 0 || _gamePlatform is not null ||
                                           _gameShow != GameShowFilter.All || _gameSort != GameSortOrder.FavouritesFirst;
    }

    private void GameSearch_Click(object sender, RoutedEventArgs e) =>
        GameSearchKeyboard.Open("Search My Games", _gameSearch, 60);

    /// <summary>All → each platform the player has games for → back to All.</summary>
    private void GamePlatform_Click(object sender, RoutedEventArgs e)
    {
        var platforms = AvailableGamePlatforms();
        if (platforms.Count == 0) { _gamePlatform = null; RenderGames(); return; }
        var index = _gamePlatform is { } current ? IndexOf(platforms, current) : -1;
        _gamePlatform = index + 1 < platforms.Count ? platforms[index + 1] : null;
        RenderGames();
    }

    private void GameShow_Click(object sender, RoutedEventArgs e)
    {
        _gameShow = (GameShowFilter)(((int)_gameShow + 1) % Enum.GetValues<GameShowFilter>().Length);
        RenderGames();
    }

    private void GameSort_Click(object sender, RoutedEventArgs e)
    {
        _gameSort = (GameSortOrder)(((int)_gameSort + 1) % Enum.GetValues<GameSortOrder>().Length);
        RenderGames();
    }

    private void GameClearFilters_Click(object sender, RoutedEventArgs e)
    {
        _gameSearch = string.Empty;
        _gamePlatform = null;
        _gameShow = GameShowFilter.All;
        _gameSort = GameSortOrder.FavouritesFirst;
        RenderGames();
        // The button disables itself once nothing is filtered, so keep the controller in the row.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => GameSearchButton.Focus()));
    }

    private static int IndexOf(IReadOnlyList<GamePlatform> platforms, GamePlatform platform)
    {
        for (var index = 0; index < platforms.Count; index++)
            if (platforms[index] == platform) return index;
        return -1;
    }
}
