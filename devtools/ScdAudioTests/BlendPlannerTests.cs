using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

public class BlendPlannerTests
{
    private const int Rate = 44100;

    internal static TrackAnalysis Track(double bpm, double seconds, bool confident = true, bool ambiguous = false, string? camelot = null,
        double lufs = -14, double peak = -3, double phraseStart = 0, double? phraseEnd = null, double firstBeat = 0)
    {
        var g = new BeatGridResult(bpm, firstBeat, 0, ambiguous, confident ? 10 : 1, confident);
        return new TrackAnalysis("t", Rate, (long)(seconds * Rate), 0, seconds, phraseStart, phraseEnd ?? seconds, lufs, peak, camelot, g, g);
    }

    private static void AssertNoHeadTailOverlap(BlendPlan plan)
    {
        for (int j = 1; j < plan.Transitions.Count; j++)
            Assert.True(plan.Transitions[j - 1].BSrcEnd <= plan.Transitions[j].ASrcStart, $"track {j}: head overlap runs into tail overlap");
        foreach (var s in plan.Tracks) Assert.True(s.SoloSrcEnd >= s.SoloSrcStart);
    }

    [Fact] // [AC-dj-blend-5]
    public void BlendPlanner_Glide_OffsetsAndFactors()
    {
        var off = BlendPlanner.GlideOffsets(124, 128, 16, Rate);
        Assert.Equal(17, off.Count);
        Assert.Equal(0, off[0]);
        Assert.Equal(Math.Round(BlendPlanner.GlideSeconds(124, 128, 16) * Rate), off[^1]);
        for (int k = 1; k < off.Count; k++) Assert.True(off[k] > off[k - 1]);
        Assert.InRange(off[1], 60 / BlendPlanner.GlideTempo(124, 128, 0, 16) * Rate - 1, 60 / BlendPlanner.GlideTempo(124, 128, 0, 16) * Rate + 1);
        // Tempo moves monotonically from just above A's to just below B's: no jumps at either edge.
        Assert.Equal(124 + 4 * 0.5 / 16, BlendPlanner.GlideTempo(124, 128, 0, 16), 9);
        Assert.Equal(128 - 4 * 0.5 / 16, BlendPlanner.GlideTempo(124, 128, 15, 16), 9);

        var plan = BlendPlanner.Plan(new[] { Track(124, 120), Track(128, 120) }, new BlendOptions(Bars: 4), Rate);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(17, t.BeatOutOffsets.Count);
        Assert.Equal(t.OutFrames, t.BeatOutOffsets[^1]);
        Assert.Equal(124, t.TempoFrom);
        Assert.Equal(128, t.TempoTo);
        Assert.Equal(8, t.BassSwapBeat);
    }

    [Fact] // [AC-dj-blend-5] [EDGE-dj-blend-17]
    public void BlendPlanner_CuePoints_PhraseWindow()
    {
        var a = Track(128, 120, phraseEnd: 100);
        var b = Track(128, 120, phraseStart: 10);
        var t = Assert.Single(BlendPlanner.Plan(new[] { a, b }, new BlendOptions(), Rate).Transitions);
        double beat = 60 / 128.0;
        Assert.InRange(t.ASrcEnd / (double)Rate, 100 - 4 * beat, 100 + 1e-3);
        Assert.Equal(16 * 4 * beat, (t.ASrcEnd - t.ASrcStart) / (double)Rate, 2);
        Assert.InRange(t.BSrcStart / (double)Rate, 10 - 1e-3, 10 + 4 * beat);
        Assert.Equal(16 * 4 * beat, (t.BSrcEnd - t.BSrcStart) / (double)Rate, 2);
        // Both cues land on downbeats (offset 0, first beat at 0).
        Assert.Equal(0, Math.Round(t.ASrcEnd / (double)Rate / beat) % 4);
        Assert.Equal(0, Math.Round(t.BSrcStart / (double)Rate / beat) % 4);
    }

    [Fact] // [EDGE-dj-blend-18]
    public void BlendPlanner_FoldTempo_HalfDouble()
    {
        Assert.Equal((2.0, 1.0), BlendPlanner.FoldTempo(128, 64));
        Assert.Equal((0.5, 1.0), BlendPlanner.FoldTempo(70, 140));
        var (m, r) = BlendPlanner.FoldTempo(124, 128);
        Assert.Equal(1.0, m);
        Assert.Equal(128 / 124.0, r, 9);
        var t = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120), Track(65, 120) }, new BlendOptions(Bars: 4), Rate).Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(2.0, t.BTempoMultiplier);
        Assert.Equal(130, t.TempoTo, 9);
    }

    [Fact] // [AC-dj-blend-7] [EDGE-dj-blend-19]
    public void BlendPlanner_TempoTooFar_Crossfade8s()
    {
        var t = Assert.Single(BlendPlanner.Plan(new[] { Track(100, 120), Track(128, 120) }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(TransitionMode.Crossfade, t.Mode);
        Assert.Equal(TransitionReason.TempoTooFar, t.Reason);
        Assert.Equal(8 * Rate, t.OutFrames);
        Assert.Null(t.BassSwapBeat);
        Assert.Empty(t.BeatOutOffsets);
    }

    [Fact] // [EDGE-dj-blend-20]
    public void BlendPlanner_LowConfidence_Crossfade()
    {
        var t = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120, confident: false) }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(TransitionMode.Crossfade, t.Mode);
        Assert.Equal(TransitionReason.BeatUnclear, t.Reason);
    }

    [Fact] // [EDGE-dj-blend-21]
    public void BlendPlanner_BeatMatchOff_AllCrossfades()
    {
        var plan = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120), Track(128, 120) }, new BlendOptions(BeatMatch: false), Rate);
        Assert.All(plan.Transitions, t =>
        {
            Assert.Equal(TransitionMode.Crossfade, t.Mode);
            Assert.Equal(TransitionReason.BeatMatchOff, t.Reason);
        });
    }

    [Fact] // [EDGE-dj-blend-22]
    public void BlendPlanner_KeyClash_Cap8_UnknownUnchanged()
    {
        var clash = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120, camelot: "8A"), Track(128, 120, camelot: "3B") }, new BlendOptions(Bars: 32), Rate).Transitions);
        Assert.Equal(8, clash.Bars);
        Assert.Equal(TransitionReason.KeyClashShortened, clash.Reason);
        var fine = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120, camelot: "8A"), Track(128, 120, camelot: "9A") }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(16, fine.Bars);
        var unknown = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120, camelot: "8A"), Track(128, 120) }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(16, unknown.Bars);
        Assert.Equal(TransitionReason.Matched, unknown.Reason);
    }

    [Fact] // [EDGE-dj-blend-23]
    public void BlendPlanner_AmbiguousDownbeat_Cap8_Flagged()
    {
        var t = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120, ambiguous: true) }, new BlendOptions(Bars: 32), Rate).Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(8, t.Bars);
        Assert.True(t.BarPhaseUncertain);
        Assert.Equal(TransitionReason.BarPhaseUncertain, t.Reason);
    }

    [Fact] // [EDGE-dj-blend-24]
    public void BlendPlanner_ShortTrack_HalvesThenTooShort_NoHeadTailOverlap()
    {
        // 16 bars at 128 = 30 s per side: a 40 s middle song forces halving.
        var halved = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 40), Track(128, 120) }, new BlendOptions(), Rate);
        Assert.All(halved.Transitions, t => Assert.Equal(TransitionMode.BeatMatched, t.Mode));
        Assert.Contains(halved.Transitions, t => t.Bars < 16);
        AssertNoHeadTailOverlap(halved);

        // 4 bars = 7.5 s per side: a 12 s middle song can't hold two, so a fade replaces one.
        var shortPlan = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 12), Track(128, 120) }, new BlendOptions(), Rate);
        Assert.Contains(shortPlan.Transitions, t => t.Mode == TransitionMode.Crossfade && t.Reason == TransitionReason.TooShort);
        AssertNoHeadTailOverlap(shortPlan);
    }

    [Fact] // [EDGE-dj-blend-24]
    public void BlendPlanner_ManyShortTracks_AllFit()
    {
        // 40 songs of 30 s at 32 bars need ~3 shortening steps per pair: far past a fixed small bound.
        var tracks = Enumerable.Range(0, 40).Select(_ => Track(128, 30)).ToList();
        var plan = BlendPlanner.Plan(tracks, new BlendOptions(Bars: 32), Rate);
        Assert.Equal(39, plan.Transitions.Count);
        AssertNoHeadTailOverlap(plan);
        Assert.Equal(plan.TotalFrames, plan.Tracks.Sum(s => s.SoloSrcEnd - s.SoloSrcStart) + plan.Transitions.Sum(t => t.OutFrames));
    }

    [Fact] // [EDGE-dj-blend-23] [EDGE-dj-blend-24]
    public void BlendPlanner_FitCrossfade_DropsBarPhaseFlag()
    {
        // Ambiguous downbeats everywhere; the short middle song forces a TooShort fade, which has no bar phase.
        var plan = BlendPlanner.Plan(new[] { Track(128, 120, ambiguous: true), Track(128, 12, ambiguous: true), Track(128, 120, ambiguous: true) },
            new BlendOptions(), Rate);
        Assert.Contains(plan.Transitions, t => t.Mode == TransitionMode.Crossfade && t.Reason == TransitionReason.TooShort);
        Assert.All(plan.Transitions.Where(t => t.Mode == TransitionMode.Crossfade), t => Assert.False(t.BarPhaseUncertain));
        Assert.All(plan.Transitions.Where(t => t.Mode == TransitionMode.BeatMatched), t => Assert.True(t.BarPhaseUncertain));
    }

    [Fact] // [EDGE-dj-blend-24]
    public void BlendPlanner_UnfittableTrack_Throws()
    {
        var ex = Assert.Throws<BlendTrackTooShortException>(() =>
            BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 0.1) with { Name = "tiny" }, Track(128, 120) }, new BlendOptions(), Rate));
        Assert.Equal("tiny", ex.Track);
    }

    [Fact] // [AC-dj-blend-3] [EDGE-dj-blend-29]
    public void BlendPlanner_ExceedsMaxLength_Throws()
    {
        var ex = Assert.Throws<BlendTooLongException>(() =>
            BlendPlanner.Plan(new[] { Track(128, 1500), Track(128, 1500), Track(128, 1500) }, new BlendOptions(), Rate));
        Assert.True(ex.Length > BlendPlanner.MaxLength);
    }

    [Fact] // [AC-dj-blend-8] [EDGE-dj-blend-28]
    public void BlendPlanner_Gains_QuietPeakySong_NotAttenuated()
    {
        Assert.Equal(0, BlendPlanner.BoostCapDb(-0.3));
        var songs = new[] { (-20.0, -0.3), (-10.0, -1.5), (-10.0, -1.5) };
        double target = BlendPlanner.TargetLufs(songs);
        Assert.Equal(-16, target, 9);
        Assert.Equal(0, BlendPlanner.GainDb(-20, -0.3, target), 9);
        Assert.Equal(-6, BlendPlanner.GainDb(-10, -1.5, target), 9);

        // Every song has headroom: the target is the quietest song's reach, and it is boosted up to its cap.
        var roomy = new[] { (-20.0, -12.0), (-10.0, -6.0), (-10.0, -6.0) };
        double t2 = BlendPlanner.TargetLufs(roomy);
        Assert.Equal(-11, t2, 9);
        Assert.Equal(9, BlendPlanner.GainDb(-20, -12, t2), 9);
        Assert.Equal(-1, BlendPlanner.GainDb(-10, -6, t2), 9);

        var plan = BlendPlanner.Plan(new[] { Track(128, 120, lufs: -20, peak: -0.3), Track(128, 120, lufs: -10, peak: -1.5), Track(128, 120, lufs: -10, peak: -1.5) },
            new BlendOptions(), Rate);
        Assert.Equal(new[] { 0.0, -6.0, -6.0 }, plan.Tracks.Select(s => Math.Round(s.GainDb, 6)));
    }

    // ---- blend-drag: the 15% beat-match limit (tempo-too-far pairs assert only "not beat-matched" here) ----

    private static TransitionPlan Pair(double a, double b, BlendOptions? o = null, string? ca = null, string? cb = null) =>
        Assert.Single(BlendPlanner.Plan(new[] { Track(a, 120, camelot: ca), Track(b, 120, camelot: cb) }, o ?? new BlendOptions(), Rate).Transitions);

    private static void AssertTooFar(TransitionPlan t)
    {
        Assert.Equal(TransitionReason.TempoTooFar, t.Reason);
        Assert.NotEqual(TransitionMode.BeatMatched, t.Mode);
    }

    [Fact] // [AC-blend-drag-12] [EDGE-blend-drag-28]
    public void Planner_LimitIs15Percent_SharedRule()
    {
        Assert.True(BlendPlanner.WithinBeatMatch(0.85));
        Assert.True(BlendPlanner.WithinBeatMatch(1.15));
        Assert.True(BlendPlanner.WithinBeatMatch(1.0));
        Assert.False(BlendPlanner.WithinBeatMatch(0.8499));
        Assert.False(BlendPlanner.WithinBeatMatch(1.1501));
        Assert.Equal(TransitionMode.BeatMatched, Pair(100, 85).Mode);
        Assert.Equal(TransitionMode.BeatMatched, Pair(100, 115).Mode);
        AssertTooFar(Pair(100, 84.99));
        AssertTooFar(Pair(100, 115.01));
        string src = System.IO.File.ReadAllText(System.IO.Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "BlendPlanner.cs"));
        int d = src.IndexOf("private static Pair Decide(", StringComparison.Ordinal);
        Assert.Contains("WithinBeatMatch(", src[d..src.IndexOf("private static double ShortFade(", d, StringComparison.Ordinal)]);
    }

    [Fact] // [AC-blend-drag-12]
    public void Planner_UserPair_124To110_BeatMatched()
    {
        var t = Pair(124, 110);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(TransitionReason.Matched, t.Reason);
        Assert.Equal(16, t.Bars);
        Assert.Equal(124, t.TempoFrom);
        Assert.Equal(110, t.TempoTo);
    }

    [Fact] // [AC-blend-drag-12] [EDGE-blend-drag-32]
    public void Planner_Within8Percent_Unchanged()
    {
        var t = Pair(124, 128, new BlendOptions(Bars: 4));
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(17, t.BeatOutOffsets.Count);
        Assert.Equal(Math.Round(BlendPlanner.GlideSeconds(124, 128, 16) * Rate), t.OutFrames);
        Assert.Equal(8, t.BassSwapBeat);
    }

    [Fact] // [EDGE-blend-drag-29]
    public void Planner_FoldedWithin15_BeatMatched()
    {
        var t = Pair(128, 58); // ×2 = 116, 9.4% slower
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(2.0, t.BTempoMultiplier);
        Assert.Equal(116, t.TempoTo, 9);
    }

    [Fact] // [EDGE-blend-drag-40]
    public void Planner_NewlyMatched_KeyClashCapAndBassSwapKept()
    {
        var clash = Pair(124, 110, new BlendOptions(Bars: 32), "8A", "3B");
        Assert.Equal(TransitionMode.BeatMatched, clash.Mode);
        Assert.Equal(8, clash.Bars);
        Assert.Equal(TransitionReason.KeyClashShortened, clash.Reason);
        Assert.Equal(16, clash.BassSwapBeat);
        Assert.Null(Pair(124, 110, new BlendOptions(BassSwap: false)).BassSwapBeat);
    }

    [Fact] // [EDGE-blend-drag-24]
    public void Plan_InFilterRangeByCache_GridMayStillCut()
    {
        Assert.InRange(106, SearchFilterState.CompatibleBpmBounds(124).Lower, SearchFilterState.CompatibleBpmBounds(124).Upper);
        AssertTooFar(Pair(124.6, 105.6)); // the grid tempos the cache rounded into range
    }

    [Fact] // [EDGE-blend-drag-25]
    public void Plan_Direction_OutgoingIsReference()
    {
        Assert.Equal(TransitionMode.BeatMatched, Pair(124, 106).Mode); // 106/124 = 0.855
        AssertTooFar(Pair(106, 124));                                 // 124/106 = 1.170
    }
}
