using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

[Collection(BlendRenderCollection.Name)]
public sealed partial class BlendRendererTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "render-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public BlendRendererTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    internal (BlendPlan Plan, float[] Mix, List<string> Paths, List<TrackAnalysis> Analyses) Render(BlendOptions o, params BlendTrack[] tracks)
    {
        var paths = tracks.Select(t => t.WriteWav(_dir)).ToList();
        var an = paths.Select((p, i) => TrackAnalyzer.Analyze(p, "t" + i, 44100, (int)Math.Round(tracks[i].Bpm), null, o.Bars, CancellationToken.None)).ToList();
        var plan = BlendPlanner.Plan(an, o, 44100);
        string wav = Path.Combine(_dir, "mix.wav");
        BlendRenderer.Render(plan, paths, wav, _ => { }, CancellationToken.None);
        var (mix, rate, ch) = BlendWav.Read(wav);
        Assert.Equal(44100, rate);
        Assert.Equal(2, ch);
        return (plan, mix, paths, an);
    }

    private static float[] Slice(float[] stereo, long fromFrame, long frames) => stereo.AsSpan((int)fromFrame * 2, (int)frames * 2).ToArray();

    [Fact] // [AC-dj-blend-5]
    public void BlendRenderer_BeatMatched_TicksAlign()
    {
        var a = new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 128, Seconds = 50, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);

        // Middle 60 % of the transition, where both tracks are clearly audible.
        long from = t.OutStart + t.OutFrames / 5, len = t.OutFrames * 3 / 5;
        var seg = Slice(mix, from, len);
        var ta = BlendWav.ToneOnsets(seg, 44100, 1000);
        var tb = BlendWav.ToneOnsets(seg, 44100, 3000);
        Assert.True(ta.Count >= 6 && tb.Count >= 6, $"{ta.Count} / {tb.Count}");
        var diffs = ta.Select(x => tb.Min(y => Math.Abs(x - y))).ToList();
        _out.WriteLine("diffs ms: " + string.Join(", ", diffs.Select(d => (d * 1000).ToString("0.0"))));
        Assert.True(diffs.Max() <= 0.010, $"max {diffs.Max() * 1000:0.0} ms");
        Assert.True(diffs.Average() <= 0.004, $"mean {diffs.Average() * 1000:0.0} ms");

        // Solo spans at native tempo: tick spacing before the transition is A's, after it B's.
        var soloA = BlendWav.ToneOnsets(Slice(mix, t.OutStart - 44100 * 10, 44100 * 8), 44100, 1000);
        var gapsA = soloA.Zip(soloA.Skip(1), (x, y) => y - x).ToList();
        Assert.InRange(gapsA.Average(), 60 / 124.0 - 0.002, 60 / 124.0 + 0.002);
        long bSolo = t.OutStart + t.OutFrames + 44100 * 2;
        var soloB = BlendWav.ToneOnsets(Slice(mix, bSolo, 44100 * 8), 44100, 3000);
        var gapsB = soloB.Zip(soloB.Skip(1), (x, y) => y - x).ToList();
        Assert.InRange(gapsB.Average(), 60 / 128.0 - 0.002, 60 / 128.0 + 0.002);
    }

    private static double RmsDb(ReadOnlySpan<float> s)
    {
        double sum = 0;
        foreach (var x in s) sum += x * x;
        return 10 * Math.Log10(sum / Math.Max(1, s.Length) + 1e-30);
    }

    private static float[] LowPass(float[] stereo, double fc = 150)
    {
        double w0 = 2 * Math.PI * fc / 44100, al = Math.Sin(w0) / Math.Sqrt(2), c = Math.Cos(w0), a0 = 1 + al;
        double b0 = (1 - c) / 2 / a0, b1 = (1 - c) / a0, b2 = b0, a1 = -2 * c / a0, a2 = (1 - al) / a0;
        var y = new float[stereo.Length];
        for (int ch = 0; ch < 2; ch++)
        {
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
            for (int i = ch; i < stereo.Length; i += 2)
            {
                double x = stereo[i], o = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = o; y[i] = (float)o;
            }
        }
        return y;
    }

    private string NoiseWav(int seed, double seconds, double amp = 0.1)
    {
        var rng = new Random(seed);
        int n = (int)(seconds * 44100);
        string path = Path.Combine(_dir, $"noise-{seed}.wav");
        using var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(44100, 16, 2));
        var buf = new float[n * 2];
        for (int i = 0; i < buf.Length; i++) buf[i] = (float)(amp * (rng.NextDouble() * 2 - 1));
        w.WriteSamples(buf, 0, buf.Length);
        return path;
    }

    [Fact] // [AC-dj-blend-6]
    public void BlendRenderer_BassSwap_LowHandOver()
    {
        // Same tick on both, so loudness matching leaves their kicks at the same level.
        var a = new BlendTrack { Bpm = 126, Seconds = 50, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 126, Seconds = 50, TickHz = 1000 };
        var swap = Render(new BlendOptions(Bars: 4, BassSwap: true), a, b);
        Assert.All(BlendRenderer.LastPadEvents, n => Assert.Equal(0, n));
        var plain = Render(new BlendOptions(Bars: 4, BassSwap: false), a, b);
        var t = swap.Plan.Transitions[0];
        Assert.Equal(8, t.BassSwapBeat);
        Assert.Null(plain.Plan.Transitions[0].BassSwapBeat);

        // With the swap each downbeat carries exactly one kick at its crossfade weight: A's before the swap beat,
        // B's after it. Without it, the other kick is there too.
        var lowS = LowPass(swap.Mix);
        var lowP = LowPass(plain.Mix);
        double Beat(float[] low, int k) => RmsDb(Slice(low, t.OutStart + t.BeatOutOffsets[k], t.BeatOutOffsets[k + 1] - t.BeatOutOffsets[k]));
        double solo = Beat(lowS, 0);   // x = 0: A alone at full weight
        double X(int k) => t.BeatOutOffsets[k] / (double)t.OutFrames;
        double expect4 = solo + 20 * Math.Log10(Math.Cos(Math.PI / 2 * X(4)));
        double expect12 = solo + 20 * Math.Log10(Math.Sin(Math.PI / 2 * X(12)));
        _out.WriteLine($"beat 4: swap {Beat(lowS, 4):0.0} (expect {expect4:0.0}) plain {Beat(lowP, 4):0.0}; beat 12: swap {Beat(lowS, 12):0.0} (expect {expect12:0.0}) plain {Beat(lowP, 12):0.0}");
        Assert.InRange(Beat(lowS, 4) - expect4, -0.75, 0.75);
        Assert.InRange(Beat(lowS, 12) - expect12, -0.75, 0.75);
        Assert.True(Beat(lowP, 4) - Beat(lowS, 4) >= 0.75);
        Assert.True(Beat(lowP, 12) - Beat(lowS, 12) >= 0.75);
    }

    [Fact] // [AC-dj-blend-6]
    public void BlendRenderer_NoBassSwap_EqualPower()
    {
        // Uncorrelated noise through an equal-power fade holds its level.
        string na = NoiseWav(1, 40), nb = NoiseWav(2, 40);
        var an = new[] { na, nb }.Select((p, i) => TrackAnalyzer.Analyze(p, "n" + i, 44100, null, null, 16, CancellationToken.None)).ToList();
        var plan = BlendPlanner.Plan(an, new BlendOptions(BassSwap: false), 44100);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.Crossfade, t.Mode);
        string wav = Path.Combine(_dir, "noise-mix.wav");
        BlendRenderer.Render(plan, new[] { na, nb }, wav, _ => { }, CancellationToken.None);
        var (mix, _, _) = BlendWav.Read(wav);
        double solo = RmsDb(Slice(mix, t.OutStart - 44100 * 3, 44100 * 2));
        for (long f = t.OutStart; f + 22050 <= t.OutStart + t.OutFrames; f += 22050)
            Assert.InRange(RmsDb(Slice(mix, f, 22050)) - solo, -1.5, 1.5);

        // Correlated kicks (aligned downbeats) sum to about +3 dB in the low band mid-transition: documented, accepted.
        var a = new BlendTrack { Bpm = 126, Seconds = 50, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 126, Seconds = 50, TickHz = 3000 };
        var r = Render(new BlendOptions(Bars: 4, BassSwap: false), a, b);
        var bt = r.Plan.Transitions[0];
        var low = LowPass(r.Mix);
        long bar = (long)Math.Round(4 * 60 / 126.0 * 44100);   // whole bars, so each window holds the same number of kicks
        double mid = RmsDb(Slice(low, bt.OutStart + bt.BeatOutOffsets[6], bar));
        double soloA = RmsDb(Slice(low, bt.OutStart - 5 * bar, 4 * bar));
        double soloB = RmsDb(Slice(low, bt.OutStart + bt.OutFrames + bar, 4 * bar));
        // Loudness matching can leave the two kicks at different levels; compare with their mean power.
        double meanPower = 10 * Math.Log10((Math.Pow(10, soloA / 10) + Math.Pow(10, soloB / 10)) / 2);
        _out.WriteLine($"mid {mid:0.0} dB, solo A {soloA:0.0}, solo B {soloB:0.0}");
        Assert.InRange(mid - meanPower, 1.5, 4.5);
    }

    [Fact] // [AC-dj-blend-8] [EDGE-dj-blend-16]
    public void BlendRenderer_NoDeadAir()
    {
        var a = new BlendTrack { Bpm = 128, Seconds = 40, LeadSilenceSec = 3, TailSilenceSec = 4 };
        var b = new BlendTrack { Bpm = 128, Seconds = 40, LeadSilenceSec = 5, TailSilenceSec = 3, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4), a, b);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        int win = 44100 / 2;
        for (long f = 0; f + win <= mix.Length / 2; f += win)
        {
            float peak = 0;
            foreach (var v in Slice(mix, f, win)) peak = Math.Max(peak, Math.Abs(v));
            Assert.True(20 * Math.Log10(peak + 1e-12) > -50, $"silent window at {f / 44100.0:0.0} s");
        }
    }

    [Fact] // [EDGE-dj-blend-27]
    public void BlendRenderer_HotTracks_NoClip()
    {
        var a = new BlendTrack { Bpm = 126, Seconds = 40, PeakDb = 0 };
        var b = new BlendTrack { Bpm = 126, Seconds = 40, PeakDb = 0, TickHz = 3000 };
        var (_, mix, _, _) = Render(new BlendOptions(Bars: 4, BassSwap: false), a, b);
        Assert.All(mix, v => Assert.True(Math.Abs(v) <= 0.8913f + 2f / 32767, v.ToString()));
    }

    [Fact] // [EDGE-dj-blend-26]
    public void BlendRenderer_MixedRatesAndMono()
    {
        var a = new BlendTrack { Bpm = 124, Seconds = 45, Rate = 48000, Mono = true, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 126, Seconds = 45, Rate = 22050, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4), a, b);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        var seg = Slice(mix, t.OutStart + t.OutFrames / 5, t.OutFrames * 3 / 5);
        var ta = BlendWav.ToneOnsets(seg, 44100, 1000);
        var tb = BlendWav.ToneOnsets(seg, 44100, 3000);
        Assert.True(ta.Count >= 4 && tb.Count >= 4);
        Assert.True(ta.Select(x => tb.Min(y => Math.Abs(x - y))).Max() <= 0.012);
    }

    [Fact] // [EDGE-dj-blend-18]
    public void BlendRenderer_HalfTime_Aligns()
    {
        var a = new BlendTrack { Bpm = 128, Seconds = 45, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 64, Seconds = 70, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(2.0, t.BTempoMultiplier);
        var seg = Slice(mix, t.OutStart + t.OutFrames / 5, t.OutFrames * 3 / 5);
        var ta = BlendWav.ToneOnsets(seg, 44100, 1000);
        var tb = BlendWav.ToneOnsets(seg, 44100, 3000);
        Assert.True(tb.Count >= 3);
        // Every half-time beat lands on a beat of A.
        Assert.True(tb.Select(y => ta.Min(x => Math.Abs(x - y))).Max() <= 0.010);
    }

    [Fact] // [AC-dj-blend-5]
    public void BlendRenderer_ThreeTracks_SecondTransitionAligns()
    {
        // The middle track has a head and a tail transition: its raw lag and consumed frames carry into the second one.
        var a = new BlendTrack { Bpm = 124, Seconds = 45, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 126, Seconds = 45, TickHz = 3000 };
        var c = new BlendTrack { Bpm = 128, Seconds = 45, TickHz = 1000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4), a, b, c);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        Assert.Equal(2, plan.Transitions.Count);
        Assert.All(BlendRenderer.LastPadEvents, n => Assert.Equal(0, n));
        var t = plan.Transitions[1];
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        var seg = Slice(mix, t.OutStart + t.OutFrames / 5, t.OutFrames * 3 / 5);
        var tb = BlendWav.ToneOnsets(seg, 44100, 3000);
        var tc = BlendWav.ToneOnsets(seg, 44100, 1000);
        Assert.True(tb.Count >= 6 && tc.Count >= 6, $"{tb.Count} / {tc.Count}");
        var diffs = tb.Select(x => tc.Min(y => Math.Abs(x - y))).ToList();
        _out.WriteLine("diffs ms: " + string.Join(", ", diffs.Select(d => (d * 1000).ToString("0.0"))));
        Assert.True(diffs.Max() <= 0.010, $"max {diffs.Max() * 1000:0.0} ms");
        // B's solo span between the transitions plays at its own tempo.
        var t0 = plan.Transitions[0];
        var solo = BlendWav.ToneOnsets(Slice(mix, t0.OutStart + t0.OutFrames + 44100, 44100 * 6), 44100, 3000);
        Assert.InRange(solo.Zip(solo.Skip(1), (x, y) => y - x).Average(), 60 / 126.0 - 0.002, 60 / 126.0 + 0.002);
    }

    [Fact] // [EDGE-dj-blend-35]
    public void BlendRenderer_SpliceAvoidsKick_NoDoubledTransient()
    {
        var a = new BlendTrack { Bpm = 125, Seconds = 45, TickHz = 1000, AccentDownbeat = false };
        var b = new BlendTrack { Bpm = 125, Seconds = 45, TickHz = 3000, AccentDownbeat = false };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4), a, b);
        var splices = BlendRenderer.LastSplices.ToList();
        Assert.Equal(2, splices.Count);
        double beat = 60 / 125.0;
        var onA = BlendWav.ToneOnsets(mix, 44100, 1000);
        var onB = BlendWav.ToneOnsets(mix, 44100, 3000);
        foreach (long sp in splices)
        {
            double s = sp / 44100.0;
            var near = onA.Concat(onB).Where(o => Math.Abs(o - s) <= 0.6).ToList();
            Assert.True(near.Min(o => Math.Abs(o - s)) >= 0.15 * beat, $"splice at {s:0.000} s sits on a beat");
            Assert.True(onA.Count(o => Math.Abs(o - s) <= 0.1) <= 1 && onB.Count(o => Math.Abs(o - s) <= 0.1) <= 1, "doubled transient");
        }
        // Tick level around each splice matches the ticks a few beats away (±1 dB).
        foreach (long sp in splices)
        {
            var (hz, ons) = sp < plan.Transitions[0].OutStart + plan.Transitions[0].OutFrames / 2 ? (1000.0, onA) : (3000.0, onB);
            double s = sp / 44100.0;
            var closest = ons.MinBy(o => Math.Abs(o - s));
            var far = ons.Where(o => Math.Abs(o - s) > 3 * beat && Math.Abs(o - s) < 6 * beat).ToList();
            double Peak(double at) { var seg = Slice(mix, (long)(at * 44100), 441); return seg.Max(v => Math.Abs(v)); }
            if (far.Count == 0) continue;
            double refDb = 20 * Math.Log10(far.Select(Peak).OrderBy(x => x).ElementAt(far.Count / 2));
            Assert.InRange(20 * Math.Log10(Peak(closest)) - refDb, -1.5, 1.5);
        }
    }

    [Theory] // [AC-blend-drag-12] [AC-blend-drag-13] [EDGE-blend-drag-31]
    [InlineData(124, 110, 4)]
    [InlineData(124, 110, 16)]
    [InlineData(120, 104, 4)]
    [InlineData(120, 104, 16)]
    [InlineData(120, 136, 4)]
    [InlineData(120, 136, 16)]
    [InlineData(100, 114, 4)]  // near the limit: B starts near 0.88
    [InlineData(100, 114, 16)]
    public void BlendRenderer_BeatMatchedWithinLimit_TicksAlign(double bpmA, double bpmB, int bars)
    {
        var a = new BlendTrack { Bpm = bpmA, Seconds = 80, TickHz = 1000 };
        var b = new BlendTrack { Bpm = bpmB, Seconds = 80, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: bars), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        Assert.All(BlendRenderer.LastPadEvents, n => Assert.Equal(0, n));

        long from = t.OutStart + t.OutFrames / 5, len = t.OutFrames * 3 / 5;
        var seg = Slice(mix, from, len);
        var ta = BlendWav.ToneOnsets(seg, 44100, 1000);
        var tb = BlendWav.ToneOnsets(seg, 44100, 3000);
        Assert.True(ta.Count >= 4 && tb.Count >= 4, $"{ta.Count} / {tb.Count}");
        var diffs = ta.Select(x => tb.Min(y => Math.Abs(x - y))).ToList();
        _out.WriteLine($"{bpmA}->{bpmB} x{bars}: max {diffs.Max() * 1000:0.0} mean {diffs.Average() * 1000:0.0} ms");
        Assert.True(diffs.Max() <= 0.010, $"max {diffs.Max() * 1000:0.0} ms");
        Assert.True(diffs.Average() <= 0.004, $"mean {diffs.Average() * 1000:0.0} ms");

        // The edges, where the stretch is largest: A's first two beats, B's last two.
        int n = t.BeatOutOffsets.Count - 1;
        void TickNear(long offset, double hz)
        {
            long at = t.OutStart + offset, w = 44100 * 40 / 1000;
            var on = BlendWav.ToneOnsets(Slice(mix, Math.Max(0, at - w), 2 * w), 44100, hz);
            Assert.Contains(on, x => Math.Abs(x - (at - Math.Max(0, at - w)) / 44100.0) <= 0.010);
        }
        TickNear(t.BeatOutOffsets[0], 1000);
        TickNear(t.BeatOutOffsets[1], 1000);
        TickNear(t.BeatOutOffsets[n - 1], 3000);
        TickNear(t.BeatOutOffsets[n], 3000);
    }

    // ---- blend-drag: cut renders from hand-made analyses (the synth's own grid) ----

    private string SilentWav(double seconds)
    {
        string path = Path.Combine(_dir, $"silent-{Guid.NewGuid():N}.wav");
        using var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(44100, 16, 2));
        var zeros = new byte[(int)(seconds * 44100) * 4];
        w.Write(zeros, 0, zeros.Length);
        return path;
    }

    private (TransitionPlan T, float[] Mix, BlendPlan Plan) RenderCut(string a, double bpmA, string b, double bpmB, double seconds = 30)
    {
        var an = new[] { BlendPlannerTests.Track(bpmA, seconds), BlendPlannerTests.Track(bpmB, seconds) };
        var plan = BlendPlanner.Plan(an, new BlendOptions(), 44100);
        string wav = Path.Combine(_dir, $"cut-{Guid.NewGuid():N}.wav");
        BlendRenderer.Render(plan, new[] { a, b }, wav, _ => { }, CancellationToken.None);
        var (mix, rate, _) = BlendWav.Read(wav);
        Assert.Equal(44100, rate);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.Cut, t.Mode);
        return (t, mix, plan);
    }

    private const double Lsb = 1.0 / 32768 + 1e-9;

    private static double MaxAbs(float[] stereo, long from, long to)
    {
        double m = 0;
        for (long i = Math.Max(0, from) * 2; i < to * 2 && i < stereo.Length; i++) m = Math.Max(m, Math.Abs(stereo[i]));
        return m;
    }

    [Fact] // [AC-blend-drag-14]
    public void BlendRenderer_Cut_BOnly_SilentBeforeRamp()
    {
        string b = new BlendTrack { Bpm = 128, Seconds = 30, TickHz = 3000 }.WriteWav(_dir);
        var (t, mix, _) = RenderCut(SilentWav(30), 100, b, 128);
        long rB = t.BSrcEnd - t.BSrcStart, cut = t.OutStart + t.OutFrames;
        Assert.True(MaxAbs(mix, t.OutStart, cut - rB) <= Lsb, $"B before its ramp: {MaxAbs(mix, t.OutStart, cut - rB)}");
        Assert.True(MaxAbs(mix, cut, cut + 44100) > 0.1);
    }

    [Fact] // [AC-blend-drag-14]
    public void BlendRenderer_Cut_AOnly_SilentAfterCut()
    {
        string a = new BlendTrack { Bpm = 100, Seconds = 30, TickHz = 1000 }.WriteWav(_dir);
        var (t, mix, plan) = RenderCut(a, 100, SilentWav(30), 128);
        long cut = t.OutStart + t.OutFrames;
        Assert.True(MaxAbs(mix, cut, plan.TotalFrames) <= Lsb, $"A after the cut: {MaxAbs(mix, cut, plan.TotalFrames)}");
        Assert.True(MaxAbs(mix, t.OutStart - 44100, t.OutStart) > 0.1);
    }

    [Fact] // [AC-blend-drag-14]
    public void BlendRenderer_Cut_LandsOnDownbeats()
    {
        string a = new BlendTrack { Bpm = 100, Seconds = 30, TickHz = 1000 }.WriteWav(_dir);
        string b = new BlendTrack { Bpm = 128, Seconds = 30, TickHz = 3000 }.WriteWav(_dir);
        var (t, mix, _) = RenderCut(a, 100, b, 128);
        long cut = t.OutStart + t.OutFrames, pre = 44100 * 50 / 1000;
        var onB = BlendWav.ToneOnsets(Slice(mix, cut - pre, pre + 2 * 44100), 44100, 3000);
        Assert.NotEmpty(onB);
        Assert.InRange(onB[0] - pre / 44100.0, -0.006, 0.006);

        long from = t.OutStart - 2 * 44100;
        var onA = BlendWav.ToneOnsets(Slice(mix, from, cut - from), 44100, 1000);
        Assert.NotEmpty(onA);
        double lastAbs = from / 44100.0 + onA[^1], beatA = 60 / 100.0;
        Assert.True(lastAbs <= cut / 44100.0 - beatA + 0.006, $"A tick at {lastAbs:0.000}, cut {cut / 44100.0:0.000}");
        double src = (t.ASrcStart + (lastAbs * 44100 - t.OutStart)) / 44100; // A's own time for that tick
        Assert.InRange(src - Math.Round(src / beatA) * beatA, -0.006, 0.006);
    }

    [Fact] // [AC-blend-drag-14]
    public void BlendRenderer_CutDispatch()
    {
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "BlendRenderer.cs")).Replace("\r\n", "\n");
        int bm = src.IndexOf("if (next.Mode == TransitionMode.BeatMatched) BeatMatched(next, extraA);", StringComparison.Ordinal);
        int cut = src.IndexOf("else if (next.Mode == TransitionMode.Cut) Cut(next);", StringComparison.Ordinal);
        int cf = src.IndexOf("else Crossfade(next);", StringComparison.Ordinal);
        Assert.True(bm >= 0 && cut > bm && cf > cut);
        Assert.Contains("long extraA = next is { Mode: TransitionMode.BeatMatched } ?", src);
        int c0 = src.IndexOf("private void Cut(TransitionPlan t)", StringComparison.Ordinal);
        string body = src[c0..src.IndexOf("private void BeatMatched(", c0, StringComparison.Ordinal)];
        Assert.Contains("Math.Cos(", body);
        Assert.Contains("(float)(j / (double)rB) * gb", body);
        Assert.Contains("_consumed[t.To] = 0;", body);
        Assert.Contains("_rawLag[t.To] = 0;", body);
        Assert.Contains("Math.Sin(Math.PI / 2 * x)", src[src.IndexOf("private void Crossfade(", StringComparison.Ordinal)..]);
    }
}
