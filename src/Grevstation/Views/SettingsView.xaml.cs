using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Grevstation.Input;
using Grevstation.Machine;
using Grevstation.Presentation;
using Grevstation.Profiles;

namespace Grevstation.Views;

public sealed record ShortcutRecordRequest(ControllerShortcutAction Action, string? ExistingBindingId);
public sealed record ShortcutHoldAdjustment(string BindingId, int DeltaMilliseconds);

public partial class SettingsView : UserControl
{
    private static readonly IReadOnlyDictionary<string, string[]> SettingsPreviewCatalog =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["settings-account"] = ["Display name", "Username and GrevID", "Profile identity"],
            ["settings-controller"] = ["Controllers and living-room remotes", "Return Home shortcuts", "Grev Overlay shortcuts", "Hold duration", "Reset shortcuts"],
            ["settings-audio"] = ["Master volume", "Mute", "Output device", "Interface sounds", "Startup sound", "Intro voice", "Sound volume"],
            ["settings-display"] = ["Resolution", "Refresh rate", "Display mode confirmation"],
            ["settings-connections"] = ["Wi-Fi status", "Wi-Fi networks", "Join new networks", "Bluetooth devices", "Refresh connections"],
            ["settings-system"] = ["Machine and Windows", ".NET runtime", "Storage", "Connected controllers"],
            ["settings-game-scan"] = ["Scan a folder for games", "Add new games automatically", "Automatic console detection", "Box art download"],
            ["settings-theme"] = ["Screen and Return Home transitions", "Overlay and modal motion", "Tile and button feedback", "Ambient background", "Controller vibration", "Animation speed", "Preview intro"],
            ["settings-power"] = ["Sleep", "Restart", "Shut down", "Power confirmation", "Start with Windows"],
            ["settings-updates"] = ["Current version", "Check for updates", "Update now", "Install updates at night", "What's new"],
            ["settings-system-files"] = ["PlayStation 2 BIOS", "PS3 and Vita firmware", "Xbox system files", "Wii U and 3DS keys", "Scan this PC and USB drives"]
        };

    private readonly SystemStatusService _systemStatusService = new();
    private readonly ControllerHardwareService _controllerHardwareService = new();
    private readonly SystemPowerService _systemPowerService = new();
    private LocalProfile? _profile;
    private ControllerShortcutConfiguration _shortcuts = ControllerShortcutService.CreateDefaults();
    private SystemPowerAction? _pendingPowerAction;
    private DateTimeOffset _pendingPowerExpiresAt;
    private IReadOnlyDictionary<string, ResolvedDashboardTile> _tilePresentations =
        new Dictionary<string, ResolvedDashboardTile>(StringComparer.OrdinalIgnoreCase);
    private ShellMotionSettings _motionSettings = new();
    // Clears an armed power action when its confirmation window ends, so the button never keeps
    // saying CONFIRM after a second press would only re-arm it.
    private readonly System.Windows.Threading.DispatcherTimer _powerConfirmationTimer = new() { Interval = TimeSpan.FromSeconds(8) };

    public event EventHandler? BackRequested;
    public event EventHandler? ManageThemesRequested;
    public event Action<string>? SaveDisplayNameRequested;
    public event Action<ShortcutRecordRequest>? RecordShortcutRequested;
    public event Action<string>? RemoveShortcutRequested;
    public event Action<ShortcutHoldAdjustment>? AdjustShortcutHoldRequested;
    public event EventHandler? ResetShortcutsRequested;
    public event EventHandler? CancelShortcutCaptureRequested;
    public event Action<ShellMotionSettings>? MotionSettingsChanged;
    public event EventHandler? StartupIntroPreviewRequested;
    public event EventHandler? ScanDirectoryRequested;
    public event EventHandler? UpdateCheckRequested;
    public event EventHandler? UpdateInstallRequested;
    public event EventHandler? UpdateAutoInstallToggled;

    public void SetUpdateState(UpdateViewState state)
    {
        UpdateCurrentVersionText.Text = $"Grevstation {state.CurrentVersion}";
        UpdateStatusText.Text = state.Status;
        UpdateLastCheckedText.Text = state.LastChecked;
        UpdateNowButton.IsEnabled = state.CanInstall;
        UpdateCheckButton.IsEnabled = !state.Busy;
        UpdateAutoButton.Content = state.InstallAutomatically ? "Install updates at night: On" : "Install updates at night: Off";
        UpdateNotesPanel.Visibility = string.IsNullOrWhiteSpace(state.Notes) ? Visibility.Collapsed : Visibility.Visible;
        UpdateNotesText.Text = state.Notes;
    }

    private void UpdateCheck_Click(object sender, RoutedEventArgs e) => UpdateCheckRequested?.Invoke(this, EventArgs.Empty);
    private void UpdateNow_Click(object sender, RoutedEventArgs e) => UpdateInstallRequested?.Invoke(this, EventArgs.Empty);
    private void UpdateAuto_Click(object sender, RoutedEventArgs e) => UpdateAutoInstallToggled?.Invoke(this, EventArgs.Empty);

    public SettingsView()
    {
        InitializeComponent();
        DisplayNameKeyboardOverlay.Completed += value => SaveDisplayNameRequested?.Invoke(value);
        DisplayNameKeyboardOverlay.Closed += (_, _) => Dispatcher.BeginInvoke(new Action(() => EditDisplayNameButton.Focus()));
        InitializeWifiJoin();
        RenderSettingsHubTiles();
        _powerConfirmationTimer.Tick += (_, _) => ResetPowerConfirmation();
        AddHandler(Keyboard.GotKeyboardFocusEvent,new KeyboardFocusChangedEventHandler(Settings_GotKeyboardFocus),true);
        ShowSettingsHub();
    }

    public void SetTilePresentations(IReadOnlyDictionary<string, ResolvedDashboardTile> presentations)
    {
        _tilePresentations = presentations;
        RenderSettingsHubTiles();
    }

    private void RenderSettingsHubTiles()
    {
        foreach (var button in new[]
                 {
                     AccountSectionButton, ControllerShortcutsSectionButton, AudioSectionButton,
                     DisplaySectionButton, ConnectionsSectionButton, SystemStatusSectionButton,
                     GameScanSectionButton, ThemeMotionSectionButton, PowerSectionButton, UpdatesSectionButton, SystemFilesSectionButton
                 })
        {
            if (button.Tag is not string id) continue;
            ShellTileMotion.Attach(button);
            var definition = DashboardTileCatalog.Get(id);
            var tile = _tilePresentations.TryGetValue(id, out var resolved)
                ? resolved
                : new ResolvedDashboardTile(id, definition.Name, definition.Detail, definition.Color, null, definition.IconAsset, false);
            button.Padding = new Thickness(0);
            button.Content = !string.IsNullOrWhiteSpace(tile.TileMediaPath)
                ? AppArtworkFactory.CreateFullTile(tile.TileMediaPath, tile.TileColor, 285, 145)
                : AppArtworkFactory.CreateTile(tile.DisplayName, tile.IconAsset, tile.TileColor);
            button.ToolTip = $"{tile.DisplayName} • {tile.Detail}";
        }
    }

    public void SetMotionSettings(ShellMotionSettings settings)
    {
        _motionSettings = settings;
        ScreenTransitionsButton.Content = $"Screen transitions: {(settings.ScreenTransitionsEnabled ? "On" : "Off")}";
        StartupIntroButton.Content = $"Startup intro: {(settings.StartupIntroEnabled ? "On" : "Off")}";
        OverlayTransitionsButton.Content = $"Overlay transitions: {(settings.OverlayTransitionsEnabled ? "On" : "Off")}";
        ReturnHomeTransitionButton.Content = $"Return Home transition: {(settings.ReturnHomeTransitionEnabled ? "On" : "Off")}";
        TileFocusAnimationButton.Content = $"Tile focus animation: {(settings.TileFocusAnimationEnabled ? "On" : "Off")}";
        TileHoverEffectsButton.Content = $"Tile hover effects: {(settings.TileHoverEffectsEnabled ? "On" : "Off")}";
        TileRevealAnimationButton.Content = $"Tile reveal animation: {(settings.TileRevealAnimationEnabled ? "On" : "Off")}";
        ModalTransitionsButton.Content = $"Modal transitions: {(settings.ModalTransitionsEnabled ? "On" : "Off")}";
        AmbientBackgroundButton.Content = $"Ambient background: {(settings.AmbientBackgroundEnabled ? "On" : "Off")}";
        DashboardBackgroundsButton.Content = $"Selected app backgrounds: {(settings.DashboardBackgroundsEnabled ? "On" : "Off")}";
        ButtonPressFeedbackButton.Content = $"Button press feedback: {(settings.ButtonPressFeedbackEnabled ? "On" : "Off")}";
        UiSoundsButton.Content = $"UI sounds: {(settings.UiSoundsEnabled ? "On" : "Off")}";
        StartupSoundButton.Content = $"Startup sound: {(settings.StartupSoundEnabled ? "On" : "Off")}";
        IntroVoiceButton.Content = $"Intro voice: {(settings.IntroVoiceEnabled ? "On" : "Off")}";
        UiSoundVolumeButton.Content = $"Sound volume: {settings.UiSoundVolumePercent}%";
        ControllerVibrationButton.Content = $"Controller vibration: {(settings.ControllerVibrationEnabled ? "On" : "Off")}";
        AnimationSpeedButton.Content = $"Animation speed: {settings.AnimationSpeed}";
        VibrationStrengthButton.Content = $"Vibration strength: {settings.VibrationStrength}";
    }

    public void ShowMotionStatus(string message) => MotionSettingsStatusText.Text = InterfaceSoundStatusText.Text = message;

    private void ScreenTransitions_Click(object sender, RoutedEventArgs e)
    {
        var next = _motionSettings with { ScreenTransitionsEnabled = !_motionSettings.ScreenTransitionsEnabled };
        SetMotionSettings(next);
        MotionSettingsChanged?.Invoke(next);
    }

    private void StartupIntro_Click(object sender, RoutedEventArgs e)
    {
        var next = _motionSettings with { StartupIntroEnabled = !_motionSettings.StartupIntroEnabled };
        SetMotionSettings(next);
        MotionSettingsChanged?.Invoke(next);
    }

    private void OverlayTransitions_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { OverlayTransitionsEnabled = !_motionSettings.OverlayTransitionsEnabled });
    private void ReturnHomeTransition_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { ReturnHomeTransitionEnabled = !_motionSettings.ReturnHomeTransitionEnabled });
    private void TileFocusAnimation_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { TileFocusAnimationEnabled = !_motionSettings.TileFocusAnimationEnabled });
    private void ManageThemes_Click(object sender, RoutedEventArgs e) => ManageThemesRequested?.Invoke(this, EventArgs.Empty);
    private void TileHoverEffects_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { TileHoverEffectsEnabled = !_motionSettings.TileHoverEffectsEnabled });
    private void TileRevealAnimation_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { TileRevealAnimationEnabled = !_motionSettings.TileRevealAnimationEnabled });
    private void ModalTransitions_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { ModalTransitionsEnabled = !_motionSettings.ModalTransitionsEnabled });
    private void AmbientBackground_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { AmbientBackgroundEnabled = !_motionSettings.AmbientBackgroundEnabled });
    private void DashboardBackgrounds_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { DashboardBackgroundsEnabled = !_motionSettings.DashboardBackgroundsEnabled });
    private void ButtonPressFeedback_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { ButtonPressFeedbackEnabled = !_motionSettings.ButtonPressFeedbackEnabled });
    private void UiSounds_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { UiSoundsEnabled = !_motionSettings.UiSoundsEnabled });
    private void StartupSound_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { StartupSoundEnabled = !_motionSettings.StartupSoundEnabled });
    private void IntroVoice_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { IntroVoiceEnabled = !_motionSettings.IntroVoiceEnabled });
    private void UiSoundVolume_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { UiSoundVolumePercent = _motionSettings.UiSoundVolumePercent >= 100 ? 10 : Math.Min(100, _motionSettings.UiSoundVolumePercent / 10 * 10 + 10) });
    private void ControllerVibration_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { ControllerVibrationEnabled = !_motionSettings.ControllerVibrationEnabled });
    private void AnimationSpeed_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { AnimationSpeed = _motionSettings.AnimationSpeed switch { ShellAnimationSpeed.Relaxed => ShellAnimationSpeed.Normal, ShellAnimationSpeed.Normal => ShellAnimationSpeed.Fast, _ => ShellAnimationSpeed.Relaxed } });
    private void VibrationStrength_Click(object sender, RoutedEventArgs e) => ChangeMotion(_motionSettings with { VibrationStrength = _motionSettings.VibrationStrength switch { ShellVibrationStrength.Low => ShellVibrationStrength.Medium, ShellVibrationStrength.Medium => ShellVibrationStrength.High, _ => ShellVibrationStrength.Low } });

    private void ChangeMotion(ShellMotionSettings next)
    {
        SetMotionSettings(next);
        MotionSettingsChanged?.Invoke(next);
    }

    private void PreviewStartupIntro_Click(object sender, RoutedEventArgs e) =>
        StartupIntroPreviewRequested?.Invoke(this, EventArgs.Empty);

    private void AnimateSettingsSurface(UIElement surface)
    {
        surface.BeginAnimation(OpacityProperty, null);
        if (!_motionSettings.ScreenTransitionsEnabled)
        {
            surface.Opacity = 1;
            return;
        }

        surface.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0.12, 1, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void ShowSettingsPreview(Button button)
    {
        if (button.Tag is not string id || !SettingsPreviewCatalog.TryGetValue(id, out var items)) return;
        var definition = DashboardTileCatalog.Get(id);
        var displayName = _tilePresentations.TryGetValue(id, out var tile) ? tile.DisplayName : definition.Name;
        SettingsPreviewTitle.Text = $"{displayName} includes";
        SettingsPreviewItems.ItemsSource = items;
    }

    private Point? _lastHubMousePoint;

    private void SettingsHubTile_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Button button) return;
        // Scrolling the hub with a controller moves the tiles under a mouse pointer that is just
        // sitting on the screen, and WPF then reports a "move" to whichever tile slid underneath.
        // Only a real pointer movement may change the preview; otherwise an idle pointer would
        // keep stealing it from the tile the controller has highlighted.
        var point = button.PointToScreen(e.GetPosition(button));
        if (_lastHubMousePoint is { } last && Math.Abs(last.X - point.X) < 1 && Math.Abs(last.Y - point.Y) < 1) return;
        _lastHubMousePoint = point;
        ShowSettingsPreview(button);
    }

    public void SetState(LocalProfile? profile, ControllerShortcutConfiguration shortcuts)
    {
        _profile = profile;
        _shortcuts = shortcuts;

        if (profile is null)
        {
            DisplayNameText.Text = "Guest / online session";
            UsernameText.Text = "No editable local Username in this session";
            GrevIdText.Text = "Local account settings require a local Primary User";
            EditDisplayNameButton.IsEnabled = false;
            if (DisplayNameKeyboardOverlay.IsOpen) DisplayNameKeyboardOverlay.Cancel();
            AccountStatusText.Text = "Switch Primary User to a local account to edit its Display Name.";
        }
        else
        {
            DisplayNameText.Text = profile.DisplayName;
            UsernameText.Text = $"Username: @{profile.Username}  •  permanent";
            GrevIdText.Text = $"GrevID: {profile.GrevId}  •  permanent";
            EditDisplayNameButton.IsEnabled = true;
            AccountStatusText.Text = "Display Name is cosmetic. Username and GrevID are not changed here.";
        }

        RenderShortcuts();
        RefreshSystemStatus();
        ResetPowerConfirmation();
    }

    public void OpenProfileEditor()
    {
        if (_profile is null)
        {
            return;
        }

        DisplayNameKeyboardOverlay.Open("Display Name", _profile.DisplayName, 50);
    }

    public void ShowAccountStatus(string message, bool closeEditor = false)
    {
        AccountStatusText.Text = message;
    }

    public void ShowShortcutStatus(string message)
    {
        ShortcutStatusText.Text = message;
    }

    public void BeginCapture(ControllerShortcutAction action, bool replacing)
    {
        CapturePanel.Visibility = Visibility.Visible;
        CaptureTitleText.Text = replacing
            ? $"Re-recording {FormatAction(action)}…"
            : $"Recording new {FormatAction(action)} combination…";
        CaptureInstructionsText.Text = "Release the button used to start recording, then hold every button you want in the combination together. Release the combination to save it.";
        ShortcutStatusText.Text = "Recording is active. It will cancel automatically after 15 seconds if no combination is completed.";
    }

    public void EndCapture(string message)
    {
        CapturePanel.Visibility = Visibility.Collapsed;
        ShortcutStatusText.Text = message;
    }

    private void RenderShortcuts()
    {
        ReturnHomeBindingsPanel.Children.Clear();
        OverlayBindingsPanel.Children.Clear();

        foreach (var binding in _shortcuts.Bindings.Where(binding => binding.Enabled))
        {
            var target = binding.Action == ControllerShortcutAction.ReturnHome
                ? ReturnHomeBindingsPanel
                : OverlayBindingsPanel;
            target.Children.Add(CreateBindingRow(binding));
        }

        if (OverlayBindingsPanel.Children.Count == 0)
        {
            OverlayBindingsPanel.Children.Add(CreateEmptyLabel("No Overlay shortcut configured."));
        }
    }

    private UIElement CreateBindingRow(ControllerShortcutBinding binding)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var details = new Border
        {
            Background = (Brush)FindResource("WindowBackgroundBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = FormatButtons(binding.Buttons),
                        FontSize = 18,
                        FontWeight = FontWeights.SemiBold
                    },
                    new TextBlock
                    {
                        Text = $"Hold {binding.HoldMilliseconds} ms  •  {binding.Id}",
                        Margin = new Thickness(0, 5, 0, 0),
                        Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush")
                    }
                }
            }
        };
        grid.Children.Add(details);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(actions, 1);

        actions.Children.Add(CreateActionButton("Re-record", binding.Id, (_, _) =>
            RecordShortcutRequested?.Invoke(new ShortcutRecordRequest(binding.Action, binding.Id)), 110));
        actions.Children.Add(CreateActionButton("-100ms", binding.Id, (_, _) =>
            AdjustShortcutHoldRequested?.Invoke(new ShortcutHoldAdjustment(binding.Id, -100)), 92));
        actions.Children.Add(CreateActionButton("+100ms", binding.Id, (_, _) =>
            AdjustShortcutHoldRequested?.Invoke(new ShortcutHoldAdjustment(binding.Id, 100)), 92));
        actions.Children.Add(CreateActionButton("Remove", binding.Id, (_, _) =>
            RemoveShortcutRequested?.Invoke(binding.Id), 90));

        grid.Children.Add(actions);
        return grid;
    }

    private Button CreateActionButton(string text, string tag, RoutedEventHandler handler, double width)
    {
        var button = new Button
        {
            Content = text,
            Tag = tag,
            Width = width,
            Height = 44,
            Margin = new Thickness(4, 0, 0, 0)
        };
        button.Click += handler;
        return button;
    }

    private TextBlock CreateEmptyLabel(string text) => new()
    {
        Text = text,
        Margin = new Thickness(2, 4, 0, 8),
        Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush")
    };

    private void RefreshSystemStatus()
    {
        try
        {
            var machine = _systemStatusService.GetMachineStatus();
            MachineNameText.Text = machine.MachineName;
            WindowsText.Text = $"{machine.WindowsDescription}  •  {machine.Architecture}";
            MachineResourcesText.Text =
                $"{machine.LogicalProcessors} logical processors  •  RAM {FormatBytes(machine.AvailableMemoryBytes)} free / {FormatBytes(machine.TotalMemoryBytes)} total  •  Uptime {FormatUptime(machine.Uptime)}";
            MachinePowerText.Text = machine.BatteryPercent.HasValue
                ? $"Power: {machine.PowerSource}  •  system battery {machine.BatteryPercent}%"
                : $"Power: {machine.PowerSource}";

            RenderStorage(_systemStatusService.GetStorageStatus());
            RenderControllerHardware(_controllerHardwareService.GetControllers());
            SystemStatusText.Text = $"Status refreshed {DateTime.Now:T}. Drive and controller hardware can change while Grevstation is running.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            SystemStatusText.Text = $"Windows status refresh failed: {ex.Message}";
        }
    }

    private void RenderStorage(IReadOnlyList<StorageStatus> drives)
    {
        StorageStatusPanel.Children.Clear();

        if (drives.Count == 0)
        {
            StorageStatusPanel.Children.Add(CreateEmptyLabel("No ready drives reported by Windows."));
            return;
        }

        foreach (var drive in drives)
        {
            var used = Math.Max(0, drive.TotalBytes - drive.FreeBytes);
            var usedPercent = drive.TotalBytes <= 0 ? 0 : (int)Math.Round(used * 100d / drive.TotalBytes);
            StorageStatusPanel.Children.Add(CreateStatusRow(
                $"{drive.Name}  {drive.Label}",
                $"{drive.DriveType}  •  {drive.Format}  •  {FormatBytes(drive.FreeBytes)} free / {FormatBytes(drive.TotalBytes)}  •  {usedPercent}% used"));
        }
    }

    private void RenderControllerHardware(IReadOnlyList<ControllerHardwareStatus> controllers)
    {
        ControllerHardwarePanel.Children.Clear();

        foreach (var controller in controllers)
        {
            ControllerHardwarePanel.Children.Add(CreateStatusRow(
                $"Controller {controller.ControllerIndex + 1}",
                controller.IsConnected
                    ? $"Connected  •  {controller.BatteryType}  •  Battery {controller.BatteryLevel}"
                    : "Not connected"));
        }
    }

    private UIElement CreateStatusRow(string title, string detail)
    {
        return new Border
        {
            Background = (Brush)FindResource("WindowBackgroundBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 17,
                        FontWeight = FontWeights.SemiBold
                    },
                    new TextBlock
                    {
                        Text = detail,
                        Margin = new Thickness(0, 5, 0, 0),
                        Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };
    }

    private void ArmOrExecutePower(SystemPowerAction action)
    {
        var now = DateTimeOffset.UtcNow;
        if (_pendingPowerAction != action || now > _pendingPowerExpiresAt)
        {
            _pendingPowerAction = action;
            _pendingPowerExpiresAt = now.AddSeconds(8);
            UpdatePowerButtons();
            PowerStatusText.Text = $"Press {FormatPowerAction(action)} again within 8 seconds to confirm.";
            _powerConfirmationTimer.Stop();
            _powerConfirmationTimer.Start();
            return;
        }

        ResetPowerConfirmation();
        try
        {
            PowerStatusText.Text = $"Requesting {FormatPowerAction(action).ToLowerInvariant()} from Windows…";
            _systemPowerService.Execute(action);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            PowerStatusText.Text = $"Windows did not complete the power action: {ex.Message}";
        }
    }

    private void ResetPowerConfirmation()
    {
        _powerConfirmationTimer.Stop();
        _pendingPowerAction = null;
        _pendingPowerExpiresAt = DateTimeOffset.MinValue;
        UpdatePowerButtons();
        PowerStatusText.Text = "No power action armed.";
    }

    private void UpdatePowerButtons()
    {
        SleepButton.Content = _pendingPowerAction == SystemPowerAction.Sleep ? "CONFIRM SLEEP" : "Sleep";
        RestartButton.Content = _pendingPowerAction == SystemPowerAction.Restart ? "CONFIRM RESTART" : "Restart";
        ShutdownButton.Content = _pendingPowerAction == SystemPowerAction.Shutdown ? "CONFIRM SHUT DOWN" : "Shut Down";
    }

    private static string FormatBytes(ulong bytes) =>
        FormatBytes(bytes > long.MaxValue ? long.MaxValue : (long)bytes);

    private static string FormatBytes(long bytes)
    {
        const double gibibyte = 1024d * 1024d * 1024d;
        const double mebibyte = 1024d * 1024d;

        return bytes >= gibibyte
            ? $"{bytes / gibibyte:0.0} GB"
            : $"{bytes / mebibyte:0.0} MB";
    }

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1)
        {
            return $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m";
        }

        return $"{uptime.Hours}h {uptime.Minutes}m";
    }

    private static string FormatPowerAction(SystemPowerAction action) => action switch
    {
        SystemPowerAction.Shutdown => "Shut Down",
        SystemPowerAction.Restart => "Restart",
        SystemPowerAction.Sleep => "Sleep",
        _ => action.ToString()
    };

    private void EditDisplayName_Click(object sender, RoutedEventArgs e) => OpenProfileEditor();

    private void AddReturnHome_Click(object sender, RoutedEventArgs e) =>
        RecordShortcutRequested?.Invoke(new ShortcutRecordRequest(ControllerShortcutAction.ReturnHome, null));

    private void AddOverlay_Click(object sender, RoutedEventArgs e) =>
        RecordShortcutRequested?.Invoke(new ShortcutRecordRequest(ControllerShortcutAction.Overlay, null));

    private void CancelCapture_Click(object sender, RoutedEventArgs e) =>
        CancelShortcutCaptureRequested?.Invoke(this, EventArgs.Empty);

    private void ResetShortcuts_Click(object sender, RoutedEventArgs e) =>
        ResetShortcutsRequested?.Invoke(this, EventArgs.Empty);

    private void RefreshSystemStatus_Click(object sender, RoutedEventArgs e) =>
        RefreshSystemStatus();

    private void Sleep_Click(object sender, RoutedEventArgs e) =>
        ArmOrExecutePower(SystemPowerAction.Sleep);

    private void Restart_Click(object sender, RoutedEventArgs e) =>
        ArmOrExecutePower(SystemPowerAction.Restart);

    private void Shutdown_Click(object sender, RoutedEventArgs e) =>
        ArmOrExecutePower(SystemPowerAction.Shutdown);

    private void CancelPowerAction_Click(object sender, RoutedEventArgs e) =>
        ResetPowerConfirmation();

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if(!TryReturnToSettingsHub())BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Settings_GotKeyboardFocus(object sender,KeyboardFocusChangedEventArgs e)
    {
        if(e.NewFocus is Button button && SettingsHub.IsVisible)
        {
            ShowSettingsPreview(button);
            button.BringIntoView(new Rect(-18,0,button.ActualWidth+36,button.ActualHeight));
            UpdateSettingsHubFade();
        }
    }

    private void SettingsHubCarousel_PreviewMouseWheel(object sender,MouseWheelEventArgs e)
    {
        SettingsHubCarousel.ScrollToHorizontalOffset(SettingsHubCarousel.HorizontalOffset-e.Delta);
        e.Handled=SettingsHubCarousel.ScrollableWidth>0;
    }

    private void SettingsHubCarousel_ScrollChanged(object sender,ScrollChangedEventArgs e)=>UpdateSettingsHubFade();

    private void UpdateSettingsHubFade()
    {
        var left=SettingsHubCarousel.HorizontalOffset>1;
        var right=SettingsHubCarousel.HorizontalOffset<SettingsHubCarousel.ScrollableWidth-1;
        SettingsHubCarousel.OpacityMask=new LinearGradientBrush(new GradientStopCollection
        {
            new(left?Colors.Transparent:Colors.Black,0),new(Colors.Black,left?0.035:0),
            new(Colors.Black,right?0.965:1),new(right?Colors.Transparent:Colors.Black,1)
        },new Point(0,0),new Point(1,0));
    }

    private static string FormatAction(ControllerShortcutAction action) =>
        action == ControllerShortcutAction.ReturnHome ? "Return Home" : "Grev Overlay";

    public static string FormatButtons(IEnumerable<ControllerButton> buttons) =>
        string.Join(" + ", buttons.Select(button => button switch
        {
            ControllerButton.LeftShoulder => "LB",
            ControllerButton.RightShoulder => "RB",
            ControllerButton.LeftTrigger => "LT",
            ControllerButton.RightTrigger => "RT",
            ControllerButton.LeftThumb => "L3",
            ControllerButton.RightThumb => "R3",
            ControllerButton.View => "View",
            ControllerButton.Menu => "Menu",
            ControllerButton.DPadUp => "D-pad Up",
            ControllerButton.DPadDown => "D-pad Down",
            ControllerButton.DPadLeft => "D-pad Left",
            ControllerButton.DPadRight => "D-pad Right",
            _ => button.ToString()
        }));
}
