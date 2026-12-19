using System.IO;

namespace Grevstation.Presentation;

/// <summary>
/// The startup intro's music, synthesised (no audio assets) into a stereo WAV that the intro
/// animation in MainWindow.StartupIntro.cs is locked to. Timeline (seconds):
/// <list type="bullet">
/// <item>0 - <see cref="SuckOutSeconds"/>: the build-up. A sub drone creeps up; a whoosh as each energy
/// wisp appears (<see cref="WispSeconds"/>); a heartbeat on every <see cref="BeatSeconds"/> beat, faster
/// and faster until it becomes a roll; strings swell and bend up a semitone; a choir fades in; a high
/// whine climbs; timpani and a noise riser drive into the hit.</item>
/// <item><see cref="SuckOutSeconds"/> - <see cref="ImpactSeconds"/>: the suck-out, near silence.</item>
/// <item><see cref="ImpactSeconds"/>: the impact. A pitch-dropping boom, a crash, a held brass and choir
/// sus4 chord that resolves to major at <see cref="ResolveSeconds"/>, a bell arpeggio from
/// <see cref="ArpeggioSeconds"/>, the announcer at <see cref="VoiceSeconds"/> (mixed in, so it can never
/// drift), and a long tail into the shell.</item>
/// </list>
/// Strings, choir and brass are wavetables (one cycle built once, then read back), so the whole
/// track renders in well under a second, off the UI thread; ShellFeedbackPlayer caches the file.
/// </summary>
public static class IntroSoundtrack
{
    public const int SampleRate = 44100;
    public const double SuckOutSeconds = 6.00;
    public const double ImpactSeconds = 6.15;
    public const double ArpeggioSeconds = 6.50;
    public const double VoiceSeconds = 6.55;
    public const double ResolveSeconds = 7.00;
    public const double LengthSeconds = 10.0;

    /// <summary>When each orbiting energy wisp appears (the animation fades one in at each).</summary>
    public static readonly double[] WispSeconds = [0.8, 1.7, 2.6, 3.4, 4.2];

    /// <summary>The heartbeat's "lub": the core pulses, the scene swells and a ring lands on it. It
    /// starts like a resting heart and races (gaps shrink by a fifth, never under 200 ms).</summary>
    public static readonly double[] BeatSeconds = BuildBeats();

    /// <summary>The softer "dub" that follows each beat.</summary>
    public static readonly double[] DubSeconds = BeatSeconds
        .Select((beat, index) => beat + Math.Min(0.17, 0.3 * ((index + 1 < BeatSeconds.Length ? BeatSeconds[index + 1] : SuckOutSeconds) - beat)))
        .ToArray();

    private const double BuildUpGain = 0.6;
    private const double HeartGain = 0.62;
    private const int TableSize = 4096;
    private static readonly Lazy<double[]> StringTable = new(() => BuildTable(harmonic => 1.0 / harmonic, 24));
    private static readonly Lazy<double[]> BrassTable = new(() => BuildTable(harmonic => Math.Pow(harmonic, -0.75) * (harmonic % 2 == 1 ? 1 : 0.7), 20));
    // An "aah" vowel: harmonics weighted by formant peaks near 800, 1150 and 2900 Hz for a ~220 Hz voice.
    private static readonly Lazy<double[]> ChoirTable = new(() => BuildTable(harmonic =>
    {
        var frequency = harmonic * 220.0;
        return Formant(frequency, 800, 90) + 0.6 * Formant(frequency, 1150, 110) + 0.25 * Formant(frequency, 2900, 160) + 0.05 / harmonic;
    }, 18));

    private static double[] BuildBeats()
    {
        var beats = new List<double>();
        var at = 1.0;
        var gap = 0.95;
        while (at < SuckOutSeconds - 0.12)
        {
            beats.Add(Math.Round(at, 3));
            at += gap;
            gap = Math.Max(0.2, gap * 0.82);
        }
        return [.. beats];
    }

    /// <summary>Renders the intro as a 16-bit stereo PCM WAV at <paramref name="volume"/> (0-1),
    /// with the announcer (a WAV written by <see cref="IntroVoice"/>) mixed in when given.</summary>
    public static byte[] RenderWave(double volume, byte[]? voiceWave = null)
    {
        var (left, right) = Render();
        if (voiceWave is not null && WaveWriter.TryReadStereo(voiceWave, out var voiceL, out var voiceR))
            MixVoice(left, right, voiceL, voiceR);
        return WaveWriter.Stereo(left, right, 0.6 * Math.Clamp(volume, 0, 1), SampleRate);
    }

    /// <summary>Lays the announcer over the music, ducking the music a little under it.</summary>
    private static void MixVoice(double[] left, double[] right, double[] voiceL, double[] voiceR)
    {
        var musicPeak = 0d;
        for (var i = 0; i < left.Length; i++) musicPeak = Math.Max(musicPeak, Math.Max(Math.Abs(left[i]), Math.Abs(right[i])));
        var voicePeak = 0d;
        for (var i = 0; i < voiceL.Length; i++) voicePeak = Math.Max(voicePeak, Math.Max(Math.Abs(voiceL[i]), Math.Abs(voiceR[i])));
        if (musicPeak <= 0 || voicePeak <= 0) return;
        var voiceGain = 1.1 * musicPeak / voicePeak;
        var start = (int)(SampleRate * VoiceSeconds);
        var duckRamp = SampleRate * 0.03;
        var voiceEnd = start + voiceL.Length;
        for (var i = start; i < left.Length; i++)
        {
            var into = Math.Min(1, (i - start) / duckRamp);
            var outOf = Math.Min(1, Math.Max(0, (voiceEnd - i) / (SampleRate * 0.4)));
            var duck = 1 - 0.3 * Math.Min(into, outOf);
            left[i] *= duck;
            right[i] *= duck;
            var v = i - start;
            if (v >= 0 && v < voiceL.Length)
            {
                left[i] += voiceL[v] * voiceGain;
                right[i] += voiceR[v] * voiceGain;
            }
        }
    }

    internal static (double[] Left, double[] Right) Render()
    {
        var length = (int)(SampleRate * LengthSeconds);
        var dryL = new double[length];
        var dryR = new double[length];
        var sub = new double[length];
        var heart = new double[length];
        var random = new Random(1977);
        var suckOut = (int)(SampleRate * SuckOutSeconds);
        var impact = (int)(SampleRate * ImpactSeconds);

        // --- Build-up -------------------------------------------------------------------------

        // Sub drone: root and fifth creeping up from near silence.
        double phaseA = 0, phaseB = 0;
        for (var i = 0; i < suckOut; i++)
        {
            var t = i / (double)suckOut;
            var root = 38 + 17 * t;
            phaseA += 2 * Math.PI * root / SampleRate;
            phaseB += 2 * Math.PI * root * 1.5 / SampleRate;
            var fadeIn = Math.Min(1, i / (SampleRate * 1.2));
            sub[i] += (Math.Sin(phaseA) + 0.45 * Math.Sin(phaseB)) * 0.42 * (0.2 + 0.8 * t * t) * fadeIn;
        }

        // A whoosh as each wisp sweeps in, alternating sides.
        for (var w = 0; w < WispSeconds.Length; w++)
            Whoosh(dryL, dryR, WispSeconds[w] - 0.35, 1.2, 0.16 + 0.05 * w, w % 2 == 0 ? -1 : 1, random);

        // The heart: a deep, punchy "lub" (a sub drop with a knock on top) and a lighter "dub" on
        // every beat, louder as it races. Kept on its own track so it sits on top of the build.
        for (var beat = 0; beat < BeatSeconds.Length; beat++)
        {
            var level = 0.55 + 0.45 * beat / (BeatSeconds.Length - 1);
            Thump(heart, BeatSeconds[beat], 150, 40, 0.42, level, drive: 2.6);
            Knock(heart, BeatSeconds[beat], level * 0.45, random);
            Thump(heart, DubSeconds[beat], 170, 48, 0.26, level * 0.62, drive: 2.4);
            Knock(heart, DubSeconds[beat], level * 0.25, random);
        }

        // Strings: a dark chord swelling from 1.2 s and bending up a semitone.
        double[] tension = [73.42, 110.0, 146.83, 174.61, 220.0, 293.66];
        for (var n = 0; n < tension.Length; n++)
        {
            Voice(dryL, StringTable.Value, 1.2, SuckOutSeconds - 1.2, tension[n] * 0.997, 0.10, attack: 3.0, release: 0.03, bend: 1.0595, vibrato: 0.004, vibratoRate: 5.1 + n * 0.13);
            Voice(dryR, StringTable.Value, 1.2, SuckOutSeconds - 1.2, tension[n] * 1.003, 0.10, attack: 3.0, release: 0.03, bend: 1.0595, vibrato: 0.004, vibratoRate: 5.3 + n * 0.11);
        }
        Voice(dryL, StringTable.Value, 3.0, SuckOutSeconds - 3.0, 587.33, 0.05, attack: 2.2, release: 0.03, bend: 1.0595, vibrato: 0.006, vibratoRate: 6.5, tremolo: 11);
        Voice(dryR, StringTable.Value, 3.0, SuckOutSeconds - 3.0, 880.0, 0.05, attack: 2.2, release: 0.03, bend: 1.0595, vibrato: 0.006, vibratoRate: 6.8, tremolo: 12);

        // Choir "aah" fading in from 3.2 s.
        foreach (var (note, pan) in new[] { (146.83, -0.5), (220.0, 0.5), (293.66, -0.2), (440.0, 0.3) })
            ChoirVoice(dryL, dryR, 3.2, SuckOutSeconds - 3.2, note, 0.08, attack: 2.0, release: 0.03, pan, bend: 1.0595);

        // A high whine climbing for the last stretch.
        var whinePhase = 0d;
        var whineStart = (int)(SampleRate * 4.4);
        for (var i = whineStart; i < suckOut; i++)
        {
            var t = (i - whineStart) / (double)(suckOut - whineStart);
            whinePhase += 2 * Math.PI * (440 * Math.Pow(4, t) * (1 + 0.006 * Math.Sin(2 * Math.PI * 6 * i / SampleRate))) / SampleRate;
            var value = Math.Sin(whinePhase) * 0.05 * t * t;
            dryL[i] += value;
            dryR[i] += value;
        }

        // Timpani roll accelerating from 4.6 s into the suck-out.
        for (var hit = 4.6; hit < SuckOutSeconds - 0.02;)
        {
            var progress = (hit - 4.6) / (SuckOutSeconds - 4.6);
            Timpani(sub, dryL, dryR, hit, 0.25 + 0.75 * progress, random);
            hit += 0.18 - 0.13 * progress;
        }

        // Noise riser from 4.2 s.
        double hpPrevInL = 0, hpPrevOutL = 0, hpPrevInR = 0, hpPrevOutR = 0;
        var riserStart = (int)(SampleRate * 4.2);
        for (var i = riserStart; i < suckOut; i++)
        {
            var t = (i - riserStart) / (double)(suckOut - riserStart);
            var inL = random.NextDouble() * 2 - 1;
            var inR = random.NextDouble() * 2 - 1;
            var a = 0.97 - 0.25 * t;
            hpPrevOutL = a * (hpPrevOutL + inL - hpPrevInL); hpPrevInL = inL;
            hpPrevOutR = a * (hpPrevOutR + inR - hpPrevInR); hpPrevInR = inR;
            var level = 0.28 * Math.Pow(t, 2.6);
            dryL[i] += hpPrevOutL * level;
            dryR[i] += hpPrevOutR * level;
        }

        // --- Impact ---------------------------------------------------------------------------

        var boomPhase = 0d;
        var boomLength = (int)(SampleRate * 2.4);
        for (var i = 0; i < boomLength && impact + i < length; i++)
        {
            var t = i / (double)boomLength;
            boomPhase += 2 * Math.PI * (30 + 130 * Math.Exp(-7 * t)) / SampleRate;
            sub[impact + i] += Math.Tanh(3.0 * Math.Sin(boomPhase)) * 1.4 * Math.Exp(-2.4 * t);
        }
        double crashL = 0, crashR = 0, crashInL = 0, crashInR = 0;
        var crashLength = (int)(SampleRate * 3.6);
        for (var i = 0; i < crashLength && impact + i < length; i++)
        {
            var t = i / (double)SampleRate;
            var inL = random.NextDouble() * 2 - 1;
            var inR = random.NextDouble() * 2 - 1;
            crashL = 0.86 * (crashL + inL - crashInL); crashInL = inL;
            crashR = 0.86 * (crashR + inR - crashInR); crashInR = inR;
            var crack = Math.Exp(-300 * t) * 0.6;
            var crash = 0.24 * Math.Exp(-1.1 * t);
            dryL[impact + i] += inL * crack + crashL * crash;
            dryR[impact + i] += inR * crack + crashR * crash;
        }

        // The held chord: Dsus4 at the hit, resolving to D major as the name lands.
        var holdSeconds = LengthSeconds - ImpactSeconds;
        double[] chord = [73.42, 110.0, 146.83, 220.0, 293.66, 440.0];
        foreach (var note in chord)
        {
            Voice(dryL, BrassTable.Value, ImpactSeconds, holdSeconds, note * 0.996, 0.11, attack: 0.012, release: 1.6, decay: 0.24, vibrato: 0.003, vibratoRate: 5);
            Voice(dryR, BrassTable.Value, ImpactSeconds, holdSeconds, note * 1.004, 0.11, attack: 0.012, release: 1.6, decay: 0.24, vibrato: 0.003, vibratoRate: 5.4);
        }
        Voice(dryL, BrassTable.Value, ImpactSeconds, ResolveSeconds - ImpactSeconds + 0.05, 196.0, 0.11, attack: 0.012, release: 0.08, decay: 0.2);
        Voice(dryR, BrassTable.Value, ImpactSeconds, ResolveSeconds - ImpactSeconds + 0.05, 392.0, 0.08, attack: 0.012, release: 0.08, decay: 0.2);
        Voice(dryL, BrassTable.Value, ResolveSeconds, LengthSeconds - ResolveSeconds, 185.0, 0.11, attack: 0.18, release: 1.6, decay: 0.24);
        Voice(dryR, BrassTable.Value, ResolveSeconds, LengthSeconds - ResolveSeconds, 369.99, 0.08, attack: 0.18, release: 1.6, decay: 0.24);
        foreach (var (note, pan) in new[] { (146.83, -0.6), (220.0, 0.6), (293.66, -0.3), (440.0, 0.3), (587.33, 0) })
            ChoirVoice(dryL, dryR, ImpactSeconds, holdSeconds, note, 0.085, attack: 0.05, release: 1.8, pan, decay: 0.14);
        ChoirVoice(dryL, dryR, ImpactSeconds, ResolveSeconds - ImpactSeconds + 0.05, 392.0, 0.07, attack: 0.05, release: 0.1, 0.2);
        ChoirVoice(dryL, dryR, ResolveSeconds, LengthSeconds - ResolveSeconds, 369.99, 0.08, attack: 0.25, release: 1.8, 0.2, decay: 0.12);
        Voice(dryL, StringTable.Value, ImpactSeconds, holdSeconds, 36.71, 0.16, attack: 0.02, release: 1.8, decay: 0.16);
        Voice(dryR, StringTable.Value, ImpactSeconds, holdSeconds, 36.71, 0.16, attack: 0.02, release: 1.8, decay: 0.16);

        double[] arpeggio = [587.33, 739.99, 880.0, 1174.66, 1318.51, 1479.98, 1760.0, 2349.32];
        for (var n = 0; n < arpeggio.Length; n++)
            Bell(dryL, dryR, ArpeggioSeconds + n * 0.1, arpeggio[n], 1.2, 0.15, n % 2 == 0 ? -0.5 : 0.5);

        // --- Mix ------------------------------------------------------------------------------

        // The music pumps with the heart: it ducks on every lub and swells back before the next.
        var beatIndex = -1;
        for (var i = 0; i < suckOut; i++)
        {
            var t = i / (double)SampleRate;
            while (beatIndex + 1 < BeatSeconds.Length && BeatSeconds[beatIndex + 1] <= t) beatIndex++;
            var pump = beatIndex < 0 ? 1 : 1 - 0.5 * Math.Exp(-(t - BeatSeconds[beatIndex]) / 0.16) * Math.Min(1, (t - BeatSeconds[beatIndex]) / 0.008 + 0.2);
            dryL[i] *= BuildUpGain * pump; dryR[i] *= BuildUpGain * pump; sub[i] *= BuildUpGain;
        }
        var duckFade = (int)(SampleRate * 0.03);
        for (var i = suckOut; i < impact; i++)
        {
            var gain = Math.Max(0.02, 1 - (i - suckOut) / (double)duckFade);
            dryL[i] *= gain; dryR[i] *= gain; sub[i] *= gain; heart[i] *= gain;
        }

        var wetL = Reverb(dryL, [1557, 1617, 1491, 1422], [225, 556]);
        var wetR = Reverb(dryR, [1617, 1557, 1422, 1491], [341, 441]);
        var left = new double[length];
        var right = new double[length];
        for (var i = 0; i < length; i++)
        {
            var fade = Math.Min(1, (length - i) / (SampleRate * 0.9));
            left[i] = (dryL[i] + 0.42 * wetL[i] + sub[i] + HeartGain * heart[i]) * fade;
            right[i] = (dryR[i] + 0.42 * wetR[i] + sub[i] + HeartGain * heart[i]) * fade;
        }
        return (left, right);
    }

    private static double Formant(double frequency, double centre, double width) =>
        Math.Exp(-Math.Pow((frequency - centre) / width, 2) / 2);

    private static double[] BuildTable(Func<int, double> amplitude, int harmonics)
    {
        var table = new double[TableSize];
        for (var h = 1; h <= harmonics; h++)
        {
            var a = amplitude(h);
            if (a < 1e-4) continue;
            for (var i = 0; i < TableSize; i++) table[i] += a * Math.Sin(2 * Math.PI * h * i / TableSize);
        }
        var peak = table.Max(Math.Abs);
        for (var i = 0; i < TableSize; i++) table[i] /= peak;
        return table;
    }

    private static void Voice(double[] channel, double[] table, double startSeconds, double seconds, double frequency, double level,
        double attack, double release, double decay = 0, double bend = 1, double vibrato = 0, double vibratoRate = 5, double tremolo = 0)
    {
        var start = (int)(SampleRate * startSeconds);
        var count = (int)(SampleRate * seconds);
        var phase = 0d;
        for (var i = 0; i < count && start + i < channel.Length; i++)
        {
            var t = i / (double)SampleRate;
            var progress = i / (double)count;
            var f = frequency * Math.Pow(bend, progress * progress) * (1 + vibrato * Math.Sin(2 * Math.PI * vibratoRate * t));
            phase += f / SampleRate * TableSize;
            if (phase >= TableSize) phase -= TableSize * Math.Floor(phase / TableSize);
            var envelope = Math.Min(1, t / attack) * Math.Min(1, (count - i) / (SampleRate * release)) * Math.Exp(-decay * t);
            if (tremolo > 0) envelope *= 0.6 + 0.4 * Math.Sin(2 * Math.PI * tremolo * t);
            channel[start + i] += table[(int)phase] * level * envelope;
        }
    }

    private static void ChoirVoice(double[] left, double[] right, double startSeconds, double seconds, double frequency, double level,
        double attack, double release, double pan, double decay = 0, double bend = 1)
    {
        foreach (var detune in new[] { 0.994, 1.0, 1.006 })
        {
            Voice(left, ChoirTable.Value, startSeconds, seconds, frequency * detune, level * Math.Sqrt((1 - pan) / 2) / 1.6, attack, release, decay, bend, 0.005, 4.6 + detune);
            Voice(right, ChoirTable.Value, startSeconds, seconds, frequency * (2 - detune), level * Math.Sqrt((1 + pan) / 2) / 1.6, attack, release, decay, bend, 0.005, 4.9 + detune);
        }
    }

    /// <summary>A breathy whoosh: noise through a sweeping low-pass, panning across.</summary>
    private static void Whoosh(double[] left, double[] right, double startSeconds, double seconds, double level, int direction, Random random)
    {
        var start = (int)(SampleRate * Math.Max(0, startSeconds));
        var count = (int)(SampleRate * seconds);
        var lp = 0d;
        var lp2 = 0d;
        for (var i = 0; i < count && start + i < left.Length; i++)
        {
            var t = i / (double)count;
            var cutoff = 200 + 2200 * Math.Sin(Math.PI * t);
            var alpha = 1 - Math.Exp(-2 * Math.PI * cutoff / SampleRate);
            lp += alpha * (random.NextDouble() * 2 - 1 - lp);
            lp2 += alpha * (lp - lp2);
            var envelope = Math.Pow(Math.Sin(Math.PI * t), 2) * level * 2.5;
            var pan = direction * (t * 2 - 1);
            left[start + i] += lp2 * envelope * Math.Sqrt((1 - pan) / 2);
            right[start + i] += lp2 * envelope * Math.Sqrt((1 + pan) / 2);
        }
    }

    /// <summary>The knock on top of a heartbeat: a very short burst of muffled noise.</summary>
    private static void Knock(double[] channel, double atSeconds, double level, Random random)
    {
        var start = (int)(SampleRate * atSeconds);
        var count = (int)(SampleRate * 0.03);
        var lp = 0d;
        for (var i = 0; i < count && start + i < channel.Length; i++)
        {
            lp += 0.25 * (random.NextDouble() * 2 - 1 - lp);
            channel[start + i] += lp * level * 3 * Math.Exp(-i / (SampleRate * 0.006));
        }
    }

    private static void Thump(double[] channel, double atSeconds, double from, double to, double seconds, double level, double drive = 1.8)
    {
        var start = (int)(SampleRate * atSeconds);
        var count = (int)(SampleRate * seconds);
        var phase = 0d;
        for (var i = 0; i < count && start + i < channel.Length; i++)
        {
            var t = i / (double)count;
            phase += 2 * Math.PI * (to + (from - to) * Math.Exp(-8 * t)) / SampleRate;
            var attack = Math.Min(1, i / (SampleRate * 0.004));
            channel[start + i] += Math.Tanh(drive * Math.Sin(phase)) * level * attack * Math.Exp(-5 * t);
        }
    }

    private static void Timpani(double[] sub, double[] left, double[] right, double atSeconds, double level, Random random)
    {
        var start = (int)(SampleRate * atSeconds);
        var count = (int)(SampleRate * 0.35);
        for (var i = 0; i < count && start + i < sub.Length; i++)
        {
            var t = i / (double)SampleRate;
            var body = Math.Sin(2 * Math.PI * 65 * t) * Math.Exp(-9 * t) * 0.35 * level;
            var skin = (random.NextDouble() * 2 - 1) * Math.Exp(-60 * t) * 0.12 * level;
            sub[start + i] += body;
            left[start + i] += skin;
            right[start + i] += skin;
        }
    }

    private static void Bell(double[] left, double[] right, double startSeconds, double frequency, double seconds, double level, double pan)
    {
        var start = (int)(SampleRate * startSeconds);
        var count = (int)(SampleRate * seconds);
        var gainL = level * Math.Sqrt((1 - pan) / 2);
        var gainR = level * Math.Sqrt((1 + pan) / 2);
        for (var i = 0; i < count && start + i < left.Length; i++)
        {
            var t = i / (double)SampleRate;
            var attack = Math.Min(1, i / (SampleRate * 0.003));
            var wave = Math.Sin(2 * Math.PI * frequency * t) + 0.35 * Math.Sin(2 * Math.PI * frequency * 2.76 * t) * Math.Exp(-9 * t);
            var value = wave * attack * Math.Exp(-5.5 * t / seconds);
            left[start + i] += value * gainL;
            right[start + i] += value * gainR;
        }
    }

    /// <summary>A small Schroeder reverb: four parallel feedback combs into two allpasses.</summary>
    internal static double[] Reverb(double[] input, int[] combDelays, int[] allpassDelays)
    {
        var output = new double[input.Length];
        foreach (var delay in combDelays)
        {
            var buffer = new double[delay];
            var index = 0;
            var damp = 0d;
            for (var i = 0; i < input.Length; i++)
            {
                var delayed = buffer[index];
                damp = delayed * 0.6 + damp * 0.4;
                buffer[index] = input[i] + damp * 0.84;
                output[i] += delayed * 0.25;
                index = (index + 1) % delay;
            }
        }
        foreach (var delay in allpassDelays)
        {
            var buffer = new double[delay];
            var index = 0;
            for (var i = 0; i < output.Length; i++)
            {
                var delayed = buffer[index];
                var value = output[i];
                buffer[index] = value + delayed * 0.5;
                output[i] = delayed - value * 0.5;
                index = (index + 1) % delay;
            }
        }
        return output;
    }
}

/// <summary>Writes and reads normalised 16-bit PCM WAV files.</summary>
internal static class WaveWriter
{
    /// <summary>Normalises the louder channel to <paramref name="peak"/> and writes a stereo WAV.</summary>
    public static byte[] Stereo(double[] left, double[] right, double peak, int sampleRate)
    {
        var max = 0d;
        for (var i = 0; i < left.Length; i++) max = Math.Max(max, Math.Max(Math.Abs(left[i]), Math.Abs(right[i])));
        var gain = max > 0 ? peak / max : 0;
        using var stream = new MemoryStream(44 + left.Length * 4);
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            var dataLength = left.Length * 4;
            writer.Write("RIFF"u8.ToArray()); writer.Write(36 + dataLength); writer.Write("WAVE"u8.ToArray());
            writer.Write("fmt "u8.ToArray()); writer.Write(16); writer.Write((short)1); writer.Write((short)2);
            writer.Write(sampleRate); writer.Write(sampleRate * 4); writer.Write((short)4); writer.Write((short)16);
            writer.Write("data"u8.ToArray()); writer.Write(dataLength);
            for (var i = 0; i < left.Length; i++)
            {
                writer.Write((short)Math.Round(Math.Clamp(left[i] * gain, -1, 1) * short.MaxValue));
                writer.Write((short)Math.Round(Math.Clamp(right[i] * gain, -1, 1) * short.MaxValue));
            }
        }
        return stream.ToArray();
    }

    /// <summary>Reads back a stereo 16-bit WAV written by <see cref="Stereo"/>.</summary>
    public static bool TryReadStereo(byte[] wave, out double[] left, out double[] right)
    {
        left = right = [];
        if (wave.Length < 44 || BitConverter.ToInt16(wave, 22) != 2 || BitConverter.ToInt16(wave, 34) != 16) return false;
        var frames = (wave.Length - 44) / 4;
        left = new double[frames];
        right = new double[frames];
        for (var i = 0; i < frames; i++)
        {
            left[i] = BitConverter.ToInt16(wave, 44 + i * 4) / 32768d;
            right[i] = BitConverter.ToInt16(wave, 46 + i * 4) / 32768d;
        }
        return frames > 0;
    }
}
