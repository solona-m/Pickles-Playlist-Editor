using NAudio.Wave;

namespace ScdAudioTests;

/// <summary>Deterministic beat tracks for the blend tests: stereo float signals with known beat times, written as 16-bit WAV.</summary>
internal sealed class BlendTrack
{
    public int Rate { get; init; } = 44100;
    public double Bpm { get; init; } = 128;
    public double Seconds { get; init; } = 60;
    /// <summary>Time of beat 0 (a downbeat), after any lead silence and ambient intro.</summary>
    public double FirstBeatSec { get; init; }
    public double LeadSilenceSec { get; init; }
    public double TailSilenceSec { get; init; }
    public double AmbientIntroSec { get; init; }
    public double FadeTailSec { get; init; }
    public bool AccentDownbeat { get; init; } = true;
    public bool Syncopated { get; init; }
    public double TickHz { get; init; } = 1000;
    /// <summary>Tempo multiplier drifts linearly from 1 to 1 + Drift over the beats.</summary>
    public double Drift { get; init; }
    public double PeakDb { get; init; } = -3;
    public bool Mono { get; init; }
    public bool NoBeat { get; init; }
    /// <summary>A steady sine over the beat span (a sustained "harmonic" layer).</summary>
    public double? PadHz { get; init; }
    public double PadAmp { get; init; } = 0.3;
    /// <summary>Beat only in L, pad only in R, plus an anti-phase side sine (+L, -R).</summary>
    public bool StereoSplit { get; init; }
    public double SideHz { get; init; } = 550;

    public List<double> BeatTimes { get; } = new();

    public double BeatStartSec => LeadSilenceSec + AmbientIntroSec + FirstBeatSec;

    /// <summary>Interleaved stereo (or mono) samples.</summary>
    public float[] Render()
    {
        int ch = Mono ? 1 : 2;
        double total = LeadSilenceSec + AmbientIntroSec + FirstBeatSec + Seconds + FadeTailSec + TailSilenceSec;
        int frames = (int)(total * Rate);
        var mono = new double[frames];
        var rng = new EnergySynth(0x1234567);

        int introStart = (int)(LeadSilenceSec * Rate), introEnd = (int)((LeadSilenceSec + AmbientIntroSec) * Rate);
        for (int i = introStart; i < introEnd; i++) mono[i] = 0.01 * rng.Gauss() + 0.01 * Math.Sin(2 * Math.PI * 220 * i / Rate);

        double beatsEnd = BeatStartSec + Seconds;
        if (!NoBeat)
        {
            double t = BeatStartSec;
            int k = 0;
            while (t < beatsEnd)
            {
                BeatTimes.Add(t);
                AddBeat(mono, t, k, rng);
                double mult = 1 + Drift * (t - BeatStartSec) / Seconds;
                t += 60.0 / (Bpm * mult);
                k++;
            }
        }
        else
        {
            for (int i = (int)(BeatStartSec * Rate); i < (int)(beatsEnd * Rate) && i < frames; i++)
                mono[i] = 0.2 * Math.Sin(2 * Math.PI * 330 * i / Rate) + 0.05 * rng.Gauss();
        }

        // Fade tail: the last FadeTailSec of beats fade out to -40 dB.
        if (FadeTailSec > 0)
        {
            int fs = (int)(beatsEnd * Rate), fe = (int)((beatsEnd + FadeTailSec) * Rate);
            for (int i = (int)((beatsEnd) * Rate); i < fe && i < frames; i++)
                mono[i] = 0.003 * Math.Sin(2 * Math.PI * 220 * i / Rate);
            _ = fs;
        }

        if (PadHz != null || StereoSplit) return RenderLayers(mono, frames, ch, beatsEnd);
        double peak = 0;
        foreach (var v in mono) peak = Math.Max(peak, Math.Abs(v));
        double g = peak > 0 ? Math.Pow(10, PeakDb / 20) / peak : 1;
        var outp = new float[frames * ch];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < ch; c++) outp[i * ch + c] = (float)(mono[i] * g);
        return outp;
    }

    private float[] RenderLayers(double[] beat, int frames, int ch, double beatsEnd)
    {
        var l = new double[frames];
        var r = new double[frames];
        int s0 = (int)(BeatStartSec * Rate), s1 = Math.Min(frames, (int)(beatsEnd * Rate));
        for (int i = 0; i < frames; i++)
        {
            double pad = PadHz is double hz && i >= s0 && i < s1 ? PadAmp * Math.Sin(2 * Math.PI * hz * i / Rate) : 0;
            double side = StereoSplit && i >= s0 && i < s1 ? PadAmp * Math.Sin(2 * Math.PI * SideHz * i / Rate) : 0;
            l[i] = StereoSplit ? beat[i] + side : beat[i] + pad;
            r[i] = StereoSplit ? pad - side : beat[i] + pad;
        }
        double peak = 0;
        for (int i = 0; i < frames; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
        double g = peak > 0 ? Math.Pow(10, PeakDb / 20) / peak : 1;
        var outp = new float[frames * ch];
        for (int i = 0; i < frames; i++)
        {
            if (ch == 1) { outp[i] = (float)((l[i] + r[i]) / 2 * g); continue; }
            outp[i * 2] = (float)(l[i] * g);
            outp[i * 2 + 1] = (float)(r[i] * g);
        }
        return outp;
    }

    private void AddBeat(double[] x, double t, int k, EnergySynth rng)
    {
        int s = (int)Math.Round(t * Rate);
        bool down = k % 4 == 0;
        // Tick on every beat.
        for (int i = 0; i < (int)(0.012 * Rate) && s + i < x.Length; i++)
            x[s + i] += 0.35 * Math.Exp(-i / (0.003 * Rate)) * Math.Sin(2 * Math.PI * TickHz * i / Rate);
        bool kick = Syncopated ? k % 2 == 0 : (!AccentDownbeat || down);
        if (kick)
        {
            double amp = Syncopated ? (down ? 1.0 : 0.6) : 1.0;
            for (int i = 0; i < (int)(0.25 * Rate) && s + i < x.Length; i++)
                x[s + i] += amp * Math.Exp(-i / (0.06 * Rate)) * Math.Sin(2 * Math.PI * (55 + 40 * Math.Exp(-i / (0.01 * Rate))) * i / Rate);
        }
        if (Syncopated)
        {
            if (k % 2 == 1)
                for (int i = 0; i < (int)(0.08 * Rate) && s + i < x.Length; i++)
                    x[s + i] += 0.25 * Math.Exp(-i / (0.02 * Rate)) * rng.Gauss();
            int h = s + (int)(30.0 / Bpm * Rate);
            for (int i = 0; i < (int)(0.02 * Rate) && h + i < x.Length; i++)
                x[h + i] += 0.08 * Math.Exp(-i / (0.004 * Rate)) * rng.Gauss();
        }
    }

    public string WriteWav(string dir, string? name = null)
    {
        var data = Render();
        string path = Path.Combine(dir, (name ?? $"track-{Guid.NewGuid():N}") + ".wav");
        using var w = new WaveFileWriter(path, new WaveFormat(Rate, 16, Mono ? 1 : 2));
        var pcm = new byte[data.Length * 2];
        for (int i = 0; i < data.Length; i++)
        {
            short v = (short)Math.Clamp(Math.Round(data[i] * 32767), short.MinValue, short.MaxValue);
            pcm[i * 2] = (byte)v;
            pcm[i * 2 + 1] = (byte)(v >> 8);
        }
        w.Write(pcm, 0, pcm.Length);
        return path;
    }

    /// <summary>The same track as a Vorbis .ogg (bundled ffmpeg).</summary>
    public string WriteOgg(string dir)
    {
        string wav = WriteWav(dir);
        string ogg = Path.ChangeExtension(wav, ".ogg");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -i \"{wav}\" -c:a libvorbis -q:a 7 \"{ogg}\"");
        File.Delete(wav);
        return ogg;
    }
}

internal static class BlendWav
{
    /// <summary>Interleaved stereo float samples and rate of a WAV.</summary>
    public static (float[] Samples, int Rate, int Channels) Read(string path)
    {
        using var r = new AudioFileReader(path);
        var list = new List<float>();
        var buf = new float[16384];
        int n;
        while ((n = ((ISampleProvider)r).Read(buf.AsSpan())) > 0) list.AddRange(buf.AsSpan(0, n).ToArray());
        return (list.ToArray(), r.WaveFormat.SampleRate, r.WaveFormat.Channels);
    }

    /// <summary>Onset times (s) of tone bursts at <paramref name="hz"/>: a Goertzel envelope over 2 ms hops, rising edges above half its max.</summary>
    public static List<double> ToneOnsets(float[] stereo, int rate, double hz, double minGapSec = 0.15, double? thresholdRel = 0.3)
    {
        int frames = stereo.Length / 2, win = (int)(0.004 * rate), hop = (int)(0.0005 * rate);
        var env = new List<double>();
        for (int s = 0; s + win < frames; s += hop)
        {
            double w = 2 * Math.Cos(2 * Math.PI * hz / rate), s1 = 0, s2 = 0;
            for (int i = 0; i < win; i++)
            {
                double x = stereo[(s + i) * 2] + stereo[(s + i) * 2 + 1];
                double s0 = x + w * s1 - s2;
                s2 = s1; s1 = s0;
            }
            env.Add(Math.Sqrt(Math.Max(0, s1 * s1 + s2 * s2 - w * s1 * s2)));
        }
        double max = env.Count > 0 ? env.Max() : 0;
        var onsets = new List<double>();
        double last = -1;
        double thr = max * (thresholdRel ?? 0.3);
        for (int i = 1; i < env.Count; i++)
        {
            if (env[i] >= thr && env[i - 1] < thr)
            {
                double t = (i * hop) / (double)rate;
                if (last < 0 || t - last >= minGapSec) { onsets.Add(t); last = t; }
            }
        }
        return onsets;
    }

    /// <summary>Level (dB) of a tone at <paramref name="hz"/>: Hann-windowed Goertzel over one channel, or the L/R mean (-1).</summary>
    public static double ToneDb(float[] stereo, int rate, double hz, long fromFrame, int frames, int channel = -1)
    {
        double w = 2 * Math.Cos(2 * Math.PI * hz / rate), s1 = 0, s2 = 0, wsum = 0;
        int total = stereo.Length / 2;
        for (int i = 0; i < frames; i++)
        {
            long f = fromFrame + i;
            double x = f < 0 || f >= total ? 0
                : channel < 0 ? (stereo[f * 2] + stereo[f * 2 + 1]) / 2 : stereo[f * 2 + channel];
            double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / frames);
            wsum += win;
            double s0 = x * win + w * s1 - s2;
            s2 = s1; s1 = s0;
        }
        double mag = Math.Sqrt(Math.Max(0, s1 * s1 + s2 * s2 - w * s1 * s2));
        return 20 * Math.Log10(2 * mag / Math.Max(wsum, 1e-12) + 1e-12);
    }

    /// <summary>Channels a and b of an interleaved buffer as stereo, times <paramref name="scale"/>.</summary>
    public static float[] Pair(float[] interleaved, int channels, int a, int b, float scale = 1f)
    {
        int n = interleaved.Length / channels;
        var o = new float[n * 2];
        for (int i = 0; i < n; i++)
        {
            o[i * 2] = interleaved[i * channels + a] * scale;
            o[i * 2 + 1] = interleaved[i * channels + b] * scale;
        }
        return o;
    }
}

/// <summary>An in-memory interleaved source for the stretcher; silence outside the array.</summary>
internal sealed class ArraySource : Pickles_Playlist_Editor.Utils.Blend.IStretchSource
{
    private readonly float[] _data;

    public ArraySource(float[] data, int channels) { _data = data; Channels = channels; }

    public int Channels { get; }
    public long Position => _data.Length / Channels;
    public bool Ended => true;

    public int ReadAt(long fromFrame, Span<float> frames)
    {
        int n = frames.Length / Channels, real = 0;
        frames.Clear();
        for (int i = 0; i < n; i++)
        {
            long f = fromFrame + i;
            if (f < 0 || f >= Position) continue;
            for (int c = 0; c < Channels; c++) frames[i * Channels + c] = _data[f * Channels + c];
            real++;
        }
        return real;
    }
}

/// <summary>Tests that call BlendRenderer read its static splice/pad records, so they never run in parallel.</summary>
[Xunit.CollectionDefinition(Name)]
public sealed class BlendRenderCollection { public const string Name = "BlendRender"; }
