using System.ComponentModel;
using System.IO;
using System.Windows;
using Grevstation.Games;
using Grevstation.Presentation;
using Grevstation.Navigation;
using Grevstation.Profiles;
using Grevstation.Views;

namespace Grevstation;

public partial class MainWindow
{
    private readonly GameAddView _gameAddView = new();
    private readonly GameFilePickerView _gameFilePickerView = new();
    private readonly GameSettingsView _gameSettingsView = new();
    private readonly ProfilePhotoPickerView _gameArtworkPickerView = new();
    private readonly GameLaunchResolver _gameLaunchResolver = new();
    private GameLibraryService? _gameLibraryService;
    private GamePlatform _pendingGamePlatform = GamePlatform.PlayStation2;
    private string? _gameFileCurrentPath;
    private string? _renderedGameLibraryOwnerGrevId;
    private int _gameLibraryRefreshGeneration;
    private bool _gameAddInProgress;
    private bool _gameLibraryIntegrationReady;
    private GameLibraryEntry? _gameSettingsEntry;
    private string? _gameArtworkCurrentPath;
    private GameVisualAssetSlot _pendingGameArtworkSlot;

    private void InitializeGameLibraryIntegration()
    {
        if (_gameLibraryIntegrationReady)
        {
            return;
        }

        _gameLibraryIntegrationReady = true;
        _gameLibraryService = new GameLibraryService(_paths);
        _grevDad.ResolveSaveAppIdAsync = ResolveSaveAppIdAsync;
        _installedLibraryView.InitializeGameLibraryUi();

        _installedLibraryView.AddGameRequested += (_, _) => OpenGameAdd();
        _installedLibraryView.GameLaunchRequested += game =>
        {
            CloseInstalledLibraryActionMenuForAction();
            _ = LaunchGameAsync(game);
        };
        _installedLibraryView.GameSettingsRequested += game =>
        {
            CloseInstalledLibraryActionMenuForAction();
            OpenGameSettings(game);
        };
        _installedLibraryView.YourGamesToggleRequested += game =>
        {
            CloseInstalledLibraryActionMenuForAction();
            _ = ToggleYourGamesAsync(game);
        };
        _dashboardView.GameRequested += game => _ = LaunchGameAsync(game);

        _gameSettingsView.BackRequested += (_, _) => _navigation.GoBack();
        _gameSettingsView.FavouriteToggleRequested += (_, _) => _ = ToggleGameFavouriteAsync();
        _gameSettingsView.SaveNameRequested += name => _ = SaveGameNameAsync(name);
        _gameSettingsView.ChooseIconRequested += (_, _) => OpenGameArtworkPicker(GameVisualAssetSlot.Icon);
        _gameSettingsView.ChooseTileRequested += (_, _) => OpenGameArtworkPicker(GameVisualAssetSlot.TileMedia);
        _gameSettingsView.ChooseBackgroundRequested += (_, _) => OpenGameArtworkPicker(GameVisualAssetSlot.BackgroundMedia);
        _gameSettingsView.ReusableIconRequested += path => _ = UseReusableGameIconAsync(path);
        _gameSettingsView.ResetRequested += (_, _) => _ = ResetGamePresentationAsync();
        _gameSettingsView.SaveLayoutRequested += layout => _ = SaveGamePresentationLayoutAsync(layout);
        _gameSettingsView.AutoScrapeRequested += (_, _) => _ = AutoScrapeCurrentGameAsync();
        _gameSettingsView.ManualScrapeRequested += query => _ = SearchCurrentGameArtworkAsync(query);
        _gameSettingsView.ScrapeResultRequested += result => _ = ApplyScrapeResultAsync(result);

        _gameArtworkPickerView.HomeRequested += (_, _) => ShowGameArtworkHome();
        _gameArtworkPickerView.UpRequested += (_, _) => NavigateGameArtworkUp();
        _gameArtworkPickerView.CancelRequested += (_, _) => _navigation.GoBack();
        _gameArtworkPickerView.NavigateRequested += NavigateGameArtworkPath;
        _gameArtworkPickerView.PhotoSelected += path => _ = SaveSelectedGameArtworkAsync(path);

        _gameAddView.BackRequested += (_, _) => _navigation.GoBack();
        _gameAddView.ChooseFileRequested += OpenGameFilePicker;

        InitializePlayTogether();
        InitializeBackgroundMode();
        InitializeGameScanIntegration();
        InitializeGameAutoAdd();

        _gameFilePickerView.HomeRequested += (_, _) => ShowGameFileHome();
        _gameFilePickerView.UpRequested += (_, _) => NavigateGameFileUp();
        _gameFilePickerView.CancelRequested += (_, _) => _navigation.GoBack();
        _gameFilePickerView.NavigateRequested += NavigateGameFilePath;
        _gameFilePickerView.GameSelected += path => _ = AddSelectedGameAsync(path);

        _navigation.RouteChanged += route =>
        {
            switch (route)
            {
                case Route.GameAdd:
                    RenderGameAdd();
                    RouteHost.Content = _gameAddView;
                    FocusRouteSoon();
                    break;
                case Route.GameFilePicker:
                    RouteHost.Content = _gameFilePickerView;
                    FocusRouteSoon();
                    break;
                case Route.GameSettings:
                    RouteHost.Content = _gameSettingsView;
                    RenderGameSettings();
                    FocusRouteSoon();
                    break;
                case Route.GameArtworkPicker:
                    RouteHost.Content = _gameArtworkPickerView;
                    FocusRouteSoon();
                    break;
                case Route.InstalledLibrary:
                case Route.Dashboard:
                    _ = RefreshProfileGamesAsync();
                    break;
            }
        };

        _session.Changed += (_, _) =>
        {
            // Never leave one profile's game objects clickable while another Primary GrevID is
            // becoming active. In-flight reads are invalidated and both cached surfaces are cleared
            // synchronously on the UI thread before the replacement library is loaded.
            if (Dispatcher.CheckAccess())
            {
                InvalidateProfileGameLibrary();
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(InvalidateProfileGameLibrary));
            }
        };
    }

    private void OpenGameSettings(GameLibraryEntry game)
    {
        if (_session.PrimaryUser?.GrevId is null) return;
        _gameSettingsEntry = game;
        _navigation.Navigate(Route.GameSettings);
    }

    private void RenderGameSettings()
    {
        var primary = _session.PrimaryUser;
        if (_gameSettingsEntry is null || primary?.GrevId is null) return;
        _gameSettingsView.SetGame(
            _gameSettingsEntry,
            primary.DisplayName,
            primary.GrevId,
            _gameLibraryService?.GetReusableIcons(primary.GrevId) ?? Array.Empty<string>());
        _gameSettingsView.SetFavourite(false);
        _ = LoadGameFavouriteAsync(primary.GrevId, _gameSettingsEntry.GameId);
    }

    private async Task LoadGameFavouriteAsync(string grevId, string gameId)
    {
        try
        {
            var isFavourite = await _grevDad.FavouriteGames.IsFavouriteAsync(grevId, FavouriteGameService.KeyForLibraryGame(gameId));
            if (_gameSettingsEntry?.GameId == gameId && _session.PrimaryUser?.GrevId == grevId) _gameSettingsView.SetFavourite(isFavourite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Stars or unstars the game for the profile's Favourite games widget (synced with
    /// grev.dad for a linked profile, kept locally otherwise).</summary>
    private async Task ToggleGameFavouriteAsync()
    {
        var game = _gameSettingsEntry;
        if (game is null) return;
        var (isFavourite, message) = await ToggleFavouriteAsync(game);
        if (isFavourite is { } value) _gameSettingsView.SetFavourite(value);
        if (message is not null) _gameSettingsView.ShowStatus(message);
    }

    private YourGamesService? _yourGames;
    private YourGamesService YourGames => _yourGames ??= new YourGamesService(_paths, _grevDad.FavouriteGames);

    /// <summary>Adds a game to (or takes it out of) Your Games from its action menu.</summary>
    private async Task ToggleYourGamesAsync(GameLibraryEntry game)
    {
        var grevId = _session.PrimaryUser?.GrevId;
        if (grevId is null) return;
        try
        {
            var added = await YourGames.ToggleAsync(grevId, game.GameId);
            PlayUiSound(added ? ShellSound.Favourite : ShellSound.Back);
            await RefreshProfileGamesAsync();
            _installedLibraryView.ShowGameStatus(added
                ? $"{game.DisplayName} added to Your Games."
                : $"{game.DisplayName} removed from Your Games. It is still in All Games.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _installedLibraryView.ShowGameStatus(ex.Message);
        }
    }

    private async Task<(bool? IsFavourite, string? Message)> ToggleFavouriteAsync(GameLibraryEntry game)
    {
        var primary = _session.PrimaryUser;
        if (primary?.GrevId is null) return (null, null);
        try
        {
            var favourite = new FavouriteGame(
                FavouriteGameService.KeyForLibraryGame(game.GameId),
                game.DisplayName,
                GameLibraryService.GetPlatformDisplayName(game.Platform),
                ContentId: game.GameId);
            var isFavourite = await _grevDad.ToggleFavouriteGameAsync(primary.GrevId, favourite);
            PlayUiSound(isFavourite ? ShellSound.Favourite : ShellSound.Back);
            return (isFavourite, isFavourite ? $"{game.DisplayName} added to your favourite games." : $"{game.DisplayName} removed from your favourite games.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, ex.Message);
        }
    }

    private async Task SaveGameNameAsync(string displayName)
    {
        var service = _gameLibraryService;
        var primary = _session.PrimaryUser;
        if (service is null || primary?.GrevId is null || _gameSettingsEntry is null) return;
        try
        {
            _gameSettingsEntry = await service.SaveDisplayNameAsync(primary.GrevId, _gameSettingsEntry.GameId, displayName);
            RenderGameSettings();
            await RefreshProfileGamesAsync();
            _gameSettingsView.ShowStatus("Game name saved for this GrevID.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _gameSettingsView.ShowStatus($"Could not save the game name: {ex.Message}");
        }
    }

    private void OpenGameArtworkPicker(GameVisualAssetSlot slot)
    {
        if (_session.PrimaryUser?.GrevId is null || _gameSettingsEntry is null) return;
        _pendingGameArtworkSlot = slot;
        _gameArtworkCurrentPath = null;
        _gameArtworkPickerView.SetPurpose(
            slot switch { GameVisualAssetSlot.Icon => "Choose Console Logo", GameVisualAssetSlot.TileMedia => "Choose Full Game Tile", _ => "Choose Dashboard Background" },
            slot switch { GameVisualAssetSlot.Icon => "console logo", GameVisualAssetSlot.TileMedia => "full game tile", _ => "dashboard background" });
        ShowGameArtworkHome();
        _navigation.Navigate(Route.GameArtworkPicker);
    }

    private void ShowGameArtworkHome()
    {
        _gameArtworkCurrentPath = null;
        try
        {
            var locations = _fileSystem.GetHomeLocations(_paths.Root)
                .Where(location => location.Name is not "Test Area" and not "Grevstation Data")
                .ToArray();
            _gameArtworkPickerView.ShowHome(locations);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _gameArtworkPickerView.ShowError(ex.Message);
        }
    }

    private void NavigateGameArtworkPath(string path)
    {
        try
        {
            var entries = _fileSystem.GetEntries(path);
            _gameArtworkCurrentPath = path;
            _gameArtworkPickerView.ShowDirectory(path, entries, _fileSystem.GetParent(path) is not null);
            FocusRouteSoon();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _gameArtworkPickerView.ShowError(ex.Message);
        }
    }

    private void NavigateGameArtworkUp()
    {
        if (string.IsNullOrWhiteSpace(_gameArtworkCurrentPath))
        {
            ShowGameArtworkHome();
            return;
        }
        var parent = _fileSystem.GetParent(_gameArtworkCurrentPath);
        if (parent is null) ShowGameArtworkHome();
        else NavigateGameArtworkPath(parent);
    }

    private async Task SaveSelectedGameArtworkAsync(string path)
    {
        var service = _gameLibraryService;
        var primary = _session.PrimaryUser;
        var slot = _pendingGameArtworkSlot;
        if (service is null || primary?.GrevId is null || _gameSettingsEntry is null) return;

        try
        {
            _gameSettingsEntry = await service.SaveCustomAssetAsync(primary.GrevId, _gameSettingsEntry.GameId, slot, path);
            if (_navigation.Current == Route.GameArtworkPicker) _navigation.GoBack();
            await RefreshProfileGamesAsync();
            _gameSettingsView.ShowStatus(slot switch
            {
                GameVisualAssetSlot.Icon => "Custom console logo saved for this GrevID.",
                GameVisualAssetSlot.TileMedia => "Custom full game tile saved for this GrevID and applied to Installed Apps and Home.",
                _ => "Custom dashboard background saved for this GrevID."
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _gameArtworkPickerView.ShowError($"Could not save the artwork: {ex.Message}");
        }
    }

    private async Task UseReusableGameIconAsync(string iconPath)
    {
        var service = _gameLibraryService;
        var primary = _session.PrimaryUser;
        if (service is null || primary?.GrevId is null || _gameSettingsEntry is null) return;
        try
        {
            _gameSettingsEntry = await service.UseReusableIconAsync(primary.GrevId, _gameSettingsEntry.GameId, iconPath);
            RenderGameSettings();
            await RefreshProfileGamesAsync();
            _gameSettingsView.ShowStatus("Saved console logo applied at the top-left. The full-tile artwork was left unchanged.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _gameSettingsView.ShowStatus($"Could not apply the saved icon: {ex.Message}");
        }
    }

    private async Task ResetGamePresentationAsync()
    {
        var service = _gameLibraryService;
        var primary = _session.PrimaryUser;
        if (service is null || primary?.GrevId is null || _gameSettingsEntry is null) return;
        try
        {
            _gameSettingsEntry = await service.ResetPresentationAsync(primary.GrevId, _gameSettingsEntry.GameId);
            RenderGameSettings();
            await RefreshProfileGamesAsync();
            _gameSettingsView.ShowStatus("Game name, console logo and full tile restored to their defaults. Saved reusable console logos were kept.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _gameSettingsView.ShowStatus($"Could not restore defaults: {ex.Message}");
        }
    }

    private async Task SaveGamePresentationLayoutAsync(GamePresentationLayout layout)
    {
        var service = _gameLibraryService;
        var primary = _session.PrimaryUser;
        if (service is null || primary?.GrevId is null || _gameSettingsEntry is null) return;
        try
        {
            _gameSettingsEntry = await service.SavePresentationLayoutAsync(primary.GrevId, _gameSettingsEntry.GameId, layout);
            RenderGameSettings();
            await RefreshProfileGamesAsync();
            _gameSettingsView.ShowStatus("Tile colour and console-logo layout saved for this GrevID.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _gameSettingsView.ShowStatus($"Could not save the presentation layout: {ex.Message}");
        }
    }

    private void InvalidateProfileGameLibrary()
    {
        Interlocked.Increment(ref _gameLibraryRefreshGeneration);
        _renderedGameLibraryOwnerGrevId = null;
        var primary = _session.PrimaryUser;
        _installedLibraryView.SetGames(Array.Empty<GameLibraryEntry>(), primary);
        _dashboardView.SetGames(Array.Empty<GameLibraryEntry>());

        if (_navigation.Current is Route.InstalledLibrary or Route.Dashboard)
        {
            _ = RefreshProfileGamesAsync();
        }
    }

    private void OpenGameAdd()
    {
        var primary = _session.PrimaryUser;
        if (primary?.GrevId is null)
        {
            _installedLibraryView.ShowGameStatus("A persistent Primary GrevID is required to add individual games.");
            return;
        }

        RenderGameAdd();
        _navigation.Navigate(Route.GameAdd);
    }

    private void RenderGameAdd()
    {
        var primary = _session.PrimaryUser;
        if (primary?.GrevId is null)
        {
            return;
        }
        _gameAddView.SetOwner(primary.DisplayName, primary.GrevId);
    }

    private void OpenGameFilePicker(GamePlatform platform)
    {
        var primary = _session.PrimaryUser;
        if (primary?.GrevId is null)
        {
            _gameAddView.ShowStatus("A persistent Primary GrevID is required to add games.");
            return;
        }

        _pendingGamePlatform = platform;
        _gameFileCurrentPath = null;
        _gameFilePickerView.SetPlatform(platform);
        ShowGameFileHome();
        _navigation.Navigate(Route.GameFilePicker);
    }

    private void ShowGameFileHome()
    {
        _gameFileCurrentPath = null;
        try
        {
            var locations = _fileSystem.GetHomeLocations(_paths.Root)
                .Where(location => location.Name is not "Test Area" and not "Grevstation Data")
                .ToArray();
            _gameFilePickerView.ShowHome(locations);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _gameFilePickerView.ShowError(ex.Message);
        }
    }

    private void NavigateGameFilePath(string path)
    {
        try
        {
            var entries = _fileSystem.GetEntries(path);
            _gameFileCurrentPath = path;
            _gameFilePickerView.ShowDirectory(path, entries, _fileSystem.GetParent(path) is not null);
            FocusRouteSoon();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _gameFilePickerView.ShowError(ex.Message);
        }
    }

    private void NavigateGameFileUp()
    {
        if (string.IsNullOrWhiteSpace(_gameFileCurrentPath))
        {
            ShowGameFileHome();
            return;
        }

        var parent = _fileSystem.GetParent(_gameFileCurrentPath);
        if (parent is null) ShowGameFileHome();
        else NavigateGameFilePath(parent);
    }

    private async Task AddSelectedGameAsync(string path)
    {
        var service = _gameLibraryService;
        var primary = _session.PrimaryUser;
        if (service is null || primary?.GrevId is null)
        {
            return;
        }
        if (_gameAddInProgress)
        {
            _gameFilePickerView.ShowError("That game is already being added.");
            return;
        }

        _gameAddInProgress = true;
        try
        {
            var game = await service.AddAsync(primary.GrevId, _pendingGamePlatform, path);
            // A game the player picked by hand is one they want: it goes straight into Your Games.
            try { await YourGames.SetAsync(primary.GrevId, game.GameId, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            // GameFilePicker -> GameAdd -> InstalledLibrary. Return through both existing history
            // entries so Installed keeps the same Back destination it had before Add Game.
            if (_navigation.Current == Route.GameFilePicker)
            {
                _navigation.GoBack();
            }
            if (_navigation.Current == Route.GameAdd)
            {
                _navigation.GoBack();
            }

            await RefreshProfileGamesAsync();
            _installedLibraryView.ShowGameStatus(
                $"Added {game.DisplayName} • {GameLibraryService.GetPlatformDisplayName(game.Platform)} to Your Games. It is now available here and on Home.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            _gameFilePickerView.ShowError(ex.Message);
        }
        finally
        {
            _gameAddInProgress = false;
        }
    }

    private async Task RefreshProfileGamesAsync()
    {
        var service = _gameLibraryService;
        var primary = _session.PrimaryUser;
        if (service is null)
        {
            return;
        }

        if (primary?.GrevId is null)
        {
            Interlocked.Increment(ref _gameLibraryRefreshGeneration);
            _renderedGameLibraryOwnerGrevId = null;
            _installedLibraryView.SetGames(Array.Empty<GameLibraryEntry>(), primary);
            _dashboardView.SetGames(Array.Empty<GameLibraryEntry>());
            return;
        }

        var ownerGrevId = primary.GrevId;
        var generation = Interlocked.Increment(ref _gameLibraryRefreshGeneration);
        if (!string.Equals(_renderedGameLibraryOwnerGrevId, ownerGrevId, StringComparison.OrdinalIgnoreCase))
        {
            _installedLibraryView.SetYourGames(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            _installedLibraryView.SetGames(Array.Empty<GameLibraryEntry>(), primary);
            _dashboardView.SetGames(Array.Empty<GameLibraryEntry>());
        }

        try
        {
            var games = await service.GetForProfileAsync(ownerGrevId);
            IReadOnlySet<string> yourGameIds;
            try
            {
                yourGameIds = await YourGames.GetAsync(ownerGrevId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable Your Games file must never hide the library: All Games still works.
                yourGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            if (generation != Volatile.Read(ref _gameLibraryRefreshGeneration) ||
                !string.Equals(_session.PrimaryUser?.GrevId, ownerGrevId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _renderedGameLibraryOwnerGrevId = ownerGrevId;
            _installedLibraryView.SetYourGames(yourGameIds);
            _installedLibraryView.SetGames(games, primary);
            // Home shows the player's own picks, not every game on the drives.
            _dashboardView.SetGames(games.Where(game => yourGameIds.Contains(game.GameId)).ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (generation != Volatile.Read(ref _gameLibraryRefreshGeneration) ||
                !string.Equals(_session.PrimaryUser?.GrevId, ownerGrevId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _renderedGameLibraryOwnerGrevId = null;
            _installedLibraryView.SetGames(Array.Empty<GameLibraryEntry>(), primary);
            _dashboardView.SetGames(Array.Empty<GameLibraryEntry>());
            _installedLibraryView.ShowGameStatus($"Game library unavailable: {ex.Message}");
            _dashboardView.ShowStatus($"Game library unavailable: {ex.Message}");
        }
    }

    private bool _gameLaunchInProgress;

    private async Task LaunchGameAsync(GameLibraryEntry game)
    {
        var primary = _session.PrimaryUser;
        if (primary?.GrevId is null)
        {
            ShowGameLaunchError("Choose a persistent Primary User before launching a game.");
            return;
        }

        // Preparing a game can take minutes the first time (a core download, a firmware install);
        // a second press of A must not start a second copy of that work.
        if (_gameLaunchInProgress)
        {
            ShowGameLaunchProgress("Still getting the last game ready…");
            return;
        }

        _gameLaunchInProgress = true;
        try
        {
            var installedApps = await _installedApps.GetInstalledForUserAsync(primary.GrevId);
            // No emulator for this game yet: take the player straight to its Grev Store page,
            // where Install is one press of A, instead of a dead-end error.
            var neededAppId = GameLaunchResolver.GetHostAppId(game.Platform);
            if (FindProfileApp(installedApps, neededAppId, primary.GrevId) is null &&
                (_grevStoreCatalog.Find(neededAppId) ?? _grevStoreCatalog.GetAll().FirstOrDefault(package =>
                    string.Equals(package.App.AppId, neededAppId, StringComparison.OrdinalIgnoreCase))) is { } neededPackage)
            {
                ShowGameLaunchProgress($"{game.DisplayName} needs {neededPackage.App.Name}. Install it here, then start the game again.");
                OpenStorePackage(neededPackage);
                return;
            }

            await PrepareEmulatorSystemFilesAsync(game, installedApps, primary.GrevId);
            var runtimeEntry = _gameLaunchResolver.Resolve(game, installedApps, primary.GrevId);
            // The game runs under its own GameId, but its saves live in the emulator's folders,
            // so the cloud-save gate uses the emulator's setting.
            var hostAppId = GameLaunchResolver.GetHostAppId(game.Platform);
            var hostName = installedApps.FirstOrDefault(entry =>
                string.Equals(entry.Manifest.Definition.AppId, hostAppId, StringComparison.OrdinalIgnoreCase))?.Manifest.Definition.Name ?? hostAppId;
            await PrepareCloudSaveForLaunchAsync(primary.GrevId, hostAppId, hostName);
            // A directly launched game owns the console surface for its complete emulator
            // lifetime. Emulator setup/file dialogs can temporarily hide their main window;
            // that must never be mistaken for the game ending or minimizing to the tray.
            var launched = await _runtimeSessions.LaunchAsync(
                runtimeEntry,
                _session,
                keepShellHiddenWhileRunning: true);
            _foregroundLaunchSessionId = launched.LaunchSessionId;
            _installedLibraryView.ShowLaunchStarted(launched);
            PlayUiSound(ShellSound.Confirm);
            _dashboardView.ShowStatus($"Starting {game.DisplayName}…");
            UpdateRuntimeSurfaces();
            Hide();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            ShowGameLaunchError(ex.Message);
        }
        finally
        {
            _gameLaunchInProgress = false;
        }
    }

    /// <summary>
    /// Sets the game's emulator up with BIOS, firmware and keys the player already has, right
    /// before launch, so a missing selection never stops a game behind an emulator error screen.
    /// </summary>
    private async Task PrepareEmulatorSystemFilesAsync(GameLibraryEntry game, IReadOnlyList<Apps.InstalledAppEntry> installedApps, string grevId)
    {
        var hostAppId = GameLaunchResolver.GetHostAppId(game.Platform);
        if (hostAppId == "retroarch")
        {
            var retroArch = FindProfileApp(installedApps, "retroarch", grevId);
            if (retroArch?.DataRoot is { } retroArchData && File.Exists(Path.Combine(retroArchData, "retroarch.cfg")))
            {
                try { Store.Installers.RetroArchInstallerService.ApplyQuickResumeOnce(Path.Combine(retroArchData, "retroarch.cfg")); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                // RetroAchievements: this profile's username, with achievements on, before the game starts.
                try { new RetroAchievementsSetup(_paths).ApplyBeforeLaunch(grevId, Path.Combine(retroArchData, "retroarch.cfg")); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            if (retroArch is not null) await MoveRetroArchSavesAsync(retroArch);
            if (retroArch is not null)
                await new RetroArchCoreService().EnsureCoreAsync(retroArch.BinaryRoot, game.Platform,
                    RetroArchCoreService.ReadSystemDirectory(retroArch.DataRoot),
                    new Progress<string>(ShowGameLaunchProgress));
            return;
        }

        if (Store.SystemFiles.SystemFilesService.KindsFor(hostAppId).Count == 0) return;
        var host = FindProfileApp(installedApps, hostAppId, grevId);
        if (host is null) return;
        var dataRoot = hostAppId == "pcsx2" ? _paths.GetProfileAppDataRoot(grevId, "pcsx2") : host.DataRoot ?? host.BinaryRoot;
        var message = await new Store.SystemFiles.SystemFilesService(_machineDefaults).PrepareEmulatorAsync(
            hostAppId, host.BinaryRoot, dataRoot,
            new Progress<string>(ShowGameLaunchProgress));
        if (message is not null) throw new InvalidOperationException(message);
    }

    /// <summary>Brings saves from before 0.27.0 into the profile's folders, once, before RetroArch looks there.</summary>
    private static async Task MoveRetroArchSavesAsync(Apps.InstalledAppEntry retroArch)
    {
        try { await Task.Run(() => RetroArchSaveMigration.Run(retroArch.BinaryRoot, retroArch.DataRoot)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Your earlier RetroArch saves could not be copied into this profile, so the game was not started. Close RetroArch, check there is free space, then try again. ({ex.Message})", ex);
        }
    }

    private static Apps.InstalledAppEntry? FindProfileApp(IReadOnlyList<Apps.InstalledAppEntry> installedApps, string appId, string grevId) =>
        installedApps.FirstOrDefault(entry =>
            string.Equals(entry.Manifest.Definition.AppId, appId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Manifest.OwnerGrevId, grevId, StringComparison.OrdinalIgnoreCase));

    /// <summary>One-time launch preparation (a core download, a firmware install) is shown where the game was started from.</summary>
    private void ShowGameLaunchProgress(string message)
    {
        if (_navigation.Current == Route.Dashboard) _dashboardView.ShowStatus(message);
        else _installedLibraryView.ShowStatus(message);
    }

    private void ShowGameLaunchError(string message)
    {
        if (_navigation.Current == Route.Dashboard)
        {
            _dashboardView.ShowStatus($"Game launch failed: {message}");
        }
        else
        {
            _installedLibraryView.ShowLaunchError(message);
            PlayUiSound(ShellSound.Error);
        }
    }

    /// <summary>
    /// Maps a finished session's AppId to the app that owns its save data: a library game maps to
    /// its emulator, anything else is already an app.
    /// </summary>
    private async Task<string> ResolveSaveAppIdAsync(string grevId, string appId)
    {
        if (_gameLibraryService is not { } library) return appId;
        try
        {
            var game = (await library.GetForProfileAsync(grevId))
                .FirstOrDefault(entry => string.Equals(entry.GameId, appId, StringComparison.OrdinalIgnoreCase));
            return game is null ? appId : GameLaunchResolver.GetHostAppId(game.Platform);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return appId;
        }
    }
}
