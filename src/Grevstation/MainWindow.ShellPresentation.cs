using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Grevstation.Input;
using Grevstation.Navigation;
using Grevstation.Presentation;

namespace Grevstation;

public partial class MainWindow
{
    private long _introAnimationVersion;

    private double MotionSpeedFactor => _shellMotionSettings.AnimationSpeed switch
    {
        ShellAnimationSpeed.Relaxed => 1.35,
        ShellAnimationSpeed.Fast => .72,
        _ => 1
    };

    private Duration MotionDuration(double milliseconds) =>
        TimeSpan.FromMilliseconds(milliseconds * MotionSpeedFactor);

    private void InitializePresentationEffects()
    {
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(PresentationFocusChanged), true);
        AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(PresentationFocusChanged), true);
        // Mouse users get the same sounds as controller users: a tick when the pointer moves onto
        // a different button, and the select sound when one is pressed.
        AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(PresentationMouseMove), true);
        AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(PresentationMouseDown), true);
        PowerMenuOverlay.IsVisibleChanged += (_, _) =>
        {
            if (PowerMenuOverlay.IsVisible) AnimateModalEntrance(PowerMenuCard.IsVisible ? PowerMenuCard : ProfileQuickMenuCard);
            PlayUiSound(PowerMenuOverlay.IsVisible ? ShellSound.MenuOpen : ShellSound.MenuClose);
        };
        StoreModalOverlay.IsVisibleChanged += (_, _) =>
        {
            if (StoreModalOverlay.IsVisible && StoreModalOverlay.Child is FrameworkElement card) AnimateModalEntrance(card);
            PlayUiSound(StoreModalOverlay.IsVisible ? ShellSound.MenuOpen : ShellSound.MenuClose);
        };
        ShellTileMotion.Configure(_shellMotionSettings);
        ShellSmoothScroll.Register();
        ConfigureSmoothScroll(_shellMotionSettings);
        ApplyAmbientBackgroundSetting();
        // The grev.dad grid comes and goes with the theme, so re-apply when the theme changes.
        ThemeApplier.LayoutApplied += _ => Dispatcher.BeginInvoke(ApplyAmbientBackgroundSetting);
        // Pause the drifting dots while Grevstation is behind a game or minimised.
        Activated += (_, _) => GrevDotField.IsPaused = false;
        Deactivated += (_, _) =>
        {
            GrevDotField.IsPaused = true;
            // Never leave the pointer hidden over another app or a game.
            if (Mouse.OverrideCursor == Cursors.None) Mouse.OverrideCursor = null;
        };
    }

    private async Task SaveMotionSettingsAsync(ShellMotionSettings settings)
    {
        try
        {
            await _shellMotionSettingsService.SaveAsync(settings);
            var previous = _shellMotionSettings;
            _shellMotionSettings = settings;
            // Let the player hear what they just chose.
            if (settings.UiSoundsEnabled && (!previous.UiSoundsEnabled || previous.UiSoundVolumePercent != settings.UiSoundVolumePercent))
                PlayUiSound(ShellSound.Select);
            if (settings.StartupSoundEnabled && !previous.StartupSoundEnabled)
                _shellFeedback.Play(ShellSound.Startup, settings.UiSoundVolumePercent);
            ShellTileMotion.Configure(settings);
            ConfigureSmoothScroll(settings);
            _settingsView.SetMotionSettings(settings);
            _overlayWindow.ConfigurePresentation(settings);
            if (!settings.ScreenTransitionsEnabled) ResetRouteAnimation();
            ApplyAmbientBackgroundSetting();
            if (!settings.DashboardBackgroundsEnabled) ShowDashboardBackground(null);
            _settingsView.ShowMotionStatus("Saved for this Grevstation machine.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _settingsView.SetMotionSettings(_shellMotionSettings);
            _settingsView.ShowMotionStatus($"Could not save these settings: {ex.Message}");
        }
    }

    /// <summary>Focus scrolling glides with the tile focus animation and follows animation speed.</summary>
    private void ConfigureSmoothScroll(ShellMotionSettings settings)
    {
        ShellSmoothScroll.Enabled = settings.TileFocusAnimationEnabled;
        ShellSmoothScroll.DurationMilliseconds = 170 * settings.AnimationSpeed switch
        {
            ShellAnimationSpeed.Relaxed => 1.35,
            ShellAnimationSpeed.Fast => .72,
            _ => 1
        };
    }

    private void AnimateRouteTransition(NavigationTransition? transition)
    {
        if (!_shellMotionSettings.ScreenTransitionsEnabled ||
            _startupIntroPlaying ||
            transition is null ||
            transition.Kind is NavigationTransitionKind.SameRoutePush or NavigationTransitionKind.SameRouteBack)
        {
            ResetRouteAnimation();
            return;
        }

        var from = transition.Kind == NavigationTransitionKind.Back ? -28d : 28d;
        var transform = RouteHost.RenderTransform as TranslateTransform ?? new TranslateTransform();
        RouteHost.RenderTransform = transform;
        RouteHost.RenderTransformOrigin = new Point(0.5, 0.5);

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        RouteHost.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0.12, 1, MotionDuration(260)) { EasingFunction = easing });
        transform.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(from, 0, MotionDuration(300)) { EasingFunction = easing });
    }

    private void ResetRouteAnimation()
    {
        RouteHost.BeginAnimation(OpacityProperty, null);
        RouteHost.Opacity = 1;
        if (RouteHost.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            transform.X = 0;
        }
    }

    private void BeginStartupIntro(bool force = false)
    {
        if (!force && !_shellMotionSettings.StartupIntroEnabled)
        {
            StartupIntroOverlay.Visibility = Visibility.Collapsed;
            ShellInteractionHost.IsEnabled = true;
            _startupIntroPlaying = false;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(FocusFirstButton));
            return;
        }

        var version = ++_introAnimationVersion;
        if (_shellMotionSettings.StartupSoundEnabled)
        {
            _shellFeedback.Play(ShellSound.Startup, _shellMotionSettings.UiSoundVolumePercent);
        }
        _startupIntroPlaying = true;
        ShellInteractionHost.IsEnabled = false;
        StartupIntroOverlay.Visibility = Visibility.Visible;
        StartupIntroOverlay.Opacity = 1;
        IntroOuterGlow.Opacity = 0;
        IntroGlowScale.ScaleX = IntroGlowScale.ScaleY = 0.25;
        IntroMark.Opacity = 0;
        IntroMarkScale.ScaleX = IntroMarkScale.ScaleY = 0.55;
        IntroTitleText.Opacity = 0;
        IntroTaglineText.Opacity = 0;
        IntroLightBar.Width = 0;

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        IntroOuterGlow.BeginAnimation(OpacityProperty,
            TimedAnimation(0, 0.9, 720, 80, easeOut));
        IntroGlowScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            TimedAnimation(0.25, 1, 820, 40, easeOut));
        IntroGlowScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            TimedAnimation(0.25, 1, 820, 40, easeOut));
        IntroMark.BeginAnimation(OpacityProperty,
            TimedAnimation(0, 1, 560, 360, easeOut));
        IntroMarkScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            TimedAnimation(0.55, 1, 650, 310, easeOut));
        IntroMarkScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            TimedAnimation(0.55, 1, 650, 310, easeOut));
        IntroTitleText.BeginAnimation(OpacityProperty,
            TimedAnimation(0, 1, 500, 880, easeOut));
        IntroLightBar.BeginAnimation(FrameworkElement.WidthProperty,
            TimedAnimation(0, 330, 620, 1040, easeOut));
        IntroTaglineText.BeginAnimation(OpacityProperty,
            TimedAnimation(0, 1, 460, 1370, easeOut));

        var finish = TimedAnimation(1, 0, 620, 2600, new QuadraticEase { EasingMode = EasingMode.EaseInOut });
        finish.Completed += (_, _) =>
        {
            if (version != _introAnimationVersion) return;
            StartupIntroOverlay.Visibility = Visibility.Collapsed;
            StartupIntroOverlay.BeginAnimation(OpacityProperty, null);
            StartupIntroOverlay.Opacity = 1;
            ShellInteractionHost.IsEnabled = true;
            _startupIntroPlaying = false;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(FocusFirstButton));
        };
        StartupIntroOverlay.BeginAnimation(OpacityProperty, finish);
    }

    private void AnimateReturnHome()
    {
        if (!_shellMotionSettings.ReturnHomeTransitionEnabled) return;
        BeginAnimation(OpacityProperty, null);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, MotionDuration(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (Keyboard.FocusedElement is Button button) PulseFocusedButton(button);
        }));
    }

    /// <summary>
    /// Focus motion is delegated to <see cref="ShellTileMotion"/> so a controller focus and a
    /// mouse hover drive the same transform on the same element. Attaching on first focus also
    /// covers tiles that views create at runtime without every view having to remember to opt in.
    /// </summary>
    private void PresentationFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is Control newControl and not ScrollViewer and not TextBox && Window.GetWindow(newControl) == this)
            _lastFocusedControl = new WeakReference<Control>(newControl);
        if (e.OldFocus is Button oldButton) ShellTileMotion.Settle(oldButton);
        if (e.NewFocus is not Button newButton) return;
        ShellTileMotion.Attach(newButton);
        ShellTileMotion.Settle(newButton);
    }

    private void PulseFocusedButton(Button button)
    {
        ShellTileMotion.Attach(button);
        ShellTileMotion.Pulse(button);
    }

    private void AnimateModalEntrance(FrameworkElement card)
    {
        if (!_shellMotionSettings.ModalTransitionsEnabled) return;
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, MotionDuration(180)));
        var transform = card.RenderTransform as ScaleTransform ?? new ScaleTransform(1, 1);
        card.RenderTransform = transform;
        card.RenderTransformOrigin = new Point(.5, .5);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.97, 1, MotionDuration(190)) { EasingFunction = easing });
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(.97, 1, MotionDuration(190)) { EasingFunction = easing });
    }

    private void ApplyAmbientBackgroundSetting()
    {
        AmbientBackgroundLayer.Visibility = _shellMotionSettings.AmbientBackgroundEnabled ? Visibility.Visible : Visibility.Collapsed;
        AmbientGlowOneTransform.BeginAnimation(TranslateTransform.XProperty, null);
        AmbientGlowOneTransform.BeginAnimation(TranslateTransform.YProperty, null);
        AmbientGlowTwoTransform.BeginAnimation(TranslateTransform.XProperty, null);
        AmbientGlowTwoTransform.BeginAnimation(TranslateTransform.YProperty, null);
        ApplyGrevGridBackground();
        if (!_shellMotionSettings.AmbientBackgroundEnabled) return;
        var duration = TimeSpan.FromSeconds(18 * MotionSpeedFactor);
        var drift = new SineEase { EasingMode = EasingMode.EaseInOut };
        AmbientGlowOneTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 150, duration) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = drift });
        AmbientGlowOneTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 90, duration) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = drift });
        AmbientGlowTwoTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -130, duration) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = drift });
        AmbientGlowTwoTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -70, duration) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = drift });
    }

    /// <summary>
    /// The grev.dad background for themes using the Grid style. The grid always shows with that
    /// style; its slow drift and the dots only run while the Ambient background setting is on.
    /// </summary>
    private void ApplyGrevGridBackground()
    {
        var grid = ThemeApplier.CurrentLayout.BackgroundStyle == HomeBackgroundStyle.Grid;
        var moving = grid && _shellMotionSettings.AmbientBackgroundEnabled;
        GrevGridLayer.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
        GrevGridDrift.BeginAnimation(TranslateTransform.YProperty, null);
        var accent = (TryFindResource(ThemeApplier.AccentKey) as SolidColorBrush)?.Color ?? Colors.CornflowerBlue;
        GrevDotField.Accent = accent;
        GrevDotField.IsRunning = moving;
        if (!grid) return;
        GrevGridLines.Fill = ThemeApplier.CreateGridBrush(accent);
        if (moving)
            GrevGridDrift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, 32, TimeSpan.FromSeconds(9 * MotionSpeedFactor)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    /// <summary>Plays an interface sound when UI sounds are on, at the chosen volume.</summary>
    private void PlayUiSound(ShellSound sound)
    {
        if (_shellMotionSettings.UiSoundsEnabled) _shellFeedback.Play(sound, _shellMotionSettings.UiSoundVolumePercent);
    }

    private ButtonBase? _mouseHoverButton;
    private DateTime _lastMouseHoverSoundUtc;

    private static ButtonBase? FindSoundButton(object? source)
    {
        var current = source as DependencyObject;
        while (current is not null && current is not ButtonBase)
            current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        return current is ButtonBase { IsEnabled: true, IsVisible: true } button ? button : null;
    }

    private Point? _lastMouseScreenPosition;
    private bool _mouseUsedSinceControllerInput;
    private WeakReference<Control>? _lastFocusedControl;

    private void PresentationMouseMove(object sender, MouseEventArgs e)
    {
        if (_startupIntroPlaying) return;
        // WPF also raises MouseMove when a layout change slides a new element under a still
        // pointer (a carousel scrolling under a parked mouse). Only a real movement counts as the
        // player picking the mouse back up.
        var position = PointToScreen(e.GetPosition(this));
        if (_lastMouseScreenPosition is { } last && (position - last).Length < 2) return;
        _lastMouseScreenPosition = position;
        EnterMouseMode();

        var button = FindSoundButton(e.OriginalSource);
        if (ReferenceEquals(button, _mouseHoverButton)) return;
        _mouseHoverButton = button;
        // Sweeping the pointer across a row of tiles should tick, not buzz.
        var now = DateTime.UtcNow;
        if (button is null || now - _lastMouseHoverSoundUtc < TimeSpan.FromMilliseconds(70)) return;
        _lastMouseHoverSoundUtc = now;
        PlayUiSound(ShellSound.Navigate);
    }

    private void PresentationMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_startupIntroPlaying) return;
        EnterMouseMode();
        if (e.ChangedButton != MouseButton.Left) return;
        if (FindSoundButton(e.OriginalSource) is not null) PlayUiSound(ShellSound.Select);
    }

    /// <summary>The mouse is in use: show the pointer and let hover highlight tiles again.</summary>
    private void EnterMouseMode()
    {
        _mouseUsedSinceControllerInput = true;
        if (Mouse.OverrideCursor == Cursors.None) Mouse.OverrideCursor = null;
        if (ShellTileMotion.HoverSuppressed)
        {
            ShellTileMotion.HoverSuppressed = false;
            if (_mouseHoverButton is Button hovered) ShellTileMotion.Settle(hovered);
        }
    }

    /// <summary>
    /// A controller or keyboard press after the mouse was used. The pointer and its hover glow are
    /// hidden (so only one tile ever looks selected), and when focus is not on something the
    /// player can see, the press first puts it back instead of being lost: on the tile under the
    /// pointer, else where the controller last was, else the first reachable button. Returns true
    /// when that press was spent restoring focus.
    /// </summary>
    private bool ResumeControllerFocus(InputAction action)
    {
        // The Guide overlay is its own window with its own focus, and a background Grevstation
        // (a game in front) must never move focus or hide the pointer.
        if (_overlayWindow.IsOpen || !IsActive) return false;
        var mouseWasUsed = _mouseUsedSinceControllerInput;
        _mouseUsedSinceControllerInput = false;
        if (mouseWasUsed && Mouse.OverrideCursor is null && IsActive) Mouse.OverrideCursor = Cursors.None;
        if (!ShellTileMotion.HoverSuppressed)
        {
            ShellTileMotion.HoverSuppressed = true;
            if (_mouseHoverButton is Button hovered && !hovered.IsKeyboardFocused) ShellTileMotion.Settle(hovered);
        }

        if (action == InputAction.Back) return false;
        if (Keyboard.FocusedElement is TextBox) return false;

        // The player was pointing at a tile: carry on from there, as if the controller had moved to it.
        if (mouseWasUsed && _mouseHoverButton is { IsMouseOver: true } pointed && IsUsableFocusTarget(pointed) &&
            !pointed.IsKeyboardFocused)
        {
            pointed.Focus();
            return action != InputAction.Accept;
        }

        if (Keyboard.FocusedElement is Control current and not ScrollViewer && IsUsableFocusTarget(current)) return false;

        if (_lastFocusedControl?.TryGetTarget(out var previous) == true && IsUsableFocusTarget(previous))
            previous.Focus();
        else
            FocusFirstReachableButton();
        return true;
    }

    /// <summary>A focus target the player can actually see and reach: shown, enabled, in this
    /// window and not covered by an overlay (the hit test at its centre lands on it).</summary>
    private bool IsUsableFocusTarget(Control control)
    {
        if (!control.IsVisible || !control.IsEnabled || !control.Focusable) return false;
        if (Window.GetWindow(control) != this || control.ActualWidth < 1 || control.ActualHeight < 1) return false;
        try
        {
            var centre = control.TranslatePoint(new Point(control.ActualWidth / 2, control.ActualHeight / 2), this);
            var hit = InputHitTest(centre) as DependencyObject;
            while (hit is not null && !ReferenceEquals(hit, control))
                hit = hit is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
            return hit is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void FocusFirstReachableButton()
    {
        if (GetOpenControllerKeyboard() is { } controllerKeyboard)
        {
            controllerKeyboard.FocusInitial();
            return;
        }
        // Only a button that is not covered counts, so an open overlay's buttons win over the page.
        var candidate = FindVisualChildren<Button>(this).FirstOrDefault(IsUsableFocusTarget);
        if (candidate is not null) candidate.Focus();
        else FocusFirstButton();
    }

    private void HandlePresentationInputFeedback(InputAction action, int? controllerIndex)
    {
        var sound = action switch
        {
            InputAction.Accept => ShellSound.Select,
            InputAction.Back => ShellSound.Back,
            _ => ShellSound.Navigate
        };
        PlayUiSound(sound);
        if (action == InputAction.Accept && _shellMotionSettings.ButtonPressFeedbackEnabled && Keyboard.FocusedElement is Button button) PulseFocusedButton(button);
        if (controllerIndex.HasValue && _shellMotionSettings.ControllerVibrationEnabled && action is InputAction.Accept or InputAction.Back)
        {
            var strength = _shellMotionSettings.VibrationStrength switch
            {
                ShellVibrationStrength.Medium => (ushort)10500,
                ShellVibrationStrength.High => (ushort)18000,
                _ => (ushort)5500
            };
            _controllerInput.PulseVibration(controllerIndex.Value, strength, action == InputAction.Accept ? 55 : 38);
        }
    }

    private DoubleAnimation TimedAnimation(
        double from,
        double to,
        int durationMilliseconds,
        int delayMilliseconds,
        IEasingFunction easing) =>
        new(from, to, MotionDuration(durationMilliseconds))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds * MotionSpeedFactor),
            EasingFunction = easing,
            FillBehavior = FillBehavior.HoldEnd
        };
}
