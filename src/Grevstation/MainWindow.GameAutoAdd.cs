using System.IO;
using Grevstation.Games;
using Grevstation.Notifications;
using Grevstation.Views;

namespace Grevstation;

/// <summary>New games in the Games folders appear by themselves once a profile signs in.</summary>
public partial class MainWindow
{
    private readonly HashSet<string> _gameAutoAddDoneFor = new(StringComparer.OrdinalIgnoreCase);
    private GameAutoAddService? _gameAutoAdd;
    private bool _gameAutoAddRunning;

    private GameAutoAddService GameAutoAdd => _gameAutoAdd ??= new GameAutoAddService(_paths);

    private void InitializeGameAutoAdd()
    {
        _settingsView.SetGameAutoAdd(GameAutoAdd.IsEnabled);
        _settingsView.GameAutoAddToggled += (_, _) =>
        {
            GameAutoAdd.SetEnabled(!GameAutoAdd.IsEnabled);
            _settingsView.SetGameAutoAdd(GameAutoAdd.IsEnabled);
            if (GameAutoAdd.IsEnabled) _gameAutoAddDoneFor.Clear();
            QueueGameAutoAdd();
        };
        _session.Changed += (_, _) => QueueGameAutoAdd();
        // Games installed from inside Vita3K show up once it closes.
        _runtimeSessions.SessionEnded += snapshot =>
        {
            if (!string.Equals(snapshot.AppId, "vita3k", StringComparison.OrdinalIgnoreCase)) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (snapshot.PrimaryGrevId is { } player) _gameAutoAddDoneFor.Remove(player);
                QueueGameAutoAdd();
            }));
        };
    }

    private void QueueGameAutoAdd() =>
        _ = Dispatcher.InvokeAsync(async () =>
        {
            // Let sign-in and the dashboard settle first; this is background work.
            await Task.Delay(TimeSpan.FromSeconds(20));
            await AutoAddNewGamesAsync();
        });

    private async Task AutoAddNewGamesAsync()
    {
        var service = _gameLibraryService;
        var grevId = _session.PrimaryUser?.GrevId;
        if (service is null || grevId is null || !GameAutoAdd.IsEnabled || _gameAutoAddRunning || _gameScanInProgress ||
            !_gameAutoAddDoneFor.Add(grevId))
            return;

        _gameAutoAddRunning = true;
        var added = new List<GameLibraryEntry>();
        var addedPaths = new List<string>();
        try
        {
            var addedBefore = await GameAutoAdd.GetAddedBeforeAsync(grevId);
            var vita3K = FindProfileApp(await _installedApps.GetInstalledForUserAsync(grevId), "vita3k", grevId);
            // Vita3K last: a .vpk found in a Games folder is then already in the library.
            foreach (var root in (await _machineDefaults.GetGamesRootsAsync()).Cast<string?>().Append(null))
            {
                if (root is null ? vita3K is null : !Directory.Exists(root)) continue;
                var existing = await service.GetForProfileAsync(grevId);
                var report = root is not null
                    ? await _gameScanService.ScanAsync(root, existing)
                    : new GameScanReport(await Task.Run(() => VitaGames.FindInstalled(vita3K!.DataRoot ?? vita3K.BinaryRoot, existing)), 0, 0, false);
                foreach (var candidate in GameAutoAddService.PickNew(report, addedBefore))
                {
                    if (_session.PrimaryUser?.GrevId != grevId) return; // someone else signed in
                    try
                    {
                        var entry = await service.AddAsync(grevId, candidate.Platform!.Value, candidate.SourcePath, candidate.SuggestedName);
                        added.Add(entry);
                        addedPaths.Add(candidate.SourcePath);
                        await TryApplyBoxArtAsync(service, grevId, entry, new GameScanSelection(candidate, candidate.Platform.Value));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                                   or ArgumentException or InvalidOperationException)
                    {
                        addedPaths.Add(candidate.SourcePath); // don't retry a file that can't be added
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException or InvalidDataException)
        {
            // Background convenience only; Scan a Folder still works.
        }
        finally
        {
            _gameAutoAddRunning = false;
        }

        if (addedPaths.Count > 0) await GameAutoAdd.RememberAsync(grevId, addedPaths);
        if (added.Count == 0) return;
        await RefreshProfileGamesAsync();
        if (_notificationService is null) return;
        var names = string.Join(", ", added.Take(3).Select(game => game.DisplayName)) + (added.Count > 3 ? $" and {added.Count - 3} more" : "");
        try
        {
            await _notificationService.PublishAsync(NotificationSeverity.Success, "Games",
                added.Count == 1 ? "New game added" : $"{added.Count} new games added",
                $"Ready to play: {names}.", grevId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }
}
