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

    [Fact] // [AC-dj-blend-7] [EDGE-dj-blend-19] [AC-blend-drag-14] [EDGE-blend-drag-37]
    public void Planner_TempoTooFar_CutOnDownbeats()
    {
        var a = Track(100, 120, phraseEnd: 110);
        var b = Track(128, 120, phraseStart: 3);
        var t = Assert.Single(BlendPlanner.Plan(new[] { a, b }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(TransitionMode.Cut, t.Mode);
        Assert.Equal(TransitionReason.TempoTooFar, t.Reason);
        Assert.Equal(Math.Round(2 * 60 / 100.0 * Rate), t.OutFrames);
        var ga = a.Tail!.Value;
        var gb = b.Head!.Value;
        long aEnd = (long)Math.Round(ga.BeatSec(BlendPlanner.LastDownbeatAtOrBefore(ga, Math.Min(a.PhraseEndSec, a.ContentEndSec))) * Rate);
        long bDown = (long)Math.Round(gb.BeatSec(BlendPlanner.FirstDownbeatAtOrAfter(gb, Math.Max(b.PhraseStartSec, b.ContentStartSec))) * Rate);
        Assert.Equal(aEnd, t.ASrcEnd);
        Assert.Equal(108 * Rate, t.ASrcEnd);          // last downbeat before the 110 s phrase end
        Assert.Equal((long)(3.75 * Rate), t.BSrcEnd); // first downbeat after the 3 s phrase start
        Assert.Equal(t.OutFrames, t.ASrcEnd - t.ASrcStart);
        Assert.Equal(bDown, t.BSrcEnd);
        Assert.Equal(Math.Round(0.008 * Rate), t.BSrcEnd - t.BSrcStart);
        Assert.Equal(0, t.Bars);
        Assert.Null(t.BassSwapBeat);
        Assert.Empty(t.BeatOutOffsets);
    }

    [Fact] // [EDGE-dj-blend-20]
    public void BlendPlanner_LowConfidence_Crossfade()
    {
        var t = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120, confident: false) }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(TransitionMode.Crossfade, t.Mode);
        Assert.Equal(TransitionReason.BeatUnclear, t.Reason);
        Assert.Equal(8 * Rate, t.OutFrames); // [AC-blend-drag-16] [EDGE-blend-drag-38] no cut without reliable downbeats
        var far = Assert.Single(BlendPlanner.Plan(new[] { Track(100, 120, confident: false), Track(128, 120) }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(TransitionMode.Crossfade, far.Mode);
        Assert.Equal(8 * Rate, far.OutFrames);
    }

    [Fact] // [EDGE-dj-blend-21]
    public void BlendPlanner_BeatMatchOff_AllCrossfades()
    {
        var plan = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120), Track(100, 120) }, new BlendOptions(BeatMatch: false), Rate);
        Assert.All(plan.Transitions, t =>
        {
            Assert.Equal(TransitionMode.Crossfade, t.Mode);
            Assert.Equal(TransitionReason.BeatMatchOff, t.Reason);
            Assert.Equal(8 * Rate, t.OutFrames); // [AC-blend-drag-16] [EDGE-blend-drag-38] far-apart pairs too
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

        // 4 bars = 7.5 s per side: a 12 s middle song can't hold two, so a cut on the beat replaces one.
        var shortPlan = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 12), Track(128, 120) }, new BlendOptions(), Rate);
        Assert.Contains(shortPlan.Transitions, t => t.Mode == TransitionMode.Cut && t.Reason == TransitionReason.TooShort);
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

    [Fact] // [EDGE-dj-blend-23] [EDGE-dj-blend-24] [EDGE-blend-drag-34] [EDGE-blend-drag-35]
    public void BlendPlanner_FitCrossfade_DropsBarPhaseFlag()
    {
        // Ambiguous downbeats everywhere: a 12 s middle song gives a TooShort cut (still on a beat, flag kept),
        // a 1.5 s one forces TooShort fades, which have no bar phase.
        var cut = BlendPlanner.Plan(new[] { Track(128, 120, ambiguous: true), Track(128, 12, ambiguous: true), Track(128, 120, ambiguous: true) },
            new BlendOptions(), Rate);
        Assert.Contains(cut.Transitions, t => t.Mode == TransitionMode.Cut && t.Reason == TransitionReason.TooShort);
        Assert.All(cut.Transitions, t => Assert.True(t.BarPhaseUncertain));
        var plan = BlendPlanner.Plan(new[] { Track(128, 120, ambiguous: true), Track(128, 1.5, ambiguous: true), Track(128, 120, ambiguous: true) },
            new BlendOptions(), Rate);
        Assert.Contains(plan.Transitions, t => t.Mode == TransitionMode.Crossfade && t.Reason == TransitionReason.TooShort);
        Assert.All(plan.Transitions.Where(t => t.Mode == TransitionMode.Crossfade), t => Assert.False(t.BarPhaseUncertain));
        Assert.All(plan.Transitions.Where(t => t.Mode != TransitionMode.Crossfade), t => Assert.True(t.BarPhaseUncertain));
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

    // ---- blend-drag: the 15% beat-match limit; pairs past it cut on the beat ----

    private static TransitionPlan Pair(double a, double b, BlendOptions? o = null, string? ca = null, string? cb = null) =>
        Assert.Single(BlendPlanner.Plan(new[] { Track(a, 120, camelot: ca), Track(b, 120, camelot: cb) }, o ?? new BlendOptions(), Rate).Transitions);

    private static void AssertTooFar(TransitionPlan t)
    {
        Assert.Equal(TransitionReason.TempoTooFar, t.Reason);
        Assert.Equal(TransitionMode.Cut, t.Mode);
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
        AssertTooFar(Pair(128, 54)); // ×2 = 108, 15.6% slower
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

    // ---- blend-drag: the cut on the beat ----

    private static string PlannerSrc() => System.IO.File.ReadAllText(System.IO.Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "BlendPlanner.cs")).Replace("\r\n", "\n");

    private static string Between(string s, string from, string to)
    {
        int i = s.IndexOf(from, StringComparison.Ordinal);
        Assert.True(i >= 0, from);
        int j = s.IndexOf(to, i + from.Length, StringComparison.Ordinal);
        Assert.True(j >= 0, to);
        return s[i..j];
    }

    [Fact] // [AC-blend-drag-14] [AC-blend-drag-15] [EDGE-blend-drag-35] [EDGE-blend-drag-37]
    public void Planner_Cut_LengthFromFadeSec()
    {
        var far = Pair(100, 128);
        Assert.Equal(Math.Round(BlendPlanner.CutBeats * 60 / 100.0 * Rate), far.OutFrames);
        Assert.NotEqual(8 * Rate, far.OutFrames);
        var plan = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 12), Track(128, 120) }, new BlendOptions(), Rate);
        var cut = Assert.Single(plan.Transitions, t => t.Mode == TransitionMode.Cut);
        Assert.Equal(TransitionReason.TooShort, cut.Reason);
        Assert.Equal(Math.Round(BlendPlanner.CutBeats * 60 / 128.0 * Rate), cut.OutFrames);

        string src = PlannerSrc();
        string cue = Between(src, "if (p.Mode == TransitionMode.Cut)\n            {\n                var ga = a.Tail!.Value;", "long fade = Frames(p.FadeSec, rate);");
        Assert.Contains("Frames(p.FadeSec, rate)", cue);
        Assert.DoesNotContain("CutBeats", cue);
        Assert.Contains("p.FadeSec = CutBeats * 60.0 / ga.Bpm;", Between(src, "if (!WithinBeatMatch(ratio))", "p.Mode = TransitionMode.BeatMatched;"));
        Assert.Contains("p.FadeSec = CutBeats * 60.0 / p.BpmA;", Between(src, "else if (p.Mode == TransitionMode.BeatMatched)\n", "else if (p.Mode == TransitionMode.Cut)"));
        Assert.Contains("pairs[i].Mode == TransitionMode.BeatMatched ? pairs[i].Bars * 4 * 60.0 / pairs[i].BpmA : pairs[i].FadeSec;",
            Between(src, "private static int PickToShorten(", "/// <summary>Index of the first track"));
    }

    [Fact] // [EDGE-blend-drag-33]
    public void Planner_Cut_RampBeforeFileStart_Allowed()
    {
        var plan = BlendPlanner.Plan(new[] { Track(100, 120), Track(128, 120, firstBeat: 0.004) }, new BlendOptions(), Rate);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.Cut, t.Mode);
        Assert.True(t.BSrcStart < 0, $"BSrcStart {t.BSrcStart}");
        Assert.Equal(Math.Round(0.004 * Rate), t.BSrcEnd);
        AssertNoHeadTailOverlap(plan);
    }

    [Fact] // [EDGE-blend-drag-34]
    public void Planner_Cut_AmbiguousDownbeat_CarriesBarPhase()
    {
        var t = Assert.Single(BlendPlanner.Plan(new[] { Track(100, 120, ambiguous: true), Track(128, 120) }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(TransitionMode.Cut, t.Mode);
        Assert.Equal(TransitionReason.TempoTooFar, t.Reason);
        Assert.True(t.BarPhaseUncertain);
    }

    [Fact] // [AC-blend-drag-15] [EDGE-blend-drag-35]
    public void Planner_ShortPair_BecomesCutBeforeFade()
    {
        var plan = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 12), Track(128, 120) }, new BlendOptions(), Rate);
        Assert.Contains(plan.Transitions, t => t.Mode == TransitionMode.Cut && t.Reason == TransitionReason.TooShort);
        Assert.DoesNotContain(plan.Transitions, t => t.Mode == TransitionMode.Crossfade);
        AssertNoHeadTailOverlap(plan);
    }

    [Fact] // [AC-blend-drag-15] [EDGE-blend-drag-36]
    public void Planner_TooShortForCut_FallsToShortFade()
    {
        long half = (long)Math.Round(0.5 * Rate); // ShortFade = min(8, 1.5/3, 120/3)
        var matched = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 1.5), Track(128, 120) }, new BlendOptions(), Rate);
        Assert.All(matched.Transitions, t =>
        {
            Assert.Equal(TransitionMode.Crossfade, t.Mode);
            Assert.Equal(TransitionReason.TooShort, t.Reason);
            Assert.Equal(half, t.OutFrames);
        });
        AssertNoHeadTailOverlap(matched);

        Assert.All(new[] { Pair(100, 128), Pair(128, 100) }, t => Assert.Equal(TransitionMode.Cut, t.Mode)); // both start as cuts
        var far = BlendPlanner.Plan(new[] { Track(100, 120), Track(128, 1.5), Track(100, 120) }, new BlendOptions(), Rate);
        Assert.All(far.Transitions, t =>
        {
            Assert.Equal(TransitionMode.Crossfade, t.Mode);
            Assert.Equal(TransitionReason.TooShort, t.Reason);
            Assert.Equal(half, t.OutFrames);
            Assert.NotEqual(Math.Round(60 / 100.0 * Rate), t.OutFrames);
            Assert.NotEqual(Math.Round(60 / 128.0 * Rate), t.OutFrames);
        });
        AssertNoHeadTailOverlap(far);

        string loop = Between(PlannerSrc(), "if (p.Mode == TransitionMode.BeatMatched && p.Bars > MinBars)", "else break;");
        int cut = loop.IndexOf("else if (p.Mode == TransitionMode.Cut)", StringComparison.Ordinal);
        int halve = loop.IndexOf("else if (p.Reason != TransitionReason.TooShort || p.FadeSec > 0.5)", StringComparison.Ordinal);
        Assert.True(cut >= 0 && halve > cut);
        Assert.Contains("p.FadeSec = ShortFade(", loop[cut..halve]);
        Assert.DoesNotContain("Math.Min(0.5", loop[cut..halve]);
        Assert.Contains("p.FadeSec = Math.Min(p.FadeSec / 2, ShortFade(tracks[pick], tracks[pick + 1]));", loop[halve..]);
    }

    [Fact] // [AC-blend-drag-15] [EDGE-blend-drag-42]
    public void Planner_OneSecondMiddleSong_StillPlans()
    {
        var plan = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 1.0), Track(128, 120) }, new BlendOptions(), Rate);
        long third = (long)Math.Round(1.0 / 3 * Rate);
        Assert.All(plan.Transitions, t =>
        {
            Assert.Equal(TransitionMode.Crossfade, t.Mode);
            Assert.Equal(TransitionReason.TooShort, t.Reason);
            Assert.Equal(third, t.OutFrames);
        });
        AssertNoHeadTailOverlap(plan);
    }

    [Fact] // [AC-blend-drums-first-3] [EDGE-blend-drums-first-5] [EDGE-blend-drums-first-7]
    public void Planner_DrumSwapBeat_HalfOfBeats()
    {
        foreach (bool bassSwap in new[] { true, false })
            foreach (var (bars, beat) in new[] { (4, 8), (16, 32), (32, 64) })
            {
                var t = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 240), Track(128, 240) }, new BlendOptions(Bars: bars, BassSwap: bassSwap, DrumsFirst: true), Rate).Transitions);
                Assert.Equal(TransitionMode.BeatMatched, t.Mode);
                Assert.Equal(bars, t.Bars);
                Assert.Equal(beat, t.DrumSwapBeat);
                if (bassSwap) Assert.Equal(t.BassSwapBeat, t.DrumSwapBeat); // the layered path opens B's shelf at the drum swap
            }
        var clash = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120, camelot: "8A"), Track(128, 120, camelot: "3B") }, new BlendOptions(Bars: 32, DrumsFirst: true), Rate).Transitions);
        Assert.Equal(TransitionReason.KeyClashShortened, clash.Reason);
        Assert.Equal(8, clash.Bars);
        Assert.Equal(16, clash.DrumSwapBeat);
        // 16 bars at 128 = 30 s a side: a 25 s middle song halves its pairs down to 4 bars.
        var halved = BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 25), Track(128, 120) }, new BlendOptions(DrumsFirst: true), Rate);
        Assert.Contains(halved.Transitions, t => t.Mode == TransitionMode.BeatMatched && t.Bars == 4 && t.DrumSwapBeat == 8);
        foreach (var t in halved.Transitions.Where(t => t.Mode == TransitionMode.BeatMatched)) Assert.Equal(t.Bars * 4 / 2, t.DrumSwapBeat);
    }

    [Fact] // [AC-blend-drums-first-6] [EDGE-blend-drums-first-1] [EDGE-blend-drums-first-2] [EDGE-blend-drums-first-4]
    public void Planner_DrumSwapBeat_NullUnlessBeatMatched()
    {
        var on = new BlendOptions(DrumsFirst: true);
        var cut = Assert.Single(BlendPlanner.Plan(new[] { Track(100, 120), Track(128, 120) }, on, Rate).Transitions);
        Assert.Equal(TransitionMode.Cut, cut.Mode);
        Assert.Null(cut.DrumSwapBeat);
        var unclear = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120, confident: false) }, on, Rate).Transitions);
        Assert.Equal(TransitionReason.BeatUnclear, unclear.Reason);
        Assert.Null(unclear.DrumSwapBeat);
        var off = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120) }, on with { BeatMatch = false }, Rate).Transitions);
        Assert.Equal(TransitionReason.BeatMatchOff, off.Reason);
        Assert.Null(off.DrumSwapBeat);
        var classic = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 120), Track(128, 120) }, new BlendOptions(), Rate).Transitions);
        Assert.Equal(TransitionMode.BeatMatched, classic.Mode);
        Assert.Null(classic.DrumSwapBeat);
        Assert.False(new BlendOptions().DrumsFirst);
    }

    [Fact] // [AC-blend-drums-first-8]
    public void Planner_DrumsFirst_DoesNotChangeTimeline()
    {
        var sets = new[]
        {
            new[] { Track(124, 120), Track(128, 120) },
            new[] { Track(128, 120, camelot: "8A"), Track(128, 120, camelot: "3B") },
            new[] { Track(128, 120), Track(128, 40), Track(128, 120) },
            new[] { Track(100, 120), Track(128, 120), Track(124, 120, confident: false) },
        };
        foreach (var set in sets)
            foreach (var o in new[] { new BlendOptions(), new BlendOptions(Bars: 32, BassSwap: false), new BlendOptions(Bars: 8) })
            {
                var a = BlendPlanner.Plan(set, o, Rate);
                var b = BlendPlanner.Plan(set, o with { DrumsFirst = true }, Rate);
                Assert.Equal(a.TotalFrames, b.TotalFrames);
                Assert.Equal(a.Tracks, b.Tracks);
                Assert.Equal(a.Transitions.Count, b.Transitions.Count);
                for (int i = 0; i < a.Transitions.Count; i++)
                {
                    var x = a.Transitions[i];
                    var y = b.Transitions[i];
                    Assert.Equal(x.BeatOutOffsets, y.BeatOutOffsets);
                    Assert.Equal(x with { BeatOutOffsets = y.BeatOutOffsets }, y with { DrumSwapBeat = null });
                }
            }
    }

    private static void AssertSamePlan(BlendPlan x, BlendPlan y)
    {
        Assert.Equal(x.TotalFrames, y.TotalFrames);
        Assert.Equal(x.Tracks, y.Tracks);
        Assert.Equal(x.Transitions.Count, y.Transitions.Count);
        for (int i = 0; i < x.Transitions.Count; i++)
        {
            var (a, b) = (x.Transitions[i], y.Transitions[i]);
            Assert.Equal(a.BeatOutOffsets, b.BeatOutOffsets);
            Assert.Equal(a with { BeatOutOffsets = b.BeatOutOffsets }, b);
        }
    }

    [Fact] // [AC-blend-stem-moves-12]
    public void PairBars_PerPairOverride()
    {
        var tracks = new[] { Track(180, 600), Track(180, 600), Track(180, 600) };
        var o = new BlendOptions(Bars: 16);
        var plan = BlendPlanner.Plan(tracks, o, Rate, new int?[] { 64, null });
        Assert.Equal(new[] { 64, 16 }, plan.Transitions.Select(t => t.Bars));
        Assert.Equal(new int?[] { 128, 32 }, plan.Transitions.Select(t => t.BassSwapBeat));
        Assert.Equal(new[] { 257, 65 }, plan.Transitions.Select(t => t.BeatOutOffsets.Count));
        AssertNoHeadTailOverlap(plan);
        var today = BlendPlanner.Plan(tracks, o, Rate);
        AssertSamePlan(today, BlendPlanner.Plan(tracks, o, Rate, null));
        AssertSamePlan(today, BlendPlanner.Plan(tracks, o, Rate, new int?[] { null, null }));
        AssertSamePlan(today, BlendPlanner.Plan(tracks, o, Rate, new int?[] { 16 }));   // a short list: the rest use o.Bars
    }

    [Fact] // [AC-blend-stem-moves-12] [EDGE-blend-stem-moves-24]
    public void PairBars_CapsAndHalvingStillApply()
    {
        var bars64 = new int?[] { 64 };
        var clash = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 600, camelot: "8A"), Track(128, 600, camelot: "3B") }, new BlendOptions(), Rate, bars64).Transitions);
        Assert.Equal(8, clash.Bars);
        Assert.Equal(TransitionReason.KeyClashShortened, clash.Reason);
        var phase = Assert.Single(BlendPlanner.Plan(new[] { Track(128, 600), Track(128, 600, ambiguous: true) }, new BlendOptions(), Rate, bars64).Transitions);
        Assert.Equal(8, phase.Bars);
        // 64 bars at 128 = 120 s a side: a 150 s middle song is halved
        var halved = BlendPlanner.Plan(new[] { Track(128, 600), Track(128, 150), Track(128, 600) }, new BlendOptions(), Rate, new int?[] { 64, 64 });
        Assert.All(halved.Transitions, t => Assert.True(t.Bars < 64));
        AssertNoHeadTailOverlap(halved);
        var cut = BlendPlanner.Plan(new[] { Track(128, 600), Track(128, 12), Track(128, 600) }, new BlendOptions(), Rate, new int?[] { 64, 64 });
        Assert.Contains(cut.Transitions, t => t.Mode == TransitionMode.Cut && t.Reason == TransitionReason.TooShort);
    }

    [Fact] // [EDGE-blend-stem-moves-3] [EDGE-blend-stem-moves-25]
    public void PairBars_NonBeatMatched_Unchanged()
    {
        foreach (var (tracks, o) in new[]
        {
            (new[] { Track(100, 300), Track(128, 300) }, new BlendOptions()),          // too far apart: a cut
            (new[] { Track(128, 300), Track(128, 300) }, new BlendOptions(BeatMatch: false)),
            (new[] { Track(128, 300, confident: false), Track(128, 300) }, new BlendOptions()),
        })
        {
            var today = BlendPlanner.Plan(tracks, o, Rate);
            Assert.NotEqual(TransitionMode.BeatMatched, Assert.Single(today.Transitions).Mode);
            AssertSamePlan(today, BlendPlanner.Plan(tracks, o, Rate, new int?[] { 64 }));
        }
    }

    [Fact] // [AC-blend-stem-moves-7] [EDGE-blend-stem-moves-27]
    public void TooLong_StillThrownByPlan()
    {
        // capped to 8 bars by the key clash: the estimate (64 bars) under-counts, the plan still refuses
        var tracks = new[] { Track(128, 1500, camelot: "8A"), Track(128, 1500, camelot: "3B"), Track(128, 1500, camelot: "8A") };
        var ex = Assert.Throws<BlendTooLongException>(() => BlendPlanner.Plan(tracks, new BlendOptions(), Rate, new int?[] { 64, 64 }));
        Assert.True(ex.Length > BlendPlanner.MaxLength);
    }
}
