using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

// Per-stem moves on a stems transition: Auto stays the legacy schedule, Fade and Cut replace one stem's curve.
public class BlendStemMovesTests
{
    private const long L = BlendStemWeightsTests.L;

    private static TransitionPlan Plan(int bars, int? sw, int? bs, bool uncertain = false) => BlendStemWeightsTests.Plan(bars, sw, bs, uncertain);

    // Shapes() plus glide offsets, other swap beats and a half-time B.
    internal static List<TransitionPlan> AllPlans() => PlanList().ToList();

    public static IEnumerable<object[]> Plans() => Enumerable.Range(0, AllPlans().Count).Select(i => new object[] { i });

    private static IEnumerable<TransitionPlan> PlanList()
    {
        foreach (var row in BlendStemWeightsTests.Shapes())
            yield return Plan((int)row[0]!, (int?)row[1], (int?)row[2]);
        foreach (int bars in new[] { 4, 8, 16 })
        {
            int n = bars * 4;
            var off = BlendPlanner.GlideOffsets(124, 131, n, 44100);
            yield return Plan(bars, bars * 2, bars * 2) with { BeatOutOffsets = off, OutFrames = off[n] };
        }
        yield return Plan(16, 30, 30, uncertain: true);
        yield return Plan(16, null, 24);
        yield return Plan(16, 16, 40);
        yield return Plan(8, 16, 16) with { TempoTo = Plan(8, 16, 16).TempoTo / 2, BTempoMultiplier = 2.0 };
    }

    private static void AssertBitsEqual(float x, float y, string what) =>
        Assert.True(BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(y), $"{what}: {x} vs {y}");

    private static void AssertSame(StemGains x, StemGains y, string what)
    {
        AssertBitsEqual(x.D, y.D, what + " D");
        AssertBitsEqual(x.B, y.B, what + " B");
        AssertBitsEqual(x.V, y.V, what + " V");
        AssertBitsEqual(x.O, y.O, what + " O");
    }

    [Theory] // [AC-blend-stem-moves-5] [AC-blend-auto-moves-8] [EDGE-blend-auto-moves-16] an unresolved plan
    [MemberData(nameof(Plans))]
    public void StemWeights_AutoMatchesLegacy(int p)
    {
        var t = AllPlans()[p];
        var legacy = new LegacyStemWeights(t);
        var w = new StemWeights(t);
        for (long i = 0; i <= t.OutFrames; i++)
        {
            var (la, lb) = legacy.At(i);
            var (a, b) = w.At(i);
            AssertSame(la, a, $"A at {i}");
            AssertSame(lb, b, $"B at {i}");
        }
    }

    private static readonly StemMove[] AllMoves = Enum.GetValues<StemMove>();
    private static readonly Stem[] AllStems = Enum.GetValues<Stem>();

    private static TransitionPlan WithMoves(TransitionPlan t, StemMoves m) => t with { Moves = m };

    private static (float A, float B) Pair(StemGains a, StemGains b, Stem s) => s switch
    {
        Stem.Drums => (a.D, b.D), Stem.Bass => (a.B, b.B), Stem.Vocals => (a.V, b.V), _ => (a.O, b.O),
    };

    [Fact] // [AC-blend-stem-moves-2]
    public void StemMoves_DefaultAuto_IndexerWithCustom()
    {
        var m = default(StemMoves);
        Assert.True(m.IsAuto);
        Assert.Empty(m.Custom);
        m = m.With(Stem.Vocals, StemMove.EchoAtHalf).With(Stem.Drums, StemMove.CutAtQuarter);
        Assert.False(m.IsAuto);
        Assert.Equal(StemMove.EchoAtHalf, m[Stem.Vocals]);
        Assert.Equal(StemMove.CutAtQuarter, m[Stem.Drums]);
        Assert.Equal(new[] { (Stem.Drums, StemMove.CutAtQuarter), (Stem.Vocals, StemMove.EchoAtHalf) }, m.Custom.ToArray());
        Assert.True(new Handover(null, default).IsDefault);
        Assert.False(new Handover(16, default).IsDefault);
    }

    [Fact] // [AC-blend-stem-moves-2] [EDGE-blend-stem-moves-30]
    public void PadCycle_AndPoints()
    {
        Assert.Equal(StemMove.Fade, StemMoveInfo.Next(StemMove.Auto));
        Assert.Equal(StemMove.CutAtHalf, StemMoveInfo.Next(StemMove.Fade));
        for (int p = 0; p < 5; p++)
        {
            var cut = StemMoveInfo.Make(StemMoveKind.Cut, p);
            var echo = StemMoveInfo.Make(StemMoveKind.Echo, p);
            Assert.Equal(echo, StemMoveInfo.Next(cut));
            Assert.Equal(StemMove.Auto, StemMoveInfo.Next(echo));
            Assert.Equal(StemMoveInfo.Make(StemMoveKind.Cut, 4 - p), StemMoveInfo.WithPoint(cut, 4 - p));
            Assert.Equal(StemMoveInfo.Make(StemMoveKind.Echo, 4 - p), StemMoveInfo.WithPoint(echo, 4 - p));
        }
        Assert.Equal(StemMove.Fade, StemMoveInfo.WithPoint(StemMove.Fade, 2));
        foreach (var m in AllMoves) Assert.Equal(m, StemMoveInfo.Make(StemMoveInfo.Kind(m), Math.Max(0, StemMoveInfo.Point(m))));
        Assert.Equal(-1, StemMoveInfo.Point(StemMove.Auto));
        Assert.Equal(-1, StemMoveInfo.Point(StemMove.Fade));
        Assert.Null(Pickles_Playlist_Editor.BlendStemsText.PadBrushKey(StemMoveKind.Auto));
        Assert.Equal("SystemFillColorAttentionBackgroundBrush", Pickles_Playlist_Editor.BlendStemsText.PadBrushKey(StemMoveKind.Fade));
        Assert.Equal("SystemFillColorCriticalBackgroundBrush", Pickles_Playlist_Editor.BlendStemsText.PadBrushKey(StemMoveKind.Cut));
        Assert.Equal("SystemFillColorCautionBackgroundBrush", Pickles_Playlist_Editor.BlendStemsText.PadBrushKey(StemMoveKind.Echo));
    }

    [Fact] // [AC-blend-stem-moves-3]
    public void Fade_EqualPowerAcrossTransition()
    {
        foreach (var t0 in AllPlans())
            foreach (var s in AllStems)
            {
                var t = WithMoves(t0, default(StemMoves).With(s, StemMove.Fade));
                var w = new StemWeights(t);
                for (long i = 0; i < t.OutFrames; i += 37)
                {
                    var (a, b) = w.At(i);
                    var (ga, gb) = Pair(a, b, s);
                    double x = i / (double)t.OutFrames;
                    Assert.Equal(Math.Cos(Math.PI / 2 * x), ga, 1e-5);
                    Assert.Equal(Math.Sin(Math.PI / 2 * x), gb, 1e-5);
                }
            }
    }

    [Fact] // [AC-blend-stem-moves-4] [EDGE-blend-stem-moves-5]
    public void Cut_SwapsOnBarLine()
    {
        foreach (int bars in new[] { 4, 8, 16, 32 })
            for (int p = 0; p < 5; p++)
                foreach (var kind in new[] { StemMoveKind.Cut, StemMoveKind.Echo })
                    foreach (var s in AllStems)
                    {
                        var move = StemMoveInfo.Make(kind, p);
                        var t0 = Plan(bars, bars * 2, bars * 2);
                        var t = WithMoves(t0, default(StemMoves).With(s, move));
                        int c = StemWeights.CutBeat(move, bars);
                        Assert.Equal(bars * p, c);
                        long hi = Math.Clamp(t.BeatOutOffsets[c], Math.Max(1, L / 64), t.OutFrames), lo = hi - Math.Max(1, L / 64);
                        var w = new StemWeights(t);
                        var legacy = new LegacyStemWeights(t0);
                        foreach (long i in new[] { 0, lo - 1, lo, (lo + hi) / 2, hi, hi + 1, t.OutFrames - 1 })
                        {
                            if (i < 0 || i > t.OutFrames) continue;
                            var (a, b) = w.At(i);
                            var (ga, gb) = Pair(a, b, s);
                            if (i < lo) { Assert.Equal(1f, ga); Assert.Equal(0f, gb); }
                            if (i >= hi) { Assert.Equal(0f, ga); Assert.Equal(1f, gb); }
                            var (la, lb) = legacy.At(i);
                            foreach (var o in AllStems.Where(x => x != s))
                                Assert.Equal(Pair(la, lb, o), Pair(a, b, o));
                        }
                    }
    }

    [Fact] // [AC-blend-stem-moves-5] [EDGE-blend-stem-moves-9]
    public void OtherStems_KeepLegacyCurves()
    {
        foreach (var t0 in AllPlans())
        {
            var legacy = new LegacyStemWeights(t0);
            foreach (var s in AllStems)
                foreach (var m in AllMoves.Where(x => x != StemMove.Auto))
                {
                    var w = new StemWeights(WithMoves(t0, default(StemMoves).With(s, m)));
                    for (long i = 0; i <= t0.OutFrames; i += 97)
                    {
                        var (la, lb) = legacy.At(i);
                        var (a, b) = w.At(i);
                        foreach (var o in AllStems.Where(x => x != s))
                        {
                            var (x1, y1) = Pair(la, lb, o);
                            var (x2, y2) = Pair(a, b, o);
                            AssertBitsEqual(x1, x2, $"{s}={m} {o} A at {i}");
                            AssertBitsEqual(y1, y2, $"{s}={m} {o} B at {i}");
                        }
                    }
                }
        }
        // an explicit bass cut swaps even with Swap basslines off
        var nb = WithMoves(Plan(16, null, null), default(StemMoves).With(Stem.Bass, StemMove.CutAtHalf));
        var (a0, b0) = new StemWeights(nb).At(31 * L);
        var (a1, b1) = new StemWeights(nb).At(33 * L);
        Assert.Equal(1f, a0.B); Assert.Equal(0f, b0.B); Assert.Equal(0f, a1.B); Assert.Equal(1f, b1.B);
    }

    [Fact] // [AC-blend-stem-moves-11]
    public void EchoTail_Shape()
    {
        Assert.Equal(1, StemEcho.DelayBeats);
        Assert.Equal(4, StemEcho.Repeats);
        Assert.Equal(0.6f, StemEcho.Wet);
        Assert.Equal(0.5f, StemEcho.Feedback);
        const int d = 640, r = d / 64;
        var send = new float[d * 2];
        for (int f = 0; f < d; f++) { send[f * 2] = (float)Math.Sin(f * 0.1); send[f * 2 + 1] = 0.5f; }
        var spans = new (long, int)[] { (0, d), (d, d), (2 * d, d), (3 * d, d) };
        var tail = StemEcho.Tail(send, spans);
        Assert.Equal(4 * d * 2, tail.Length);
        for (int k = 0; k < 4; k++)
        {
            double g = 0.6 * Math.Pow(0.5, k);
            for (int f = r; f < d - r; f++) Assert.Equal(send[f * 2] * g, tail[(k * d + f) * 2], 1e-6);
            Assert.Equal(0f, tail[(k * d) * 2 + 1]);                                // fade-in starts at 0
            Assert.Equal(0.5 * g * Math.Sin(Math.PI / 2 * 4 / r), tail[(k * d + 4) * 2 + 1], 1e-6);
            Assert.Equal(0.0, tail[(k * d + d - 1) * 2 + 1], 1e-6);                 // fade-out ends at 0
        }
        Assert.All(StemEcho.Tail(new float[d * 2], spans), v => Assert.Equal(0f, v));
        // a shorter span cuts the repeat, a longer one leaves silence after it
        var odd = StemEcho.Tail(send, new (long, int)[] { (0, d / 2), (d / 2, d + 100) });
        Assert.Equal((d / 2 + d + 100) * 2, odd.Length);
        Assert.Equal(0.0, odd[(d / 2 - 1) * 2 + 1], 1e-6);
        Assert.All(odd.Skip((d / 2 + d) * 2), v => Assert.Equal(0f, v));
        int rShort = d / 2 / 64;                                                 // a short span ramps over its own 1/64
        Assert.Equal(0.5 * 0.6 * Math.Sin(Math.PI / 2 * 2 / rShort), odd[2 * 2 + 1], 1e-6);
        Assert.Equal(0.5 * 0.6, odd[rShort * 2 + 1], 1e-6);
    }

    [Fact] // [AC-blend-stem-moves-11]
    public void Echo_GainsEqualCut_ListsEchoes()
    {
        foreach (var t0 in AllPlans())
            for (int p = 0; p < 5; p++)
                foreach (var s in AllStems)
                {
                    var cut = new StemWeights(WithMoves(t0, default(StemMoves).With(s, StemMoveInfo.Make(StemMoveKind.Cut, p))));
                    var echo = new StemWeights(WithMoves(t0, default(StemMoves).With(s, StemMoveInfo.Make(StemMoveKind.Echo, p))));
                    Assert.Empty(cut.Echoes);
                    Assert.Equal(new[] { (s, StemWeights.CutBeat(StemMoveInfo.Make(StemMoveKind.Echo, p), t0.Bars)) }, echo.Echoes.ToArray());
                    for (long i = 0; i <= t0.OutFrames; i += 211) Assert.Equal(cut.At(i), echo.At(i));
                }
    }

    [Fact] // [AC-blend-stem-moves-11] [EDGE-blend-stem-moves-14]
    public void EchoSpans_OnGrid()
    {
        var off = BlendPlanner.GlideOffsets(124, 131, 16, 44100); // a tempo glide: beats change length
        long Len(int k) => off[k + 1] - off[k];
        Assert.Equal(new (long, int)[] { (0, (int)Len(8)), (off[9] - off[8], (int)Len(9)), (off[10] - off[8], (int)Len(10)), (off[11] - off[8], (int)Len(11)) },
            StemEcho.RepeatSpans(off, 8, 999).ToArray());
        Assert.Equal(new (long, int)[] { (0, (int)Len(14)), (off[15] - off[14], (int)Len(15)), (off[16] - off[14], 777), (off[16] - off[14] + 777, 777) },
            StemEcho.RepeatSpans(off, 14, 777).ToArray());
        Assert.Equal(new (long, int)[] { (0, 500), (500, 500), (1000, 500), (1500, 500) }, StemEcho.RepeatSpans(off, 16, 500).ToArray());
    }

    [Fact] // [EDGE-blend-stem-moves-6]
    public void CutEcho_StartAndEnd_RampInside_EdgesHold()
    {
        foreach (var t0 in AllPlans())
            foreach (var s in AllStems)
                foreach (var m in AllMoves)
                {
                    var w = new StemWeights(WithMoves(t0, default(StemMoves).With(s, m)));
                    var (a0, b0) = w.At(0);
                    Assert.Equal(new StemGains(1, 1, 1, 1), a0);
                    Assert.Equal(new StemGains(0, 0, 0, 0), b0);
                    var (a1, b1) = w.At(t0.OutFrames);
                    Assert.Equal(new StemGains(0, 0, 0, 0), a1);
                    Assert.Equal(new StemGains(1, 1, 1, 1), b1);
                }
    }

    [Fact] // [EDGE-blend-stem-moves-7]
    public void SameMoveOnAllStems_Uniform_NoRegions()
    {
        foreach (var t0 in AllPlans())
            foreach (var m in new[] { StemMove.Fade, StemMove.CutAtHalf, StemMove.CutAtStart })
            {
                var t = WithMoves(t0, new StemMoves(m, m, m, m));
                var w = new StemWeights(t);
                for (long i = 0; i <= t.OutFrames; i += 13)
                {
                    var (a, b) = w.At(i);
                    Assert.True(a.Uniform && b.Uniform, $"{m} at {i}");
                }
                var (af, at, bf, bt) = StemRegions.For(t, 44100, w);
                Assert.Equal(af, at);
                Assert.Equal(bf, bt);
            }
    }

    [Fact] // [EDGE-blend-stem-moves-8]
    public void VocalsFade_Overlaps_AutoVocalsNever()
    {
        var t = WithMoves(Plan(16, 32, 32), default(StemMoves).With(Stem.Vocals, StemMove.Fade));
        var (a, b) = new StemWeights(t).At(t.OutFrames / 2);
        Assert.True(a.V > 0 && b.V > 0);
        foreach (var t0 in AllPlans())
        {
            var w = new StemWeights(WithMoves(t0, default(StemMoves).With(Stem.Drums, StemMove.CutAtQuarter)));
            for (long i = 0; i < t0.OutFrames; i += 7)
            {
                var (x, y) = w.At(i);
                Assert.True(x.V == 0 || y.V == 0, $"both vocals at {i}");
            }
        }
    }

    [Fact] // [EDGE-blend-stem-moves-14]
    public void Cut_OnOutputGrid_WithTempoMultiplier()
    {
        var one = Plan(4, null, null);
        var two = one with { TempoTo = one.TempoTo / 2, BTempoMultiplier = 2.0 };
        foreach (var m in new[] { StemMove.CutAtHalf, StemMove.EchoAtHalf })
        {
            var w1 = new StemWeights(WithMoves(one, default(StemMoves).With(Stem.Drums, m)));
            var w2 = new StemWeights(WithMoves(two, default(StemMoves).With(Stem.Drums, m)));
            for (long i = 0; i <= one.OutFrames; i += 5) Assert.Equal(w1.At(i), w2.At(i));
            Assert.Equal(0f, w2.At(two.BeatOutOffsets[8]).A.D);
            Assert.Equal(1f, w2.At(two.BeatOutOffsets[8] - L / 64 - 1).A.D);
        }
    }

    [Fact] // [EDGE-blend-stem-moves-15]
    public void CutBeat_RoundsToBarLine()
    {
        Assert.Equal(8, StemWeights.CutBeat(StemMove.CutAtQuarter, 6));     // 1.5 rounds away from zero
        Assert.Equal(12, StemWeights.CutBeat(StemMove.CutAtHalf, 6));
        Assert.Equal(20, StemWeights.CutBeat(StemMove.EchoAtThreeQuarters, 6)); // 4.5 → 5
        Assert.Equal(24, StemWeights.CutBeat(StemMove.CutAtEnd, 6));
        Assert.Equal(4, StemWeights.CutBeat(StemMove.CutAtQuarter, 2));
        Assert.Equal(-1, StemWeights.CutBeat(StemMove.Auto, 16));
        Assert.Equal(-1, StemWeights.CutBeat(StemMove.Fade, 16));
        foreach (int bars in new[] { 2, 4, 6, 8, 16, 32, 64 })
            foreach (var m in AllMoves.Where(x => StemMoveInfo.Point(x) >= 0))
            {
                int c = StemWeights.CutBeat(m, bars);
                Assert.Equal(0, c % 4);
                Assert.InRange(c, 0, bars * 4);
            }
    }

    [Fact] // [EDGE-blend-stem-moves-16]
    public void Moves_PowerAndJumpBounded()
    {
        foreach (var t0 in AllPlans().Take(16))
            foreach (var s in AllStems)
                foreach (var m in AllMoves)
                {
                    var t = WithMoves(t0, default(StemMoves).With(s, m));
                    var w = new StemWeights(t);
                    long r = Math.Max(1, t.BeatOutOffsets.Zip(t.BeatOutOffsets.Skip(1), (x, y) => y - x).Min() / StemWeights.CutRampDivisor);
                    double step = Math.PI / 2 / r + 1e-4;
                    var prev = w.At(0);
                    for (long i = 1; i <= t.OutFrames; i++)
                    {
                        var cur = w.At(i);
                        var (a, b) = Pair(cur.A, cur.B, s);
                        Assert.InRange(a * (double)a + b * (double)b, 0, 2.0 + 1e-6);
                        var (pa, pb) = Pair(prev.A, prev.B, s);
                        Assert.True(Math.Abs(a - pa) <= step && Math.Abs(b - pb) <= step, $"{s}={m} jump at {i}");
                        prev = cur;
                    }
                }
    }

    [Fact] // [EDGE-blend-stem-moves-20] [EDGE-blend-stem-moves-23]
    public void Regions_CoverEchoSend()
    {
        const int rate = 44100;
        long pad = (long)Math.Ceiling((TempoStretcher.PrerollSec + BlendRenderer.SpliceSearchSec + StemRegions.PadSec) * rate);
        var t0 = Plan(16, 32, 32);
        double beatA = 60.0 / t0.TempoFrom * rate;
        var start = WithMoves(t0, default(StemMoves).With(Stem.Vocals, StemMove.EchoAtStart));
        var (af, _, _, _) = StemRegions.For(start, rate, new StemWeights(start));
        Assert.True(af <= t0.ASrcStart - (long)beatA - pad + 1, $"{af}");
        var all = WithMoves(t0, new StemMoves(StemMove.EchoAtHalf, StemMove.EchoAtHalf, StemMove.EchoAtHalf, StemMove.EchoAtHalf));
        var (f2, t2, _, _) = StemRegions.For(all, rate, new StemWeights(all));
        Assert.True(f2 <= t0.ASrcStart + 31 * beatA - pad + 1 && t2 >= t0.ASrcStart + 32 * beatA + pad - 1, $"{f2}..{t2}");
    }

    [Fact] // [EDGE-blend-stem-moves-23]
    public void EchoSends_SumToFull()
    {
        var buf = new float[8 * 3];
        var rnd = new Random(3);
        for (int i = 0; i < buf.Length; i++) buf[i] = (float)(rnd.NextDouble() - 0.5);
        for (int f = 0; f < 3; f++)
        {
            Span<float> sum = stackalloc float[2];
            Span<float> lr = stackalloc float[2];
            foreach (var s in AllStems) { StemEcho.Send(buf, f, s, 0.7f, lr); sum[0] += lr[0]; sum[1] += lr[1]; }
            Assert.Equal(0.7 * buf[f * 8], sum[0], 1e-4);
            Assert.Equal(0.7 * buf[f * 8 + 1], sum[1], 1e-4);
        }
    }

    [Fact] // [AC-blend-stem-moves-13]
    public void BarNumbers()
    {
        Assert.Equal(8, Pickles_Playlist_Editor.BlendStemsText.BarNumber(StemMove.CutAtQuarter, 32));
        Assert.Equal(16, Pickles_Playlist_Editor.BlendStemsText.BarNumber(StemMove.EchoAtHalf, 32));
        Assert.Equal(24, Pickles_Playlist_Editor.BlendStemsText.BarNumber(StemMove.CutAtThreeQuarters, 32));
        Assert.Equal(0, Pickles_Playlist_Editor.BlendStemsText.BarNumber(StemMove.CutAtStart, 32));
        Assert.Equal(32, Pickles_Playlist_Editor.BlendStemsText.BarNumber(StemMove.EchoAtEnd, 32));
        Assert.Equal(new[] { 0, 8, 16, 24, 32 }, Pickles_Playlist_Editor.BlendStemsText.StripBars(32));
        Assert.Equal(new[] { 0, 16, 32, 48, 64 }, Pickles_Playlist_Editor.BlendStemsText.StripBars(64));
        Assert.Equal(new[] { 0, 2, 4, 6, 8 }, Pickles_Playlist_Editor.BlendStemsText.StripBars(8));
        foreach (var m in new[] { StemMove.CutAtQuarter, StemMove.CutAtHalf, StemMove.CutAtThreeQuarters })
            Assert.Equal("BlendMove_CutAtBar", Pickles_Playlist_Editor.BlendStemsText.MoveKey(m));
        foreach (var m in new[] { StemMove.EchoAtQuarter, StemMove.EchoAtHalf, StemMove.EchoAtThreeQuarters })
            Assert.Equal("BlendMove_EchoAtBar", Pickles_Playlist_Editor.BlendStemsText.MoveKey(m));
        Assert.Equal("BlendMove_CutAtStart", Pickles_Playlist_Editor.BlendStemsText.MoveKey(StemMove.CutAtStart));
        Assert.Equal("BlendMove_EchoAtEnd", Pickles_Playlist_Editor.BlendStemsText.MoveKey(StemMove.EchoAtEnd));
        Assert.Equal("BlendMove_Fade", Pickles_Playlist_Editor.BlendStemsText.MoveKey(StemMove.Fade));
    }
}
