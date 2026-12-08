using NAudio.Dsp;
using Pickles_Playlist_Editor.Utils.Blend;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

public sealed class BlendHpssTests : IDisposable
{
    private const int Rate = 44100;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "hpss-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public BlendHpssTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static string HpssSrc() => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "Hpss.cs")).Replace("\r\n", "\n");
    private static string SourceSrc() => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "PercussiveSource.cs")).Replace("\r\n", "\n");

    /// <summary>4-channel frames [from, from + frames) read the way the stretcher reads: 1024-frame chunks.</summary>
    internal static float[] ReadFour(IStretchSource src, long from, int frames)
    {
        var all = new float[frames * 4];
        for (int off = 0; off < frames; off += 1024)
        {
            int n = Math.Min(1024, frames - off);
            src.ReadAt(from + off, all.AsSpan(off * 4, n * 4));
        }
        return all;
    }

    private static float[] Sub(float[] a, float[] b)
    {
        var o = new float[a.Length];
        for (int i = 0; i < a.Length; i++) o[i] = a[i] - b[i];
        return o;
    }

    // Beat starts (frames into the buffer) of the track's beats that sit wholly inside [from, from + frames).
    private static List<(int Start, int Len, bool Down)> Beats(BlendTrack t, long from, int frames, int rate)
    {
        var o = new List<(int, int, bool)>();
        for (int k = 0; k + 1 < t.BeatTimes.Count; k++)
        {
            long s = (long)Math.Round(t.BeatTimes[k] * rate) - from, e = (long)Math.Round(t.BeatTimes[k + 1] * rate) - from;
            if (s >= (int)(0.01 * rate) && e <= frames) o.Add(((int)s, (int)(e - s), k % 4 == 0));
        }
        return o;
    }

    private static (long From, int Len) OnsetWin(int start, int rate) => (start - (int)(0.003 * rate), (int)(0.015 * rate));

    // After the kick on a downbeat, from just past the tick otherwise, to the beat's end.
    private static (long From, int Len) PadWin(int start, int len, bool down, int rate)
    {
        int skip = (int)((down ? 0.25 : 0.02) * rate);
        return (start + skip, len - skip);
    }

    private (float[] X, float[] P, BlendTrack T, long From) SplitTrack(BlendTrack t, double fromSec, double seconds)
    {
        string wav = t.WriteWav(_dir);
        using var src = AudioSource.Open(wav, t.Rate);
        var ps = new PercussiveSource(src);
        long from = (long)(fromSec * t.Rate);
        var four = ReadFour(ps, from, (int)(seconds * t.Rate));
        return (BlendWav.Pair(four, 4, 0, 1), BlendWav.Pair(four, 4, 2, 3, 1 / PercussiveSource.PScale), t, from);
    }

    private static float[] Click(int frames, int at, float amp = 0.8f)
    {
        var x = new float[frames * 2];
        x[at * 2] = amp;
        x[at * 2 + 1] = amp;
        return x;
    }

    // Runs a stereo signal through Hpss hop by hop; returns P aligned to the input (delay removed).
    private static float[] RunHpss(float[] stereo)
    {
        var h = new Hpss();
        int hops = stereo.Length / 2 / Hpss.Hop;
        var p = new float[stereo.Length];
        var hop = new float[Hpss.Hop * 2];
        for (int k = 0; k < hops + Hpss.DelayHops; k++)
        {
            if (k < hops) h.Push(stereo.AsSpan(k * Hpss.Hop * 2, Hpss.Hop * 2));
            else h.Push(new float[Hpss.Hop * 2]);
            if (h.TryPop(hop))
            {
                int outHop = k - Hpss.DelayHops;
                if (outHop < hops) hop.CopyTo(p, outHop * Hpss.Hop * 2);
            }
        }
        return p;
    }

    private static double Rms(float[] s, int from, int to)
    {
        double e = 0;
        for (int i = from * 2; i < to * 2; i++) e += s[i] * (double)s[i];
        return Math.Sqrt(e / Math.Max(1, (to - from) * 2));
    }

    private static double Db(double a) => 20 * Math.Log10(a + 1e-15);

    [Fact] // [AC-blend-drums-first-2] [EDGE-blend-drums-first-22]
    public void Hpss_SplitsTicksFromSustainedTone()
    {
        var (x, p, t, from) = SplitTrack(new BlendTrack { Bpm = 124, TickHz = 3000, PadHz = 330, Seconds = 20, FirstBeatSec = 1.0 }, 4.0, 8.0);
        var h = Sub(x, p);
        var beats = Beats(t, from, x.Length / 2, Rate);
        Assert.True(beats.Count >= 12);
        foreach (var (s, len, down) in beats)
        {
            var (of, ol) = OnsetWin(s, Rate);
            double xt = BlendWav.ToneDb(x, Rate, 3000, of, ol), pt = BlendWav.ToneDb(p, Rate, 3000, of, ol), ht = BlendWav.ToneDb(h, Rate, 3000, of, ol);
            var (pf, pl) = PadWin(s, len, down, Rate);
            double xp = BlendWav.ToneDb(x, Rate, 330, pf, pl), pp = BlendWav.ToneDb(p, Rate, 330, pf, pl);
            _out.WriteLine($"tick X {xt:0.0} P {pt:0.0} H {ht:0.0} | pad X {xp:0.0} P {pp:0.0}");
            Assert.InRange(pt - xt, -1.0, 1.0);
            Assert.True(ht <= xt - 15, $"tick in H {ht - xt:0.0} dB");
            Assert.True(pp <= xp - 15, $"pad in P {pp - xp:0.0} dB");
        }
    }

    [Fact] // [AC-blend-drums-first-2] [EDGE-blend-drums-first-27]
    public void Hpss_StereoPerChannel()
    {
        var (x, p, t, from) = SplitTrack(new BlendTrack { Bpm = 124, TickHz = 3000, PadHz = 330, StereoSplit = true, Seconds = 20, FirstBeatSec = 1.0 }, 4.0, 8.0);
        foreach (var (s, len, down) in Beats(t, from, x.Length / 2, Rate))
        {
            var (of, ol) = OnsetWin(s, Rate);
            double xl = BlendWav.ToneDb(x, Rate, 3000, of, ol, 0), pl = BlendWav.ToneDb(p, Rate, 3000, of, ol, 0), pr = BlendWav.ToneDb(p, Rate, 3000, of, ol, 1);
            Assert.InRange(pl - xl, -1.0, 1.0);
            Assert.True(pr <= pl - 30, $"tick in P_R {pr - pl:0.0} dB");
            var (pf, pn) = PadWin(s, len, down, Rate);
            Assert.True(BlendWav.ToneDb(p, Rate, 330, pf, pn, 1) <= BlendWav.ToneDb(x, Rate, 330, pf, pn, 1) - 15);
            for (int c = 0; c < 2; c++)
                Assert.True(BlendWav.ToneDb(p, Rate, 550, pf, pn, c) <= BlendWav.ToneDb(x, Rate, 550, pf, pn, c) - 15, $"side tone in P ch{c}");
        }
        string src = HpssSrc();
        Assert.Contains("pow[k] = a.X * a.X + a.Y * a.Y + b.X * b.X + b.Y * b.Y;", src); // power of both channels: anti-phase content never cancels
        Assert.Contains("z[i].X = _inL[i] * _win[i];", src);
        Assert.Contains("z[i].Y = _inR[i] * _win[i];", src);
    }

    [Fact] // [AC-blend-drums-first-2]
    public void Hpss_ClickTrainPassesFully_SineRejected()
    {
        int frames = Rate * 12, period = (int)(0.6 * Rate), warm = Rate;
        var clicks = new float[frames * 2];
        for (int at = 1000; at < frames; at += period) { clicks[at * 2] = 0.5f; clicks[at * 2 + 1] = 0.5f; }
        var p = RunHpss(clicks);
        double xr = Rms(clicks, warm, frames - Rate), pr = Rms(p, warm, frames - Rate), dr = Rms(Sub(clicks, p), warm, frames - Rate);
        _out.WriteLine($"clicks: P {Db(pr / xr):0.00} dB, X-P {Db(dr / xr):0.0} dB");
        Assert.InRange(Db(pr / xr), -1.0, 1.0);
        Assert.True(Db(dr / xr) <= -15);

        var sine = new float[frames * 2];
        for (int i = 0; i < frames; i++) sine[i * 2] = sine[i * 2 + 1] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / Rate));
        var ps = RunHpss(sine);
        double sr = Db(Rms(ps, warm, frames - Rate) / Rms(sine, warm, frames - Rate));
        _out.WriteLine($"sine in P {sr:0.0} dB");
        Assert.True(sr <= -25);
    }

    [Fact] // [AC-blend-drums-first-2]
    public void Hpss_FftScaling()
    {
        const int n = Hpss.FftSize, m = 11;
        var d = new Complex[n];
        d[0].X = 1;
        FastFourierTransform.FFT(true, m, d);
        foreach (var c in d) { Assert.Equal(1.0 / n, c.X, 1e-9); Assert.Equal(0, c.Y, 1e-9); }

        var ones = new Complex[n];
        for (int i = 0; i < n; i++) ones[i].X = 1;
        FastFourierTransform.FFT(true, m, ones);
        Assert.Equal(1, ones[0].X, 1e-6);
        for (int i = 1; i < n; i++) Assert.True(Math.Abs(ones[i].X) <= 1e-6 && Math.Abs(ones[i].Y) <= 1e-6);

        var rng = new Random(7);
        var orig = new float[n * 2];
        var z = new Complex[n];
        for (int i = 0; i < n; i++) { z[i].X = orig[i * 2] = (float)(rng.NextDouble() * 2 - 1); z[i].Y = orig[i * 2 + 1] = (float)(rng.NextDouble() * 2 - 1); }
        FastFourierTransform.FFT(true, m, z);
        FastFourierTransform.FFT(false, m, z);
        for (int i = 0; i < n; i++) { Assert.Equal(orig[i * 2], z[i].X, 1e-5); Assert.Equal(orig[i * 2 + 1], z[i].Y, 1e-5); }
    }

    [Fact] // [AC-blend-drums-first-2] [EDGE-blend-drums-first-25]
    public void Hpss_Delay_AndWarmup()
    {
        Assert.Equal(11, Hpss.DelayHops);
        Assert.Equal(5632, Hpss.DelayFrames);
        Assert.Equal(6144, Hpss.WarmupFrames);

        const int clickHop = 20, offset = 137;
        var h = new Hpss();
        var hop = new float[Hpss.Hop * 2];
        var popped = new List<(int AfterPush, float[] Hop)>();
        for (int k = 0; k < 40; k++)
        {
            var input = new float[Hpss.Hop * 2];
            if (k == clickHop) { input[offset * 2] = 0.8f; input[offset * 2 + 1] = 0.8f; }
            h.Push(input);
            Assert.Equal(k >= Hpss.DelayHops, h.TryPop(hop));
            if (k >= Hpss.DelayHops) popped.Add((k, (float[])hop.Clone()));
        }
        var (at, peakHop) = popped.Select(q => (q.AfterPush, q.Hop)).MaxBy(q => q.Hop.Max(Math.Abs));
        Assert.Equal(clickHop + Hpss.DelayHops, at);
        int arg = Array.IndexOf(peakHop, peakHop.MaxBy(Math.Abs)) / 2;
        Assert.Equal(offset, arg);
        float peak = Math.Abs(peakHop[offset * 2]);
        Assert.InRange(peak, 0.75f, 0.85f);
        foreach (var (k, ph) in popped)
        {
            int limit = k < at ? ph.Length : k == at ? offset * 2 : 0;
            for (int i = 0; i < limit; i++) Assert.True(Math.Abs(ph[i]) <= peak * 0.01f, $"pre-echo after push {k} at {i / 2}");
        }

        // Through the source: the click is at its own frame, and channels 1-2 are the source untouched.
        int clickFrame = 30011;
        string wav = WriteStereo(Click(Rate * 3, clickFrame), Rate);
        using var src = AudioSource.Open(wav, Rate);
        using var raw = AudioSource.Open(wav, Rate);
        var four = ReadFour(new PercussiveSource(src), 20000, 20000);
        var p = BlendWav.Pair(four, 4, 2, 3, 1 / PercussiveSource.PScale);
        int pk = Enumerable.Range(0, 20000).MaxBy(i => Math.Abs(p[i * 2]));
        Assert.Equal(clickFrame - 20000, pk);
        var x = new float[20000 * 2];
        raw.ReadAt(20000, x);
        Assert.Equal(x, BlendWav.Pair(four, 4, 0, 1));
    }

    private string WriteStereo(float[] stereo, int rate)
    {
        string path = Path.Combine(_dir, $"raw-{Guid.NewGuid():N}.wav");
        using var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(rate, 16, 2));
        var pcm = new byte[stereo.Length * 2];
        for (int i = 0; i < stereo.Length; i++)
        {
            short v = (short)Math.Clamp(Math.Round(stereo[i] * 32767), short.MinValue, short.MaxValue);
            pcm[i * 2] = (byte)v;
            pcm[i * 2 + 1] = (byte)(v >> 8);
        }
        w.Write(pcm, 0, pcm.Length);
        return path;
    }

    [Fact] // [EDGE-blend-drums-first-12]
    public void PercussiveSource_StartIndependent()
    {
        var t = new BlendTrack { Bpm = 124, TickHz = 3000, PadHz = 330, Seconds = 20, FirstBeatSec = 1.0, Syncopated = true };
        string wav = t.WriteWav(_dir);
        long s = 7 * Rate + 333;
        int n = 3 * Rate;
        float[] Read(long from, int frames, long? jumpFrom = null)
        {
            using var src = AudioSource.Open(wav, Rate);
            var ps = new PercussiveSource(src);
            if (jumpFrom is long j) ReadFour(ps, j, Rate); // read elsewhere first: the jump restarts the split
            return ReadFour(ps, from, frames);
        }
        var direct = Read(s, n);
        var early = Read(s - 3 * Rate, n + 3 * Rate);
        var jumped = Read(s, n, jumpFrom: s - 2 * Rate - 5000);
        for (int i = 0; i < n * 4; i++)
        {
            Assert.True(Math.Abs(direct[i] - early[i + 3 * Rate * 4]) <= 1e-6, $"frame {i / 4}");
            Assert.True(Math.Abs(direct[i] - jumped[i]) <= 1e-6, $"frame {i / 4} after a jump");
        }
    }

    [Fact] // [EDGE-blend-drums-first-10] [EDGE-blend-drums-first-11]
    public void PercussiveSource_FileEdges()
    {
        var t = new BlendTrack { Bpm = 124, TickHz = 3000, PadHz = 330, Seconds = 4 };
        string wav = t.WriteWav(_dir);
        int length = t.Render().Length / 2;
        using var src = AudioSource.Open(wav, Rate);
        var ps = new PercussiveSource(src);
        long from = -2048;
        int frames = length + 20000 - (int)from;
        var four = ReadFour(ps, from, frames);
        for (int i = 0; i < frames; i++)
        {
            long f = from + i;
            if (f >= 0 && f < length) continue;
            for (int c = 0; c < 4; c++) Assert.True(four[i * 4 + c] == 0f, $"frame {f} ch{c}");
        }
        Assert.Contains(four, v => v != 0f);
    }

    [Fact] // [AC-blend-drums-first-2]
    public void PercussiveSource_ScaledP()
    {
        Assert.Equal(1f / 256, PercussiveSource.PScale);
        var t = new BlendTrack { Bpm = 124, TickHz = 3000, PadHz = 330, Seconds = 20, FirstBeatSec = 1.0 };
        string wav = t.WriteWav(_dir);
        long from = 5 * Rate + 77;
        int n = 2 * Rate;
        float[] four;
        using (var src = AudioSource.Open(wav, Rate)) four = ReadFour(new PercussiveSource(src), from, n);

        // Reference: a bare splitter fed on the same absolute hop grid from further back.
        using var raw = AudioSource.Open(wav, Rate);
        var h = new Hpss();
        long hop0 = (from - Hpss.WarmupFrames) / Hpss.Hop - 5;
        var refP = new Dictionary<long, (float L, float R)>();
        var input = new float[Hpss.Hop * 2];
        var output = new float[Hpss.Hop * 2];
        for (long k = hop0; (k - Hpss.DelayHops) * Hpss.Hop < from + n; k++)
        {
            raw.ReadAt(k * Hpss.Hop, input);
            h.Push(input);
            if (!h.TryPop(output)) continue;
            long start = (k - Hpss.DelayHops) * Hpss.Hop;
            for (int i = 0; i < Hpss.Hop; i++) refP[start + i] = (output[i * 2], output[i * 2 + 1]);
        }
        for (int i = 0; i < n; i++)
        {
            var (l, r) = refP[from + i];
            Assert.Equal(l * PercussiveSource.PScale, four[i * 4 + 2]);
            Assert.Equal(r * PercussiveSource.PScale, four[i * 4 + 3]);
        }
    }

    [Fact] // [EDGE-blend-drums-first-13] [EDGE-blend-drums-first-28]
    public void Hpss_Silence_EdgeBins()
    {
        var zero = RunHpss(new float[Rate * 4 * 2]);
        Assert.All(zero, v => Assert.Equal(0f, v));

        int frames = Rate * 4;
        var dc = new float[frames * 2];
        Array.Fill(dc, 0.1f);
        var p = RunHpss(dc);
        Assert.All(p, v => Assert.True(float.IsFinite(v)));
        float worst = 0;
        for (int i = Rate; i < frames - Rate; i++) worst = Math.Max(worst, Math.Max(Math.Abs(p[i * 2]), Math.Abs(p[i * 2 + 1])));
        _out.WriteLine($"DC in P: {worst:0.000000}");
        Assert.True(worst <= 1e-3, $"{worst}");

        string src = HpssSrc();
        Assert.Contains("_sel[d] = b < 0 || b >= Bins ? 0f : tp[b]; // zero-padded edges", src);
        Assert.DoesNotContain("Math.Clamp(", src);
    }

    [Theory] // [EDGE-blend-drums-first-14]
    [InlineData(22050)]
    [InlineData(48000)]
    public void Hpss_Rates(int rate)
    {
        var (x, p, t, from) = SplitTrack(new BlendTrack { Rate = rate, Bpm = 124, TickHz = 3000, PadHz = 330, Seconds = 20, FirstBeatSec = 1.0 }, 4.0, 8.0);
        var h = Sub(x, p);
        foreach (var (s, len, down) in Beats(t, from, x.Length / 2, rate))
        {
            var (of, ol) = OnsetWin(s, rate);
            var (pf, pl) = PadWin(s, len, down, rate);
            Assert.True(BlendWav.ToneDb(h, rate, 3000, of, ol) <= BlendWav.ToneDb(x, rate, 3000, of, ol) - 12);
            Assert.True(BlendWav.ToneDb(p, rate, 330, pf, pl) <= BlendWav.ToneDb(x, rate, 330, pf, pl) - 12);
        }

        int clickFrame = rate + 4321;
        string wav = WriteStereo(Click(rate * 3, clickFrame), rate);
        using var src = AudioSource.Open(wav, rate);
        var four = ReadFour(new PercussiveSource(src), rate / 2, rate);
        var pc = BlendWav.Pair(four, 4, 2, 3);
        Assert.Equal(clickFrame - rate / 2, Enumerable.Range(0, rate).MaxBy(i => Math.Abs(pc[i * 2])));
    }

    [Fact] // [AC-blend-drums-first-9]
    public void Hpss_Throughput_AndFixedBuffers()
    {
        var t = new BlendTrack { Bpm = 124, TickHz = 3000, PadHz = 330, Seconds = 30, Syncopated = true };
        var stereo = t.Render();
        var h = new Hpss();
        var hop = new float[Hpss.Hop * 2];
        var sw = Stopwatch.StartNew();
        for (int k = 0; (k + 1) * Hpss.Hop * 2 <= stereo.Length; k++)
        {
            h.Push(stereo.AsSpan(k * Hpss.Hop * 2, Hpss.Hop * 2));
            h.TryPop(hop);
        }
        sw.Stop();
        _out.WriteLine($"30 s split in {sw.Elapsed.TotalSeconds:0.00} s");
        Assert.True(sw.Elapsed.TotalSeconds < 15);

        foreach (string src in new[] { HpssSrc(), SourceSrc() })
            foreach (string bad in new[] { "List<", "Queue<", "File.", "FileStream", "WaveFileWriter", "Logger." })
                Assert.DoesNotContain(bad, src);
    }
}
