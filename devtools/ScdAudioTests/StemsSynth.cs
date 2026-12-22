using System.Text.Json;

namespace ScdAudioTests;

/// <summary>The synthetic signal of devtools/aiscan/make_stems_reference.py, rebuilt exactly, and its reference values.</summary>
internal static class StemsSynth
{
    public const int Rate = 44100;

    /// <summary>Interleaved stereo float32, the same formula as the Python script (double, then float).</summary>
    public static float[] Fixture(int frames)
    {
        var x = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)Rate, tb = t % 0.5, to = (t + 0.25) % 0.5;
            double kick = 0.5 * Math.Exp(-30.0 * tb) * Math.Sin(2 * Math.PI * 55.0 * tb);
            double tick = 0.15 * Math.Exp(-200.0 * to) * Math.Sin(2 * Math.PI * 3000.0 * to);
            double bass = 0.2 * Math.Sin(2 * Math.PI * 110.0 * t);
            double pad = 0.08 * (Math.Sin(2 * Math.PI * 261.63 * t) + Math.Sin(2 * Math.PI * 329.63 * t) + Math.Sin(2 * Math.PI * 392.0 * t));
            double voice = 0.15 * Math.Sin(2 * Math.PI * 700.0 * t + 4.0 * Math.Sin(2 * Math.PI * 5.0 * t)) * (0.5 + 0.5 * Math.Sin(2 * Math.PI * 0.25 * t));
            x[i * 2] = (float)(kick + tick + bass + pad + voice);
            x[i * 2 + 1] = (float)(kick + tick + bass + 1.2 * pad + 0.6 * voice);
        }
        return x;
    }

    public static float[] Channel(float[] stereo, int c)
    {
        var o = new float[stereo.Length / 2];
        for (int i = 0; i < o.Length; i++) o[i] = stereo[i * 2 + c];
        return o;
    }

    private static readonly Lazy<JsonElement> s_ref = new(() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(RuntimeTargetTests.RepoRoot(), "devtools", "ScdAudioTests", "Fixtures", "stems", "reference.json"))).RootElement);

    public static JsonElement Reference => s_ref.Value;
}

/// <summary>
/// A beat track made of four known stems: drums (a tick every beat, a kick on downbeats), a bass sine, a vocal sine and a
/// pad ("other"). Writes the mix as 16-bit WAV and the exact stems as a
/// <see cref="Pickles_Playlist_Editor.Utils.Blend.StemFile"/>.
/// </summary>
internal sealed class StemTrack
{
    public int Rate { get; init; } = 44100;
    public double Bpm { get; init; } = 124;
    public double Seconds { get; init; } = 50;
    public double TickHz { get; init; } = 1000;
    public double BassHz { get; init; } = 80;
    public double VoxHz { get; init; } = 700;
    public double PadHz { get; init; } = 1500;
    public double Amp { get; init; } = 0.12;

    /// <summary>[drums, bass, vocals, pad] stereo-identical mono signals.</summary>
    public float[][] Stems()
    {
        int n = (int)(Seconds * Rate);
        var d = new float[n]; var b = new float[n]; var v = new float[n]; var p = new float[n];
        double beat = 60.0 / Bpm;
        for (int k = 0; k * beat < Seconds; k++)
        {
            int s = (int)Math.Round(k * beat * Rate);
            for (int i = 0; i < (int)(0.012 * Rate) && s + i < n; i++)
                d[s + i] += (float)(0.35 * Math.Exp(-i / (0.003 * Rate)) * Math.Sin(2 * Math.PI * TickHz * i / Rate));
            if (k % 4 == 0)
                for (int i = 0; i < (int)(0.25 * Rate) && s + i < n; i++)
                    d[s + i] += (float)(0.6 * Math.Exp(-i / (0.06 * Rate)) * Math.Sin(2 * Math.PI * (55 + 40 * Math.Exp(-i / (0.01 * Rate))) * i / Rate));
        }
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            b[i] = (float)(Amp * Math.Sin(2 * Math.PI * BassHz * t));
            v[i] = (float)(Amp * Math.Sin(2 * Math.PI * VoxHz * t));
            p[i] = (float)(Amp * Math.Sin(2 * Math.PI * PadHz * t));
        }
        return [d, b, v, p];
    }

    /// <summary>Writes the mix WAV and the stems file (whole song); returns their paths.</summary>
    public (string Wav, string Stems) Write(string dir, string name)
    {
        var s = Stems();
        int n = s[0].Length;
        string wav = Path.Combine(dir, name + ".wav"), stems = Path.Combine(dir, name + ".f32");
        var pcm = new byte[n * 4];
        for (int i = 0; i < n; i++)
        {
            short x = (short)Math.Clamp(Math.Round((s[0][i] + s[1][i] + s[2][i] + s[3][i]) * 32767), short.MinValue, short.MaxValue);
            pcm[i * 4] = pcm[i * 4 + 2] = (byte)x;
            pcm[i * 4 + 1] = pcm[i * 4 + 3] = (byte)(x >> 8);
        }
        using (var w = new NAudio.Wave.WaveFileWriter(wav, new NAudio.Wave.WaveFormat(Rate, 16, 2))) w.Write(pcm, 0, pcm.Length);
        using (var w = new Pickles_Playlist_Editor.Utils.Blend.StemFile.Writer(stems))
        {
            var f = new float[6];
            for (int i = 0; i < n; i++)
            {
                f[0] = f[1] = s[0][i]; f[2] = f[3] = s[1][i]; f[4] = f[5] = s[2][i];
                w.Write(f);
            }
        }
        return (wav, stems);
    }
}
