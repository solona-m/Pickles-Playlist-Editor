using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

public class BlendStemWeightsTests
{
    internal const long L = 1000; // frames per beat in the synthetic plans

    internal static TransitionPlan Plan(int bars, int? drumSwap, int? bassSwap, bool uncertain = false, long beat = L, int rate = 44100)
    {
        int n = bars * 4;
        var off = Enumerable.Range(0, n + 1).Select(k => k * beat).ToList();
        double bpm = 60.0 * rate / beat;
        return new TransitionPlan(0, 1, TransitionMode.BeatMatched, TransitionReason.Matched, bars, uncertain,
            100_000, n * beat, 200_000, 200_000 + n * beat, 50_000, 50_000 + n * beat, bpm, bpm, 1.0, off, bassSwap, drumSwap);
    }

    public static IEnumerable<object?[]> Shapes()
    {
        foreach (int bars in new[] { 4, 8, 16, 32 })
            foreach (bool df in new[] { true, false })
                foreach (bool bs in new[] { true, false })
                    yield return new object?[] { bars, df ? bars * 2 : null, bs ? (df ? bars * 2 : bars * 2) : null };
    }

    [Theory] // [AC-blend-ai-stems-7] [EDGE-blend-ai-stems-30] [EDGE-blend-ai-stems-39]
    [MemberData(nameof(Shapes))]
    public void Vocals_NeverOverlap_AllShapes(int bars, int? sw, int? bs)
    {
        var t = Plan(bars, sw, bs);
        var w = new StemWeights(t);
        long q = t.BeatOutOffsets[bars * 3];
        for (long i = 0; i < t.OutFrames; i++)
        {
            var (a, b) = w.At(i);
            Assert.True(a.V == 0 || b.V == 0, $"both vocals at {i}: {a.V} {b.V}");
            if (i < q) Assert.Equal(0f, b.V); // B's vocals wait for 3/4, by design
        }
    }

    [Theory] // [AC-blend-ai-stems-8]
    [MemberData(nameof(Shapes))]
    public void Edges_FullOnBothSides(int bars, int? sw, int? bs)
    {
        var t = Plan(bars, sw, bs);
        var w = new StemWeights(t);
        var (a0, b0) = w.At(0);
        Assert.Equal(new StemGains(1, 1, 1, 1), a0);
        Assert.Equal(new StemGains(0, 0, 0, 0), b0);
        var (a1, b1) = w.At(t.OutFrames);
        Assert.Equal(new StemGains(0, 0, 0, 0), a1);
        Assert.Equal(new StemGains(1, 1, 1, 1), b1);
        // Continuous: no gain jumps more than a quarter-sine step over the shortest ramp (one beat).
        var prev = w.At(0);
        double step = Math.PI / 2 / L + 1e-4;
        for (long i = 1; i <= t.OutFrames; i++)
        {
            var cur = w.At(i);
            foreach (var (x, y) in new[] { (prev.A.D, cur.A.D), (prev.A.B, cur.A.B), (prev.A.V, cur.A.V), (prev.A.O, cur.A.O),
                         (prev.B.D, cur.B.D), (prev.B.B, cur.B.B), (prev.B.V, cur.B.V), (prev.B.O, cur.B.O) })
                Assert.True(Math.Abs(x - y) <= step, $"jump at {i}");
            prev = cur;
        }
    }

    [Fact] // [EDGE-blend-ai-stems-28]
    public void DrumsFirstOff_ClassicShapeWithGates()
    {
        var t = Plan(16, null, 32);
        var w = new StemWeights(t);
        long b0 = 32 * L, b1 = 33 * L;
        for (long i = 0; i < t.OutFrames; i += 37)
        {
            var (a, b) = w.At(i);
            double x = i / (double)t.OutFrames;
            Assert.Equal(Math.Cos(Math.PI / 2 * x), a.O, 1e-5);
            Assert.Equal(Math.Sin(Math.PI / 2 * x), b.O, 1e-5);
            Assert.Equal(a.O, a.D);
            Assert.Equal(b.O, b.D);
            if (i < b0) { Assert.Equal(a.O, a.B); Assert.Equal(0f, b.B); }
            if (i >= b1) { Assert.Equal(0f, a.B); Assert.Equal(b.O, b.B); }
            if (i < 28 * L) Assert.Equal(a.O, a.V);  // A's vocals leave over the 4 beats before the bass swap
            if (i >= b0) Assert.Equal(0f, a.V);
            if (i >= 52 * L) Assert.Equal(b.O, b.V);
        }
    }

    [Fact] // [EDGE-blend-ai-stems-29]
    public void NoBassSwap_BassFollowsOther()
    {
        foreach (int? sw in new int?[] { 32, null })
        {
            var w = new StemWeights(Plan(16, sw, null));
            for (long i = 0; i <= 64 * L; i += 13)
            {
                var (a, b) = w.At(i);
                Assert.Equal(a.O, a.B);
                Assert.Equal(b.O, b.B);
            }
        }
    }

    [Fact] // [AC-blend-ai-stems-5]
    public void DrumsFirst_Shape()
    {
        var w = new StemWeights(Plan(16, 32, null));
        for (long i = 0; i < 32 * L; i += 11)
        {
            var (a, b) = w.At(i);
            Assert.Equal(new StemGains(1, 1, a.V, 1), a with { V = a.V });
            Assert.Equal(0f, b.O);
            Assert.Equal(0f, b.B);
            Assert.Equal(Math.Sin(Math.PI / 2 * i / (32 * L)), b.D, 1e-5);
        }
        for (long i = 33 * L; i <= 64 * L; i += 11)
        {
            var (a, b) = w.At(i);
            Assert.Equal(0f, a.D);       // A's drums are gone after the swap beat
            Assert.Equal(1f, b.O);
            Assert.Equal(1f, b.D);
            if (i >= 48 * L) Assert.Equal(0f, a.O);
        }
    }

    [Fact] // [EDGE-blend-ai-stems-35]
    public void PerStemPower_Bounded()
    {
        foreach (var row in Shapes())
        {
            var w = new StemWeights(Plan((int)row[0]!, (int?)row[1], (int?)row[2]));
            for (long i = 0; i <= (int)row[0]! * 4 * L; i += 7)
            {
                var (a, b) = w.At(i);
                foreach (var (x, y) in new[] { (a.D, b.D), (a.B, b.B), (a.V, b.V), (a.O, b.O) })
                    Assert.InRange(x * (double)x + y * (double)y, 0, 2.0 + 1e-6); // ≤ +3 dB for uncorrelated songs
            }
        }
    }

    [Fact] // [EDGE-blend-ai-stems-52]
    public void SwapBeatsFromPlan_BarPhaseUncertain()
    {
        // The schedule reads the plan's swap beats as they are, even off a bar line; vocals still never overlap.
        var t = Plan(16, 30, 30, uncertain: true);
        var w = new StemWeights(t);
        Assert.Equal(1f, w.At(30 * L - 1).A.D);
        Assert.Equal(0f, w.At(31 * L).A.D);
        Assert.Equal(0f, w.At(30 * L).A.V);
        Assert.Equal(1f, w.At(26 * L - 1).A.V);
        for (long i = 0; i < t.OutFrames; i++) { var (a, b) = w.At(i); Assert.True(a.V == 0 || b.V == 0); }
    }
}

public class BlendStemRegionsTests
{
    [Fact] // [EDGE-blend-ai-stems-37]
    public void SpansCoverWeightedReads_AndOnlyThose()
    {
        const int rate = 44100;
        long beat = (long)Math.Round(60.0 / 128 * rate);
        foreach (var (sw, bs) in new (int?, int?)[] { (32, null), (32, 32), (null, 32), (null, null) })
        {
            var t = BlendStemWeightsTests.Plan(16, sw, bs, beat: beat, rate: rate);
            var w = new StemWeights(t);
            var (af, at, bf, bt) = StemRegions.For(t, rate, w);
            long pad = (long)Math.Ceiling((TempoStretcher.PrerollSec + BlendRenderer.SpliceSearchSec + StemRegions.PadSec) * rate);
            long firstA = -1, lastA = -1, firstB = -1, lastB = -1;
            for (long i = 0; i < t.OutFrames; i++)
            {
                var (a, b) = w.At(i);
                if (!a.Uniform) { if (firstA < 0) firstA = i; lastA = i; }
                if (!b.Uniform) { if (firstB < 0) firstB = i; lastB = i; }
            }
            // Every partially weighted output frame maps (1:1 here) into the span with the pad to spare; the span reaches no further than a step past it.
            Assert.InRange(t.ASrcStart + firstA - pad, af - 1, af + 2 * 16 + 1);
            Assert.InRange(t.ASrcStart + lastA + pad, at - 2 * 16 - 1, at + 1);
            Assert.InRange(t.BSrcStart + firstB - pad, bf - 1, bf + 2 * 16 + 1);
            Assert.InRange(t.BSrcStart + lastB + pad, bt - 2 * 16 - 1, bt + 1);
        }

        var df = BlendStemWeightsTests.Plan(16, 32, null, beat: beat, rate: rate);
        var r = StemRegions.For(df, rate, new StemWeights(df));
        using var sep = new HtDemucsSeparator(new NoCore());
        int segs = sep.Segments(r.ATo - r.AFrom, rate) + sep.Segments(r.BTo - r.BFrom, rate);
        Assert.True(segs <= 9, "segments " + segs);
    }

    [Fact] // [EDGE-blend-ai-stems-24]
    public void SpanFollowsBeatGrid_WhenTempoDiffers()
    {
        const int rate = 44100;
        var t = BlendStemWeightsTests.Plan(8, 16, null) with { TempoTo = 60.0 * rate / 2000 }; // B's source beat is twice the output beat
        var (_, _, bf, bt) = StemRegions.For(t, rate, new StemWeights(t));
        long pad = (long)Math.Ceiling((TempoStretcher.PrerollSec + BlendRenderer.SpliceSearchSec + StemRegions.PadSec) * rate);
        Assert.InRange(bt - pad - t.BSrcStart, 2000 * 28 - 64, 2000 * 28 + 64); // B is uniform from 3/4 + 4 beats (beat 28)
        Assert.True(bf <= t.BSrcStart - pad);
    }

    private sealed class NoCore : IHtDemucsCore
    {
        public (float[] Time, float[] Spec) Run(float[] mix, float[] spec, CancellationToken ct) => throw new NotSupportedException();
    }
}

public sealed class BlendStemSourceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "stemsrc-" + Guid.NewGuid().ToString("N"));

    public BlendStemSourceTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact] // [EDGE-blend-ai-stems-27]
    public void OutsideSpan_ZeroStems_FullPassthrough()
    {
        var track = new BlendTrack { Seconds = 6 };
        string wav = track.WriteWav(_dir);
        string stems = Path.Combine(_dir, "s.f32");
        long from = 44100, to = 2 * 44100;
        using (var w = new StemFile.Writer(stems))
            for (long f = from; f < to; f++) w.Write(new float[] { 1, 2, 3, 4, 5, 6 });
        using var a = AudioSource.Open(wav, 44100);
        using var b = AudioSource.Open(wav, 44100);
        using var src = new StemSource(a, stems, from);
        Assert.Equal(8, src.Channels);
        var buf = new float[3 * 44100 * 8];
        src.ReadAt(0, buf);
        var raw = new float[3 * 44100 * 2];
        b.ReadAt(0, raw);
        for (int i = 0; i < 3 * 44100; i++)
        {
            Assert.Equal(raw[i * 2], buf[i * 8]);
            Assert.Equal(raw[i * 2 + 1], buf[i * 8 + 1]);
            bool inside = i >= from && i < to;
            for (int c = 0; c < 6; c++) Assert.Equal(inside ? (c + 1) * PercussiveSource.PScale : 0f, buf[i * 8 + 2 + c]);
        }
        using var none = new StemSource(b, null, 0);
        none.ReadAt(44100, buf);
        Assert.All(Enumerable.Range(0, 1000), i => Assert.Equal(0f, buf[i * 8 + 5]));
    }
}
