using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

// Auto's DJ rules: the pure pick, its inputs, and how a picked plan renders.
public class BlendAutoMovesTests
{
    private static readonly KeyRelation[] Keys = Enum.GetValues<KeyRelation>();
    private static readonly bool[] Bools = { false, true };

    internal static IEnumerable<AutoContext> AllContexts()
    {
        foreach (var k in Keys)
            foreach (bool wide in Bools)
                foreach (bool df in Bools)
                    foreach (bool bs in Bools)
                        foreach (int f in new[] { 0, 1 })
                            yield return new AutoContext(k, wide, df, bs, f);
    }

    public static IEnumerable<object[]> Contexts() => AllContexts().Select(c => new object[] { (int)c.Key, c.WideTempo, c.DrumsFirst, c.BassSwap, c.Flavour });

    // The rule table, written out: (key, wide, flavour) → vocals, melody.
    private static readonly Dictionary<(KeyRelation, bool, int), (StemMove Vocals, StemMove Other)> Top = new()
    {
        [(KeyRelation.Clash, false, 0)] = (StemMove.CutAtHalf, StemMove.CutAtHalf),
        [(KeyRelation.Clash, false, 1)] = (StemMove.CutAtHalf, StemMove.CutAtHalf),
        [(KeyRelation.Clash, true, 0)] = (StemMove.CutAtHalf, StemMove.CutAtHalf),
        [(KeyRelation.Clash, true, 1)] = (StemMove.CutAtHalf, StemMove.CutAtHalf),
        [(KeyRelation.Compatible, true, 0)] = (StemMove.EchoAtHalf, StemMove.EchoAtHalf),
        [(KeyRelation.Compatible, true, 1)] = (StemMove.EchoAtHalf, StemMove.EchoAtHalf),
        [(KeyRelation.Compatible, false, 0)] = (StemMove.CutAtHalf, StemMove.Fade),
        [(KeyRelation.Compatible, false, 1)] = (StemMove.EchoAtThreeQuarters, StemMove.CutAtThreeQuarters),
        [(KeyRelation.Unknown, true, 0)] = (StemMove.EchoAtHalf, StemMove.EchoAtHalf),
        [(KeyRelation.Unknown, true, 1)] = (StemMove.EchoAtHalf, StemMove.EchoAtHalf),
        [(KeyRelation.Unknown, false, 0)] = (StemMove.CutAtHalf, StemMove.Fade),
        [(KeyRelation.Unknown, false, 1)] = (StemMove.EchoAtThreeQuarters, StemMove.CutAtThreeQuarters),
    };

    [Theory] // [AC-blend-auto-moves-2] [AC-blend-auto-moves-3] [AC-blend-auto-moves-4] [AC-blend-auto-moves-5] [EDGE-blend-auto-moves-20] [EDGE-blend-auto-moves-21]
    [MemberData(nameof(Contexts))]
    public void Pick_RuleTable(int keyIndex, bool wide, bool drumsFirst, bool bassSwap, int flavour)
    {
        var key = (KeyRelation)keyIndex;
        var m = StemAuto.Pick(new AutoContext(key, wide, drumsFirst, bassSwap, flavour));
        Assert.Equal(drumsFirst ? StemMove.CutAtQuarter : StemMove.Fade, m.Drums);
        Assert.Equal(bassSwap ? StemMove.CutAtHalf : StemMove.Fade, m.Bass);
        var (v, o) = Top[(key, wide, flavour)];
        Assert.Equal(v, m.Vocals);
        Assert.Equal(o, m.Other);
    }

    [Fact] // [EDGE-blend-auto-moves-20] [EDGE-blend-auto-moves-21]
    public void Pick_NamedRows()
    {
        // Drums first on, Swap basslines off: B's bass fades in from bar 0, its drums take over at ¼
        var a = StemAuto.Pick(new AutoContext(KeyRelation.Compatible, false, true, false, 0));
        Assert.Equal((StemMove.CutAtQuarter, StemMove.Fade), (a.Drums, a.Bass));
        // a clash with Swap basslines off keeps the bass overlap; vocals and melody still cut at ½
        var b = StemAuto.Pick(new AutoContext(KeyRelation.Clash, false, false, false, 1));
        Assert.Equal(new StemMoves(StemMove.Fade, StemMove.Fade, StemMove.CutAtHalf, StemMove.CutAtHalf), b);
    }

    [Fact] // [AC-blend-auto-moves-4] [AC-blend-auto-moves-5]
    public void Pick_Invariants()
    {
        foreach (var c in AllContexts())
        {
            var m = StemAuto.Pick(c);
            foreach (var s in Enum.GetValues<Stem>())
            {
                var kind = StemMoveInfo.Kind(m[s]);
                Assert.NotEqual(StemMoveKind.Auto, kind);
                if (kind is StemMoveKind.Cut or StemMoveKind.Echo) Assert.Contains(StemMoveInfo.Point(m[s]), new[] { 1, 2, 3 });
                if (kind == StemMoveKind.Echo)
                {
                    Assert.NotEqual(KeyRelation.Clash, c.Key);
                    Assert.True(s == Stem.Vocals && (c.WideTempo || c.Flavour == 1) || s == Stem.Other && c.WideTempo, $"{s} echoes in {c}");
                }
            }
            Assert.NotEqual(StemMove.Fade, m.Vocals);
            Assert.Contains(StemMoveInfo.Kind(m.Drums), new[] { StemMoveKind.Fade, StemMoveKind.Cut });
            Assert.Contains(StemMoveInfo.Kind(m.Bass), new[] { StemMoveKind.Fade, StemMoveKind.Cut });
        }
    }

    private static readonly (string, string)[] Samples =
        "abcdefghi".Zip("bcdefghi", (x, y) => ($@"Music\{x}.scd", $@"Music\{y}.scd")).ToArray();

    [Fact] // [AC-blend-auto-moves-6] [EDGE-blend-auto-moves-17]
    public void Flavour_StableAndVaried()
    {
        Assert.Equal(0x811C9DC5u, StemAuto.Fnv1a(""));
        Assert.Equal(0xE40C292Cu, StemAuto.Fnv1a("a"));
        Assert.Equal(0xBF9CF968u, StemAuto.Fnv1a("foobar"));
        Assert.Equal(new[] { 0, 0, 1, 0, 0, 1, 0, 0 }, Samples.Select(StemAuto.Flavour).ToArray());
        Assert.Equal(StemAuto.Flavour((@"Music\a.scd", @"Music\b.scd")), StemAuto.Flavour(("MUSIC/A.SCD", @"music\b.scd")));
        Assert.Equal(StemAuto.Flavour((@"Music\c.scd", @"Music\d.scd")), StemAuto.Flavour(("music/C.scd", "MUSIC/d.SCD")));
        Assert.DoesNotContain("GetHashCode", File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "StemAuto.cs")));
    }

    [Fact] // [AC-blend-auto-moves-6]
    public void SameStats_DifferentPairs_CanDiffer()
    {
        BlendSource S(string rel) => new(rel, "pl", rel);
        var o = new BlendOptions(DrumsFirst: true);
        var ab = StemAuto.Pick(StemAuto.For(S(@"Music\a.scd"), S(@"Music\b.scd"), (124, "8A"), (124, "8A"), o));
        var cd = StemAuto.Pick(StemAuto.For(S(@"Music\c.scd"), S(@"Music\d.scd"), (124, "8A"), (124, "8A"), o));
        Assert.Equal((StemMove.CutAtHalf, StemMove.Fade), (ab.Vocals, ab.Other));
        Assert.Equal((StemMove.EchoAtThreeQuarters, StemMove.CutAtThreeQuarters), (cd.Vocals, cd.Other));
        Assert.Equal((ab.Drums, ab.Bass), (cd.Drums, cd.Bass));
    }

    [Fact] // [EDGE-blend-auto-moves-1] [EDGE-blend-auto-moves-5]
    public void Keys_MatchPlannerClashRule()
    {
        foreach (var a in Camelot.AllCodes)
            foreach (var b in Camelot.AllCodes)
                Assert.Equal(!Camelot.Compatible(a).Contains(b), StemAuto.Keys(a, b) == KeyRelation.Clash);
        Assert.Equal(KeyRelation.Unknown, StemAuto.Keys(null, "8A"));
        Assert.Equal(KeyRelation.Unknown, StemAuto.Keys("8A", null));
        foreach (var c in AllContexts().Where(c => c.Key == KeyRelation.Unknown))
            Assert.Equal(StemAuto.Pick(c with { Key = KeyRelation.Compatible }), StemAuto.Pick(c));
        var both = StemAuto.Pick(new AutoContext(KeyRelation.Clash, true, true, true, 1));
        Assert.Equal((StemMove.CutAtHalf, StemMove.CutAtHalf), (both.Vocals, both.Other));
        Assert.DoesNotContain(Enum.GetValues<Stem>(), s => StemMoveInfo.Kind(both[s]) == StemMoveKind.Echo);
    }

    [Fact] // [EDGE-blend-auto-moves-2] [EDGE-blend-auto-moves-3] [EDGE-blend-auto-moves-4]
    public void Wide_FoldedRatioBoundary()
    {
        foreach (var (x, y) in new (int?, int?)[] { (124, 124), (125, 135), (128, 138), (70, 140), (null, 128), (0, 128), (128, null) })
            Assert.False(StemAuto.Wide(x, y), $"{x} vs {y}");
        foreach (var (x, y) in new (int?, int?)[] { (128, 140), (124, 135) })
            Assert.True(StemAuto.Wide(x, y), $"{x} vs {y}");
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

    private static List<StemMoves> DistinctPicks() => AllContexts().Select(StemAuto.Pick).Distinct().ToList();

    [Fact] // [AC-blend-auto-moves-7] [AC-blend-auto-moves-8] [EDGE-blend-auto-moves-13]
    public void Rendered_ResolvesOnlyAutoStems()
    {
        var partials = new[]
        {
            default(StemMoves),
            default(StemMoves).With(Stem.Drums, StemMove.EchoAtEnd),
            default(StemMoves).With(Stem.Vocals, StemMove.Fade).With(Stem.Bass, StemMove.CutAtStart),
        };
        var allExplicit = new StemMoves(StemMove.Fade, StemMove.CutAtQuarter, StemMove.EchoAtHalf, StemMove.CutAtEnd);
        var q = new StemMoves(StemMove.CutAtQuarter, StemMove.CutAtHalf, StemMove.EchoAtThreeQuarters, StemMove.Fade);
        Assert.Equal(q, default(StemMoves).Resolve(q));
        Assert.Equal(allExplicit, allExplicit.Resolve(q));
        Assert.Equal(new StemMoves(StemMove.EchoAtEnd, q.Bass, q.Vocals, q.Other), default(StemMoves).With(Stem.Drums, StemMove.EchoAtEnd).Resolve(q));
        Assert.Equal(new StemMoves(q.Drums, StemMove.EchoAtEnd, q.Vocals, q.Other), default(StemMoves).With(Stem.Bass, StemMove.EchoAtEnd).Resolve(q));
        Assert.Equal(new StemMoves(q.Drums, q.Bass, StemMove.EchoAtEnd, q.Other), default(StemMoves).With(Stem.Vocals, StemMove.EchoAtEnd).Resolve(q));
        Assert.Equal(new StemMoves(q.Drums, q.Bass, q.Vocals, StemMove.EchoAtEnd), default(StemMoves).With(Stem.Other, StemMove.EchoAtEnd).Resolve(q));
        foreach (var t0 in BlendStemMovesTests.AllPlans())
            foreach (var pick in DistinctPicks())
            {
                foreach (var m in partials)
                {
                    var w = new StemWeights(t0 with { Moves = m, AutoMoves = pick });
                    var e = new StemWeights(t0 with { Moves = m.Resolve(pick) });
                    Assert.Equal(e.Echoes, w.Echoes);
                    for (long i = 0; i <= t0.OutFrames; i += 13)
                    {
                        var (a, b) = w.At(i);
                        var (x, y) = e.At(i);
                        AssertSame(x, a, $"A at {i}");
                        AssertSame(y, b, $"B at {i}");
                    }
                }
                var we = new StemWeights(t0 with { Moves = allExplicit, AutoMoves = pick });
                var wn = new StemWeights(t0 with { Moves = allExplicit });
                for (long i = 0; i <= t0.OutFrames; i += 29)
                {
                    AssertSame(wn.At(i).A, we.At(i).A, $"explicit A at {i}");
                    AssertSame(wn.At(i).B, we.At(i).B, $"explicit B at {i}");
                }
            }
    }

    [Fact] // [AC-blend-auto-moves-4] [EDGE-blend-auto-moves-15]
    public void AutoPicks_DryOverlapOnlyInRamp()
    {
        foreach (var t0 in BlendStemMovesTests.AllPlans())
            foreach (var pick in DistinctPicks())
            {
                var t = t0 with { AutoMoves = pick };
                var w = new StemWeights(t);
                int n = t.Bars * 4;
                long At(int k) => t.BeatOutOffsets[Math.Clamp(k, 0, n)];
                foreach (var s in Enum.GetValues<Stem>())
                {
                    if (s == Stem.Other || StemMoveInfo.Kind(pick[s]) == StemMoveKind.Fade) continue;
                    int c = StemWeights.CutBeat(pick[s], t.Bars);
                    long beat = c < n ? At(c + 1) - At(c) : At(n) - At(n - 1);
                    long r = Math.Max(1, beat / StemWeights.CutRampDivisor);
                    long hi = Math.Clamp(At(c), Math.Min(r, t.OutFrames), t.OutFrames);
                    for (long i = 0; i <= t.OutFrames; i += 7)
                    {
                        var (a, b) = w.At(i);
                        float ga = s switch { Stem.Drums => a.D, Stem.Bass => a.B, _ => a.V };
                        float gb = s switch { Stem.Drums => b.D, Stem.Bass => b.B, _ => b.V };
                        if (ga > 0 && gb > 0) Assert.True(i >= hi - r && i < hi, $"{s} {pick[s]} overlaps at {i} (ramp {hi - r}..{hi})");
                    }
                }
            }
    }

    [Fact] // [EDGE-blend-auto-moves-6] [EDGE-blend-auto-moves-7]
    public void AutoPicks_OnBarLines_AnyLength()
    {
        foreach (int bars in new[] { 4, 8, 16, 32, 64 })
            foreach (var pick in DistinctPicks())
                foreach (var s in Enum.GetValues<Stem>())
                {
                    int p = StemMoveInfo.Point(pick[s]);
                    if (p < 0) continue;
                    int c = StemWeights.CutBeat(pick[s], bars);
                    Assert.Equal(0, c % 4);
                    Assert.Equal(4 * (int)Math.Round(bars * p / 4.0, MidpointRounding.AwayFromZero), c);
                }
        // the length is not an input: a capped transition gets the same pick
        BlendSource S(string rel) => new(rel, "pl", rel);
        var (a, b) = (S(@"Music\a.scd"), S(@"Music\b.scd"));
        Assert.Equal(StemAuto.Pick(StemAuto.For(a, b, (124, "8A"), (124, "3B"), new BlendOptions(Bars: 32))),
            StemAuto.Pick(StemAuto.For(a, b, (124, "8A"), (124, "3B"), new BlendOptions(Bars: 8))));
    }

    [Fact] // [AC-blend-auto-moves-1] [EDGE-blend-auto-moves-6]
    public void PanelBars_CapsOnKnownClash()
    {
        Assert.Equal(8, Pickles_Playlist_Editor.BlendStemsText.PanelBars(32, KeyRelation.Clash));
        Assert.Equal(8, Pickles_Playlist_Editor.BlendStemsText.PanelBars(8, KeyRelation.Clash));
        Assert.Equal(4, Pickles_Playlist_Editor.BlendStemsText.PanelBars(4, KeyRelation.Clash));
        Assert.Equal(64, Pickles_Playlist_Editor.BlendStemsText.PanelBars(64, KeyRelation.Compatible));
        Assert.Equal(32, Pickles_Playlist_Editor.BlendStemsText.PanelBars(32, KeyRelation.Unknown));
        var plan = BlendPlanner.Plan(new[] { BlendPlannerTests.Track(128, 600, camelot: "8A"), BlendPlannerTests.Track(128, 600, camelot: "3B") },
            new BlendOptions(Bars: 32), 44100, new int?[] { 32 });
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(Pickles_Playlist_Editor.BlendStemsText.PanelBars(32, StemAuto.Keys("8A", "3B")), t.Bars);
    }
}
