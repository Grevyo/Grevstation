using System.IO;
using System.Media;
using System.Windows.Media;

namespace Grevstation.Presentation;

public enum ShellSound
{
    Navigate,
    Select,
    Back,
    Confirm,
    Error,
    Startup,
    Notification,
    PageOpen,
    MenuOpen,
    MenuClose,
    SignIn,
    Favourite,
    ControllerConnected,
    ControllerDisconnected
}

/// <summary>
/// Grevstation's interface sounds. Each sound is synthesised once (no audio assets to ship) into a
/// small WAV file and played through WPF's MediaPlayer, so Grevstation has its own entry in the
/// Windows Volume Mixer instead of sharing the often-muted "System sounds" slider, and a quick run
/// of sounds can overlap instead of cutting each other off. Where MediaPlayer is unavailable (Windows
/// N editions without media components) it falls back to the older in-memory SoundPlayer.
/// Must be used from the UI thread; sound must never interrupt navigation, so every failure is silent.
/// </summary>
public sealed class ShellFeedbackPlayer : IDisposable
{
    private const int SampleRate = 44100;
    private const int VoicesPerSound = 3;
    private readonly string _cacheDirectory;
    private readonly Dictionary<ShellSound, MediaPlayer[]> _voices = new();
    private readonly Dictionary<ShellSound, int> _nextVoice = new();
    private bool _mediaPlayerFailed;
    private SoundPlayer? _fallback;

    public ShellFeedbackPlayer(string? cacheDirectory = null) =>
        // v10: bump when the sound design changes so stale cached files are never played.
        _cacheDirectory = cacheDirectory ?? Path.Combine(Path.GetTempPath(), "Grevstation", "Sounds", "v10");

    /// <summary>Where rendered sounds are cached (the intro voice is cached here too).</summary>
    public string CacheDirectory => _cacheDirectory;

    private MediaPlayer? _introPlayer;

    /// <summary>
    /// Gets the startup intro ready to start on cue: renders the soundtrack with the announcer mixed
    /// in (off the UI thread, cached after the first time), opens it, and returns once Windows has
    /// actually loaded it, so <see cref="StartIntro"/> starts sound at once. Null when there is no
    /// media playback (the caller then plays the plain startup sound) or it took too long.
    /// </summary>
    public async Task<MediaPlayer?> PrepareIntroAsync(bool withVoice, int volumePercent, TimeSpan timeout)
    {
        var volume = Math.Clamp(volumePercent, 0, 100) / 100d;
        if (volume <= 0 || _mediaPlayerFailed) return null;
        try
        {
            var cache = _cacheDirectory;
            var file = await Task.Run(async () =>
            {
                string? voicePath = null;
                if (withVoice)
                {
                    var voice = IntroVoice.PrepareAsync(cache);
                    if (await Task.WhenAny(voice, Task.Delay(timeout)) == voice) voicePath = voice.Result;
                }
                var name = voicePath is null ? "intro.wav" : $"intro-{Path.GetFileNameWithoutExtension(voicePath)}.wav";
                var path = Path.Combine(cache, name);
                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(cache);
                    var wave = IntroSoundtrack.RenderWave(1, voicePath is null ? null : await File.ReadAllBytesAsync(voicePath));
                    var temporary = path + $".{Guid.NewGuid():N}.tmp";
                    await File.WriteAllBytesAsync(temporary, wave);
                    File.Move(temporary, path, overwrite: true);
                }
                return path;
            });

            _introPlayer?.Close();
            var player = new MediaPlayer();
            _introPlayer = player;
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaOpened += (_, _) => opened.TrySetResult(true);
            player.MediaFailed += (_, _) => { _mediaPlayerFailed = true; opened.TrySetResult(false); };
            player.Volume = volume;
            player.Open(new Uri(file, UriKind.Absolute));
            if (await Task.WhenAny(opened.Task, Task.Delay(timeout)) != opened.Task || !opened.Task.Result) return null;
            return player;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or UriFormatException)
        {
            return null;
        }
    }

    /// <summary>Stops the startup intro's music (the intro was skipped or finished).</summary>
    public void StopIntro()
    {
        if (_voices.TryGetValue(ShellSound.Startup, out var voices))
            foreach (var voice in voices) voice.Stop();
        _introPlayer?.Stop();
        _fallback?.Stop();
    }

    public void Play(ShellSound sound, int volumePercent)
    {
        var volume = Math.Clamp(volumePercent, 0, 100) / 100d;
        if (volume <= 0) return;
        try
        {
            if (!_mediaPlayerFailed && TryPlayWithMediaPlayer(sound, volume)) return;
            PlayWithSoundPlayer(sound, volume);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Presentation feedback must never interrupt controller navigation.
        }
    }

    private bool TryPlayWithMediaPlayer(ShellSound sound, double volume)
    {
        if (!_voices.TryGetValue(sound, out var voices))
        {
            var file = EnsureSoundFile(sound);
            voices = new MediaPlayer[VoicesPerSound];
            for (var index = 0; index < voices.Length; index++)
            {
                var player = new MediaPlayer();
                player.MediaFailed += (_, _) => _mediaPlayerFailed = true;
                player.Open(new Uri(file, UriKind.Absolute));
                voices[index] = player;
            }
            _voices[sound] = voices;
        }

        // Round-robin voices so a fast run of the same sound overlaps naturally.
        var next = _nextVoice.GetValueOrDefault(sound);
        _nextVoice[sound] = (next + 1) % voices.Length;
        var voice = voices[next];
        voice.Stop();
        voice.Volume = volume;
        voice.Position = TimeSpan.Zero;
        voice.Play();
        return !_mediaPlayerFailed;
    }

    private void PlayWithSoundPlayer(ShellSound sound, double volume)
    {
        var bytes = RenderWave(sound, volume);
        _fallback?.Stop();
        _fallback?.Dispose();
        _fallback = new SoundPlayer(new MemoryStream(bytes));
        _fallback.Play();
    }

    private string EnsureSoundFile(ShellSound sound)
    {
        Directory.CreateDirectory(_cacheDirectory);
        var path = Path.Combine(_cacheDirectory, $"{sound.ToString().ToLowerInvariant()}.wav");
        if (!File.Exists(path))
        {
            var temporary = path + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temporary, RenderWave(sound, 1));
            File.Move(temporary, path, overwrite: true);
        }
        return path;
    }

    /// <summary>One tone in a sound: when it starts, its pitch (gliding to an end pitch), length,
    /// loudness and how bright it is (how much of the 2nd/3rd harmonic is mixed in).</summary>
    private readonly record struct Tone(int StartMs, double Frequency, double EndFrequency, int Milliseconds, double Level, double Brightness);

    /// <summary>The sound design. Short, soft and console-like: navigation is a tiny tick, selection
    /// rises, back falls, confirm is a bright three-note chime, error is low and dull.</summary>
    private static Tone[] Design(ShellSound sound) => sound switch
    {
        ShellSound.Navigate => [new(0, 1320, 1250, 45, 0.55, 0.25)],
        ShellSound.Select => [new(0, 660, 680, 70, 0.75, 0.35), new(45, 990, 1000, 110, 0.7, 0.3)],
        ShellSound.Back => [new(0, 880, 860, 70, 0.7, 0.3), new(45, 587, 560, 120, 0.7, 0.25)],
        ShellSound.Confirm => [new(0, 784, 784, 90, 0.7, 0.35), new(70, 988, 988, 90, 0.7, 0.35), new(140, 1319, 1319, 260, 0.75, 0.4)],
        ShellSound.Error => [new(0, 233, 220, 140, 0.9, 0.55), new(110, 175, 165, 200, 0.9, 0.5)],
        ShellSound.Notification => [new(0, 1047, 1047, 140, 0.65, 0.3), new(120, 1568, 1568, 320, 0.6, 0.3)],
        // A soft upward sweep under the select sound as a new page slides in.
        ShellSound.PageOpen => [new(0, 440, 880, 160, 0.45, 0.15), new(60, 1320, 1320, 140, 0.3, 0.2)],
        ShellSound.MenuOpen => [new(0, 740, 1110, 90, 0.6, 0.3), new(50, 1480, 1480, 130, 0.45, 0.25)],
        ShellSound.MenuClose => [new(0, 1110, 740, 90, 0.6, 0.3), new(50, 554, 554, 110, 0.45, 0.25)],
        // Welcome: a warm major arpeggio.
        ShellSound.SignIn => [new(0, 523, 523, 120, 0.6, 0.3), new(80, 659, 659, 120, 0.6, 0.3), new(160, 784, 784, 120, 0.6, 0.3), new(240, 1047, 1047, 380, 0.65, 0.35)],
        // A bright sparkle for starring a game.
        ShellSound.Favourite => [new(0, 1568, 1568, 70, 0.5, 0.4), new(50, 2093, 2093, 70, 0.5, 0.4), new(100, 2637, 2637, 220, 0.5, 0.35)],
        ShellSound.ControllerConnected => [new(0, 587, 587, 90, 0.6, 0.35), new(90, 880, 880, 200, 0.65, 0.35)],
        ShellSound.ControllerDisconnected => [new(0, 880, 880, 90, 0.6, 0.35), new(90, 587, 587, 200, 0.6, 0.35)],
        _ => [new(0, 392, 392, 900, 0.5, 0.4), new(180, 587, 587, 900, 0.5, 0.35), new(360, 784, 784, 1000, 0.5, 0.3), new(560, 1175, 1175, 1100, 0.45, 0.25)]
    };

    /// <summary>Renders a sound as a 16-bit mono PCM WAV file. Public so tests can check the format
    /// and that every sound is audible but never clips.</summary>
    public static byte[] RenderWave(ShellSound sound, double volume)
    {
        // The startup sound is the intro's full stereo soundtrack.
        if (sound == ShellSound.Startup) return IntroSoundtrack.RenderWave(volume);
        var tones = Design(sound);
        var totalMs = tones.Max(tone => tone.StartMs + tone.Milliseconds) + 20;
        var samples = new double[SampleRate * totalMs / 1000];
        foreach (var tone in tones)
        {
            var start = SampleRate * tone.StartMs / 1000;
            var count = SampleRate * tone.Milliseconds / 1000;
            var phase = 0d;
            for (var index = 0; index < count && start + index < samples.Length; index++)
            {
                var progress = index / (double)count;
                var frequency = tone.Frequency + (tone.EndFrequency - tone.Frequency) * progress;
                phase += 2 * Math.PI * frequency / SampleRate;
                // A 4 ms attack avoids clicks; the exponential decay makes it ring like a chime.
                var attack = Math.Min(1d, index / (SampleRate * 0.004));
                var decay = Math.Exp(-4.5 * progress);
                var release = Math.Min(1d, (count - index) / (SampleRate * 0.01));
                var wave = Math.Sin(phase) + tone.Brightness * 0.5 * Math.Sin(2 * phase) + tone.Brightness * 0.25 * Math.Sin(3 * phase);
                samples[start + index] += wave / (1 + 0.75 * tone.Brightness) * tone.Level * attack * decay * release;
            }
        }

        // Normalise to a fixed peak so every sound sits at the same loudness, never clipping.
        var peak = samples.Max(Math.Abs);
        var gain = peak > 0 ? 0.5 / peak * Math.Clamp(volume, 0, 1) : 0;
        using var stream = new MemoryStream(44 + samples.Length * sizeof(short));
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            var dataLength = samples.Length * sizeof(short);
            writer.Write("RIFF"u8.ToArray()); writer.Write(36 + dataLength); writer.Write("WAVE"u8.ToArray());
            writer.Write("fmt "u8.ToArray()); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(SampleRate); writer.Write(SampleRate * sizeof(short)); writer.Write((short)sizeof(short)); writer.Write((short)16);
            writer.Write("data"u8.ToArray()); writer.Write(dataLength);
            foreach (var sample in samples) writer.Write((short)Math.Round(sample * gain * short.MaxValue));
        }
        return stream.ToArray();
    }

    public void Dispose()
    {
        foreach (var player in _voices.Values.SelectMany(voices => voices))
        {
            player.Stop();
            player.Close();
        }
        _voices.Clear();
        _introPlayer?.Stop();
        _introPlayer?.Close();
        _fallback?.Stop();
        _fallback?.Dispose();
    }
}
