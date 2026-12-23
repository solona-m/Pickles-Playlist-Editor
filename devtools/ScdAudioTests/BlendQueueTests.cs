using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ScdAudioTests;

// Headless: the queue model and the compatible filter. Nothing here touches BPMDetector/KeyDetector (live caches).
public class BlendQueueTests
{
    private const string Root = @"E:\Mods\DJ";

    private static BlendSource S(string rel, string? name = null) => new(name ?? rel, "P", rel);

    private static void AssertNumbered(BlendQueue q) =>
        Assert.Equal(Enumerable.Range(1, q.Items.Count), q.Items.Select(i => i.Position));

    [Fact] // [AC-blend-queue-2] [EDGE-blend-queue-1]
    public void Add_AppendsInOrder_SkipsQueuedAndBatchRepeats()
    {
        var q = new BlendQueue();
        var first = q.Add(new[] { S("a.scd"), S("b.scd"), S("c.scd"), S("b.scd") }, Root);
        Assert.Equal(new[] { "a.scd", "b.scd", "c.scd" }, first.Select(i => i.Source.ScdRel));
        var more = q.Add(new[] { S("A.SCD"), S("d.scd") }, Root);
        Assert.Equal(new[] { "d.scd" }, more.Select(i => i.Source.ScdRel));
        Assert.Equal(new[] { "a.scd", "b.scd", "c.scd", "d.scd" }, q.Sources().Select(s => s.ScdRel));
        AssertNumbered(q);
    }

    [Fact] // [AC-blend-queue-2] [EDGE-blend-queue-21]
    public void Add_DedupesAcrossSeparatorsAndCase()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("sound/a.scd") }, Root);
        q.Add(new[] { S(@"SOUND\a.scd") }, Root);
        Assert.Single(q.Items);
    }

    [Fact] // [AC-blend-queue-4] [EDGE-blend-queue-1]
    public void Add_AllDuplicates_ReturnsEmpty()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a.scd"), S("b.scd") }, Root);
        int changed = 0;
        q.Changed += () => changed++;
        var added = q.Add(new[] { S("b.scd"), S("a.scd") }, Root);
        Assert.Empty(added);
        Assert.Equal(2, q.Items.Count);
        Assert.Equal(0, changed);
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-24]
    public void Changed_OncePerOwnOperation()
    {
        var q = new BlendQueue();
        int changed = 0;
        q.Changed += () => { changed++; AssertNumbered(q); };
        q.Add(Enumerable.Range(1, 5).Select(i => S($"s{i}.scd")), Root);
        Assert.Equal(1, changed);
        q.Remove(q.Items[1]);
        Assert.Equal(2, changed);
        Assert.True(q.Move(q.Items[0], +1));
        Assert.Equal(3, changed);
        q.Clear();
        Assert.Equal(4, changed);
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-15]
    public void ExternalDrag_RemoveAtThenInsert_RenumbersAndRaisesChanged()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b"), S("c"), S("d") }, Root);
        int changed = 0;
        q.Changed += () => { changed++; AssertNumbered(q); };
        var a = q.Items[0];
        q.Items.RemoveAt(0);   // what ListView's reorder does
        q.Items.Insert(2, a);
        Assert.Equal(new[] { "b", "c", "a", "d" }, q.Sources().Select(s => s.ScdRel));
        AssertNumbered(q);
        Assert.InRange(changed, 1, 2);
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-14]
    public void Move_SwapsNeighbours_AndRefusesEnds()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b"), S("c") }, Root);
        Assert.True(q.Move(q.Items[0], +1));
        Assert.Equal(new[] { "b", "a", "c" }, q.Sources().Select(s => s.ScdRel));
        Assert.True(q.Move(q.Items[2], -1));
        Assert.Equal(new[] { "b", "c", "a" }, q.Sources().Select(s => s.ScdRel));
        Assert.False(q.Move(q.Items[0], -1));
        Assert.False(q.Move(q.Items[2], +1));
        Assert.Equal(new[] { "b", "c", "a" }, q.Sources().Select(s => s.ScdRel));
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-15]
    public void Positions_RenumberOnAnyCollectionChange()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b"), S("c"), S("d") }, Root);
        q.Remove(q.Items[1]); AssertNumbered(q);
        q.Move(q.Items[0], +1); AssertNumbered(q);
        q.Items.Move(2, 0); AssertNumbered(q);
        var x = q.Items[0]; q.Items.RemoveAt(0); q.Items.Insert(1, x); AssertNumbered(q);
        q.Items.Insert(0, new BlendQueueItem(S("e"))); AssertNumbered(q);
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-16]
    public void Remove_And_Clear()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b") }, Root);
        q.Remove(q.Items[0]);
        Assert.Equal(new[] { "b" }, q.Sources().Select(s => s.ScdRel));
        q.Clear();
        Assert.Empty(q.Items);
        Assert.Null(q.ModRoot);
    }

    [Fact] // [AC-blend-queue-9] [EDGE-blend-queue-8]
    public void ResetIfModRootChanged_ClearsOnlyOnMismatch()
    {
        var q = new BlendQueue();
        Assert.False(q.ResetIfModRootChanged(@"E:\Other"));   // empty queue
        q.Add(new[] { S("a") }, Root);
        Assert.False(q.ResetIfModRootChanged(Root));
        Assert.Single(q.Items);
        Assert.True(q.ResetIfModRootChanged(@"E:\Other"));
        Assert.Empty(q.Items);
    }

    [Fact] // [AC-blend-queue-9] [EDGE-blend-queue-8]
    public void EmptiedQueue_RecordsTheNewRoot()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a") }, Root);
        q.Remove(q.Items[0]);
        q.Add(new[] { S("b") }, @"E:\Other");
        Assert.Equal(@"E:\Other", q.ModRoot);
        Assert.False(q.ResetIfModRootChanged(@"E:\Other"));
        Assert.Single(q.Items);
    }

    [Fact] // [EDGE-blend-queue-2]
    public void Add_SkipsBlankScdRel()
    {
        var q = new BlendQueue();
        int changed = 0;
        q.Changed += () => changed++;
        Assert.Empty(q.Add(new[] { S(""), S("  ") }, Root));
        Assert.Empty(q.Items);
        Assert.Null(q.ModRoot);
        Assert.Equal(0, changed);
        Assert.Single(q.Add(new[] { S(""), S("a") }, Root));
    }

    [Fact] // [AC-blend-queue-9] [EDGE-blend-queue-23]
    public void SameRoot_IgnoresCaseAndTrailingSeparator()
    {
        Assert.True(BlendQueue.SameRoot(@"E:\Mods\DJ", @"e:\mods\dj\"));
        Assert.True(BlendQueue.SameRoot(@"E:\Mods\DJ", "E:/Mods/DJ/"));
        Assert.False(BlendQueue.SameRoot(@"E:\Mods\DJ", @"E:\Mods\DJ2"));
    }

    [Fact] // [EDGE-blend-queue-10]
    public void Add_DedupesOnScdRelNotName()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("x.scd", "One"), S("x.scd", "Two") }, Root);
        Assert.Single(q.Items);
        Assert.Equal("One", q.Items[0].Source.DisplayName);
    }

    // ---- compatible filter ----

    [Fact] // [AC-blend-queue-3] [AC-blend-drag-9]
    public void FilterCompatible_SetsBeatMatchRange_AndCompatibleKeys()
    {
        var f = new SearchFilterState();
        Assert.True(f.FilterCompatible(128, "Am"));
        Assert.Equal((109, 147), (f.BpmMin, f.BpmMax));
        Assert.Equal("8A", f.PickedKey);
        Assert.Equal(new HashSet<string> { "8A", "7A", "9A", "8B" }, f.Keys.ToHashSet());
        Assert.True(f.Matches(113, "C", null));    // 8B
        Assert.False(f.Matches(148, "Am", null));
        Assert.False(f.Matches(108, "Am", null));
        Assert.False(f.Matches(128, "Bbm", null)); // 3A
    }

    [Fact] // [AC-blend-drag-9] [AC-blend-drag-12]
    public void FilterCompatible_UserPair_124Shows110()
    {
        var f = new SearchFilterState();
        Assert.True(f.FilterCompatible(124, null));
        Assert.Equal((106, 142), (f.BpmMin, f.BpmMax));
        Assert.True(f.Matches(110, null, null));
    }

    [Fact] // [AC-blend-drag-10] [EDGE-blend-drag-22]
    public void CompatibleBounds_EqualPlannerRule_Exhaustive()
    {
        for (int a = 40; a <= 170; a++)
        {
            var (lo, hi) = SearchFilterState.CompatibleBpmBounds(a);
            for (int b = 20; b <= 250; b++)
            {
                bool inRange = b >= lo && b <= hi;
                Assert.True(inRange == BlendPlanner.WithinBeatMatch((double)b / a), $"A={a} B={b}");
                if (inRange) Assert.Equal(1.0, BlendPlanner.FoldTempo(a, b).Multiplier);
            }
        }
        Assert.Equal((85, 115), SearchFilterState.CompatibleBpmBounds(100));
    }

    [Fact] // [AC-blend-drag-10]
    public void CompatibleBounds_FollowMaxTempoDiff()
    {
        Assert.Equal(0.15, BlendPlanner.MaxTempoDiff);
        Assert.Equal(15, SearchFilterState.CompatibleTempoPercent);
        Assert.Null(typeof(SearchFilterState).GetField("CompatibleBpmRange", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public));
        foreach (var file in Directory.GetFiles(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui"), "*.cs"))
            Assert.DoesNotContain("0.15", File.ReadAllText(file));
    }

    [Fact] // [EDGE-blend-drag-23]
    public void CompatibleBounds_Unclamped()
    {
        Assert.Equal((170, 230), SearchFilterState.CompatibleBpmBounds(200));
        Assert.Equal((17, 23), SearchFilterState.CompatibleBpmBounds(20));
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "SearchFilterState.cs"));
        int i = src.IndexOf("CompatibleBpmBounds(int bpm)", StringComparison.Ordinal);
        string body = src[i..src.IndexOf(";", i, StringComparison.Ordinal)];
        Assert.DoesNotContain("BpmFloor", body);
        Assert.DoesNotContain("BpmCeiling", body);
    }

    [Fact] // [EDGE-blend-drag-26]
    public void FilterCompatible_HalfDoubleLeftToUser()
    {
        var f = new SearchFilterState();
        f.FilterCompatible(124, null);
        Assert.False(f.HalfDoubleTime);
        Assert.False(f.Matches(62, null, null));
        var g = new SearchFilterState { HalfDoubleTime = true };
        g.FilterCompatible(124, null);
        Assert.True(g.HalfDoubleTime);
        Assert.True(g.Matches(62, null, null));
    }

    [Fact] // [AC-blend-queue-3] [EDGE-blend-queue-7]
    public void FilterCompatible_LeavesOtherFilters()
    {
        var f = new SearchFilterState();
        f.SetEnergyMin(3); f.SetEnergyMax(6);
        f.HalfDoubleTime = true;
        f.IncludeUnanalysed = true;
        f.SetBpmRange(60, 70);
        f.PickKey("1B");
        Assert.True(f.FilterCompatible(128, "Am"));
        Assert.Equal((3, 6), (f.EnergyMin, f.EnergyMax));
        Assert.True(f.HalfDoubleTime);
        Assert.True(f.IncludeUnanalysed);
        Assert.Equal((109, 147), (f.BpmMin, f.BpmMax));
        Assert.Equal("8A", f.PickedKey);
    }

    [Fact] // [AC-blend-queue-4] [EDGE-blend-queue-4] [EDGE-blend-drag-22] [EDGE-blend-drag-27]
    public void FilterCompatible_PartialStats()
    {
        var f = new SearchFilterState();
        f.PickKey("5B");
        Assert.True(f.FilterCompatible(100, null));
        Assert.Equal((85, 115), (f.BpmMin, f.BpmMax));
        Assert.Null(f.PickedKey); // the previous song's key doesn't linger [AC-ple-issue-batch-7]

        var g = new SearchFilterState();
        g.SetBpmRange(90, 100);
        Assert.True(g.FilterCompatible(null, "Am"));
        Assert.Equal("8A", g.PickedKey);
        Assert.Equal((SearchFilterState.BpmFloor, SearchFilterState.BpmCeiling), (g.BpmMin, g.BpmMax));
    }

    [Theory] // [AC-blend-queue-4] [EDGE-blend-queue-3] [AC-blend-queue-6] [EDGE-ple-issue-batch-11]
    [InlineData(null, null)]
    [InlineData(0, "garbage")]
    public void FilterCompatible_NoStats_ReturnsFalseNoChange(int? bpm, string? key)
    {
        var f = new SearchFilterState();
        f.SetBpmRange(90, 100);
        f.PickKey("2A");
        Assert.False(SearchFilterState.CanFilterCompatible(bpm, key));
        Assert.False(f.FilterCompatible(bpm, key));
        Assert.Equal((90, 100), (f.BpmMin, f.BpmMax));
        Assert.Equal("2A", f.PickedKey);
    }

    [Theory] // [EDGE-blend-queue-5] [EDGE-blend-drag-23]
    [InlineData(45, 40, 51)]
    [InlineData(165, 141, 170)]
    [InlineData(200, 170, 170)]
    [InlineData(20, 40, 40)]
    public void FilterCompatible_ClampsAtBounds_AndLegacyBpm(int bpm, int lo, int hi)
    {
        var f = new SearchFilterState();
        Assert.True(f.FilterCompatible(bpm, null));
        Assert.Equal((lo, hi), (f.BpmMin, f.BpmMax));
        Assert.True(f.BpmMin <= f.BpmMax);
    }

    [Fact] // [AC-blend-queue-3] [EDGE-blend-queue-26] [EDGE-blend-drag-23]
    public void FilterCompatible_NewRangeEntirelyAboveOrBelow()
    {
        var f = new SearchFilterState();
        f.FilterCompatible(128, null);
        f.FilterCompatible(170, null);
        Assert.Equal((145, 170), (f.BpmMin, f.BpmMax));
        f.FilterCompatible(50, null);
        Assert.Equal((43, 57), (f.BpmMin, f.BpmMax));
        var g = new SearchFilterState();
        g.SetBpmRange(40, 60);
        g.SetBpmRange(150, 160);
        Assert.Equal((150, 160), (g.BpmMin, g.BpmMax));
    }

    [Fact] // [EDGE-blend-queue-6]
    public void FilterCompatible_SameKeyTwice_StaysOn()
    {
        var f = new SearchFilterState();
        f.FilterCompatible(null, "Am");
        f.FilterCompatible(null, "Am");
        Assert.True(f.KeyActive);
        var g = new SearchFilterState();
        g.PickKey("8A");
        g.PickKey("8A");
        Assert.False(g.KeyActive); // the wheel toggles; the filter doesn't
    }

    private static readonly Handover Echo = new(null, default(StemMoves).With(Stem.Vocals, StemMove.EchoAtHalf));
    private static readonly Handover Long = new(64, default);

    [Fact] // [AC-blend-stem-moves-1] [AC-blend-stem-moves-6] [EDGE-blend-stem-moves-1] [EDGE-blend-stem-moves-11]
    public void PairAfter_TracksAdjacency()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b"), S("c") }, Root);
        Assert.Equal(("a", "b"), q.PairAfter(q.Items[0]));
        Assert.Null(q.PairAfter(q.Items[2]));
        Assert.Equal(new[] { true, true, false }, q.Items.Select(i => i.HasNext));
        q.Move(q.Items[2], -1); // a c b
        Assert.Equal(("a", "c"), q.PairAfter(q.Items[0]));
        Assert.Equal(new[] { true, true, false }, q.Items.Select(i => i.HasNext));
        Assert.False(q.HasNext(q.Items[2]));
        Assert.Null(q.PairAfter(new BlendQueueItem(S("x"))));
    }

    [Fact] // [AC-blend-stem-moves-6] [EDGE-blend-stem-moves-1]
    public void Handover_FollowsThePair()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b"), S("c") }, Root);
        Assert.True(q.SetHandoverAfter(q.Items[0], Echo));
        Assert.True(q.SetHandoverAfter(q.Items[1], Long));
        Assert.False(q.SetHandoverAfter(q.Items[2], Echo)); // the last row has no handover
        q.Move(q.Items[0], 1);                               // b a c: a→b no longer adjacent
        Assert.Equal(default, q.HandoverAfter(q.Items[0]));
        Assert.Empty(q.Handovers());
        Assert.Equal(new int?[] { null, null }, q.PairBars());
        q.Move(q.Items[1], -1);                              // a b c again: both come back
        Assert.Equal(Echo, q.HandoverAfter(q.Items[0]));
        Assert.Equal(Long, q.HandoverAfter(q.Items[1]));
        Assert.Equal(2, q.Handovers().Count);
        Assert.Equal(new int?[] { null, 64 }, q.PairBars());
    }

    [Fact] // [AC-blend-stem-moves-6] [EDGE-blend-stem-moves-18]
    public void Clear_And_ModRootReset_DropHandovers()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b") }, Root);
        q.SetHandoverAfter(q.Items[0], Echo);
        q.Clear();
        q.Add(new[] { S("a"), S("b") }, Root);
        Assert.Equal(default, q.HandoverAfter(q.Items[0]));
        q.SetHandoverAfter(q.Items[0], Echo);
        Assert.True(q.ResetIfModRootChanged(@"E:\Other"));
        q.Add(new[] { S("a"), S("b") }, @"E:\Other");
        Assert.Equal(default, q.HandoverAfter(q.Items[0]));
    }

    [Fact] // [AC-blend-stem-moves-6] [EDGE-blend-stem-moves-18]
    public void EmptiedQueue_DropsHandovers()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b") }, Root);
        q.SetHandoverAfter(q.Items[0], Echo);
        q.Remove(q.Items[1]);
        q.Add(new[] { S("b") }, Root);                       // still non-empty in between: kept
        Assert.Equal(Echo, q.HandoverAfter(q.Items[0]));
        q.Remove(q.Items[0]);
        q.Remove(q.Items[0]);                                // empty
        q.Add(new[] { S("a"), S("b") }, Root);
        Assert.Equal(default, q.HandoverAfter(q.Items[0]));
    }

    [Fact] // [AC-blend-stem-moves-6]
    public void MixedCaseLookup()
    {
        var q = new BlendQueue();
        q.Add(new[] { S(@"Music\A.scd"), S(@"music/b.SCD") }, Root);
        q.SetHandoverAfter(q.Items[0], Echo);
        var snap = q.Handovers();
        Assert.True(snap.ContainsKey((@"MUSIC\a.SCD", @"music\B.scd")));      // keys are ModPath.Key, matched ignoring case
        Assert.Equal(Echo, q.HandoverAfter(q.Items[0]));
    }

    [Fact] // [EDGE-blend-stem-moves-13]
    public void SetDefault_RemovesEntry_ChangedOnlyOnChange()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b") }, Root);
        int changed = 0;
        q.Changed += () => changed++;
        q.SetHandoverAfter(q.Items[0], Echo);
        Assert.Equal(1, changed);
        q.SetHandoverAfter(q.Items[0], Echo);
        Assert.Equal(1, changed);                            // unchanged: no signal
        q.SetHandoverAfter(q.Items[0], Echo with { Bars = 16 });
        Assert.Equal(2, changed);
        q.SetHandoverAfter(q.Items[0], default);
        Assert.Equal(3, changed);
        Assert.Empty(q.Handovers());
        q.SetHandoverAfter(q.Items[0], new Handover(null, new StemMoves(StemMove.Auto, StemMove.Auto, StemMove.Auto, StemMove.Auto)));
        Assert.Equal(3, changed);                            // all Auto is the default
    }

    [Fact] // [EDGE-blend-stem-moves-10]
    public void Handovers_SnapshotIndependent()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("a"), S("b") }, Root);
        q.SetHandoverAfter(q.Items[0], Echo);
        var snap = q.Handovers();
        q.SetHandoverAfter(q.Items[0], Long);
        q.Clear();
        Assert.Equal(Echo, Assert.Single(snap).Value);
    }

    private static string Full(string rel) => Path.Combine(Root, rel);

    [Fact] // [AC-ple-issue-batch-13] [EDGE-ple-issue-batch-22] [EDGE-ple-issue-batch-24]
    public void Remap_FollowsMovedFile_WithHandovers_AndRollsBack()
    {
        var q = new BlendQueue();
        q.Add(new[] { S(@"old\a.scd"), S("b.scd"), S("c.scd") }, Root);
        q.SetHandoverAfter(q.Items[0], new Handover { Bars = 8 });
        q.SetHandoverAfter(q.Items[1], new Handover { Bars = 32 });
        Assert.True(q.Remap(Full(@"old\a.scd"), Full(@"new\a_1.scd")));
        Assert.Equal(@"new\a_1.scd", q.Items[0].Source.ScdRel);
        Assert.Equal(new int?[] { 8, 32 }, q.PairBars());
        Assert.True(q.Remap(Full(@"new\a_1.scd"), Full(@"old\a.scd")));
        Assert.Equal(@"old\a.scd", q.Items[0].Source.ScdRel);
        Assert.Equal(8, q.PairBars()[0]);
    }

    [Fact] // [EDGE-ple-issue-batch-23] [EDGE-ple-issue-batch-40]
    public void Remap_CaseAndSlashMatch_UnrelatedRaisesNothing()
    {
        var q = new BlendQueue();
        q.Add(new[] { S("Sound/A.scd"), S("b.scd") }, Root);
        int changed = 0;
        q.Changed += () => changed++;
        Assert.False(q.Remap(Full("x.scd"), Full("y.scd")));
        Assert.False(q.Remap(@"E:\Other\b.scd", @"E:\Other\c.scd"));
        Assert.Equal(0, changed);
        Assert.True(q.Remap("e:/mods/dj/sound/a.SCD", Full(@"z\a.scd")));
        Assert.Equal(1, changed);
        Assert.Equal(new[] { @"z\a.scd", "b.scd" }, q.Sources().Select(s => s.ScdRel));
    }

    [Fact] // [EDGE-ple-issue-batch-37]
    public void SongFileMoves_ThrowingHandler_Swallowed()
    {
        Action<string, string> bad = (_, _) => throw new InvalidOperationException("x");
        Pickles_Playlist_Editor.Utils.SongFileMoves.Moved += bad;
        try { Pickles_Playlist_Editor.Utils.SongFileMoves.Report(@"C:\none\a.scd", @"C:\none\b.scd"); }
        finally { Pickles_Playlist_Editor.Utils.SongFileMoves.Moved -= bad; }
    }
}
