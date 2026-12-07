using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class EnergyRankingTests
{
    private static readonly EnergyFeatures Mid = new(-14, 3, 2000, 0.1, 6, 12);

    private static EnergySample S(string id, EnergyFeatures f, int? bpm = 120) => new(id, f, bpm);

    private static EnergyFeatures Ramp(int i) => new(-30 + i, 0.5 + 0.4 * i, 800 + 150 * i, 0.02 * i, 15 - 0.6 * i, 20 - 0.5 * i);

    [Theory] // [AC-energy-score-3] [EDGE-energy-score-3] [EDGE-energy-score-4]
    [InlineData(0, 0, 0)]
    [InlineData(20, 0, 20)]
    [InlineData(29.9, 0, 29.9)]
    [InlineData(100, 15, 85)]
    [InlineData(200, 40, 160)]
    [InlineData(600, 240, 360)]
    public void Body_Window_Table(double seconds, double start, double end)
    {
        var (s, e) = EnergyBody.Window(TimeSpan.FromSeconds(seconds));
        Assert.Equal(start, s.TotalSeconds, 6);
        Assert.Equal(end, e.TotalSeconds, 6);
    }

    [Fact] // [AC-energy-score-3]
    public void Weights_FixedOrder_SumToOne()
    {
        var c = EnergyRanking.Components;
        Assert.Equal(new[] { EnergyComponent.Loudness, EnergyComponent.BeatDensity, EnergyComponent.Brightness, EnergyComponent.LowEndPunch,
            EnergyComponent.LoudnessRange, EnergyComponent.Crest, EnergyComponent.Bpm }, c.Select(x => x.Component));
        Assert.Equal(1.0, c.Sum(x => x.Weight), 9);
        // Dynamics (range + crest) is one criterion in the stated order.
        var groups = new[] { c[0].Weight, c[1].Weight, c[2].Weight, c[3].Weight, c[4].Weight + c[5].Weight, c[6].Weight };
        for (int i = 1; i < groups.Length; i++) Assert.True(groups[i] < groups[i - 1]);
    }

    public static IEnumerable<object[]> AdjacentPairs() => new[]
    {
        new object[] { "loudness", "beats" }, new object[] { "beats", "brightness" }, new object[] { "brightness", "punch" },
        new object[] { "punch", "dynamics" }, new object[] { "dynamics", "bpm" },
    };

    private static EnergySample Better(string id, string criterion)
    {
        var f = Mid;
        int bpm = 120;
        switch (criterion)
        {
            case "loudness": f = f with { Lufs = -8 }; break;
            case "beats": f = f with { OnsetsPerSec = 6 }; break;
            case "brightness": f = f with { CentroidHz = 4000 }; break;
            case "punch": f = f with { Punch = 0.4 }; break;
            case "dynamics": f = f with { LraLu = 2, CrestDb = 6 }; break;
            case "bpm": bpm = 170; break;
        }
        return S(id, f, bpm);
    }

    [Theory] // [AC-energy-score-3]
    [MemberData(nameof(AdjacentPairs))]
    public void Weights_EachOutranksTheNext(string stronger, string weaker)
    {
        var r = EnergyRanking.Build(new[] { Better("a", stronger), Better("b", weaker) });
        Assert.True(r.CompositeOf("a") > r.CompositeOf("b"));
        Assert.Null(r.ScoreOf("a")); // below MinLibrary, composites still defined
    }

    [Fact] // [AC-energy-score-3]
    public void Deciles_TenAndTwentySongs()
    {
        var ten = EnergyRanking.Build(Enumerable.Range(0, 10).Select(i => S("s" + i, Ramp(i), 80 + 8 * i)));
        Assert.Equal(Enumerable.Range(1, 10), Enumerable.Range(0, 10).Select(i => ten.ScoreOf("s" + i)!.Value));

        var twenty = EnergyRanking.Build(Enumerable.Range(0, 20).Select(i => S("s" + i, Ramp(i), 80 + 4 * i)));
        Assert.Equal(1, twenty.ScoreOf("s0"));
        Assert.Equal(1, twenty.ScoreOf("s1"));
        Assert.Equal(10, twenty.ScoreOf("s18"));
        Assert.Equal(10, twenty.ScoreOf("s19"));
        Assert.Equal(Enumerable.Range(1, 10).SelectMany(e => new[] { e, e }), Enumerable.Range(0, 20).Select(i => twenty.ScoreOf("s" + i)!.Value));
    }

    [Fact] // [AC-energy-score-3]
    public void Dynamics_Inverted()
    {
        Assert.True(EnergyRanking.Inverted(EnergyComponent.LoudnessRange));
        Assert.True(EnergyRanking.Inverted(EnergyComponent.Crest));
        var flat = S("flat", Mid with { LraLu = 2, CrestDb = 6 });
        var wide = S("wide", Mid with { LraLu = 14, CrestDb = 20 });
        var r = EnergyRanking.Build(new[] { flat, wide });
        Assert.True(r.CompositeOf("flat") > r.CompositeOf("wide"));
    }

    [Fact] // [AC-energy-score-3]
    public void ChillVsBangers_EndToEnd()
    {
        const int Sr = 44100;
        var lib = new List<EnergySample>();
        for (int i = 0; i < 6; i++)
        {
            var chill = EnergySynth.Mix(new EnergySynth((uint)(100 + i)).DarkNoise(12, -30 - i, 0.98), EnergySynth.Sine(220, 12, -32));
            var banger = EnergySynth.Mix(new EnergySynth((uint)(200 + i)).Clicks(6 + i * 0.3, 12, dbfs: -3), new EnergySynth((uint)(300 + i)).Noise(12, -12 + 0.3 * i),
                EnergySynth.Pulses(55, 128, 12, -6));
            lib.Add(S("chill" + i, EnergyAnalyzer.Analyze(chill, 1, Sr)!.Value, 80 + i));
            lib.Add(S("bang" + i, EnergyAnalyzer.Analyze(banger, 1, Sr)!.Value, 128 + i));
        }
        var r = EnergyRanking.Build(lib);
        for (int i = 0; i < 6; i++)
        {
            Assert.InRange(r.ScoreOf("chill" + i)!.Value, 1, 5);
            Assert.InRange(r.ScoreOf("bang" + i)!.Value, 6, 10);
        }
    }

    [Fact] // [EDGE-energy-score-2]
    public void BelowMinLibrary_ScoreNull_CompositeDefined()
    {
        var r = EnergyRanking.Build(Enumerable.Range(0, 9).Select(i => S("s" + i, Ramp(i))));
        Assert.Equal(9, r.Count);
        Assert.All(Enumerable.Range(0, 9), i => { Assert.Null(r.ScoreOf("s" + i)); Assert.NotNull(r.CompositeOf("s" + i)); });
        Assert.Null(r.CompositeOf("missing"));
        var one = EnergyRanking.Build(new[] { S("x", Mid) });
        Assert.NotNull(one.CompositeOf("x"));
    }

    [Fact] // [EDGE-energy-score-5]
    public void UnknownBpm_Neutral_NotInDistribution()
    {
        // Same features; only BPM differs. The unknown one sits exactly in the middle.
        var r = EnergyRanking.Build(new[] { S("slow", Mid, 80), S("fast", Mid, 170), S("unknown", Mid, null), S("zero", Mid, 0) });
        Assert.True(r.CompositeOf("fast") > r.CompositeOf("unknown"));
        Assert.True(r.CompositeOf("unknown") > r.CompositeOf("slow"));
        Assert.Equal(r.CompositeOf("unknown"), r.CompositeOf("zero"));
        Assert.Equal((r.CompositeOf("fast")!.Value + r.CompositeOf("slow")!.Value) / 2, r.CompositeOf("unknown")!.Value, 9);
    }

    [Fact] // [EDGE-energy-score-6]
    public void ExactTies_SameScore_DuplicateIdsCountOnce()
    {
        var lib = Enumerable.Range(0, 10).Select(i => S("s" + i, Ramp(i))).ToList();
        lib.Add(S("twin", Ramp(4)));
        lib.Add(S("s4", Ramp(9))); // duplicate id: first wins
        var r = EnergyRanking.Build(lib);
        Assert.Equal(11, r.Count);
        Assert.Equal(r.ScoreOf("s4"), r.ScoreOf("twin"));
        Assert.Equal(r.CompositeOf("s4"), r.CompositeOf("twin"));
    }

    [Fact] // [EDGE-energy-score-39]
    public void TieTolerance_NormalisedLoudness()
    {
        var lib = Enumerable.Range(0, 12).Select(i => S("n" + i, Mid with { Lufs = -14.0 - 0.245 + i * (0.49 / 11) })).ToList();
        lib.Add(S("loud", Mid with { Lufs = -12.0 }));
        var r = EnergyRanking.Build(lib);
        var tied = Enumerable.Range(0, 12).Select(i => r.CompositeOf("n" + i)!.Value).ToArray();
        Assert.All(tied, c => Assert.Equal(tied[0], c, 12));
        Assert.True(r.CompositeOf("loud") > tied[0]);
        Assert.Equal(0.5, EnergyRanking.Percentile(new[] { -14.0, -13.6 }, -13.8, 0.5), 9);
    }
}
