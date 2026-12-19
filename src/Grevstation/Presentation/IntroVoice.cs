using System.IO;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace Grevstation.Presentation;

/// <summary>
/// The announcer that says "Grevstation" as the intro's title lands. It uses the Windows speech
/// voice installed on the PC (no voice recording ships with Grevstation), pitched down and slowed,
/// then given a stadium echo and reverb. The result is cached as a WAV, so after the first start
/// it costs nothing. Every failure (no voices installed, speech service missing) means silence.
/// </summary>
public static class IntroVoice
{
    public const string Phrase = "Grevstation";
    private const int CacheVersion = 2;
    private static Task<string?>? _pending;

    /// <summary>Starts (or reuses) making the voice file; the task gives its path, or null.</summary>
    public static Task<string?> PrepareAsync(string cacheDirectory) =>
        _pending ??= Task.Run(() => CreateAsync(cacheDirectory));

    private static async Task<string?> CreateAsync(string cacheDirectory)
    {
        try
        {
            using var synthesizer = new SpeechSynthesizer();
            var voice = SpeechSynthesizer.AllVoices
                .Where(candidate => candidate.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(candidate => candidate.Gender == VoiceGender.Male)
                .ThenByDescending(candidate => candidate.Language.Equals("en-GB", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault() ?? SpeechSynthesizer.DefaultVoice;
            if (voice is null) return null;

            var path = Path.Combine(cacheDirectory, $"intro-voice-v{CacheVersion}-{Sanitise(voice.Id)}.wav");
            if (File.Exists(path)) return path;

            synthesizer.Voice = voice;
            var ssml =
                $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='{voice.Language}'>" +
                $"<prosody pitch='+6%' rate='-8%' volume='x-loud'><emphasis level='strong'>{Phrase}!</emphasis></prosody></speak>";
            using var stream = await synthesizer.SynthesizeSsmlToStreamAsync(ssml);
            var bytes = new byte[stream.Size];
            using (var reader = new DataReader(stream.GetInputStreamAt(0)))
            {
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
            }

            var wave = Process(bytes);
            if (wave is null) return null;
            Directory.CreateDirectory(cacheDirectory);
            var temporary = path + $".{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(temporary, wave);
            File.Move(temporary, path, overwrite: true);
            return path;
        }
        catch (Exception)
        {
            // Speech is decoration: any failure (missing components, COM errors) is silence.
            return null;
        }
    }

    /// <summary>
    /// Turns the speech engine's WAV into the announcer's shout: brightened, doubled into a small
    /// gang of voices, driven into soft saturation for a little grit, then given a stadium echo and
    /// reverb, as 44.1 kHz stereo.
    /// </summary>
    internal static byte[]? Process(byte[] wave)
    {
        if (!TryReadPcm(wave, out var samples, out var sourceRate)) return null;
        var rate = IntroSoundtrack.SampleRate;
        var resampled = Shout(Resample(samples, sourceRate, rate), rate);
        var tail = (int)(rate * 1.2);
        var length = resampled.Length + tail;
        var dry = new double[length];
        Array.Copy(resampled, dry, resampled.Length);

        // Stadium echo: two repeats, the second wider.
        var left = new double[length];
        var right = new double[length];
        var echo1 = (int)(rate * 0.19);
        var echo2 = (int)(rate * 0.38);
        for (var i = 0; i < length; i++)
        {
            var value = dry[i];
            var first = i >= echo1 ? dry[i - echo1] * 0.34 : 0;
            var second = i >= echo2 ? dry[i - echo2] * 0.16 : 0;
            left[i] = value + first + second * 1.2;
            right[i] = value + first * 0.8 + second;
        }
        var wetL = IntroSoundtrack.Reverb(left, [1557, 1617, 1491, 1422], [225, 556]);
        var wetR = IntroSoundtrack.Reverb(right, [1617, 1557, 1422, 1491], [341, 441]);
        for (var i = 0; i < length; i++)
        {
            left[i] += 0.45 * wetL[i];
            right[i] += 0.45 * wetR[i];
        }
        return WaveWriter.Stereo(left, right, 0.62, rate);
    }

    /// <summary>The shout: presence boost, three slightly offset voices, and gentle distortion.</summary>
    internal static double[] Shout(double[] voice, int rate)
    {
        var peak = voice.Length == 0 ? 0 : voice.Max(Math.Abs);
        if (peak <= 0) return voice;
        // Brighten: add a high-passed copy so it cuts through like a shout.
        var bright = new double[voice.Length];
        var previous = 0d;
        for (var i = 0; i < voice.Length; i++)
        {
            var x = voice[i] / peak;
            bright[i] = x + 0.7 * (x - previous);
            previous = x;
        }
        // A small gang: two more copies a few milliseconds behind, their delay wavering slightly.
        var gang = new double[voice.Length];
        for (var i = 0; i < voice.Length; i++)
        {
            var t = i / (double)rate;
            var first = i - rate * (0.011 + 0.0015 * Math.Sin(2 * Math.PI * 0.9 * t));
            var second = i - rate * (0.023 + 0.002 * Math.Sin(2 * Math.PI * 1.3 * t + 1));
            gang[i] = bright[i] + 0.55 * Sample(bright, first) + 0.4 * Sample(bright, second);
        }
        // A little grit: drive into soft clipping and blend with the clean shout.
        var gangPeak = gang.Max(Math.Abs);
        for (var i = 0; i < gang.Length; i++)
        {
            var x = gang[i] / gangPeak;
            gang[i] = 0.65 * Math.Tanh(2.6 * x) / Math.Tanh(2.6) + 0.35 * x;
        }
        return gang;
    }

    private static double Sample(double[] source, double position)
    {
        if (position < 0) return 0;
        var index = (int)position;
        if (index + 1 >= source.Length) return 0;
        var fraction = position - index;
        return source[index] + (source[index + 1] - source[index]) * fraction;
    }

    private static bool TryReadPcm(byte[] wave, out double[] samples, out int sampleRate)
    {
        samples = [];
        sampleRate = 0;
        if (wave.Length < 44 || System.Text.Encoding.ASCII.GetString(wave, 0, 4) != "RIFF") return false;
        int channels = 0, bits = 0, position = 12;
        while (position + 8 <= wave.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(wave, position, 4);
            var size = BitConverter.ToInt32(wave, position + 4);
            var body = position + 8;
            if (id == "fmt ")
            {
                if (BitConverter.ToInt16(wave, body) != 1) return false; // PCM only
                channels = BitConverter.ToInt16(wave, body + 2);
                sampleRate = BitConverter.ToInt32(wave, body + 4);
                bits = BitConverter.ToInt16(wave, body + 14);
            }
            else if (id == "data" && channels > 0 && bits == 16)
            {
                var available = Math.Min(size, wave.Length - body);
                var frames = available / (2 * channels);
                samples = new double[frames];
                for (var frame = 0; frame < frames; frame++)
                {
                    var sum = 0d;
                    for (var channel = 0; channel < channels; channel++)
                        sum += BitConverter.ToInt16(wave, body + (frame * channels + channel) * 2) / 32768d;
                    samples[frame] = sum / channels;
                }
                return frames > 0 && sampleRate > 0;
            }
            position = body + size + (size % 2);
        }
        return false;
    }

    private static double[] Resample(double[] source, int fromRate, int toRate)
    {
        if (fromRate == toRate) return source;
        var length = (int)((long)source.Length * toRate / fromRate);
        var result = new double[length];
        for (var i = 0; i < length; i++)
        {
            var position = i * (double)fromRate / toRate;
            var index = (int)position;
            var fraction = position - index;
            var a = source[Math.Min(index, source.Length - 1)];
            var b = source[Math.Min(index + 1, source.Length - 1)];
            result[i] = a + (b - a) * fraction;
        }
        return result;
    }

    private static string Sanitise(string value) =>
        new(value.Select(character => char.IsLetterOrDigit(character) ? character : '_').TakeLast(40).ToArray());
}
