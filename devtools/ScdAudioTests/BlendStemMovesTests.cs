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

    [Theory] // [AC-blend-stem-moves-5]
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
}
