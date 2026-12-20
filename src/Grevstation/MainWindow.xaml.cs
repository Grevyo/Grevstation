using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Grevstation.Apps;
using Grevstation.Input;
using Grevstation.Navigation;
using Grevstation.Online;
using Grevstation.Presentation;
using Grevstation.Profiles;
using Grevstation.Runtime;
using Grevstation.Sessions;
using Grevstation.Storage;
using Grevstation.Store;
using Grevstation.Store.Installers;
using Grevstation.Views;

namespace Grevstation;

public partial class MainWindow : Window
{
    private readonly NavigationService _navigation = new();
    private readonly SessionContext _session = new();
    private readonly AppPaths _paths = new();
    private readonly ControllerShortcutService _controllerShortcuts;
    private readonly IControllerInputSource _controllerInput;
    private readonly ProfileService _profileService;
    private readonly AppCatalogService _appCatalogue;
    private readonly AppPathResolver _appPathResolver;
    private readonly InstalledAppService _installedApps;
    private readonly RuntimeSessionManager _runtimeSessions;
    private readonly GrevOverlayWindow _overlayWindow;
    private readonly ShellFeedbackPlayer _shellFeedback = new();
    private readonly bool[] _controllers = new bool[4];
    private readonly MachineDefaultsService _machineDefaults;
    private readonly FirstRunSetupView _firstRunSetupView = new();
    private readonly LoginView _loginView = new();
    private readonly CreateProfileView _createProfileView = new();
    private readonly DashboardView _dashboardView = new();
    private readonly InstalledLibraryView _installedLibraryView = new();
    private readonly RunningAppsView _runningAppsView = new();
    private readonly AppKillerView _appKillerView = new();
    private readonly SettingsView _settingsView = new();
    private readonly ShellMotionSettingsService _shellMotionSettingsService;
    private ShellMotionSettings _shellMotionSettings;
    private bool _startupIntroPlaying;
    private IReadOnlyList<LocalProfile> _profiles = Array.Empty<LocalProfile>();
    private Guid? _foregroundLaunchSessionId;
    private readonly Dictionary<string, (int Failures, DateTimeOffset LockedUntil)> _profilePasswordAttempts = new(StringComparer.OrdinalIgnoreCase);
    private bool _profileManagementSignInPending;
    private ShortcutRecordRequest? _pendingShortcutRecord;
    private readonly GrevDadCoordinator _grevDad;

    public MainWindow()
    {
        InitializeComponent();
        _machineDefaults = new MachineDefaultsService(_paths);
        _shellMotionSettingsService = new ShellMotionSettingsService(_paths);
        _shellMotionSettings = _shellMotionSettingsService.Load();
        _settingsView.SetMotionSettings(_shellMotionSettings);
        _controllerShortcuts = new ControllerShortcutService(_paths);
        _controllerInput = new ControllerInputService(_controllerShortcuts);
        _profileService = new ProfileService(_paths);
        _appCatalogue = new AppCatalogService(_paths);
        _appPathResolver = new AppPathResolver(_paths);
        _installedApps = new InstalledAppService(_paths, _appPathResolver, _appCatalogue);
        _runtimeSessions = new RuntimeSessionManager(
            new ProcessTreeService(),
            new ProcessWindowService(),
            new PlaytimeService(_paths),
            new AppLaunchResolver());
        _overlayWindow = new GrevOverlayWindow();
        _overlayWindow.ConfigurePresentation(_shellMotionSettings);
        InitializePresentationEffects();
        EnsureActivityInfrastructure();

        _grevDad = new GrevDadCoordinator(
            _paths,
            _session,
            _navigation,
            _runtimeSessions,
            _profileService,
            Dispatcher,
            _dashboardView,
            _profileEditView,
            _createProfileView,
            _profileView,
            RouteHost,
            ShellFriendsButton,
            GetProfileTarget,
            RefreshLoginProfileDetailsAsync,
            LoadProfileStatsAsync,
            (severity, source, title, message, grevId) => PublishActivityNotificationAsync(severity, source, title, message, grevId));

        _navigation.RouteChanged += route => Dispatcher.Invoke(() => ShowRoute(route));
        _session.Changed += (_, _) => Dispatcher.Invoke(RefreshSessionSurfaces);

        _firstRunSetupView.ContinueRequested += result => _ = CompleteFirstRunSetupAsync(result);

        _loginView.LocalProfileSignInRequested += SignInLocal;
        _loginView.PasswordSignInRequested += VerifyPasswordAndSignIn;
        _loginView.GuestSignInRequested += SignInTemporaryGuest;
        _loginView.CreateProfileRequested += (_, _) => OpenCreateProfile();
        _loginView.ManageProfilesRequested += (_, _) => BeginProfileManagementSignIn();
        _loginView.StartFreshRequested += (_, _) => _ = StartFreshFromLoginAsync(password: null);
        _loginView.StartFreshPasswordEntered += password => _ = StartFreshFromLoginAsync(password);

        _createProfileView.CreateRequested += request => _ = CreateProfileAsync(request, _loginView.ActivationControllerIndex);
        _createProfileView.OnboardingFinished += profile => FinishOnboarding(profile, _loginView.ActivationControllerIndex);
        _createProfileView.OnboardingSkipped += profile => _ = SkipGrevDadOnboardingAsync(profile, _loginView.ActivationControllerIndex);
        _createProfileView.CancelRequested += (_, _) => ReturnToLogin();
        _dashboardView.ManageUsersRequested += (_, _) => OpenSessionLobby();
        _dashboardView.InstalledAppsRequested += (_, _) => _ = OpenInstalledLibraryAsync();
        _dashboardView.YourGamesRequested += (_, _) => _ = OpenInstalledLibraryAsync("YourGames");
        _dashboardView.AllGamesRequested += (_, _) => _ = OpenInstalledLibraryAsync("AllGames");
        _dashboardView.RunningAppsRequested += (_, _) => OpenRunningApps();
        _dashboardView.AppKillerRequested += (_, _) => OpenAppKiller();
        _dashboardView.SettingsRequested += (_, _) => OpenSettings();
        _dashboardView.SettingsPageRequested += OpenSettings;
        _dashboardView.MyProfileRequested += (_, _) => OpenPrimaryUserProfile();
        _dashboardView.UsersControllersRequested += (_, _) => OpenSessionLobby();
        _dashboardView.AddGameRequested += (_, _) => AddGameFromDashboard();
        _dashboardView.LogoutRequested += (_, _) => Logout();
        _dashboardView.BackgroundPreviewRequested += ShowDashboardBackground;

        _installedLibraryView.BackRequested += (_, _) => _navigation.GoBack();
        _installedLibraryView.LaunchRequested += entry => _ = LaunchInstalledAppAsync(entry);

        _runningAppsView.BackRequested += (_, _) => _navigation.GoBack();
        _runningAppsView.SwitchRequested += SwitchToSession;
        _runningAppsView.CloseRequested += RequestCloseSession;

        _appKillerView.BackRequested += (_, _) => _navigation.GoBack();
        _appKillerView.SwitchRequested += SwitchToSession;
        _appKillerView.CloseRequested += RequestCloseSession;
        _appKillerView.ForceCloseRequested += ForceCloseSession;

        _settingsView.BackRequested += (_, _) => CloseSettings();
        _settingsView.SaveDisplayNameRequested += displayName => _ = SaveDisplayNameAsync(displayName);
        _settingsView.RecordShortcutRequested += BeginShortcutRecording;
        _settingsView.RemoveShortcutRequested += RemoveShortcut;
        _settingsView.AdjustShortcutHoldRequested += AdjustShortcutHold;
        _settingsView.ResetShortcutsRequested += (_, _) => ResetShortcuts();
        _settingsView.CancelShortcutCaptureRequested += (_, _) => CancelShortcutRecording();
        _settingsView.MotionSettingsChanged += settings => _ = SaveMotionSettingsAsync(settings);
        _settingsView.StartupIntroPreviewRequested += (_, _) => BeginStartupIntro(force: true);

        _overlayWindow.ResumeRequested += SwitchToSession;
        _overlayWindow.SwitchRequested += SwitchToSession;
        _overlayWindow.CloseRequested += launchSessionId =>
        {
            RequestCloseSession(launchSessionId);
            BringGrevstationToFront();
        };
        _overlayWindow.ReturnHomeRequested += (_, _) => BringGrevstationToFront();
        _overlayWindow.RunningAppsRequested += (_, _) =>
        {
            OpenRunningApps();
            RestoreWindowWithoutChangingRoute();
        };

        _runtimeSessions.SessionChanged += _ =>
            Dispatcher.BeginInvoke(new Action(UpdateRuntimeSurfaces));
        _runtimeSessions.SessionEnded += snapshot =>
            Dispatcher.BeginInvoke(new Action(() => HandleRuntimeSessionEnded(snapshot)));

        _controllerInput.ActionPressed += input =>
            Dispatcher.BeginInvoke(new Action(() => HandleInput(input.Action, input.ControllerIndex)));
        _controllerInput.ConnectionChanged += change =>
            Dispatcher.BeginInvoke(new Action(() => UpdateControllerStatus(change)));
        _controllerInput.ShortcutRequested += shortcut =>
            Dispatcher.BeginInvoke(new Action(() => HandleSystemShortcut(shortcut)));
        _controllerInput.ShortcutCaptured += capture =>
            Dispatcher.BeginInvoke(new Action(() => CompleteShortcutRecording(capture)));
        _controllerInput.ShortcutCaptureTimedOut += () =>
            Dispatcher.BeginInvoke(new Action(ShortcutRecordingTimedOut));

        Loaded += (_, _) => BeginStartupIntro();
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) =>
        {
            _overlayWindow.Dismiss();
            _overlayWindow.Close();
            _controllerInput.Dispose();
            _shellFeedback.Dispose();
            _runtimeSessions.Dispose();
            _grevDad.Dispose();
            _boxArtService?.Dispose();
        };
    }

    private async Task InitializeAsync()
    {
        _paths.EnsureMachineLayout();
        Grevstation.Presentation.UiStallLog.Start(_paths.Logs, () => $"route={_navigation.Current}");
        await _profileService.EnsureBuiltInGuestAsync();
        _profiles = await _profileService.GetProfilesAsync();
        RefreshSessionSurfaces();
        UpdateRuntimeSurfaces();

        var machineDefaults = await _machineDefaults.GetAsync();
        if (!machineDefaults.SetupCompleted)
        {
            // First launch on this PC: ask where games and BIOS files should live before Login is
            // ever shown. Every profile, and every app installed through the Grev Store, will use
            // whatever is chosen here - see MachineDefaultsService.
            var installerPreferences = InstallerFirstRunPreferences.Load(
                _paths,
                _machineDefaults.DefaultGamesRoot,
                _machineDefaults.DefaultBiosRoot);
            _firstRunSetupView.Reset(
                installerPreferences.GamesRoot,
                installerPreferences.BiosRoot,
                installerPreferences.EmulatorSetup ? installerPreferences.Consoles : []);
            _navigation.Reset(Route.FirstRunSetup);
        }
        else
        {
            _navigation.Reset(Route.Login);
            await RefreshLoginProfileDetailsAsync();
        }

        // XInput polling starts only after every Loaded-time integration is wired, profile/session
        // state is ready, and an initial route exists. Controller input can never race shell startup.
        _controllerInput.Start();
    }

    private async Task CompleteFirstRunSetupAsync(FirstRunSetupResult result)
    {
        try
        {
            await _machineDefaults.SaveAsync(
                result.GamesRoot,
                result.BiosRoot,
                result.AdditionalGamesRoots);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _firstRunSetupView.ShowError($"Could not use those folders: {ex.Message}");
            return;
        }

        try
        {
            var startup = new Grevstation.Machine.WindowsStartupService();
            if (startup.IsAvailable) startup.SetEnabled(result.StartWithWindows);
            MarkStartupChoiceAsked();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            // Startup is a convenience; Settings → Power can turn it on later.
        }

        // Games belong to a GrevID, and no profile exists at first-run time, so the requested scan
        // is held until an account is actually signed in. See OfferPendingFirstRunScan.
        _pendingFirstRunScanRoot = result.ScanGamesFolder ? result.GamesRoot : null;

        _navigation.Reset(Route.Login);
        await RefreshLoginProfileDetailsAsync();
        if (!HasPersistentProfiles)
        {
            // Setup flows straight into creating the first account; Cancel still lands on Login.
            OpenCreateProfile();
        }
    }

    private void SignInLocal(ProfileSignInRequest request)
    {
        if (_profileManagementSignInPending && request.Profile.Role != AccountRole.Admin)
        {
            _loginView.ShowStatus("Profile management requires an Admin account.");
            return;
        }

        var addingPlayer = _session.HasSignedInUsers;
        if (addingPlayer && _session.SignedInUsers.Count >= SessionContext.MaximumPlayers)
        {
            _loginView.ShowStatus($"{SessionContext.MaximumPlayers} players are already signed in. Return to Who's Playing or Manage Players to change the current session.");
            return;
        }

        if (addingPlayer && request.ControllerIndex is int controllerIndex)
        {
            var currentOwner = _session.GetUserForController(controllerIndex);
            if (currentOwner is not null)
            {
                _loginView.ShowStatus(
                    $"Controller {controllerIndex + 1} is already assigned to {currentOwner.DisplayName}. Use an unassigned controller to join, or reassign it deliberately from Who's Playing.");
                return;
            }
        }

        _loginView.ClearStatus();
        _session.SignInLocal(request.Profile, request.ControllerIndex);
        PlayUiSound(ShellSound.SignIn);

        if (_profileManagementSignInPending)
        {
            _profileManagementSignInPending = false;
            _loginView.EndAdminManagementSignIn();
            RefreshProfilePlayerViews();
            _navigation.Navigate(Route.ProfilePlayers);
            return;
        }

        if (!addingPlayer)
        {
            EnterHome();
            return;
        }

        CloseSessionLobby();
    }

    private void VerifyPasswordAndSignIn(ProfileSignInRequest request, string password)
    {
        if (_profilePasswordAttempts.TryGetValue(request.Profile.GrevId, out var attempt) && attempt.LockedUntil > DateTimeOffset.UtcNow)
        {
            _loginView.ShowStatus($"Too many incorrect attempts. Try again in {Math.Ceiling((attempt.LockedUntil-DateTimeOffset.UtcNow).TotalSeconds)} seconds.");
            return;
        }
        var current = _profiles.FirstOrDefault(profile => string.Equals(profile.GrevId, request.Profile.GrevId, StringComparison.OrdinalIgnoreCase));
        if (current is null || !_profileService.VerifyControllerPassword(current, password))
        {
            var failures = attempt.Failures + 1;
            _profilePasswordAttempts[request.Profile.GrevId] = failures >= 5 ? (0, DateTimeOffset.UtcNow.AddSeconds(30)) : (failures, DateTimeOffset.MinValue);
            _loginView.ShowStatus("That profile password is incorrect.");
            return;
        }
        _profilePasswordAttempts.Remove(request.Profile.GrevId);
        SignInLocal(request with { Profile = current });
    }

    private async Task RefreshLoginProfileDetailsAsync()
    {
        var statsService = _profileStatsService;
        var presentationService = _profilePresentationService;
        if (statsService is null || presentationService is null) return;
        var stats = new Dictionary<string, ProfileStatsSnapshot>(StringComparer.OrdinalIgnoreCase);
        var presentations = new Dictionary<string, ProfilePresentationSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _profiles)
        {
            try
            {
                stats[profile.GrevId] = await statsService.GetAsync(profile.GrevId, _runtimeSessions.GetActiveSessions());
                presentations[profile.GrevId] = await presentationService.GetAsync(profile.GrevId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        _loginView.SetProfileDetails(stats, presentations);
    }

    private void EnterHome()
    {
        if (!_session.HasSignedInUsers)
        {
            return;
        }

        _dashboardView.SetSession(_session);
        _navigation.Reset(Route.Dashboard);

        // A first-run scan request waits for a signed-in GrevID to own the games. Let the dashboard
        // finish presenting before taking the user to the scan screen they asked for during setup.
        if (_pendingFirstRunScanRoot is not null)
        {
            Dispatcher.BeginInvoke(new Action(OfferPendingFirstRunScan));
        }
    }

    private async Task OpenInstalledLibraryAsync(string filter = "All")
    {
        if (!_session.HasSignedInUsers)
        {
            _navigation.Reset(Route.Login);
            return;
        }

        var primary = _session.PrimaryUser;
        var entries = await _installedApps.GetInstalledForUserAsync(primary?.GrevId);
        _installedLibraryView.SetLibrary(entries, primary);
        _installedLibraryView.SelectFilter(filter);
        _navigation.Navigate(Route.InstalledLibrary);
    }

    private void OpenRunningApps()
    {
        if (!_session.HasSignedInUsers)
        {
            _navigation.Reset(Route.Login);
            return;
        }

        UpdateRuntimeSurfaces();
        _navigation.Navigate(Route.RunningApps);
    }

    private void OpenAppKiller()
    {
        if (!_session.HasSignedInUsers)
        {
            _navigation.Reset(Route.Login);
            return;
        }

        UpdateRuntimeSurfaces();
        _navigation.Navigate(Route.AppKiller);
    }

    private void OpenSettings()
    {
        RefreshSettingsState();
        _settingsView.ShowSettingsHub();
        _navigation.Navigate(Route.Settings);
    }

    private void OpenSettings(SettingsPage page)
    {
        RefreshSettingsState();
        _navigation.Navigate(Route.Settings);
        _settingsView.OpenSettingsPage(page);
    }

    private void CloseSettings()
    {
        CancelShortcutRecording(showMessage: false);
        _navigation.GoBack();
    }

    private void RefreshSettingsState()
    {
        _settingsView.SetState(GetPrimaryLocalProfile(), _controllerShortcuts.LoadOrCreate());
    }

    private LocalProfile? GetPrimaryLocalProfile()
    {
        var grevId = _session.PrimaryUser?.GrevId;
        if (string.IsNullOrWhiteSpace(grevId))
        {
            return null;
        }

        return _profiles.FirstOrDefault(profile =>
            string.Equals(profile.GrevId, grevId, StringComparison.OrdinalIgnoreCase));
    }

    private async Task SaveDisplayNameAsync(string displayName)
    {
        var profile = GetPrimaryLocalProfile();
        if (profile is null)
        {
            _settingsView.ShowAccountStatus("A local Primary User is required to edit Display Name.");
            return;
        }

        try
        {
            var updated = await _profileService.UpdateDisplayNameAsync(profile.GrevId, displayName);
            _profiles = await _profileService.GetProfilesAsync();
            _session.UpdateDisplayName(updated.GrevId, updated.DisplayName);
            RefreshSettingsState();
            _settingsView.ShowAccountStatus(
                $"Display Name changed to {updated.DisplayName}. Username @{updated.Username} and GrevID {updated.GrevId} were not changed.",
                closeEditor: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _settingsView.ShowAccountStatus(ex.Message);
        }
    }

    private void BeginShortcutRecording(ShortcutRecordRequest request)
    {
        _pendingShortcutRecord = request;
        _settingsView.BeginCapture(request.Action, request.ExistingBindingId is not null);
        _controllerInput.BeginShortcutCapture();
    }

    private void CompleteShortcutRecording(ControllerShortcutCaptureEventArgs capture)
    {
        var request = _pendingShortcutRecord;
        _pendingShortcutRecord = null;
        if (request is null)
        {
            return;
        }

        var configuration = _controllerShortcuts.LoadOrCreate();
        var bindings = configuration.Bindings.ToList();

        if (request.ExistingBindingId is not null)
        {
            var index = bindings.FindIndex(binding =>
                string.Equals(binding.Id, request.ExistingBindingId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                _settingsView.EndCapture("That shortcut no longer exists. Nothing was changed.");
                return;
            }

            bindings[index] = bindings[index] with { Buttons = capture.Buttons };
        }
        else
        {
            var prefix = request.Action == ControllerShortcutAction.ReturnHome ? "return-home" : "overlay";
            var hold = request.Action == ControllerShortcutAction.ReturnHome ? 700 : 450;
            bindings.Add(new ControllerShortcutBinding(
                $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)],
                request.Action,
                capture.Buttons,
                hold));
        }

        SaveShortcutConfiguration(
            new ControllerShortcutConfiguration(configuration.Version, bindings),
            $"Saved {SettingsView.FormatButtons(capture.Buttons)} from Controller {capture.ControllerIndex + 1}.");
        _settingsView.EndCapture(ShortcutStatusMessage);
    }

    private string ShortcutStatusMessage { get; set; } = string.Empty;

    private void RemoveShortcut(string bindingId)
    {
        var configuration = _controllerShortcuts.LoadOrCreate();
        var bindings = configuration.Bindings
            .Where(binding => !string.Equals(binding.Id, bindingId, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (bindings.Length == configuration.Bindings.Count)
        {
            _settingsView.ShowShortcutStatus("That shortcut no longer exists.");
            return;
        }

        SaveShortcutConfiguration(
            new ControllerShortcutConfiguration(configuration.Version, bindings),
            "Shortcut removed.");
    }

    private void AdjustShortcutHold(ShortcutHoldAdjustment adjustment)
    {
        var configuration = _controllerShortcuts.LoadOrCreate();
        var bindings = configuration.Bindings.ToList();
        var index = bindings.FindIndex(binding =>
            string.Equals(binding.Id, adjustment.BindingId, StringComparison.OrdinalIgnoreCase));

        if (index < 0)
        {
            _settingsView.ShowShortcutStatus("That shortcut no longer exists.");
            return;
        }

        var newHold = Math.Clamp(bindings[index].HoldMilliseconds + adjustment.DeltaMilliseconds, 0, 5000);
        bindings[index] = bindings[index] with { HoldMilliseconds = newHold };

        SaveShortcutConfiguration(
            new ControllerShortcutConfiguration(configuration.Version, bindings),
            $"Hold time changed to {newHold} ms.");
    }

    private void ResetShortcuts()
    {
        SaveShortcutConfiguration(
            ControllerShortcutService.CreateDefaults(),
            "Controller system shortcuts reset to the Grevstation defaults.");
    }

    private void SaveShortcutConfiguration(ControllerShortcutConfiguration configuration, string successMessage)
    {
        try
        {
            _controllerShortcuts.Save(configuration);
            _controllerInput.ReloadShortcuts();
            RefreshSettingsState();
            ShortcutStatusMessage = successMessage;
            _settingsView.ShowShortcutStatus(successMessage);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            ShortcutStatusMessage = ex.Message;
            _settingsView.ShowShortcutStatus(ex.Message);
        }
    }

    private void CancelShortcutRecording(bool showMessage = true)
    {
        if (!_controllerInput.IsCapturingShortcut && _pendingShortcutRecord is null)
        {
            return;
        }

        _controllerInput.CancelShortcutCapture();
        _pendingShortcutRecord = null;
        if (showMessage)
        {
            _settingsView.EndCapture("Shortcut recording cancelled.");
        }
    }

    private void ShortcutRecordingTimedOut()
    {
        _pendingShortcutRecord = null;
        _settingsView.EndCapture("No combination was recorded. Recording timed out after 15 seconds.");
    }

    private void HandleSystemShortcut(ControllerShortcutEventArgs shortcut)
    {
        if (IsStoreModalOpen || IsPowerMenuOpen)
        {
            return;
        }

        switch (shortcut.Action)
        {
            case ControllerShortcutAction.ReturnHome:
                BringGrevstationToFront();
                break;
            case ControllerShortcutAction.Overlay:
                OpenOverlay();
                break;
        }
    }

    private void OpenOverlay()
    {
        if (IsStoreModalOpen || IsPowerMenuOpen)
        {
            return;
        }

        var active = _runtimeSessions.GetActiveSessions();
        var foreground = _runtimeSessions.GetForegroundSession();
        if (foreground is null && _foregroundLaunchSessionId.HasValue)
        {
            foreground = active.FirstOrDefault(session => session.LaunchSessionId == _foregroundLaunchSessionId.Value);
        }

        _overlayWindow.Open(active, foreground);
    }

    private async Task LaunchInstalledAppAsync(InstalledAppEntry entry)
    {
        try
        {
            var grevId = _session.PrimaryUser?.GrevId;
            if (!string.IsNullOrWhiteSpace(grevId))
                await PrepareCloudSaveForLaunchAsync(grevId, entry.Manifest.Definition.AppId, entry.Manifest.Definition.Name);
            var package = _grevStoreCatalog.Find(entry.Manifest.Definition.AppId);
            var keepShellHidden = package?.EffectiveRuntimePolicy.ReturnBehavior ==
                                  AppWindowReturnBehavior.KeepShellHidden;
            var launched = await _runtimeSessions.LaunchAsync(entry, _session, keepShellHidden);
            _foregroundLaunchSessionId = launched.LaunchSessionId;
            _installedLibraryView.ShowLaunchStarted(launched);
            PlayUiSound(ShellSound.Confirm);
            UpdateRuntimeSurfaces();
            Hide();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            _installedLibraryView.ShowLaunchError(ex.Message);
            PlayUiSound(ShellSound.Error);
        }
    }

    private void SwitchToSession(Guid launchSessionId)
    {
        _overlayWindow.Dismiss();
        if (!_runtimeSessions.SwitchTo(launchSessionId))
        {
            RestoreWindowWithoutChangingRoute();
            return;
        }

        _foregroundLaunchSessionId = launchSessionId;
        Hide();
    }

    private void RequestCloseSession(Guid launchSessionId)
    {
        _ = _runtimeSessions.RequestClose(launchSessionId);
        UpdateRuntimeSurfaces();
    }

    private void ForceCloseSession(Guid launchSessionId)
    {
        _ = _runtimeSessions.ForceClose(launchSessionId);
        UpdateRuntimeSurfaces();
    }

    private void HandleRuntimeSessionEnded(LaunchSessionSnapshot snapshot)
    {
        var package = _grevStoreCatalog.Find(snapshot.AppId);
        if (package is not null)
        {
            try
            {
                // Some native apps can recreate their Run entry while open. Re-assert Grevstation's
                // opt-in launch policy whenever a managed session finishes.
                WindowsAppStartupPolicy.DisableFor(package);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not remove {package.App.AppId} Windows startup entry: {ex.Message}");
            }
        }

        UpdateRuntimeSurfaces();

        if (_foregroundLaunchSessionId != snapshot.LaunchSessionId)
        {
            return;
        }

        _foregroundLaunchSessionId = null;
        _overlayWindow.Dismiss();
        RestoreWindowWithoutChangingRoute();
    }

    /// <summary>
    /// Home's My Profile tile. Guests have no permanent GrevID and therefore no profile page, so
    /// the tile reports that on Home instead of navigating to an empty route.
    /// </summary>
    /// <summary>
    /// Home's Add a Game tile. OpenGameAdd reports its own refusal on the library page, which is
    /// not where the user is standing when they start from Home, so the guard is repeated here to
    /// put the message on the surface that was actually used.
    /// </summary>
    private void AddGameFromDashboard()
    {
        if (_session.PrimaryUser?.GrevId is null)
        {
            _dashboardView.ShowStatus("A persistent Primary GrevID is required to add individual games.");
            return;
        }

        OpenGameAdd();
    }

    private void OpenPrimaryUserProfile()
    {
        var primary = _session.PrimaryUser;
        if (primary?.GrevId is null)
        {
            _dashboardView.ShowStatus("Sign in with a permanent Grevstation account to open a profile.");
            return;
        }

        OpenProfileView(primary.SessionId);
    }

    private void OpenSessionLobby()
    {
        _loginView.ClearStatus();
        RefreshSessionSurfaces();
        _navigation.Navigate(Route.Login);
    }

    private void CloseSessionLobby()
    {
        _loginView.ClearStatus();
        if (!_navigation.GoBack())
        {
            _navigation.Reset(Route.Dashboard);
        }
    }

    private bool HasPersistentProfiles => _profiles.Any(profile => !profile.IsBuiltInGuest);

    private void OpenCreateProfile()
    {
        _createProfileView.Reset(firstProfile: !HasPersistentProfiles);
        _navigation.Navigate(Route.CreateProfile);
    }

    private void BeginProfileManagementSignIn()
    {
        _profileManagementSignInPending = true;
        _loginView.BeginAdminManagementSignIn();
    }

    private async Task CreateProfileAsync(CreateProfileRequest request, int? controllerIndex)
    {
        LocalProfile created;
        try
        {
            created = await _profileService.CreateAsync(request.Username, request.Role);
            _profiles = await _profileService.GetProfilesAsync();
            RefreshSessionSurfaces();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _createProfileView.ShowError(ex.Message);
            return;
        }

        if (request.LinkGrevDad)
        {
            _createProfileView.ShowGrevDadStep(created, startLinking: true);
        }
        else
        {
            FinishOnboarding(created, controllerIndex);
        }
    }

    private async Task SkipGrevDadOnboardingAsync(LocalProfile profile, int? controllerIndex)
    {
        await _grevDad.CancelOnboardingLinkAsync(profile);
        FinishOnboarding(profile, controllerIndex);
    }

    /// <summary>
    /// Ends account creation. The very first account on a PC is signed straight in (on the
    /// controller that finished setup) because there is nobody else to choose; any later account
    /// returns to Who's Playing, where the existing sign-in, password and player rules apply.
    /// </summary>
    private void FinishOnboarding(LocalProfile profile, int? controllerIndex)
    {
        var current = _profiles.FirstOrDefault(item => string.Equals(item.GrevId, profile.GrevId, StringComparison.OrdinalIgnoreCase)) ?? profile;
        var onlyAccount = _profiles.Count(item => !item.IsBuiltInGuest) == 1;
        ReturnToLogin();
        if (onlyAccount && !_session.HasSignedInUsers && !_profileManagementSignInPending && !current.HasControllerPassword)
        {
            SignInLocal(new ProfileSignInRequest(current, controllerIndex));
        }
        else
        {
            _loginView.ShowStatus($"{current.DisplayName} is ready. Choose it to sign in.");
        }
    }

    private void ReturnToLogin()
    {
        if (!_navigation.GoBack())
        {
            _navigation.Reset(Route.Login);
        }

        RefreshSessionSurfaces();
    }

    private void Logout()
    {
        CancelShortcutRecording(showMessage: false);
        _loginView.ClearStatus();
        _profileManagementSignInPending = false;
        _loginView.EndAdminManagementSignIn();
        _session.SignOutAll();
        _navigation.Reset(Route.Login);
    }

    private void RefreshSessionSurfaces()
    {
        _loginView.Refresh(_profiles, _session, _controllers);
        _dashboardView.SetSession(_session);
        UpdateControllerHeader();
    }

    private void UpdateRuntimeSurfaces()
    {
        var active = _runtimeSessions.GetActiveSessions();
        _dashboardView.SetRunningCount(active.Count);
        _runningAppsView.SetSessions(active);
        _appKillerView.SetSessions(active);
        _overlayWindow.Refresh(active);
    }

    private void ShowRoute(Route route)
    {
        if (route != Route.Dashboard) ShowDashboardBackground(null);
        switch (route)
        {
            case Route.FirstRunSetup:
                RouteHost.Content = _firstRunSetupView;
                break;
            case Route.Login:
                RouteHost.Content = _loginView;
                break;
            case Route.CreateProfile:
                RouteHost.Content = _createProfileView;
                break;
            case Route.Dashboard:
                RouteHost.Content = _dashboardView;
                break;
            case Route.InstalledLibrary:
                RouteHost.Content = _installedLibraryView;
                break;
            case Route.RunningApps:
                RouteHost.Content = _runningAppsView;
                break;
            case Route.AppKiller:
                RouteHost.Content = _appKillerView;
                break;
            case Route.Settings:
                RouteHost.Content = _settingsView;
                break;
            default:
                // Newer route integrations own their own UserControl rendering. Do not briefly
                // replace them with Login; the shell-level navigation pass handles final focus.
                return;
        }
    }

    private readonly DashboardArtworkLoader _dashboardArtworkLoader = new();
    private CancellationTokenSource? _dashboardArtworkCancellation;

    private async void ShowDashboardBackground(string? path)
    {
        _dashboardArtworkCancellation?.Cancel();
        _dashboardArtworkCancellation?.Dispose();
        var request = new CancellationTokenSource();
        _dashboardArtworkCancellation = request;
        var token = request.Token;
        DashboardArtworkBackground.BeginAnimation(OpacityProperty, null);
        if (!_shellMotionSettings.DashboardBackgroundsEnabled || _navigation.Current != Route.Dashboard || string.IsNullOrWhiteSpace(path))
        {
            var hide = new System.Windows.Media.Animation.DoubleAnimation(DashboardArtworkBackground.Opacity, 0, TimeSpan.FromMilliseconds(140));
            hide.Completed += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                DashboardArtworkBackground.Source = null;
                DashboardArtworkBackground.Visibility = Visibility.Collapsed;
            };
            DashboardArtworkBackground.BeginAnimation(OpacityProperty, hide);
            return;
        }
        try
        {
            var image = await _dashboardArtworkLoader.LoadAsync(path, token);
            if (token.IsCancellationRequested || _navigation.Current != Route.Dashboard || !_shellMotionSettings.DashboardBackgroundsEnabled) return;
            DashboardArtworkBackground.Source = image;
            DashboardArtworkBackground.Visibility = Visibility.Visible;
            DashboardArtworkBackground.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, .20, TimeSpan.FromMilliseconds(240)));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            if (!token.IsCancellationRequested) DashboardArtworkBackground.Visibility = Visibility.Collapsed;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_startupIntroPlaying)
        {
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox && e.Key != Key.Escape)
        {
            return;
        }

        var action = KeyboardRemoteInputMapper.Map(e.Key);

        if (action is null)
        {
            return;
        }

        if(_navigation.Current==Route.Login && Keyboard.FocusedElement is Button profileButton && _loginView.MoveProfileFocus(action.Value,profileButton))
        { e.Handled=true;return; }
        HandleInput(action.Value, controllerIndex: null);
        e.Handled = true;
    }

    private void HandleInput(InputAction action, int? controllerIndex)
    {
        // In the background the shell is not on screen, so presses belong to whatever is. Only
        // the Return Home shortcut (handled separately) brings Grevstation back.
        if (_startupIntroPlaying)
        {
            TrySkipStartupIntro();
            return;
        }

        if (_backgroundMode)
        {
            return;
        }

        if (_storeInstallBusy)
        {
            return;
        }

        if (ResumeControllerFocus(action))
        {
            // That press found the player's place again rather than moving away from it.
            PlayUiSound(ShellSound.Navigate);
            NoteShellInput();
            return;
        }

        HandlePresentationInputFeedback(action, controllerIndex);
        NoteShellInput();

        if (IsUpdatePromptOpen)
        {
            switch (action)
            {
                case InputAction.Up: MoveFocus(FocusNavigationDirection.Up); break;
                case InputAction.Down: MoveFocus(FocusNavigationDirection.Down); break;
                case InputAction.Left: MoveFocus(FocusNavigationDirection.Left); break;
                case InputAction.Right: MoveFocus(FocusNavigationDirection.Right); break;
                case InputAction.Accept: ActivateFocusedControl(controllerIndex); break;
                case InputAction.Back: CloseUpdatePrompt(rememberLater: true); break;
            }
            return;
        }

        if (IsStartupChoicePromptOpen)
        {
            switch (action)
            {
                case InputAction.Left: MoveFocus(FocusNavigationDirection.Left); break;
                case InputAction.Right: MoveFocus(FocusNavigationDirection.Right); break;
                case InputAction.Accept: ActivateFocusedControl(controllerIndex); break;
                case InputAction.Back: AnswerStartupChoice(false); break;
            }
            return;
        }

        if (IsPlayInvitePromptOpen)
        {
            switch (action)
            {
                case InputAction.Left: MoveFocus(FocusNavigationDirection.Left); break;
                case InputAction.Right: MoveFocus(FocusNavigationDirection.Right); break;
                case InputAction.Accept: ActivateFocusedControl(controllerIndex); break;
                case InputAction.Back: DeclinePlayInvite(); break;
            }
            return;
        }

        if (GetOpenControllerKeyboard() is { } controllerKeyboard)
        {
            controllerKeyboard.HandleControllerInput(action);
            return;
        }

        if (IsPowerMenuOpen)
        {
            switch (action)
            {
                case InputAction.Up:
                    MoveFocus(FocusNavigationDirection.Up);
                    break;
                case InputAction.Down:
                    MoveFocus(FocusNavigationDirection.Down);
                    break;
                case InputAction.Left:
                    MoveFocus(FocusNavigationDirection.Left);
                    break;
                case InputAction.Right:
                    MoveFocus(FocusNavigationDirection.Right);
                    break;
                case InputAction.Accept:
                    ActivateFocusedControl(controllerIndex);
                    break;
                case InputAction.Back:
                    ClosePowerMenu();
                    break;
            }
            return;
        }

        if (_overlayWindow.IsOpen)
        {
            _overlayWindow.HandleControllerInput(action);
            return;
        }

        if(_navigation.Current==Route.GrevDadWeb && _grevDad.HandleWebInput(action)) return;

        // Home moves like a console dashboard: left and right run through every tile row by row,
        // up and down jump between rows keeping your place.
        if (_navigation.Current == Route.Dashboard && action is InputAction.Up or InputAction.Down or InputAction.Left or InputAction.Right &&
            _dashboardView.TryMoveHomeFocus(action switch
            {
                InputAction.Up => FocusNavigationDirection.Up,
                InputAction.Down => FocusNavigationDirection.Down,
                InputAction.Left => FocusNavigationDirection.Left,
                _ => FocusNavigationDirection.Right
            }))
            return;

        switch (action)
        {
            case InputAction.Up:
                MoveFocus(FocusNavigationDirection.Up);
                break;
            case InputAction.Down:
                MoveFocus(FocusNavigationDirection.Down);
                break;
            case InputAction.Left:
                MoveFocus(FocusNavigationDirection.Left);
                break;
            case InputAction.Right:
                MoveFocus(FocusNavigationDirection.Right);
                break;
            case InputAction.Accept:
                ActivateFocusedControl(controllerIndex);
                break;
            case InputAction.Back:
                HandleBack();
                break;
        }
    }

    private void HandleBack()
    {
        switch (_navigation.Current)
        {
            case Route.FirstRunSetup:
                _firstRunSetupView.HandleBack();
                break;
            case Route.Dashboard:
                break;
            case Route.CreateProfile:
                ReturnToLogin();
                break;
            case Route.Settings:
                if(!_settingsView.TryReturnToSettingsHub())CloseSettings();
                break;
            case Route.Login:
                if (_session.HasSignedInUsers)
                {
                    CloseSessionLobby();
                }
                break;
            default:
                _navigation.GoBack();
                break;
        }
    }

    private static void MoveFocus(FocusNavigationDirection direction)
    {
        if (Keyboard.FocusedElement is UIElement focused)
        {
            focused.MoveFocus(new TraversalRequest(direction));
        }
    }

    private void ActivateFocusedControl(int? controllerIndex)
    {
        // A tick box (or any toggle) flips with A, the same as Space does with a keyboard.
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ToggleButton { IsEnabled: true } toggle)
        {
            toggle.IsChecked = toggle.IsChecked != true;
            PlayUiSound(ShellSound.Select);
            return;
        }

        if (Keyboard.FocusedElement is not Button button || !button.IsEnabled)
        {
            return;
        }

        _loginView.ActivationControllerIndex = controllerIndex;
        try
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        }
        finally
        {
            _loginView.ActivationControllerIndex = null;
        }
    }

    private void FocusFirstButton()
    {
        if (GetOpenControllerKeyboard() is { } controllerKeyboard)
        {
            controllerKeyboard.FocusInitial();
            return;
        }

        var firstButton = FindVisualChildren<Button>(RouteHost)
            .FirstOrDefault(button => button.IsVisible && button.IsEnabled && button.Focusable);

        firstButton?.Focus();
    }

    private ControllerQwertyKeyboard? GetOpenControllerKeyboard() =>
        FindVisualChildren<ControllerQwertyKeyboard>(RouteHost)
            .FirstOrDefault(keyboard => keyboard.IsOpen);

    private void UpdateControllerStatus(ControllerConnectionEventArgs change)
    {
        var wasConnected = _controllers[change.ControllerIndex];
        _controllers[change.ControllerIndex] = change.IsConnected;
        if (wasConnected != change.IsConnected) PlayUiSound(change.IsConnected ? ShellSound.ControllerConnected : ShellSound.ControllerDisconnected);
        RefreshSessionSurfaces();
    }

    private void UpdateControllerHeader()
    {
        ProfileBubbleButton.Visibility = _session.HasSignedInUsers
            ? Visibility.Visible
            : Visibility.Collapsed;
        HeaderPlayersPanel.Children.Clear();

        if (!_session.HasSignedInUsers)
        {
            return;
        }

        foreach (var user in _session.SignedInUsers)
        {
            HeaderPlayersPanel.Children.Add(CreateHeaderPlayerBadge(user));
        }
    }

    private UIElement CreateHeaderPlayerBadge(SessionUser user)
    {
        var profile = string.IsNullOrWhiteSpace(user.GrevId)
            ? null
            : _profiles.FirstOrDefault(candidate =>
                string.Equals(candidate.GrevId, user.GrevId, StringComparison.OrdinalIgnoreCase));
        var assignedControllers = _session.GetControllersForUser(user.SessionId);
        var hasAssignedController = assignedControllers.Count > 0;
        var hasConnectedAssignedController = assignedControllers.Any(index =>
            index >= 0 && index < _controllers.Length && _controllers[index]);
        var roleBrush = GetProfileRoleBrush(user.Role);

        var controllerHost = new Grid
        {
            Width = 26,
            Height = 32,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        controllerHost.Children.Add(new TextBlock
        {
            Text = "🎮",
            FontFamily = new FontFamily("Segoe UI Symbol"),
            FontSize = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = hasConnectedAssignedController
                ? (Brush)FindResource("AccentBrush")
                : new SolidColorBrush(Color.FromRgb(91, 98, 112)),
            Opacity = hasConnectedAssignedController ? 1d : 0.55d
        });

        if (!hasAssignedController)
        {
            controllerHost.Children.Add(new TextBlock
            {
                Text = "╳",
                FontFamily = new FontFamily("Segoe UI Symbol"),
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(224, 82, 94)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var content = new Grid
        {
            Height = 34,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        content.Children.Add(controllerHost);

        var avatar = CreateHeaderAvatar(profile, user, 32, roleBrush);
        Grid.SetColumn(avatar, 1);
        content.Children.Add(avatar);

        var displayName = new TextBlock
        {
            Text = user.DisplayName,
            MaxWidth = 128,
            Margin = new Thickness(8, 0, 0, 0),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetColumn(displayName, 2);
        content.Children.Add(displayName);

        return new Border
        {
            MinWidth = 142,
            MaxWidth = 202,
            Height = 42,
            Padding = new Thickness(7, 3, 9, 3),
            Margin = new Thickness(0, 0, 6, 0),
            CornerRadius = new CornerRadius(17),
            Background = user.IsPrimary
                ? new SolidColorBrush(Color.FromRgb(31, 40, 58))
                : new SolidColorBrush(Color.FromRgb(18, 23, 33)),
            BorderBrush = roleBrush,
            BorderThickness = new Thickness(1.5),
            Effect = CreateHeaderRoleEffect(user.Role, roleBrush.Color),
            VerticalAlignment = VerticalAlignment.Center,
            Child = content
        };
    }

    private Border CreateHeaderAvatar(LocalProfile? profile, SessionUser user, double size, SolidColorBrush roleBrush)
    {
        var imageSource = profile is null ? null : ProfileAvatarCatalog.TryLoadCustomImage(profile);
        var host = new Grid();

        if (imageSource is not null)
        {
            host.Children.Add(new Image
            {
                Source = imageSource,
                Stretch = Stretch.UniformToFill,
                Clip = new EllipseGeometry(new Point(size / 2, size / 2), size / 2, size / 2)
            });
        }
        else
        {
            host.Children.Add(new TextBlock
            {
                Text = profile is null
                    ? ProfileAvatarCatalog.GetDisplayGlyph(ProfileAvatarCatalog.DefaultKey, user.DisplayName)
                    : ProfileAvatarCatalog.GetDisplayGlyph(profile.AvatarKey, profile.DisplayName),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(Color.FromRgb(31, 40, 58)),
            BorderBrush = roleBrush,
            BorderThickness = new Thickness(1.25),
            ClipToBounds = true,
            Child = host
        };
    }

    private SolidColorBrush GetProfileRoleBrush(AccountRole role) =>
        (SolidColorBrush)FindResource(role switch
        {
            AccountRole.Admin => "AdminRoleBrush",
            AccountRole.Standard => "StandardRoleBrush",
            _ => "GuestRoleBrush"
        });

    private static DropShadowEffect? CreateHeaderRoleEffect(AccountRole role, Color color) => role switch
    {
        AccountRole.Admin => new DropShadowEffect
        {
            Color = color,
            BlurRadius = 14,
            ShadowDepth = 0,
            Opacity = 0.58
        },
        AccountRole.Standard => new DropShadowEffect
        {
            Color = color,
            BlurRadius = 7,
            ShadowDepth = 0,
            Opacity = 0.18
        },
        _ => null
    };

    private void ShellBack_Click(object sender, RoutedEventArgs e) => HandleBack();

    private void ShellSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void BringGrevstationToFront()
    {
        if (IsStoreModalOpen || IsPowerMenuOpen)
        {
            return;
        }

        CancelShortcutRecording(showMessage: false);
        _overlayWindow.Dismiss();
        _foregroundLaunchSessionId = null;
        _navigation.Reset(_session.HasSignedInUsers ? Route.Dashboard : Route.Login);
        RestoreWindowWithoutChangingRoute();
        AnimateReturnHome();
    }

    private void RestoreWindowWithoutChangingRoute()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Maximized;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(FocusFirstButton));
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
