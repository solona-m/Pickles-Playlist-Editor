using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

public sealed class EnergyLibraryTests
{
    private static readonly OptionStatsNaming.Parts All = new(true, true, true, true);

    // Louder in every component as i grows, so song i ranks above song i-1.
    private static EnergyCached Song(int i) =>
        EnergyCached.Of(new EnergyFeatures(-30 + i, 0.5 + i * 0.3, 500 + i * 300, 0.01 + i * 0.03, 20 - i, 25 - i));

    private static Dictionary<string, EnergyCached> Library(int n) =>
        Enumerable.Range(0, n).ToDictionary(i => $"s{i}", Song);

    private static EnergyLibraryState Build(Dictionary<string, EnergyCached> lib, IReadOnlySet<string>? failed = null) =>
        EnergyLibrary.Build(lib.Keys, id => lib[id], _ => 120, failed);

    [Fact] // [EDGE-energy-score-36] [EDGE-energy-score-2]
    public void CoverageGate()
    {
        var lib = Library(10);
        Assert.True(Build(lib).CanTag);
        Assert.Equal(9, Build(lib).Needed);

        // 10 measured of 12: below 90% (needs 11), so no tags.
        lib["u1"] = EnergyCached.NotCached; lib["u2"] = EnergyCached.NotCached;
        var gated = Build(lib);
        Assert.False(gated.CanTag);
        Assert.False(gated.TooSmall);
        Assert.Equal(11, gated.Needed);
        Assert.Null(gated.ScoreOf("s9"));

        // A tried failure still not cached is left out of the total: 10 of 11 → needs 10.
        Assert.True(Build(lib, new HashSet<string> { "u1" }).CanTag);
        // Silent counts as measured.
        lib["u2"] = EnergyCached.Silent;
        Assert.True(Build(lib, new HashSet<string> { "u1" }).CanTag);
        // A tried failure whose energy is cached is not excluded.
        var withCachedFailure = Build(lib, new HashSet<string> { "u1", "s0" });
        Assert.Equal(1, withCachedFailure.Excluded);

        // Fewer than 10 ranked: too small, whatever the coverage.
        var small = Build(Library(9));
        Assert.True(small.TooSmall);
        Assert.False(small.CanTag);
        // Duplicate ids count once.
        Assert.Equal(10, EnergyLibrary.Build(lib.Keys.Concat(["s1", "s1"]).Where(k => k.StartsWith('s')), id => lib[id], _ => null).Total);
    }

    [Fact] // [EDGE-energy-score-36]
    public void StoppedRun_UntriedSongsStayInTotal()
    {
        // 3 tried failures, then 4 songs a stopped run never reached.
        var failed = new[] { "f1", "f2", "f3", "u1", "u2", "u3", "u4" };
        Assert.Equal(new[] { "f1", "f2", "f3" }, EnergyLibrary.TriedFailures(failed, 4));
        Assert.Equal(failed, EnergyLibrary.TriedFailures(failed, 0));
        Assert.Empty(EnergyLibrary.TriedFailures(failed, 99));

        // 10 measured + 40 never reached: the untried 40 keep coverage below 90%, so no tags.
        var lib = Library(10);
        var untried = Enumerable.Range(0, 40).Select(i => $"u{i}").ToList();
        foreach (var u in untried) lib[u] = EnergyCached.NotCached;
        var all = untried.ToList();
        Assert.False(Build(lib, EnergyLibrary.TriedFailures(all, all.Count).ToHashSet()).CanTag);
        Assert.True(Build(lib, all.ToHashSet()).CanTag); // what treating them as tried would have allowed
    }

    [Fact] // [EDGE-energy-score-36]
    public void Songs_SkipOffAndDefault()
    {
        Option O(string name, string rel) { var o = new Option { Name = name }; o.Files["sound/bpmloop.scd"] = rel; return o; }
        var songs = EnergyLibrary.Songs([O("Off", "a.scd"), O("default", "b.scd"), O("Song", "c.scd"), null, new Option { Name = "NoFile" }],
            @"C:\Mod", "sound/bpmloop.scd");
        Assert.Single(songs);
        Assert.EndsWith("c.scd", songs[0].Full);
    }

    [Fact] // [AC-energy-score-1] [EDGE-energy-score-17]
    public void ImportContext_CountingRules()
    {
        var lib = Library(9);
        var ctx = EnergyImportContext.FromLibrary(lib.Keys, id => lib[id], _ => 120);
        var a = new Option { Name = "A (120 BPM)" };
        ctx.Add(a, "new1", Song(20), 120);
        Assert.Equal(10, ctx.State().Ranking.Count);
        Assert.True(ctx.State().CanTag);

        // A failed import is tried and still uncached, so it is left out of the coverage total.
        var bad = new Option { Name = "Bad" };
        ctx.Failed(bad, "broken");
        var s = ctx.State();
        Assert.Equal(11, s.Total);
        Assert.Equal(1, s.Excluded);
        Assert.True(s.CanTag);

        Assert.Equal(1, ctx.ApplyTags(All));
        Assert.Equal("A [E10] (120 BPM)", a.Name);
        Assert.Equal("Bad", bad.Name);

        // A reused file already in the library is replaced, not counted twice.
        var ctx2 = EnergyImportContext.FromLibrary(lib.Keys, id => lib[id], _ => 120);
        ctx2.Add(new Option { Name = "Again" }, "s3", lib["s3"], 120);
        Assert.Equal(9, ctx2.State().Total);
        Assert.Equal(0, ctx2.ApplyTags(All)); // 9 ranked: too small, no tags

        // Energy off: nothing written.
        var ctx3 = EnergyImportContext.FromLibrary(lib.Keys, id => lib[id], _ => 120);
        var c = new Option { Name = "C" };
        ctx3.Add(c, "new3", Song(5), 120);
        Assert.Equal(0, ctx3.ApplyTags(All with { Energy = false }));
        Assert.Equal("C", c.Name);
    }

    [Fact] // [AC-energy-score-1] [EDGE-energy-score-17]
    public void ImportContext_BatchScoredAtEnd_OrderIndependent()
    {
        string Run(bool reverse)
        {
            var lib = Library(5);
            var ctx = EnergyImportContext.FromLibrary(lib.Keys, id => lib[id], _ => null);
            var opts = Enumerable.Range(0, 8).Select(i => (Opt: new Option { Name = $"N{i}" }, Id: $"n{i}", E: Song(i * 2))).ToList();
            if (reverse) opts.Reverse();
            foreach (var (opt, id, e) in opts) ctx.Add(opt, id, e, null);
            ctx.ApplyTags(All);
            return string.Join("|", opts.OrderBy(o => o.Id).Select(o => o.Opt.Name));
        }
        string forward = Run(false);
        Assert.Equal(forward, Run(true));
        Assert.Contains("[E", forward);
        // The first imported songs are ranked against the whole batch, not the library before them.
        Assert.StartsWith("N0 [E1]", forward);
    }

    [Fact] // [AC-energy-score-2]
    public void ExpectedNames_AddsTagOnlyWhereMissing()
    {
        var plain = new StatsEntry("P", "a.scd", "a.scd", "Song (120 BPM)", false);
        var tagged = new StatsEntry("P", "b.scd", "b.scd", "Other [E2] (120 BPM)", false);
        foreach (var mode in new[] { StatsRenameMode.Additive, StatsRenameMode.Rebuild })
        {
            var names = StatsRename.ExpectedNames([plain, tagged], _ => new CachedStats(120, null, null, 8), All with { Key = false, Camelot = false, Length = false }, mode);
            Assert.Equal("Song [E8] (120 BPM)", names[plain]);
            Assert.Equal("Other [E2] (120 BPM)", names[tagged]);
        }
        var rerank = StatsRename.ExpectedNamesWithCounts([plain, tagged, new StatsEntry("P", "c.scd", "c.scd", "[E3] Hand (120 BPM)", false)],
            _ => new CachedStats(120, null, null, 8), All with { Key = false, Camelot = false, Length = false }, StatsRenameMode.RerankEnergy);
        Assert.Equal("Other [E8] (120 BPM)", rerank.Names[tagged]);
        Assert.Equal(1, rerank.KeptHandPlaced);
        // Energy alone still names a song (a song with only an energy score is not "empty").
        Assert.False(new CachedStats(null, null, null, 4).IsEmpty);
    }
}
