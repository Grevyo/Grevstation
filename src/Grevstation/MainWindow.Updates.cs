using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Grevstation.Navigation;
using Grevstation.Notifications;
using Grevstation.Presentation;
using Grevstation.Updates;

namespace Grevstation;

/// <summary>
/// Grev Home-style updates: Grevstation asks grev.dad (or GitHub if it is down), downloads and verifies the next release in
/// the background, says once a day that it's ready (Update now / Later / install at night),
/// installs it by itself overnight when nothing is running, and if the PC was off overnight it
/// installs at the next start. Settings → Updates shows the state and release notes.
/// See docs/UPDATES.md.
/// </summary>
public partial class MainWindow
{
    private GrevstationUpdateService? _updateService;
    private UpdatePreferencesStore? _updatePreferences;
    private GrevstationUpdate? _availableUpdate;
    private string? _preparedUpdatePath;
    private bool _updateInstalling;
    private bool _updateChecking;
    private string _updateStatus = "Not checked yet.";
    private DateTime _lastShellInputAt = DateTime.UtcNow;
    private DispatcherTimer? _updatePromptCountdown;
    private int _updatePromptSecondsLeft;
    private bool _updatePromptIsStartupInstall;
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private readonly DispatcherTimer _autoUpdateTimer = new() { Interval = TimeSpan.FromMinutes(5) };

    private bool IsUpdatePromptOpen => UpdatePromptOverlay.Visibility == Visibility.Visible;

    private void InitializeUpdates()
    {
        _updateService = new GrevstationUpdateService(_paths);
        _updatePreferences = new UpdatePreferencesStore(_paths);
        _activityCenterView.InstallUpdateRequested += (_, _) => _ = InstallAvailableUpdateAsync("manual");
        _activityCenterView.CheckUpdatesRequested += (_, _) => _ = CheckForUpdatesAsync(manual: true);
        _settingsView.UpdateCheckRequested += (_, _) => _ = CheckForUpdatesAsync(manual: true);
        _settingsView.UpdateInstallRequested += (_, _) => _ = InstallAvailableUpdateAsync("manual");
        _settingsView.UpdateAutoInstallToggled += (_, _) => _ = ToggleAutomaticUpdatesAsync();
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesAsync();
        _autoUpdateTimer.Tick += (_, _) => _ = TryOvernightInstallAsync();
        _updateTimer.Start();
        _autoUpdateTimer.Start();
        PreviewKeyDown += (_, _) => _lastShellInputAt = DateTime.UtcNow;
        PreviewMouseMove += (_, _) => _lastShellInputAt = DateTime.UtcNow;
        Closed += (_, _) =>
        {
            _updateTimer.Stop();
            _autoUpdateTimer.Stop();
            _updatePromptCountdown?.Stop();
        };
        _session.Changed += (_, _) => Dispatcher.BeginInvoke(new Action(() => _ = MaybePromptForUpdateAsync()));
        _navigation.RouteChanged += route => Dispatcher.BeginInvoke(new Action(() => _ = MaybePromptForUpdateAsync()));
        Loaded += async (_, _) => await StartUpdatesAsync();
    }

    /// <summary>Called for every controller action, so controller use counts as activity.</summary>
    private void NoteShellInput() => _lastShellInputAt = DateTime.UtcNow;

    private async Task StartUpdatesAsync()
    {
        if (_updatePreferences is null) return;
        var current = GrevstationUpdateService.CurrentVersion;
        var preferences = await _updatePreferences.GetAsync();
        var justUpdated = UpdatePolicy.JustUpdatedTo(preferences, current);
        await _updatePreferences.UpdateAsync(p => p with
        {
            LastRunVersion = current.ToString(3),
            // The prepared installer has been used (or superseded) once we run its version.
            PreparedVersion = IsNewerThanCurrent(p.PreparedVersion) ? p.PreparedVersion : null,
            PreparedAt = IsNewerThanCurrent(p.PreparedVersion) ? p.PreparedAt : null,
            PreparedNotes = IsNewerThanCurrent(p.PreparedVersion) ? p.PreparedNotes : null
        });
        if (justUpdated is not null)
        {
            _updateStatus = $"Updated to {justUpdated}.";
            if (_notificationService is not null)
            {
                await _notificationService.PublishAsync(NotificationSeverity.Info, "Grevstation Update",
                    $"Grevstation was updated to {justUpdated}",
                    string.IsNullOrWhiteSpace(preferences.PreparedNotes)
                        ? "Profiles, games, artwork and settings were kept."
                        : preferences.PreparedNotes);
            }
        }

        if (!IsNewerThanCurrent(preferences.PreparedVersion)) _updateService?.RemoveOlderDownloads(null);
        RefreshUpdateSurfaces();

        // Give startup and sign-in a moment before touching the network.
        await Task.Delay(TimeSpan.FromSeconds(20));
        await CheckForUpdatesAsync();
    }

    private static bool IsNewerThanCurrent(string? version) =>
        Version.TryParse(version, out var parsed) && parsed > GrevstationUpdateService.CurrentVersion;

    private async Task CheckForUpdatesAsync(bool manual = false)
    {
        if (_updateService is null || _updatePreferences is null || _updateChecking || _updateInstalling) return;
        _updateChecking = true;
        _updateStatus = "Checking for updates…";
        RefreshUpdateSurfaces();
        try
        {
            var previous = _availableUpdate;
            _availableUpdate = await _updateService.CheckAsync();
            var checkedPreferences = await _updatePreferences.UpdateAsync(p => p with { LastCheckedAt = DateTimeOffset.Now });
            if (_availableUpdate is null)
            {
                _preparedUpdatePath = null;
                _updateStatus = $"Grevstation {GrevstationUpdateService.CurrentVersion.ToString(3)} is up to date. Checked with {_updateService.LastSource}.";
                if (manual) _activityCenterView.ShowStatus("Grevstation is up to date.");
                return;
            }

            // Checking by hand asks before downloading anything. If this version is already
            // downloaded and checked, it goes straight to the "ready" prompt instead.
            if (manual)
            {
                var alreadyPrepared = _preparedUpdatePath is not null &&
                    string.Equals(previous?.Version, _availableUpdate.Version, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(checkedPreferences.PreparedVersion, _availableUpdate.Version, StringComparison.OrdinalIgnoreCase);
                if (!alreadyPrepared) _preparedUpdatePath = null;
                _updateStatus = alreadyPrepared
                    ? $"Grevstation {_availableUpdate.Version} is ready to install."
                    : $"Grevstation {_availableUpdate.Version} is available.";
                _activityCenterView.ShowStatus(_updateStatus);
                ShowUpdatePrompt(_availableUpdate, checkedPreferences, countdownSeconds: null, askToDownload: !alreadyPrepared);
                return;
            }

            _updateStatus = $"Downloading Grevstation {_availableUpdate.Version} in the background…";
            RefreshUpdateSurfaces();
            _preparedUpdatePath = await _updateService.PrepareAsync(_availableUpdate);
            var update = _availableUpdate;
            await _updatePreferences.UpdateAsync(p => p with
            {
                PreparedVersion = update.Version,
                // Keep the first "ready since" time, so a missed night is measured correctly.
                PreparedAt = string.Equals(p.PreparedVersion, update.Version, StringComparison.OrdinalIgnoreCase) && p.PreparedAt is not null
                    ? p.PreparedAt
                    : DateTimeOffset.Now,
                PreparedNotes = update.Notes
            });
            _updateStatus = $"Grevstation {update.Version} is ready to install.";
            if (manual) _activityCenterView.ShowStatus($"Grevstation {update.Version} is ready. Choose Update now in Settings → Updates.");
            await PublishUpdateNotificationAsync(update);
            await MaybePromptForUpdateAsync(fromCheck: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException or JsonException or UnauthorizedAccessException)
        {
            _updateStatus = _availableUpdate is null
                ? "Couldn't check for updates. Check the internet connection; Grevstation tries again later."
                : $"Grevstation {_availableUpdate.Version} is available, but downloading it failed: {ex.Message}";
            if (manual) _activityCenterView.ShowStatus("Could not check for updates. Check your connection and try again.");
        }
        finally
        {
            _updateChecking = false;
            RefreshUpdateSurfaces();
        }
    }

    private async Task PublishUpdateNotificationAsync(GrevstationUpdate update)
    {
        if (_notificationService is null) return;
        var grevId = _session.PrimaryUser?.GrevId;
        var existing = grevId is null ? NotificationSnapshot.Empty : await _notificationService.GetForGrevIdAsync(grevId, 100);
        var title = $"Grevstation {update.Version} is ready";
        if (existing.Items.Any(item => item.Source == "Grevstation Update" && item.Title == title)) return;
        await _notificationService.PublishAsync(NotificationSeverity.Info, "Grevstation Update", title,
            "Choose Update now in Settings → Updates, or leave it to install tonight. Profiles, games, artwork and settings are kept.");
    }

    /// <summary>Once a day, on Home or the login screen, when nothing else is in the way.</summary>
    private async Task MaybePromptForUpdateAsync(bool fromCheck = false)
    {
        if (_updatePreferences is null || _availableUpdate is null || _preparedUpdatePath is null || _updateInstalling) return;
        if (IsUpdatePromptOpen || IsPlayInvitePromptOpen || IsStoreModalOpen || IsPowerMenuOpen || _overlayWindow.IsOpen || _startupIntroPlaying) return;
        if (_navigation.Current is not (Route.Dashboard or Route.Login)) return;
        if (_runtimeSessions.GetActiveSessions().Count > 0 || GetOpenControllerKeyboard() is not null) return;
        var preferences = await _updatePreferences.GetAsync();

        // The PC was off overnight: install at the start, with a few seconds to say "not now".
        if (_navigation.Current == Route.Login && !_session.HasSignedInUsers &&
            UpdatePolicy.ShouldInstallAtStartup(preferences, DateTimeOffset.Now))
        {
            ShowUpdatePrompt(_availableUpdate, preferences, countdownSeconds: 15);
            return;
        }

        if (!fromCheck && _navigation.Current != Route.Dashboard) return;
        if (!UpdatePolicy.ShouldPrompt(preferences, updateAvailable: true, DateTime.Now)) return;
        ShowUpdatePrompt(_availableUpdate, preferences, countdownSeconds: null);
    }

    private void ShowUpdatePrompt(GrevstationUpdate update, UpdatePreferences preferences, int? countdownSeconds, bool askToDownload = false)
    {
        UpdatePromptTitle.Text = askToDownload ? $"Grevstation {update.Version} is available" : $"Grevstation {update.Version} is ready";
        UpdatePromptNowButton.Content = askToDownload ? "Download and update" : "Update now";
        UpdatePromptLaterButton.Content = askToDownload ? "Not now" : "Later";
        PlayUiSound(ShellSound.Notification);
        UpdatePromptNotes.Text = string.IsNullOrWhiteSpace(update.Notes) ? "Improvements and fixes." : update.Notes;
        UpdatePromptAutoButton.Content = preferences.InstallAutomatically
            ? "Install updates at night: On"
            : "Install updates at night: Off";
        UpdatePromptAutoButton.Tag = preferences.InstallAutomatically;
        _updatePromptCountdown?.Stop();
        _updatePromptIsStartupInstall = countdownSeconds is not null;
        if (countdownSeconds is int seconds)
        {
            _updatePromptSecondsLeft = seconds;
            UpdatePromptBody.Text = $"Grevstation didn't get to update overnight, so it's updating now. This takes about a minute; profiles, games and settings are kept. Starting in {seconds} seconds.";
            _updatePromptCountdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _updatePromptCountdown.Tick += (_, _) =>
            {
                _updatePromptSecondsLeft--;
                UpdatePromptBody.Text = $"Grevstation didn't get to update overnight, so it's updating now. This takes about a minute; profiles, games and settings are kept. Starting in {_updatePromptSecondsLeft} seconds.";
                if (_updatePromptSecondsLeft > 0) return;
                _updatePromptCountdown?.Stop();
                CloseUpdatePrompt(rememberLater: false);
                _ = InstallAvailableUpdateAsync("startup");
            };
            _updatePromptCountdown.Start();
        }
        else if (askToDownload)
        {
            UpdatePromptBody.Text = "Do you want to download it? Grevstation downloads and checks it, then installs it. That takes about a minute, and profiles, games and settings are kept.";
        }
        else
        {
            UpdatePromptBody.Text = preferences.InstallAutomatically
                ? "It's downloaded and checked. It installs by itself tonight when nothing is running, or you can update now. It takes about a minute, and profiles, games and settings are kept."
                : "It's downloaded and checked. Update now, or later from Settings → Updates. It takes about a minute, and profiles, games and settings are kept.";
        }

        ShellInteractionHost.IsEnabled = false;
        UpdatePromptOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() => UpdatePromptNowButton.Focus()), DispatcherPriority.Input);
    }

    private void CloseUpdatePrompt(bool rememberLater)
    {
        _updatePromptCountdown?.Stop();
        UpdatePromptOverlay.Visibility = Visibility.Collapsed;
        ShellInteractionHost.IsEnabled = true;
        if (rememberLater && _updatePreferences is not null)
        {
            var today = UpdatePolicy.Today(DateTime.Now);
            var startup = _updatePromptIsStartupInstall;
            // Later on the daily prompt only hushes it until tomorrow (tonight's install still
            // happens). Not now at a missed-night start also holds that start-up install off for
            // a few hours, so the next start doesn't immediately ask again.
            _ = _updatePreferences.UpdateAsync(p => startup
                ? p with { PromptDismissedOn = today, LastAttemptVersion = p.PreparedVersion, LastAttemptAt = DateTimeOffset.Now }
                : p with { PromptDismissedOn = today });
        }

        RestoreFocusAfterUpdatePrompt();
    }

    private void RestoreFocusAfterUpdatePrompt() =>
        Dispatcher.BeginInvoke(new Action(() => (RouteHost.Content as FrameworkElement)?.MoveFocus(
            new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First))), DispatcherPriority.Input);

    private void UpdatePromptNow_Click(object sender, RoutedEventArgs e)
    {
        CloseUpdatePrompt(rememberLater: false);
        _ = InstallAvailableUpdateAsync("manual");
    }

    private void UpdatePromptLater_Click(object sender, RoutedEventArgs e) => CloseUpdatePrompt(rememberLater: true);

    private async void UpdatePromptAuto_Click(object sender, RoutedEventArgs e)
    {
        var preferences = await ToggleAutomaticUpdatesAsync();
        if (preferences is null) return;
        UpdatePromptAutoButton.Content = preferences.InstallAutomatically
            ? "Install updates at night: On"
            : "Install updates at night: Off";
    }

    private async Task<UpdatePreferences?> ToggleAutomaticUpdatesAsync()
    {
        if (_updatePreferences is null) return null;
        var preferences = await _updatePreferences.UpdateAsync(p => p with { InstallAutomatically = !p.InstallAutomatically });
        RefreshUpdateSurfaces();
        return preferences;
    }

    private async Task TryOvernightInstallAsync()
    {
        if (_updatePreferences is null || _availableUpdate is null || _preparedUpdatePath is null || _updateInstalling) return;
        var preferences = await _updatePreferences.GetAsync();
        var idle = DateTime.UtcNow - LatestInputUtc();
        if (!UpdatePolicy.ShouldInstallOvernight(preferences, _availableUpdate.Version, DateTime.Now,
                UpdatePolicy.Jitter(Environment.MachineName), _runtimeSessions.GetActiveSessions().Count > 0, idle, DateTimeOffset.Now))
            return;
        await InstallAvailableUpdateAsync("overnight");
    }

    private DateTime LatestInputUtc()
    {
        var latest = _lastShellInputAt;
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (GetLastInputInfo(ref info))
        {
            var sinceInput = TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
            var windowsInput = DateTime.UtcNow - sinceInput;
            if (windowsInput > latest) latest = windowsInput;
        }

        return latest;
    }

    private async Task InstallAvailableUpdateAsync(string reason)
    {
        if (_updateInstalling || _updateService is null || _updatePreferences is null) return;
        if (_runtimeSessions.GetActiveSessions().Count > 0)
        {
            const string busy = "Close running games and apps before updating Grevstation.";
            _activityCenterView.ShowStatus(busy);
            _updateStatus = busy;
            RefreshUpdateSurfaces();
            return;
        }

        _updateInstalling = true;
        _updateStatus = "Preparing the update…";
        RefreshUpdateSurfaces();
        _updateStatus = "Downloading and checking the Grevstation update…";
        RefreshUpdateSurfaces();
        _activityCenterView.ShowStatus(_updateStatus);
        try
        {
            _availableUpdate ??= await _updateService.CheckAsync();
            if (_availableUpdate is null)
            {
                _updateStatus = "Grevstation is already up to date.";
                _activityCenterView.ShowStatus(_updateStatus);
                return;
            }

            var version = _availableUpdate.Version;
            await _updatePreferences.UpdateAsync(p => p with { LastAttemptVersion = version, LastAttemptAt = DateTimeOffset.Now });
            await _updateService.DownloadAndLaunchAsync(_availableUpdate);
            _updateStatus = reason == "overnight" ? "Installing tonight's update…" : "Installing the update…";
            _activityCenterView.ShowStatus("The verified installer is starting. Grevstation restarts by itself when it's done.");
            RefreshUpdateSurfaces();
            await Task.Delay(600);
            Application.Current.Shutdown();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException or System.ComponentModel.Win32Exception or JsonException)
        {
            _updateStatus = $"The update could not be installed: {ex.Message}";
            _activityCenterView.ShowStatus(_updateStatus);
        }
        finally
        {
            _updateInstalling = false;
            RefreshUpdateSurfaces();
        }
    }

    private async void RefreshUpdateSurfaces()
    {
        if (_updatePreferences is null) return;
        var preferences = await _updatePreferences.GetAsync();
        var lastChecked = preferences.LastCheckedAt is { } at
            ? $"Last checked {at.LocalDateTime:ddd d MMM, HH:mm}."
            : "Not checked yet.";
        _settingsView.SetUpdateState(new UpdateViewState(
            GrevstationUpdateService.CurrentVersion.ToString(3),
            _updateStatus,
            lastChecked,
            _availableUpdate?.Notes ?? "",
            // Update now also works before the download: it downloads, checks and installs.
            CanInstall: _availableUpdate is not null && !_updateInstalling,
            Busy: _updateChecking || _updateInstalling,
            preferences.InstallAutomatically));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);
}

public sealed record UpdateViewState(
    string CurrentVersion,
    string Status,
    string LastChecked,
    string Notes,
    bool CanInstall,
    bool Busy,
    bool InstallAutomatically);
