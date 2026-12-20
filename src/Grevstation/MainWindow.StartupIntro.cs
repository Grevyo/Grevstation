using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Grevstation.Presentation;

namespace Grevstation;

/// <summary>
/// The startup intro, ten seconds, locked to <see cref="IntroSoundtrack"/>.
/// <list type="bullet">
/// <item>0 - 6 s, the build-up: a living core of light beats like a heart, faster and faster, with a
/// ring landing on every beat. Energy wisps sweep in one by one (on <see cref="IntroSoundtrack.WispSeconds"/>)
/// and orbit it on tilted paths, spinning faster and tightening in. The camera slowly pushes in,
/// warp streaks rush past and the picture trembles.</item>
/// <item>6 s, the suck-out: the wisps and core collapse to a point for a beat of silence.</item>
/// <item>6.15 s, the burst: an accent-coloured bloom (not a white flash), two shockwaves, light rays,
/// the wisps flung outward, and the logo bursting out of the core.</item>
/// <item>6.5 s, the name spells out while the announcer says it, a glint sweeps across, the accent bar
/// and tagline land, and at 9.2 s it all swells and fades into the shell.</item>
/// </list>
/// Sync: the soundtrack (with the announcer mixed in) is fully loaded before anything moves; it is
/// started first, and the animation starts from wherever the sound actually is. Any controller
/// button or key skips it. Everything is transforms and opacity on cached layers, so it stays cheap.
/// </summary>
public partial class MainWindow
{
    private const string IntroTitle = "GREVSTATION";
    private const int IntroSuckOutMs = (int)(IntroSoundtrack.SuckOutSeconds * 1000);
    private const int IntroImpactMs = (int)(IntroSoundtrack.ImpactSeconds * 1000);
    private const int IntroTitleMs = (int)(IntroSoundtrack.ArpeggioSeconds * 1000);
    private const int IntroFadeLengthMs = 800;
    private const int IntroFadeMs = (int)(IntroSoundtrack.LengthSeconds * 1000) - IntroFadeLengthMs;
    // Sound leaves the speakers a little after the player reports it; the picture waits that long.
    private const int IntroAudioLatencyMs = 30;
    private static readonly int[] IntroBeatsMs = IntroSoundtrack.BeatSeconds.Select(seconds => (int)(seconds * 1000)).ToArray();
    private static readonly int[] IntroDubsMs = IntroSoundtrack.DubSeconds.Select(seconds => (int)(seconds * 1000)).ToArray();

    // Each wisp: tilt of its orbit, how flat the orbit is, spin speed (deg/s), arc length (deg),
    // thickness, direction, and orbit size.
    private static readonly (double Tilt, double Squash, double Speed, double Arc, double Thickness, int Direction, double Size)[] IntroWispDesigns =
    [
        (-20, 0.42, 70, 200, 14, 1, 1.0),
        (35, 0.60, 85, 170, 11, -1, 0.85),
        (80, 0.35, 95, 220, 16, 1, 1.12),
        (-55, 0.70, 110, 150, 10, -1, 0.92),
        (10, 0.50, 125, 190, 13, 1, 1.05)
    ];

    private readonly List<(Grid Layer, RotateTransform Spin, ScaleTransform Size, RotateTransform Tilt)> _introWisps = [];
    private DateTime _introStartedUtc;
    private double _introShiftMs;
    private bool _introRaysBuilt;

    private void BeginStartupIntro(bool force = false)
    {
        if (!force && !_shellMotionSettings.StartupIntroEnabled)
        {
            StartupIntroOverlay.Visibility = Visibility.Collapsed;
            ShellInteractionHost.IsEnabled = true;
            _startupIntroPlaying = false;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(FocusFirstButton));
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(MaybeAskStartWithWindows));
            return;
        }

        var version = ++_introAnimationVersion;
        _introStartedUtc = DateTime.UtcNow;
        _startupIntroPlaying = true;
        ShellInteractionHost.IsEnabled = false;
        StartupIntroOverlay.Visibility = Visibility.Visible;
        StartupIntroOverlay.BeginAnimation(OpacityProperty, null);
        StartupIntroOverlay.Opacity = 1;
        PrepareIntroScene();
        _ = RunStartupIntroAsync(version);
    }

    /// <summary>Loads the sound, starts it, then starts the picture from where the sound really is.</summary>
    private async Task RunStartupIntroAsync(long version)
    {
        var volume = _shellMotionSettings.UiSoundVolumePercent;
        var soundOn = _shellMotionSettings.StartupSoundEnabled && volume > 0;
        MediaPlayer? player = null;
        if (soundOn)
            player = await _shellFeedback.PrepareIntroAsync(_shellMotionSettings.IntroVoiceEnabled, volume, TimeSpan.FromSeconds(3));
        if (version != _introAnimationVersion) return;

        // Let the window finish its first frames so the opening isn't eaten by start-up work.
        await NextFrameAsync();
        await NextFrameAsync();
        if (version != _introAnimationVersion) return;

        var shift = 0d;
        if (player is not null)
        {
            player.Position = TimeSpan.Zero;
            player.Play();
            var waited = Stopwatch.StartNew();
            while (player.Position <= TimeSpan.Zero && waited.ElapsedMilliseconds < 400) await NextFrameAsync();
            if (version != _introAnimationVersion) return;
            shift = Math.Max(0, player.Position.TotalMilliseconds - IntroAudioLatencyMs);
        }
        else if (soundOn)
        {
            _shellFeedback.Play(ShellSound.Startup, volume);
        }

        _introStartedUtc = DateTime.UtcNow;
        StartIntroTimeline(version, shift);
    }

    private static Task NextFrameAsync()
    {
        var frame = new TaskCompletionSource();
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            CompositionTarget.Rendering -= handler;
            frame.TrySetResult();
        };
        CompositionTarget.Rendering += handler;
        return frame.Task;
    }

    private void StartIntroTimeline(long version, double shiftMs)
    {
        _introShiftMs = shiftMs;
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var snap = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };

        // --- Build-up: the beating core --------------------------------------------------------
        var samples = BuildSampleTimes();
        var core = Frames().At(0, 0.25);
        var haloX = Frames().At(0, 0.3);
        var haloY = Frames().At(0, 0.3);
        var halo = Frames().At(0, 0);
        var glow = Frames().At(0, 0);
        var glowSize = Frames().At(0, 0.12);
        foreach (var t in samples)
        {
            var build = IntroBuild(t);
            var pulse = IntroPulse(t);
            var wobble = 0.05 * (1 + build);
            core.At(t, 0.25 + 0.95 * build + (0.45 + 0.45 * build) * pulse);
            var haloSize = 0.4 + 0.95 * build + 0.45 * pulse;
            haloX.At(t, haloSize * (1 + wobble * Math.Sin(t / 260.0)));
            haloY.At(t, haloSize * (1 + wobble * Math.Sin(t / 210.0 + 1.3)));
            halo.At(t, Math.Min(1, Math.Min(1, t / 1000.0) * (0.35 + 0.5 * build) + 0.4 * pulse));
            glow.At(t, Math.Min(1, Math.Min(1, t / 1200.0) * (0.06 + 0.42 * build) + 0.3 * pulse));
            glowSize.At(t, 0.12 + 0.32 * build + 0.07 * pulse);
        }
        core.At(IntroImpactMs - 10, 0.04);
        haloX.At(IntroImpactMs - 10, 0.05);
        haloY.At(IntroImpactMs - 10, 0.05);
        halo.At(IntroImpactMs, 1).At(IntroImpactMs + 450, 0);
        glow.At(IntroImpactMs - 10, 0.05).At(IntroImpactMs + 160, 1).At(IntroImpactMs + 1600, 0.55);
        glowSize.At(IntroImpactMs - 10, 0.1).At(IntroImpactMs + 600, 1);
        AnimateScale(IntroCoreScale, core.Build());
        IntroCore.BeginAnimation(OpacityProperty, Keyframes(0, (0, 0), (700, 0.9), (IntroBeatsMs[0], 1), (IntroImpactMs, 1), (IntroImpactMs + 60, 0)));
        IntroCoreHaloScale.BeginAnimation(ScaleTransform.ScaleXProperty, haloX.Build());
        IntroCoreHaloScale.BeginAnimation(ScaleTransform.ScaleYProperty, haloY.Build());
        IntroCoreHalo.BeginAnimation(OpacityProperty, halo.Build());
        IntroOuterGlow.BeginAnimation(OpacityProperty, glow.Build());
        AnimateScale(IntroGlowScale, glowSize.Build());

        // A ring lands on every beat (three rings take turns), arriving exactly with the thump.
        var rings = new (Ellipse Ring, ScaleTransform Scale)[] { (IntroRingOne, IntroRingOneScale), (IntroRingTwo, IntroRingTwoScale), (IntroRingThree, IntroRingThreeScale) };
        for (var ring = 0; ring < rings.Length; ring++)
        {
            var opacity = Frames().At(0, 0);
            var scale = Frames().At(0, 3);
            for (var index = ring; index < IntroBeatsMs.Length; index += rings.Length)
            {
                var beat = IntroBeatsMs[index];
                var gapBefore = index == 0 ? 600 : beat - IntroBeatsMs[index - 1];
                var travel = (int)Math.Min(520, gapBefore * 2.6);
                if (travel < 160) continue;
                var progress = index / (double)(IntroBeatsMs.Length - 1);
                var peak = 0.5 + 0.5 * progress;
                scale.Jump(beat - travel, 3.2 - 1.6 * progress).At(beat, 0.14);
                opacity.At(beat - travel, 0).At(beat - travel * 0.6, peak).At(beat, peak).At(beat + 70, 0);
            }
            rings[ring].Ring.BeginAnimation(OpacityProperty, opacity.Build());
            AnimateScale(rings[ring].Scale, scale.Build());
        }

        // Energy wisps sweep in one by one, orbit faster and tighter, collapse, then fling outward.
        for (var index = 0; index < _introWisps.Count; index++)
            AnimateWisp(index, (int)(IntroSoundtrack.WispSeconds[index] * 1000));

        // Warp streaks for the last stretch.
        AnimateStreaks(IntroStreaksA, IntroStreaksAScale, firstMs: 3800);
        AnimateStreaks(IntroStreaksB, IntroStreaksBScale, firstMs: 4150);

        // The picture trembles more and more, then kicks on the impact.
        var random = new Random(7);
        var shakeX = Frames().At(0, 0);
        var shakeY = Frames().At(0, 0);
        foreach (var at in samples)
        {
            // Every heartbeat thuds the picture down a little; late in the build it trembles too.
            var tremble = at < 4400 ? 0 : 6 * Math.Pow((at - 4400) / (double)(IntroSuckOutMs - 4400), 1.6);
            shakeX.At(at, (random.NextDouble() * 2 - 1) * tremble);
            shakeY.At(at, (random.NextDouble() * 2 - 1) * tremble + (3 + 6 * IntroBuild(at)) * IntroPulse(at));
        }
        shakeX.At(IntroSuckOutMs, 0);
        shakeY.At(IntroSuckOutMs, 0);
        for (var at = IntroImpactMs; at < IntroImpactMs + 600; at += 28)
        {
            var amplitude = 16 * Math.Exp(-(at - IntroImpactMs) / 150.0);
            shakeX.At(at, (random.NextDouble() * 2 - 1) * amplitude);
            shakeY.At(at, (random.NextDouble() * 2 - 1) * amplitude);
        }
        shakeX.At(IntroImpactMs + 640, 0);
        shakeY.At(IntroImpactMs + 640, 0);
        IntroStageShake.BeginAnimation(TranslateTransform.XProperty, shakeX.Build());
        IntroStageShake.BeginAnimation(TranslateTransform.YProperty, shakeY.Build());

        // The camera pushes in through the build, pulls back for the suck-out, kicks on the hit,
        // and swells into the shell at the end.
        var stage = Frames();
        foreach (var t in samples) stage.At(t, 1 + 0.07 * IntroBuild(t) + (0.015 + 0.025 * IntroBuild(t)) * IntroPulse(t));
        stage.At(IntroImpactMs - 10, 0.97).At(IntroImpactMs + 50, 1.045).At(IntroImpactMs + 520, 1).At(IntroFadeMs, 1).At(IntroFadeMs + IntroFadeLengthMs, 1.08);
        AnimateScale(IntroStageScale, stage.Build());

        // --- Burst ----------------------------------------------------------------------------
        // The accent bloom breathes with every heartbeat, then bursts on the impact.
        var bloom = Frames();
        foreach (var t in samples) bloom.At(t, (0.1 + 0.25 * IntroBuild(t)) * IntroPulse(t));
        bloom.At(IntroImpactMs, 0).At(IntroImpactMs + 50, 0.85).At(IntroImpactMs + 180, 0.55).At(IntroImpactMs + 800, 0);
        IntroFlash.BeginAnimation(OpacityProperty, bloom.Build());
        IntroShockwave.BeginAnimation(OpacityProperty, Keyframes(IntroImpactMs, (0, 0), (30, 0.9), (1000, 0)));
        AnimateScale(IntroShockwaveScale, Intro(0.3, 7.5, 1000, IntroImpactMs, easeOut));
        IntroShockwaveTwo.BeginAnimation(OpacityProperty, Keyframes(IntroImpactMs + 140, (0, 0), (30, 0.8), (1150, 0)));
        AnimateScale(IntroShockwaveTwoScale, Intro(0.3, 5.5, 1150, IntroImpactMs + 140, easeOut));
        IntroRays.BeginAnimation(OpacityProperty, Keyframes(IntroImpactMs, (0, 0), (260, 0.55), (1800, 0.26)));
        AnimateScale(IntroRaysScale, Intro(0.3, 1, 900, IntroImpactMs, easeOut));
        IntroRaysRotate.BeginAnimation(RotateTransform.AngleProperty, Intro(0, 40, IntroFadeMs + IntroFadeLengthMs - IntroImpactMs, IntroImpactMs, null));
        IntroMark.BeginAnimation(OpacityProperty, Intro(0, 1, 220, IntroImpactMs, easeOut));
        AnimateScale(IntroMarkScale, Intro(0.35, 1, 760, IntroImpactMs, snap));

        // --- Name -----------------------------------------------------------------------------
        var letters = IntroTitleLetters.Children.OfType<TextBlock>().ToArray();
        for (var index = 0; index < letters.Length; index++)
        {
            var at = IntroTitleMs + index * 55;
            letters[index].BeginAnimation(OpacityProperty, Intro(0, 1, 220, at, easeOut));
            ((TranslateTransform)letters[index].RenderTransform).BeginAnimation(TranslateTransform.YProperty, Intro(28, 0, 380, at, snap));
        }
        IntroTitleSpread.BeginAnimation(ScaleTransform.ScaleXProperty, Intro(1.18, 1, 1200, IntroTitleMs, easeOut));
        var glintAt = IntroTitleMs + letters.Length * 55 + 120;
        IntroGlint.BeginAnimation(OpacityProperty, Keyframes(glintAt, (0, 0), (60, 1), (560, 1), (640, 0)));
        IntroGlintMove.BeginAnimation(TranslateTransform.XProperty, Intro(-140, IntroTitleWidth() + 60, 640, glintAt, new SineEase { EasingMode = EasingMode.EaseInOut }));
        IntroLightBar.BeginAnimation(FrameworkElement.WidthProperty, Intro(0, 380, 620, glintAt - 150, easeOut));
        IntroTaglineText.BeginAnimation(OpacityProperty, Intro(0, 1, 500, glintAt + 250, easeOut));

        // --- Into the shell -------------------------------------------------------------------
        var finish = Intro(1, 0, IntroFadeLengthMs, IntroFadeMs, new QuadraticEase { EasingMode = EasingMode.EaseInOut });
        finish.Completed += (_, _) => FinishStartupIntro(version);
        StartupIntroOverlay.BeginAnimation(OpacityProperty, finish);
    }

    /// <summary>0 at the start, rising to 1 at the suck-out (quadratic, so it accelerates).</summary>
    private static double IntroBuild(double ms) => Math.Pow(Math.Clamp(ms / IntroSuckOutMs, 0, 1), 2);

    /// <summary>The heartbeat envelope: 1 on each lub, 0.6 on each dub, decaying fast between.</summary>
    private static double IntroPulse(double ms)
    {
        if (ms >= IntroSuckOutMs) return 0;
        var pulse = 0d;
        for (var index = 0; index < IntroBeatsMs.Length && IntroBeatsMs[index] <= ms; index++)
        {
            pulse = Math.Max(pulse, Math.Exp(-(ms - IntroBeatsMs[index]) / 110.0));
            if (IntroDubsMs[index] <= ms) pulse = Math.Max(pulse, 0.6 * Math.Exp(-(ms - IntroDubsMs[index]) / 90.0));
        }
        return pulse;
    }

    /// <summary>Times to key the build-up at: a steady grid, plus each beat and just after it so
    /// every pulse peaks exactly on its thump.</summary>
    private static List<double> BuildSampleTimes()
    {
        var times = new SortedSet<double>();
        for (var t = 0d; t < IntroSuckOutMs; t += 40) times.Add(t);
        foreach (var beat in IntroBeatsMs.Concat(IntroDubsMs))
        {
            times.Add(beat - 1);
            times.Add(beat);
            times.Add(beat + 30);
        }
        times.Add(IntroSuckOutMs);
        return [.. times.Where(t => t >= 0 && t <= IntroSuckOutMs)];
    }

    private void AnimateWisp(int index, int appearMs)
    {
        var (layer, spin, size, tilt) = _introWisps[index];
        var design = IntroWispDesigns[index];
        var opacity = Frames().At(0, 0).At(appearMs - 300, 0);
        foreach (var t in BuildSampleTimes().Where(t => t > appearMs - 300))
        {
            var baseline = t < appearMs + 500 ? 0.75 * (t - (appearMs - 300)) / 800 : 0.7 + 0.2 * IntroBuild(t);
            opacity.At(t, Math.Min(1, baseline * (1 + 0.45 * IntroPulse(t))));
        }
        var angle = Frames();
        var scale = Frames().At(0, design.Size * 1.5).At(appearMs - 300, design.Size * 1.5);
        var current = index * 72d;
        var previous = appearMs - 300d;
        for (var t = previous; t <= IntroImpactMs; t += 50)
        {
            // Spin speeds up sevenfold through the build, and faster still in the collapse.
            var speed = design.Speed * (1 + 7 * IntroBuild(t)) * (t > IntroSuckOutMs ? 2.5 : 1);
            current += speed * (t - previous) / 1000;
            previous = t;
            angle.At(t, design.Direction * current);
            if (t > appearMs + 800 && t < IntroSuckOutMs) scale.At(t, design.Size * (1 - 0.38 * IntroBuild(t)));
        }
        scale.At(IntroSuckOutMs, design.Size * 0.62).At(IntroImpactMs - 10, 0.06).At(IntroImpactMs + 750, 2.6);
        opacity.At(IntroImpactMs, 1).At(IntroImpactMs + 750, 0);
        angle.At(IntroImpactMs + 750, design.Direction * (current + 120));
        layer.BeginAnimation(OpacityProperty, opacity.Build());
        spin.BeginAnimation(RotateTransform.AngleProperty, angle.Build());
        AnimateScale(size, scale.Build());
        tilt.BeginAnimation(RotateTransform.AngleProperty, Intro(design.Tilt, design.Tilt + 35 * design.Direction, IntroImpactMs, 0, null));
    }

    /// <summary>Streaks fly in from far out to the core in cycles that get shorter and brighter.</summary>
    private void AnimateStreaks(UIElement layer, ScaleTransform scale, int firstMs)
    {
        var opacity = Frames().At(0, 0);
        var size = Frames().At(0, 2.6);
        for (var at = firstMs; at < IntroSuckOutMs - 120;)
        {
            var progress = (at - 3800) / (double)(IntroSuckOutMs - 3800);
            var period = (int)(800 - 550 * progress);
            var end = Math.Min(at + period, IntroSuckOutMs);
            size.Jump(at, 2.6).At(end - 1, 0.25);
            opacity.At(at, 0).At(at + period * 0.35, 0.2 + 0.5 * progress).At(end - 1, 0);
            at += period;
        }
        opacity.At(IntroSuckOutMs, 0);
        layer.BeginAnimation(OpacityProperty, opacity.Build());
        AnimateScale(scale, size.Build());
    }

    /// <summary>Any button or key after the first moment skips the intro.</summary>
    private bool TrySkipStartupIntro()
    {
        if (!_startupIntroPlaying) return false;
        if (DateTime.UtcNow - _introStartedUtc < TimeSpan.FromMilliseconds(350)) return true;
        var version = ++_introAnimationVersion;
        _shellFeedback.StopIntro();
        var fade = new DoubleAnimation(StartupIntroOverlay.Opacity, 0, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) => FinishStartupIntro(version);
        StartupIntroOverlay.BeginAnimation(OpacityProperty, fade);
        return true;
    }

    private void FinishStartupIntro(long version)
    {
        if (version != _introAnimationVersion) return;
        StartupIntroOverlay.Visibility = Visibility.Collapsed;
        StartupIntroOverlay.BeginAnimation(OpacityProperty, null);
        StartupIntroOverlay.Opacity = 1;
        // Drop every intro animation so nothing keeps ticking behind the collapsed overlay.
        foreach (var element in IntroElements) element.BeginAnimation(OpacityProperty, null);
        foreach (var letter in IntroTitleLetters.Children.OfType<TextBlock>()) letter.BeginAnimation(OpacityProperty, null);
        foreach (var (layer, spin, _, tilt) in _introWisps)
        {
            layer.BeginAnimation(OpacityProperty, null);
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            tilt.BeginAnimation(RotateTransform.AngleProperty, null);
        }
        IntroRaysRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        IntroStageShake.BeginAnimation(TranslateTransform.XProperty, null);
        IntroStageShake.BeginAnimation(TranslateTransform.YProperty, null);
        ShellInteractionHost.IsEnabled = true;
        _startupIntroPlaying = false;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(FocusFirstButton));
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(MaybeAskStartWithWindows));
    }

    private UIElement[] IntroElements =>
        [IntroCore, IntroCoreHalo, IntroOuterGlow, IntroRingOne, IntroRingTwo, IntroRingThree, IntroStreaksA, IntroStreaksB,
         IntroShockwave, IntroShockwaveTwo, IntroRays, IntroMark, IntroFlash, IntroGlint, IntroTaglineText];

    private void PrepareIntroScene()
    {
        var accent = (TryFindResource(ThemeApplier.AccentKey) as SolidColorBrush)?.Color ?? Colors.White;
        var light = Mix(accent, Colors.White, 0.55);
        IntroGlowCore.Color = Color.FromArgb(0xAA, accent.R, accent.G, accent.B);
        IntroGlowMid.Color = Color.FromArgb(0x30, accent.R, accent.G, accent.B);
        IntroHaloInner.Color = Color.FromArgb(0xC0, light.R, light.G, light.B);
        IntroHaloOuter.Color = Color.FromArgb(0x50, accent.R, accent.G, accent.B);
        IntroShockwave.Fill = SoftRing(light, 0xE0);
        IntroShockwaveTwo.Fill = SoftRing(accent, 0xC0);
        IntroTitleGlow.Color = accent;
        // The burst is a bloom of the accent colour from the centre, not a white screen; the stops
        // fall off gradually so it has no visible edge.
        var bloom = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0xD0, light.R, light.G, light.B), 0),
                new GradientStop(Color.FromArgb(0x90, accent.R, accent.G, accent.B), 0.22),
                new GradientStop(Color.FromArgb(0x38, accent.R, accent.G, accent.B), 0.55),
                new GradientStop(Color.FromArgb(0x10, accent.R, accent.G, accent.B), 0.8),
                new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1)
            }
        };
        bloom.Freeze();
        IntroFlash.Fill = bloom;
        BuildIntroRays(accent);
        BuildIntroStreaks(accent);
        BuildIntroWisps(accent, light);

        if (IntroTitleLetters.Children.Count == 0)
        {
            foreach (var character in IntroTitle)
            {
                IntroTitleLetters.Children.Add(new TextBlock
                {
                    Text = character.ToString(),
                    FontSize = 64,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    Margin = new Thickness(5, 0, 5, 0),
                    RenderTransform = new TranslateTransform()
                });
            }
        }

        foreach (var letter in IntroTitleLetters.Children.OfType<TextBlock>())
        {
            letter.BeginAnimation(OpacityProperty, null);
            letter.Opacity = 0;
        }
        foreach (var element in IntroElements)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = 0;
        }
        foreach (var (layer, _, _, _) in _introWisps)
        {
            layer.BeginAnimation(OpacityProperty, null);
            layer.Opacity = 0;
        }
        IntroLightBar.BeginAnimation(FrameworkElement.WidthProperty, null);
        IntroLightBar.Width = 0;
    }

    /// <summary>A soft band of light near the edge of a circle, fading on both sides.</summary>
    private static Brush SoftRing(Color color, byte alpha)
    {
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0.62),
                new GradientStop(Color.FromArgb((byte)(alpha * 0.35), color.R, color.G, color.B), 0.82),
                new GradientStop(Color.FromArgb(alpha, color.R, color.G, color.B), 0.93),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }
        };
        brush.Freeze();
        return brush;
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)(from.R + (to.R - from.R) * amount),
        (byte)(from.G + (to.G - from.G) * amount),
        (byte)(from.B + (to.B - from.B) * amount));

    /// <summary>
    /// Builds the orbiting wisps: each a comet-like arc of light (a wide soft glow and a bright
    /// thread, both tapering at the ends, brightest at the head) on its own cached layer, which
    /// spins inside a tilted, flattened frame so the orbits look like they circle the core in depth.
    /// </summary>
    private void BuildIntroWisps(Color accent, Color light)
    {
        if (_introWisps.Count > 0) return;
        const double box = 1000;
        const double radius = 380;
        foreach (var design in IntroWispDesigns)
        {
            var layer = new Grid { Width = box, Height = box, CacheMode = new BitmapCache(), RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0 };
            var spin = new RotateTransform();
            var size = new ScaleTransform(design.Size, design.Size);
            var transforms = new TransformGroup();
            transforms.Children.Add(spin);
            transforms.Children.Add(size);
            layer.RenderTransform = transforms;

            var arc = design.Arc * Math.PI / 180;
            Point At(double t, double offset)
            {
                var angle = -arc + arc * t;
                var r = radius * (1 + 0.04 * Math.Sin(3 * Math.PI * t)) + offset;
                return new Point(box / 2 + r * Math.Cos(angle), box / 2 + r * Math.Sin(angle));
            }
            System.Windows.Shapes.Path Ribbon(double thickness, Color head, byte headAlpha)
            {
                var geometry = new StreamGeometry();
                using (var context = geometry.Open())
                {
                    const int steps = 64;
                    context.BeginFigure(At(0, 0), true, true);
                    for (var step = 1; step <= steps; step++)
                    {
                        var t = step / (double)steps;
                        context.LineTo(At(t, thickness / 2 * Math.Pow(Math.Sin(Math.PI * Math.Min(1, t * 1.15)), 0.7)), false, true);
                    }
                    for (var step = steps; step >= 0; step--)
                    {
                        var t = step / (double)steps;
                        context.LineTo(At(t, -thickness / 2 * Math.Pow(Math.Sin(Math.PI * Math.Min(1, t * 1.15)), 0.7)), false, true);
                    }
                }
                geometry.Freeze();
                var brush = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = At(0, 0),
                    EndPoint = At(1, 0),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0),
                        new GradientStop(Color.FromArgb((byte)(headAlpha * 0.5), accent.R, accent.G, accent.B), 0.55),
                        new GradientStop(Color.FromArgb(headAlpha, head.R, head.G, head.B), 1)
                    }
                };
                brush.Freeze();
                return new System.Windows.Shapes.Path { Data = geometry, Fill = brush };
            }

            var ribbons = new Grid();
            if (design.Direction < 0) ribbons.RenderTransform = new ScaleTransform(-1, 1, box / 2, box / 2);
            ribbons.Children.Add(Ribbon(design.Thickness * 4.2, accent, 0x58));
            ribbons.Children.Add(Ribbon(design.Thickness * 1.8, accent, 0xA0));
            ribbons.Children.Add(Ribbon(design.Thickness * 0.7, light, 0xFF));
            layer.Children.Add(ribbons);

            var tilt = new RotateTransform(design.Tilt);
            var frame = new Grid { Width = box, Height = box, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5), IsHitTestVisible = false };
            var frameTransforms = new TransformGroup();
            frameTransforms.Children.Add(new ScaleTransform(1, design.Squash));
            frameTransforms.Children.Add(tilt);
            frame.RenderTransform = frameTransforms;
            frame.Children.Add(layer);
            IntroWispHost.Children.Add(frame);
            _introWisps.Add((layer, spin, size, tilt));
        }
    }

    /// <summary>Sixteen thin light rays fanning out from the centre, tinted with the theme accent.</summary>
    private void BuildIntroRays(Color accent)
    {
        if (_introRaysBuilt) return;
        _introRaysBuilt = true;
        const double radius = 900;
        const int rays = 16;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            for (var index = 0; index < rays; index++)
            {
                var angle = index * 2 * Math.PI / rays;
                var spread = index % 2 == 0 ? 0.035 : 0.018;
                context.BeginFigure(new Point(radius, radius), true, true);
                context.LineTo(new Point(radius + radius * Math.Cos(angle - spread), radius + radius * Math.Sin(angle - spread)), false, false);
                context.LineTo(new Point(radius + radius * Math.Cos(angle + spread), radius + radius * Math.Sin(angle + spread)), false, false);
            }
        }
        geometry.Freeze();
        var fill = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0xB0, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0x70, accent.R, accent.G, accent.B), 0.25),
                new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1)
            }
        };
        fill.Freeze();
        IntroRaysPath.Data = geometry;
        IntroRaysPath.Fill = fill;
    }

    /// <summary>Thin warp streaks between a ring near the core and the edge, tinted with the accent.</summary>
    private void BuildIntroStreaks(Color accent)
    {
        if (IntroStreaksAPath.Data is not null) return;
        foreach (var (path, seed) in new[] { (IntroStreaksAPath, 3), (IntroStreaksBPath, 11) })
        {
            var random = new Random(seed);
            const double centre = 900;
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                for (var index = 0; index < 56; index++)
                {
                    var angle = random.NextDouble() * 2 * Math.PI;
                    var inner = 220 + random.NextDouble() * 260;
                    var outer = inner + 120 + random.NextDouble() * 260;
                    var width = 0.004 + random.NextDouble() * 0.004;
                    context.BeginFigure(new Point(centre + inner * Math.Cos(angle), centre + inner * Math.Sin(angle)), true, true);
                    context.LineTo(new Point(centre + outer * Math.Cos(angle - width), centre + outer * Math.Sin(angle - width)), false, false);
                    context.LineTo(new Point(centre + outer * Math.Cos(angle + width), centre + outer * Math.Sin(angle + width)), false, false);
                }
            }
            geometry.Freeze();
            var fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0xFF, 255, 255, 255), 0.15),
                    new GradientStop(Color.FromArgb(0xE0, accent.R, accent.G, accent.B), 0.45),
                    new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 0.95)
                }
            };
            fill.Freeze();
            path.Data = geometry;
            path.Fill = fill;
        }
    }

    private double IntroTitleWidth()
    {
        IntroTitleLetters.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return IntroTitleLetters.DesiredSize.Width;
    }

    private static void AnimateScale(ScaleTransform transform, AnimationTimeline animation)
    {
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    /// <summary>A simple animation at a time (ms) on the intro's timeline.</summary>
    private DoubleAnimation Intro(double from, double to, int durationMs, int delayMs, IEasingFunction? easing) =>
        new(from, to, TimeSpan.FromMilliseconds(durationMs))
        {
            // Negative when the sound is already ahead: the animation starts part-way through.
            BeginTime = TimeSpan.FromMilliseconds(delayMs - _introShiftMs),
            EasingFunction = easing,
            FillBehavior = FillBehavior.HoldEnd
        };

    /// <summary>Linear keyframes at times (ms) relative to <paramref name="startMs"/> on the intro's timeline.</summary>
    private DoubleAnimationUsingKeyFrames Keyframes(int startMs, params (int AtMs, double Value)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(startMs - _introShiftMs), FillBehavior = FillBehavior.HoldEnd };
        foreach (var (at, value) in frames)
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(at))));
        return animation;
    }

    private IntroFrames Frames() => new(_introShiftMs);

    /// <summary>Builds keyframe animations from absolute intro times: linear moves and instant jumps.</summary>
    private sealed class IntroFrames(double shiftMs)
    {
        private readonly DoubleAnimationUsingKeyFrames _animation = new() { FillBehavior = FillBehavior.HoldEnd, BeginTime = TimeSpan.FromMilliseconds(-shiftMs) };
        private double _last = -1;

        public IntroFrames At(double ms, double value) => Add(new LinearDoubleKeyFrame(value), ms);
        public IntroFrames Jump(double ms, double value) => Add(new DiscreteDoubleKeyFrame(value), ms);

        private IntroFrames Add(DoubleKeyFrame frame, double ms)
        {
            // Keep key times strictly increasing so overlapping cues never reorder.
            ms = Math.Max(ms, _last + 1);
            _last = ms;
            frame.KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms));
            _animation.KeyFrames.Add(frame);
            return this;
        }

        public DoubleAnimationUsingKeyFrames Build() => _animation;
    }
}
