using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

/// <summary>Drums-first transitions: B's drum layer leads, the layers swap on the halfway beat, A's rest fades by 3/4.</summary>
public sealed partial class BlendRendererTests
{
    private const int R = 44100;
    private static readonly BlendOptions DrumsFirst4 = new(Bars: 4, BassSwap: false, DrumsFirst: true);

    // A: 1 kHz ticks over a 1.5 kHz pad; B: 3 kHz ticks over a 2.2 kHz pad (above the bass-swap shelf).
    private static BlendTrack PadA(double bpm = 124, double seconds = 50) => new() { Bpm = bpm, Seconds = seconds, TickHz = 1000, PadHz = 1500 };
    private static BlendTrack PadB(double bpm = 124, double seconds = 50) => new() { Bpm = bpm, Seconds = seconds, TickHz = 3000, PadHz = 2200 };

    // Tick level near a beat: the loudest 12 ms Hann window starting 20 ms either side of it.
    private static double TickDb(float[] mix, double hz, long beat)
    {
        double best = double.NegativeInfinity;
        int len = R * 12 / 1000;
        for (long s = beat - R * 20 / 1000; s <= beat + R * 20 / 1000; s += R / 2000)
            best = Math.Max(best, BlendWav.ToneDb(mix, R, hz, s, len));
        return best;
    }

    // Pad window: from 250 ms after the beat (past any kick and tick) to the next beat.
    private static (long From, int Len) PadWindow(long beat, long next) => (beat + R / 4, (int)(next - beat - R / 4));

    private static double PadDb(float[] mix, double hz, long beat, long next)
    {
        var (f, n) = PadWindow(beat, next);
        return BlendWav.ToneDb(mix, R, hz, f, n);
    }

    private static double Median(IEnumerable<double> xs) { var l = xs.OrderBy(x => x).ToList(); return l[l.Count / 2]; }

    private sealed record Solo(double TickA, double PadA, double TickB, double PadB);

    // Levels of each song alone: A's beats before the transition, B's after it (skipping the splice beats).
    private static Solo SoloLevels(float[] mix, TransitionPlan t, double hzA = 1000, double hzB = 3000, double padA = 1500, double padB = 2200)
    {
        double la = 60.0 / t.TempoFrom * R, lb = 60.0 / t.TempoTo / t.BTempoMultiplier * R;
        long end = t.OutStart + t.OutFrames;
        var a = Enumerable.Range(2, 6).Select(m => (long)Math.Round(t.OutStart - m * la)).ToList();
        var b = Enumerable.Range(2, 6).Select(m => (long)Math.Round(end + m * lb)).ToList();
        return new Solo(Median(a.Select(x => TickDb(mix, hzA, x))), Median(a.Select(x => PadDb(mix, padA, x, x + (long)la))),
            Median(b.Select(x => TickDb(mix, hzB, x))), Median(b.Select(x => PadDb(mix, padB, x, x + (long)lb))));
    }

    private static long Beat(TransitionPlan t, int k) => t.OutStart + t.BeatOutOffsets[k];

    private static (float AH, float AP, float BH, float BP) W(TransitionPlan t, long i)
    {
        int n = t.BeatOutOffsets.Count - 1, sw = t.DrumSwapBeat!.Value;
        return BlendRenderer.LayerWeights(i, t.BeatOutOffsets[sw], t.BeatOutOffsets[sw + 1], t.BeatOutOffsets[n * 3 / 4]);
    }

    private static double Db(double x) => 20 * Math.Log10(Math.Max(x, 1e-9));

    // First onset of a tone in a short window around a beat (s, relative to the beat).
    private static double? LocalOnset(float[] mix, double hz, long beat)
    {
        long from = beat - R * 30 / 1000;
        var on = BlendWav.ToneOnsets(Slice(mix, from, R * 80 / 1000), R, hz);
        return on.Count == 0 ? null : on[0] - 0.030;
    }

    [Fact] // [EDGE-blend-drums-first-21] [EDGE-blend-drums-first-30]
    public void LayerWeights_Shape()
    {
        const long L = 21339;
        long s = 8 * L, e = 9 * L, q = 12 * L, total = 16 * L;
        Assert.Equal((1f, 1f, 0f, 0f), BlendRenderer.LayerWeights(0, s, e, q));
        for (long i = q; i < total; i += 97) Assert.Equal((0f, 0f, 1f, 1f), BlendRenderer.LayerWeights(i, s, e, q));
        double step = Math.PI / (2.0 * Math.Min(s, Math.Min(e - s, q - s))) + 1e-6;
        var prev = BlendRenderer.LayerWeights(0, s, e, q);
        for (long i = 1; i < total; i++)
        {
            var w = BlendRenderer.LayerWeights(i, s, e, q);
            Assert.True(Math.Abs(w.AH - prev.AH) <= step && Math.Abs(w.AP - prev.AP) <= step
                && Math.Abs(w.BH - prev.BH) <= step && Math.Abs(w.BP - prev.BP) <= step, $"step at {i}");
            if (i >= s && i < e) Assert.Equal(1.0, w.AP * (double)w.AP + w.BH * (double)w.BH, 5);
            prev = w;
        }
    }

    [Fact] // [AC-blend-drums-first-8] [EDGE-blend-drums-first-18] [EDGE-blend-drums-first-30]
    public void LayerWeights_PowerWithinBounds()
    {
        const long L = 1000;
        foreach (int n in new[] { 16, 32, 64, 128 })
        {
            long s = n / 2 * L, e = s + L, q = n * 3 / 4 * L;
            foreach (double h in new[] { 0, 0.25, 0.5, 0.75, 1 })
                for (long i = 0; i < n * L; i++)
                {
                    var w = BlendRenderer.LayerWeights(i, s, e, q);
                    double p = h * w.AH * w.AH + (1 - h) * w.AP * w.AP + h * w.BH * w.BH + (1 - h) * w.BP * w.BP;
                    double db = 10 * Math.Log10(p);
                    Assert.InRange(db, -1e-6, 3.0103);
                    if (i == 0 || i >= q) Assert.Equal(0, db, 9);
                }
        }
    }

    /// <summary>How late A's ticks land on transition beats 0-2, against where the same detector puts them in A's solo.</summary>
    internal static double[] EarlyLateness(float[] mix, TransitionPlan t, double hz)
    {
        double beat = 60 / t.TempoFrom * R;
        var solo = Enumerable.Range(3, 6).Select(m => LocalOnset(mix, hz, (long)Math.Round(t.OutStart - m * beat))).ToList();
        Assert.DoesNotContain(null, solo);
        double zero = Median(solo.Select(x => x!.Value));
        return Enumerable.Range(0, 3).Select(k => (LocalOnset(mix, hz, Beat(t, k)) ?? double.NaN) - zero).ToArray();
    }

    [Theory] // [AC-ple-issue-batch-14] the repro of #70: ticks over a sustained 220 Hz pad
    [InlineData(false)]
    [InlineData(true)]
    public void EarlyBeats_OnGrid_WithPad(bool drumsFirst)
    {
        var a = new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 1000, PadHz = 220 };
        var b = new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 3000, PadHz = 220 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 8, BassSwap: false, DrumsFirst: drumsFirst), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        var late = EarlyLateness(mix, t, 1000);
        _out.WriteLine("beats 0-2 ms: " + string.Join(", ", late.Select(x => (x * 1000).ToString("0.0"))));
        Assert.All(late, x => Assert.InRange(x, -0.004, 0.004));
    }

    [Fact] // [AC-blend-drums-first-2] [EDGE-blend-drums-first-22]
    public void DrumsFirst_FirstHalf_BDrumsOnly()
    {
        var (plan, mix, _, _) = Render(DrumsFirst4, PadA(), PadB());
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(8, t.DrumSwapBeat);
        var solo = SoloLevels(mix, t);
        _out.WriteLine($"solo: tick A {solo.TickA:0.0} pad A {solo.PadA:0.0} tick B {solo.TickB:0.0} pad B {solo.PadB:0.0}");

        Assert.InRange(TickDb(mix, 1000, Beat(t, 0)) - solo.TickA, -1.5, 1.5);
        Assert.True(TickDb(mix, 3000, Beat(t, 0)) <= solo.TickB - 30, $"B tick on beat 0: {TickDb(mix, 3000, Beat(t, 0)) - solo.TickB:0.0} dB");
        for (int k = 1; k < 8; k++)
        {
            double expectB = solo.TickB + Db(W(t, t.BeatOutOffsets[k]).BP);
            double tb = TickDb(mix, 3000, Beat(t, k)), ta = TickDb(mix, 1000, Beat(t, k));
            double pa = PadDb(mix, 1500, Beat(t, k), Beat(t, k + 1)), pb = PadDb(mix, 2200, Beat(t, k), Beat(t, k + 1));
            _out.WriteLine($"beat {k}: tick B {tb - solo.TickB:0.0} (expect {expectB - solo.TickB:0.0}) tick A {ta - solo.TickA:0.0} pad A {pa - solo.PadA:0.0} pad B {pb - solo.PadB:0.0}");
            Assert.InRange(tb - expectB, -1.5, 1.5);
            Assert.InRange(ta - solo.TickA, -1.5, 1.5);
            Assert.InRange(pa - solo.PadA, -1.0, 1.0);
            Assert.True(pb <= solo.PadB - 15, $"B pad on beat {k}");
            double? oa = LocalOnset(mix, 1000, Beat(t, k)), ob = LocalOnset(mix, 3000, Beat(t, k));
            Assert.True(oa != null && ob != null, $"beat {k}: ticks not found");
            Assert.True(Math.Abs(oa!.Value - ob!.Value) <= 0.010, $"beat {k}: B tick {(ob - oa) * 1000:0.0} ms off A's");
        }
    }

    [Fact] // [AC-blend-drums-first-3]
    public void DrumsFirst_Handover_AtHalfwayBarLine()
    {
        var a = PadA();
        var (plan, mix, _, an) = Render(DrumsFirst4, a, PadB());
        var t = Assert.Single(plan.Transitions);
        var solo = SoloLevels(mix, t);
        // Beat 8 is a downbeat where all of A and B's drums hit together: the limiter takes up to 3 dB off both
        // (DrumsFirst_LimiterEngagement's bound), so both sit at full weight relative to each other.
        double a8 = TickDb(mix, 1000, Beat(t, 8)) - solo.TickA, b8 = TickDb(mix, 3000, Beat(t, 8)) - solo.TickB;
        _out.WriteLine($"beat 8: tick A {a8:0.0} tick B {b8:0.0}");
        Assert.InRange(a8 - b8, -1.0, 1.0);
        Assert.InRange(a8, -4.5, 1.5);
        Assert.InRange(b8, -4.5, 1.5);
        for (int k = 9; k < 16; k++)
        {
            double ta = TickDb(mix, 1000, Beat(t, k)), tb = TickDb(mix, 3000, Beat(t, k)), pb = PadDb(mix, 2200, Beat(t, k), Beat(t, k + 1));
            _out.WriteLine($"beat {k}: tick A {ta - solo.TickA:0.0} tick B {tb - solo.TickB:0.0} pad B {pb - solo.PadB:0.0}");
            Assert.True(ta <= solo.TickA - 15, $"A tick on beat {k}: {ta - solo.TickA:0.0} dB");
            Assert.InRange(tb - solo.TickB, -1.5, 1.5);
            Assert.InRange(pb - solo.PadB, -1.0, 1.0);
        }
        // The swap beat is a downbeat of A's own grid (the synth's truth).
        double srcSec = (t.ASrcStart + 8 * 60.0 / t.TempoFrom * R) / R;
        int nearest = Enumerable.Range(0, a.BeatTimes.Count).MinBy(j => Math.Abs(a.BeatTimes[j] - srcSec));
        Assert.True(Math.Abs(a.BeatTimes[nearest] - srcSec) < 0.02);
        Assert.Equal(0, nearest % 4);
        _ = an;
    }

    [Fact] // [AC-blend-drums-first-4]
    public void DrumsFirst_SecondHalf_AFades_EdgesAsToday()
    {
        var (plan, mix, _, _) = Render(DrumsFirst4, PadA(), PadB());
        var splices = BlendRenderer.LastSplices.ToList();
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        Assert.All(BlendRenderer.LastPadEvents, x => Assert.Equal(0, x));
        var t = Assert.Single(plan.Transitions);
        var solo = SoloLevels(mix, t);
        for (int k = 8; k < 12; k++)
        {
            var (f, n) = PadWindow(Beat(t, k), Beat(t, k + 1));
            double ws = 0, wa = 0;
            for (int i = 0; i < n; i++)
            {
                double hann = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
                ws += hann;
                wa += hann * W(t, f - t.OutStart + i).AH;
            }
            double expect = solo.PadA + Db(wa / ws), got = PadDb(mix, 1500, Beat(t, k), Beat(t, k + 1));
            _out.WriteLine($"beat {k}: pad A {got - solo.PadA:0.0} (expect {expect - solo.PadA:0.0})");
            Assert.InRange(got - expect, -1.0, 1.0);
        }
        for (int k = 12; k < 16; k++)
            Assert.True(PadDb(mix, 1500, Beat(t, k), Beat(t, k + 1)) <= solo.PadA - 40, $"A pad on beat {k}");

        var off = Render(DrumsFirst4 with { DrumsFirst = false }, PadA(), PadB());
        var to = Assert.Single(off.Plan.Transitions);
        Assert.Equal(to.OutStart, t.OutStart);
        Assert.Equal(to.OutFrames, t.OutFrames);
        var offSplices = BlendRenderer.LastSplices.ToList();
        Assert.Equal(2, splices.Count);
        Assert.Equal(2, offSplices.Count);
        long extraA = (long)Math.Round(60.0 / t.TempoFrom * R), extraB = (long)Math.Round(60.0 / t.TempoTo * R), end = t.OutStart + t.OutFrames;
        foreach (var sp in new[] { splices, offSplices })
        {
            Assert.InRange(sp[0], t.OutStart - extraA, t.OutStart - 1);
            Assert.InRange(sp[1], end, end + extraB - 1);
        }
    }

    [Fact] // [AC-blend-drums-first-5] [EDGE-blend-drums-first-7]
    public void DrumsFirst_WithBassSwap_LowsSwapAtHandover()
    {
        // No pads: the low band is the kicks alone, one on every beat.
        var a = new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 1000, AccentDownbeat = false };
        var b = new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 3000, AccentDownbeat = false };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(8, t.BassSwapBeat);
        Assert.Equal(8, t.DrumSwapBeat);
        var low = LowPass(mix);
        double la = 60.0 / t.TempoFrom * R;
        double BeatDb(long at, long len) => RmsDb(Slice(low, at, len));
        long len = (long)la;
        double soloA = Median(new[] { 4, 8, 12 }.Select(m => BeatDb((long)Math.Round(t.OutStart - m * la), len)));
        double soloB = Median(new[] { 4, 8, 12 }.Select(m => BeatDb((long)Math.Round(t.OutStart + t.OutFrames + m * la), len)));
        double d4 = BeatDb(Beat(t, 4), Beat(t, 5) - Beat(t, 4)), d12 = BeatDb(Beat(t, 12), Beat(t, 13) - Beat(t, 12));
        _out.WriteLine($"low band: beat 4 {d4 - soloA:0.0} dB vs A solo, beat 12 {d12 - soloB:0.0} dB vs B solo");
        Assert.InRange(d4 - soloA, -1.5, 1.5);   // A's kick alone: B's lows shelved
        Assert.InRange(d12 - soloB, -1.5, 1.5);  // B's kick alone: A gone, its lows shelved
        for (int k = 9; k <= 11; k++)            // A's rest (kick body) still fading: its lows must be shelved
        {
            double dk = BeatDb(Beat(t, k), Beat(t, k + 1) - Beat(t, k));
            _out.WriteLine($"low band: beat {k} {dk - soloB:0.0} dB vs B solo");
            Assert.InRange(dk - soloB, -1.5, 1.5);
        }
    }

    [Fact] // [EDGE-blend-drums-first-6]
    public void DrumsFirst_NoBassSwap_RendersWithinCeiling()
    {
        var (plan, mix, _, _) = Render(DrumsFirst4, PadA(), PadB());
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        Assert.All(BlendRenderer.LastPadEvents, x => Assert.Equal(0, x));
        Assert.All(mix, v => Assert.True(Math.Abs(v) <= 0.8913f + 2f / 32767, v.ToString()));
    }

    [Fact] // [AC-blend-drums-first-8] [EDGE-blend-drums-first-18]
    public void DrumsFirst_LoudnessBounded()
    {
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true), PadA(), PadB());
        var t = Assert.Single(plan.Transitions);
        long bar = (long)Math.Round(4 * 60.0 / t.TempoFrom * R), extraA = bar / 4, extraB = (long)Math.Round(60.0 / t.TempoTo * R);
        double soloA = RmsDb(Slice(mix, t.OutStart - extraA - 4 * bar, 4 * bar));
        double soloB = RmsDb(Slice(mix, t.OutStart + t.OutFrames + extraB, 4 * bar));
        double mean = 10 * Math.Log10((Math.Pow(10, soloA / 10) + Math.Pow(10, soloB / 10)) / 2);
        for (int b = 0; b < 4; b++)
        {
            double db = RmsDb(Slice(mix, Beat(t, 4 * b), t.BeatOutOffsets[4 * b + 4] - t.BeatOutOffsets[4 * b])) - mean;
            _out.WriteLine($"bar {b}: {db:0.00} dB (solo A {soloA - mean:0.0}, B {soloB - mean:0.0})");
            Assert.InRange(db, -1.5, 3.0);
        }
    }

    [Fact] // [AC-blend-drums-first-8] [EDGE-blend-drums-first-17] [EDGE-blend-drums-first-18]
    public void DrumsFirst_LimiterEngagement()
    {
        var (plan, _, _, an) = Render(new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true), PadA(), PadB());
        double peak = 20 * Math.Log10(Assert.Single(BlendRenderer.LastLayeredPeaks));
        double bound = Enumerable.Range(0, 2).Max(j => an[j].SamplePeakDb + plan.Tracks[j].GainDb) + 3.0;
        _out.WriteLine($"layered peak {peak:0.00} dBFS, bound {bound:0.00}");
        Assert.True(peak <= bound, $"{peak:0.00} > {bound:0.00}");

        foreach (bool swap in new[] { true, false })
        {
            var hot = Render(new BlendOptions(Bars: 4, BassSwap: swap, DrumsFirst: true),
                new BlendTrack { Bpm = 126, Seconds = 40, PeakDb = 0, PadHz = 220 }, new BlendTrack { Bpm = 126, Seconds = 40, PeakDb = 0, TickHz = 3000, PadHz = 330 });
            Assert.All(hot.Mix, v => Assert.True(Math.Abs(v) <= 0.8913f + 2f / 32767, v.ToString()));
        }
    }

    private byte[] RenderBytes(BlendPlan plan, IReadOnlyList<string> paths)
    {
        string wav = Path.Combine(_dir, $"bytes-{Guid.NewGuid():N}.wav");
        BlendRenderer.Render(plan, paths, wav, _ => { }, CancellationToken.None);
        return File.ReadAllBytes(wav);
    }

    [Fact] // [AC-blend-drums-first-6] [EDGE-blend-drums-first-1] [EDGE-blend-drums-first-2]
    public void DrumsFirst_CutAndCrossfade_ByteIdentical()
    {
        var on = new BlendOptions(DrumsFirst: true);
        string a = new BlendTrack { Bpm = 100, Seconds = 30, TickHz = 1000 }.WriteWav(_dir), b = new BlendTrack { Bpm = 128, Seconds = 30, TickHz = 3000 }.WriteWav(_dir);
        var cutAn = new[] { BlendPlannerTests.Track(100, 30), BlendPlannerTests.Track(128, 30) };
        var cutOn = BlendPlanner.Plan(cutAn, on, R);
        Assert.Equal(TransitionMode.Cut, Assert.Single(cutOn.Transitions).Mode);
        Assert.Equal(RenderBytes(BlendPlanner.Plan(cutAn, new BlendOptions(), R), new[] { a, b }), RenderBytes(cutOn, new[] { a, b }));

        string na = NoiseWav(11, 40), nb = NoiseWav(12, 40);
        var nAn = new[] { na, nb }.Select((p, i) => TrackAnalyzer.Analyze(p, "n" + i, R, null, null, 16, CancellationToken.None)).ToList();
        var xfOn = BlendPlanner.Plan(nAn, on, R);
        Assert.Equal(TransitionMode.Crossfade, Assert.Single(xfOn.Transitions).Mode);
        Assert.Equal(RenderBytes(BlendPlanner.Plan(nAn, new BlendOptions(), R), new[] { na, nb }), RenderBytes(xfOn, new[] { na, nb }));

        string ta = new BlendTrack { Bpm = 124, Seconds = 40 }.WriteWav(_dir), tb = new BlendTrack { Bpm = 124, Seconds = 40, TickHz = 3000 }.WriteWav(_dir);
        var tAn = new[] { ta, tb }.Select((p, i) => TrackAnalyzer.Analyze(p, "b" + i, R, 124, null, 16, CancellationToken.None)).ToList();
        var noMatch = BlendPlanner.Plan(tAn, on with { BeatMatch = false }, R);
        Assert.Null(Assert.Single(noMatch.Transitions).DrumSwapBeat);
        Assert.Equal(RenderBytes(BlendPlanner.Plan(tAn, new BlendOptions(BeatMatch: false), R), new[] { ta, tb }), RenderBytes(noMatch, new[] { ta, tb }));
    }

    [Fact] // [AC-blend-drums-first-3] [AC-blend-drums-first-5] [AC-blend-drums-first-6] [EDGE-blend-drums-first-3] [EDGE-blend-drums-first-6]
    public void Renderer_LayeredDispatch_ClassicUntouched()
    {
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "BlendRenderer.cs")).Replace("\r\n", "\n");
        int layered = src.IndexOf("if (next is { Mode: TransitionMode.BeatMatched, DrumSwapBeat: int }) BeatMatchedLayered(next, extraA);", StringComparison.Ordinal);
        int classic = src.IndexOf("else if (next.Mode == TransitionMode.BeatMatched) BeatMatched(next, extraA);", StringComparison.Ordinal);
        Assert.True(layered >= 0 && classic > layered);

        string Body(string sig)
        {
            int s = src.IndexOf(sig, StringComparison.Ordinal);
            Assert.True(s >= 0, sig);
            int e = src.IndexOf("\n            private ", s + sig.Length, StringComparison.Ordinal);
            return src[s..e];
        }
        string bm = Body("private void BeatMatched(TransitionPlan t, long extraA)");
        foreach (string bad in new[] { "PercussiveSource", "DrumSwapBeat", "LayerWeights", "MixLayeredBeat" }) Assert.DoesNotContain(bad, bm);
        Assert.Contains("float wa = (float)Math.Cos(Math.PI / 2 * x) * ga, wb = (float)Math.Sin(Math.PI / 2 * x) * gb;", bm);
        string lay = Body("private void BeatMatchedLayered(TransitionPlan t, long extraA)");
        Assert.Equal(lay.IndexOf("shelfB.RampTo(KillDb", StringComparison.Ordinal), lay.LastIndexOf("shelfB.RampTo(KillDb", StringComparison.Ordinal)); // one B kill
        Assert.DoesNotContain("bool swap", lay);
        foreach (string need in new[] { "new TempoStretcher(_rate, 4)", "new PercussiveSource(", "carryFrom * stA.Channels", "carry.Count / stA.Channels * fA",
                     "if (t.BassSwapBeat is int) shelfB.RampTo(KillDb, 0);", "if (k == sw)", "shelfA.RampTo(KillDb, len);" })
            Assert.Contains(need, lay);
        Assert.Contains("* 256", Body("internal static float[] MixLayeredBeat("));
        Assert.DoesNotContain("PercussiveSource", Body("private void Crossfade(TransitionPlan t)"));
        Assert.DoesNotContain("PercussiveSource", Body("private void Cut(TransitionPlan t)"));
    }

    // B's 3 kHz onsets in the first half of the transition, each against the nearest A tick.
    private static List<double> FirstHalfGaps(float[] mix, TransitionPlan t)
    {
        int n = t.BeatOutOffsets.Count - 1;
        var seg = Slice(mix, Beat(t, n / 8), t.BeatOutOffsets[n / 2] - t.BeatOutOffsets[n / 8]);
        var ta = BlendWav.ToneOnsets(seg, R, 1000);
        var tb = BlendWav.ToneOnsets(seg, R, 3000);
        Assert.True(ta.Count >= 2 && tb.Count >= 2, $"{ta.Count} / {tb.Count}");
        return tb.Select(y => ta.Min(x => Math.Abs(x - y))).ToList();
    }

    [Theory] // [AC-blend-drums-first-8] [EDGE-blend-drums-first-23]
    [InlineData(124, 110, 4)]
    [InlineData(124, 110, 16)]
    [InlineData(120, 136, 4)]
    [InlineData(120, 136, 16)]
    public void DrumsFirst_GlideAligns(double bpmA, double bpmB, int bars)
    {
        var a = new BlendTrack { Bpm = bpmA, Seconds = 80, TickHz = 1000 };
        var b = new BlendTrack { Bpm = bpmB, Seconds = 80, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: bars, BassSwap: false, DrumsFirst: true), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(bars * 2, t.DrumSwapBeat);
        Assert.All(BlendRenderer.LastPadEvents, x => Assert.Equal(0, x));
        var gaps = FirstHalfGaps(mix, t);
        _out.WriteLine($"{bpmA}->{bpmB} x{bars}: max {gaps.Max() * 1000:0.0} mean {gaps.Average() * 1000:0.0} ms over {gaps.Count}");
        Assert.True(gaps.Max() <= 0.010, $"max {gaps.Max() * 1000:0.0} ms");
        Assert.True(gaps.Average() <= 0.004, $"mean {gaps.Average() * 1000:0.0} ms");
    }

    [Fact] // [EDGE-blend-drums-first-8]
    public void DrumsFirst_HalfTime_Aligns()
    {
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4, DrumsFirst: true),
            new BlendTrack { Bpm = 128, Seconds = 45, TickHz = 1000 }, new BlendTrack { Bpm = 64, Seconds = 70, TickHz = 3000 });
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(2.0, t.BTempoMultiplier);
        Assert.NotNull(t.DrumSwapBeat);
        Assert.True(FirstHalfGaps(mix, t).Max() <= 0.010);
    }

    [Fact] // [EDGE-blend-drums-first-9]
    public void DrumsFirst_ThreeTracks_SecondTransitionAligns()
    {
        var a = new BlendTrack { Bpm = 124, Seconds = 45, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 126, Seconds = 45, TickHz = 3000 };
        var c = new BlendTrack { Bpm = 128, Seconds = 45, TickHz = 1000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4, DrumsFirst: true), a, b, c);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        Assert.Equal(2, plan.Transitions.Count);
        Assert.All(plan.Transitions, x => Assert.NotNull(x.DrumSwapBeat));
        Assert.All(BlendRenderer.LastPadEvents, n => Assert.Equal(0, n));
        var t = plan.Transitions[1];
        var seg = Slice(mix, t.OutStart + t.OutFrames / 5, t.OutFrames * 3 / 5);
        var tb = BlendWav.ToneOnsets(seg, R, 3000);
        var tc = BlendWav.ToneOnsets(seg, R, 1000);
        Assert.True(tb.Count >= 3 && tc.Count >= 6, $"{tb.Count} / {tc.Count}");
        var diffs = tb.Select(x => tc.Min(y => Math.Abs(x - y))).ToList();
        _out.WriteLine("diffs ms: " + string.Join(", ", diffs.Select(d => (d * 1000).ToString("0.0"))));
        Assert.True(diffs.Max() <= 0.010, $"max {diffs.Max() * 1000:0.0} ms");
        var t0 = plan.Transitions[0];
        var solo = BlendWav.ToneOnsets(Slice(mix, t0.OutStart + t0.OutFrames + R, R * 6), R, 3000);
        Assert.InRange(solo.Zip(solo.Skip(1), (x, y) => y - x).Average(), 60 / 126.0 - 0.002, 60 / 126.0 + 0.002);
    }

    [Fact] // [EDGE-blend-drums-first-15]
    public void DrumsFirst_MixedRatesAndMono()
    {
        var a = new BlendTrack { Bpm = 124, Seconds = 45, Rate = 48000, Mono = true, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 126, Seconds = 45, Rate = 22050, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4, DrumsFirst: true), a, b);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        var t = Assert.Single(plan.Transitions);
        Assert.NotNull(t.DrumSwapBeat);
        Assert.True(FirstHalfGaps(mix, t).Max() <= 0.012);
    }

    [Fact] // [EDGE-blend-drums-first-10]
    public void DrumsFirst_HeadAtFileStart()
    {
        var a = new BlendTrack { Bpm = 126, Seconds = 45, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 126, Seconds = 45, TickHz = 3000, LeadSilenceSec = 0, FirstBeatSec = 0.02 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4, DrumsFirst: true), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.NotNull(t.DrumSwapBeat);
        Assert.True(t.BSrcStart < R / 2, $"B's head starts at {t.BSrcStart / (double)R:0.00} s");
        Assert.Equal(plan.TotalFrames, mix.Length / 2);
        Assert.All(BlendRenderer.LastPadEvents, x => Assert.Equal(0, x));
    }

    [Fact] // [EDGE-blend-drums-first-20]
    public void DrumsFirst_SplicesAvoidBeats()
    {
        var a = new BlendTrack { Bpm = 125, Seconds = 45, TickHz = 1000, AccentDownbeat = false };
        var b = new BlendTrack { Bpm = 125, Seconds = 45, TickHz = 3000, AccentDownbeat = false };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4, DrumsFirst: true), a, b);
        Assert.NotNull(plan.Transitions[0].DrumSwapBeat);
        var splices = BlendRenderer.LastSplices.ToList();
        Assert.Equal(2, splices.Count);
        double beat = 60 / 125.0;
        var onA = BlendWav.ToneOnsets(mix, R, 1000);
        var onB = BlendWav.ToneOnsets(mix, R, 3000);
        foreach (long sp in splices)
        {
            double s = sp / (double)R;
            var near = onA.Concat(onB).Where(o => Math.Abs(o - s) <= 0.6).ToList();
            Assert.True(near.Min(o => Math.Abs(o - s)) >= 0.15 * beat, $"splice at {s:0.000} s sits on a beat");
            Assert.True(onA.Count(o => Math.Abs(o - s) <= 0.1) <= 1 && onB.Count(o => Math.Abs(o - s) <= 0.1) <= 1, "doubled transient");
        }
        foreach (long sp in splices)
        {
            var ons = sp < plan.Transitions[0].OutStart + plan.Transitions[0].OutFrames / 2 ? onA : onB;
            double s = sp / (double)R;
            var closest = ons.MinBy(o => Math.Abs(o - s));
            var far = ons.Where(o => Math.Abs(o - s) > 3 * beat && Math.Abs(o - s) < 6 * beat).ToList();
            double Peak(double at) { var seg = Slice(mix, (long)(at * R), 441); return seg.Max(v => Math.Abs(v)); }
            if (far.Count == 0) continue;
            double refDb = 20 * Math.Log10(far.Select(Peak).OrderBy(x => x).ElementAt(far.Count / 2));
            Assert.InRange(20 * Math.Log10(Peak(closest)) - refDb, -1.5, 1.5);
        }
    }

    [Fact] // [EDGE-blend-drums-first-29]
    public void DrumsFirst_KeyClash_StaysLayered()
    {
        var o = new BlendOptions(Bars: 32, BassSwap: false, DrumsFirst: true);
        var tracks = new[] { PadA(128, 80), PadB(128, 80) };
        var paths = tracks.Select(x => x.WriteWav(_dir)).ToList();
        var keys = new[] { "8A", "3B" };
        var an = paths.Select((p, i) => TrackAnalyzer.Analyze(p, "k" + i, R, 128, keys[i], o.Bars, CancellationToken.None)).ToList();
        var plan = BlendPlanner.Plan(an, o, R);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionReason.KeyClashShortened, t.Reason);
        Assert.Equal(8, t.Bars);
        Assert.Equal(16, t.DrumSwapBeat);
        string wav = Path.Combine(_dir, "clash.wav");
        BlendRenderer.Render(plan, paths, wav, _ => { }, CancellationToken.None);
        var mix = BlendWav.Read(wav).Samples;
        var solo = SoloLevels(mix, t);
        for (int k = 24; k < 32; k++)
            Assert.True(PadDb(mix, 1500, Beat(t, k), Beat(t, k + 1)) <= solo.PadA - 40, $"A pad on beat {k}");
    }

    [Fact] // [AC-blend-drums-first-9] [EDGE-blend-drums-first-16]
    public void DrumsFirst_CancelMidTransition()
    {
        var o = new BlendOptions(Bars: 4, DrumsFirst: true);
        var tracks = new[] { PadA(), PadB() };
        var paths = tracks.Select(x => x.WriteWav(_dir)).ToList();
        var an = paths.Select((p, i) => TrackAnalyzer.Analyze(p, "c" + i, R, 124, null, o.Bars, CancellationToken.None)).ToList();
        var plan = BlendPlanner.Plan(an, o, R);
        var t = Assert.Single(plan.Transitions);
        Assert.NotNull(t.DrumSwapBeat);
        int at = (int)((t.OutStart + t.OutFrames / 4) * 100 / plan.TotalFrames) + 1;
        Assert.True(at * plan.TotalFrames / 100 < t.OutStart + t.OutFrames, "the cancel point lies inside the transition");
        using var cts = new CancellationTokenSource();
        string wav = Path.Combine(_dir, "cancel.wav");
        Assert.ThrowsAny<OperationCanceledException>(() => BlendRenderer.Render(plan, paths, wav, p => { if (p >= at) cts.Cancel(); }, cts.Token));
        File.Delete(wav);
        Assert.False(File.Exists(wav));
    }

    [Fact] // [AC-blend-drums-first-5] [EDGE-blend-drums-first-7]
    public void DrumsFirst_MixShelvesEachSide()
    {
        // 60 Hz in B's drum layer before the swap, and in A's full layer as it fades: each comes out by its own shelf.
        const int n = 4800;
        long s = 10 * n, e = 11 * n, q = 12 * n;
        // drums: the tone in the full and the drum layer; rest: in the full layer only
        float[] Layer(bool drums) { var x = new float[n * 4]; for (int f = 0; f < n; f++) for (int c = 0; c < (drums ? 2 : 1); c++) x[f * 4 + c * 2] = (float)Math.Sin(2 * Math.PI * 60 * f / R) * (c == 1 ? 1f / 256 : 1f); return x; }
        double Level(float[] a4, float[] b4, long at, bool killA, bool killB)
        {
            var sa = new LowShelf(R); var sb = new LowShelf(R);
            if (killA) sa.RampTo(BlendRenderer.KillDb, 0);
            if (killB) sb.RampTo(BlendRenderer.KillDb, 0);
            var m = BlendRenderer.MixLayeredBeat(a4, b4, at, s, e, q, sa, sb, 1f, 1f);
            return RmsDb(m.AsSpan(m.Length / 2).ToArray());
        }
        var zero = new float[n * 4];
        double bOpen = Level(zero, Layer(true), 5 * n, false, false), bShut = Level(zero, Layer(true), 5 * n, false, true);
        double aOpen = Level(Layer(false), zero, s, false, false), aShut = Level(Layer(false), zero, s, true, false);
        _out.WriteLine($"B drums 60 Hz {bOpen:0.0} -> {bShut:0.0} dB, A full 60 Hz {aOpen:0.0} -> {aShut:0.0} dB");
        Assert.True(bOpen > -20 && bShut <= bOpen - 20, "B's shelf on its drum layer");
        Assert.True(aOpen > -20 && aShut <= aOpen - 20, "A's shelf on its fading layers");
    }

    [Fact] // [AC-blend-drums-first-2] [AC-blend-drums-first-3] [EDGE-blend-drums-first-6]
    public void DrumsFirst_NoBassSwap_AKickLeavesAtTheSwap()
    {
        // The splitter leaves a kick's body in A's rest layer; without A's shelf it would play on over B's kick.
        double KickDb(float[] mix, TransitionPlan t, int k) => RmsDb(Slice(LowPass(mix, 80), Beat(t, k), Beat(t, k + 1) - Beat(t, k)));
        var opts = new BlendOptions(Bars: 4, BassSwap: false, DrumsFirst: true);

        // A kicks on every beat, B on downbeats only: A's kick leaves at the swap.
        var (pOut, mixOut, _, _) = Render(opts, new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 1000, AccentDownbeat = false },
            new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 3000 });
        var t = Assert.Single(pOut.Transitions);
        Assert.Null(t.BassSwapBeat);
        Assert.Equal(8, t.DrumSwapBeat);
        double soloA = KickDb(mixOut, t, 1);
        foreach (int k in new[] { 2, 3, 5, 6, 7 }) // not before the swap (beat 4 has B's unshelved downbeat)
        {
            double got = KickDb(mixOut, t, k) - soloA;
            _out.WriteLine($"A kick beat {k}: {got:0.0} dB");
            Assert.InRange(got, -1.5, 1.5);
        }
        foreach (int k in new[] { 9, 10, 11 })
        {
            double got = KickDb(mixOut, t, k) - soloA;
            _out.WriteLine($"A kick beat {k}: {got:0.0} dB");
            Assert.True(got <= -15, $"A's kick on beat {k}");
        }
    }

    [Fact] // [AC-blend-drums-first-5] [EDGE-blend-drums-first-6]
    public void DrumsFirst_NoBassSwap_BDrumsUnshelved()
    {
        // B kicks on every beat, A on downbeats only: with Swap basslines off B's drum layer keeps its lows.
        double LowDb(float[] mix, TransitionPlan t, int k) => RmsDb(Slice(LowPass(mix), Beat(t, k), Beat(t, k + 1) - Beat(t, k)));
        BlendTrack A() => new() { Bpm = 124, Seconds = 50, TickHz = 1000 };
        BlendTrack B() => new() { Bpm = 124, Seconds = 50, TickHz = 3000, AccentDownbeat = false };
        var (pOff, off, _, _) = Render(new BlendOptions(Bars: 4, BassSwap: false, DrumsFirst: true), A(), B());
        var (pOn, on, _, _) = Render(new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true), A(), B());
        var tOff = Assert.Single(pOff.Transitions);
        var tOn = Assert.Single(pOn.Transitions);
        foreach (int k in new[] { 3, 5, 7 })
        {
            double margin = LowDb(off, tOff, k) - LowDb(on, tOn, k);
            _out.WriteLine($"beat {k}: B lows unshelved {margin:0.0} dB above shelved");
            Assert.True(margin >= 6, $"beat {k}");
        }
    }
}
