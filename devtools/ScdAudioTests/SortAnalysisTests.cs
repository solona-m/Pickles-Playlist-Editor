using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

[Collection("stats-timing")]
public class SortAnalysisTests
{
    private static Option Song(string name, string rel)
    {
        var o = new Option { Name = name };
        if (rel.Length > 0) o.Files["sound/bpmloop.scd"] = rel;
        return o;
    }

    private static string RelOf(Option o) => o.Files.Count == 0 ? "" : o.Files.Values.First();

    private static Playlist Pl(params Option[] songs) => new() { Name = "p", Options = songs.ToList() };

    private static List<string> Names(IEnumerable<Option> songs) => songs.Select(o => o.Name).ToList();

    [Fact] // [AC-gh-19-sort-analysis-2] [EDGE-gh-19-sort-analysis-4]
    public void OrderByBpm_AscendingDescending_StableTies_ZeroLowest()
    {
        var bpm = new Dictionary<string, int> { ["a"] = 120, ["b"] = 0, ["c"] = 90, ["d"] = 120, ["e"] = 150 };
        var songs = bpm.Keys.Select(k => Song(k, k)).ToList();
        Assert.Equal(new[] { "b", "c", "a", "d", "e" }, Names(Playlist.OrderByBpm(songs, o => bpm[o.Name], SortDirection.Ascending)));
        Assert.Equal(new[] { "e", "a", "d", "c", "b" }, Names(Playlist.OrderByBpm(songs, o => bpm[o.Name], SortDirection.Descending)));
    }

    [Fact] // [AC-gh-19-sort-analysis-2] [EDGE-gh-19-sort-analysis-4] [EDGE-gh-19-sort-analysis-18]
    public void OrderByBpmZigZag_FastSlowAlternation_UnknownsParkedLast()
    {
        var bpm = new Dictionary<string, int> { ["u1"] = 0, ["a"] = 100, ["b"] = 140, ["u2"] = -1, ["c"] = 80, ["d"] = 120, ["e"] = 160 };
        var songs = bpm.Keys.Select(k => Song(k, k)).ToList();
        // Pre-change algorithm: sorted 80,100,120,140,160; Descending opens high.
        Assert.Equal(new[] { "e", "c", "b", "a", "d", "u1", "u2" },
            Names(Playlist.OrderByBpmZigZag(songs, o => bpm[o.Name], SortDirection.Descending)));
        Assert.Equal(new[] { "c", "e", "a", "b", "d", "u1", "u2" },
            Names(Playlist.OrderByBpmZigZag(songs, o => bpm[o.Name], SortDirection.Ascending)));
    }

    [Fact] // [AC-gh-19-sort-analysis-2] [EDGE-gh-19-sort-analysis-4] [EDGE-gh-19-sort-analysis-18]
    public void OrderByCamelot_WheelOrder_UnknownNullEmptyLast_BothDirections()
    {
        var key = new Dictionary<string, string?> { ["n"] = null, ["x"] = "C", ["e"] = "", ["y"] = "F#m", ["bad"] = "zz", ["z"] = "A Minor" };
        var songs = key.Keys.Select(k => Song(k, k)).ToList();
        var known = new[] { "x", "y", "z" }.OrderBy(k => Camelot.SortIndex(key[k])).ToList();
        var asc = Names(Playlist.OrderByCamelot(songs, o => key[o.Name], SortDirection.Ascending));
        var desc = Names(Playlist.OrderByCamelot(songs, o => key[o.Name], SortDirection.Descending));
        Assert.Equal(known.Concat(new[] { "n", "e", "bad" }), asc);
        Assert.Equal(Enumerable.Reverse(known).Concat(new[] { "n", "e", "bad" }), desc);
    }

    [Fact] // [EDGE-gh-19-sort-analysis-2] [EDGE-gh-19-sort-analysis-3] [EDGE-gh-19-sort-analysis-19]
    public void UncachedRels_DistinctFirstSeen_AcrossPlaylists_SkipsOffAndEmpty()
    {
        var p1 = Pl(Song("off", "o.scd"), Song("A", "a.scd"), Song("B", "b.scd"), Song("A2", "a.scd"), Song("Empty", ""));
        var p2 = Pl(Song("C", "c.scd"), Song("B2", "b.scd"));
        var probed = new List<string>();
        var result = SortAnalysis.UncachedRels(new[] { p1, p2 }, RelOf, rel => { probed.Add(rel); return false; });
        Assert.Equal(new[] { "a.scd", "b.scd", "c.scd" }, result);
        Assert.Equal(new[] { "a.scd", "b.scd", "c.scd" }, probed);
    }

    [Fact] // [AC-gh-19-sort-analysis-2] [EDGE-gh-19-sort-analysis-22]
    public void UncachedRels_DefaultOptionWithScd_IsIncluded()
    {
        var p = Pl(Song("Default", "d.scd"), Song("DEFAULT", "d2.scd"), Song("Default", ""));
        Assert.Equal(new[] { "d.scd", "d2.scd" }, SortAnalysis.UncachedRels(new[] { p }, RelOf, _ => false));
    }

    [Fact] // [AC-gh-19-sort-analysis-3] [EDGE-gh-19-sort-analysis-1]
    public void UncachedRels_AllSkipped_IsEmpty()
    {
        var p = Pl(Song("A", "a.scd"), Song("B", "b.scd"));
        Assert.Empty(SortAnalysis.UncachedRels(new[] { p }, RelOf, _ => true));
    }

    [Fact] // [EDGE-gh-19-sort-analysis-13] [EDGE-gh-19-sort-analysis-24]
    public void UncachedRels_NoPlaylistsOrNullOptions_IsEmpty()
    {
        Assert.Empty(SortAnalysis.UncachedRels(Array.Empty<Playlist>(), RelOf, _ => false));
        Assert.Empty(SortAnalysis.UncachedRels(new[] { new Playlist { Name = "n", Options = null! }, Pl() }, RelOf, _ => false));
        var nullName = Song("x", "x.scd");
        nullName.Name = null!;
        var odd = new Playlist { Name = "o", Options = new List<Option> { null!, nullName } };
        Assert.Empty(SortAnalysis.UncachedRels(new[] { odd }, RelOf, _ => false));
        var mixed = new Playlist { Name = "m", Options = new List<Option> { null!, nullName, Song("A", "a.scd") } };
        Assert.Equal(new[] { "a.scd" }, SortAnalysis.UncachedRels(new[] { mixed }, RelOf, _ => false));
    }

    [Fact] // [AC-gh-19-sort-analysis-9] [EDGE-gh-19-sort-analysis-20] [EDGE-gh-19-sort-analysis-23]
    public void SortFailureMemory_RemembersPerStat_ResetsOnModKey()
    {
        var m = new SortFailureMemory();
        Assert.Equal(new[] { "a", "b" }, m.Remember("m1", SortStat.Bpm, new[] { "a", "b" }));
        Assert.True(m.Contains("m1", SortStat.Bpm, "a"));
        Assert.False(m.Contains("m1", SortStat.Key, "a"));
        Assert.False(m.Contains("m1", SortStat.Bpm, "A")); // exact
        Assert.Equal(new[] { "c" }, m.Remember("m1", SortStat.Bpm, new[] { "a", "c" }));
        Assert.False(m.Contains("m2", SortStat.Bpm, "a"));
        Assert.False(m.Contains("m1", SortStat.Bpm, "a")); // cleared by the mod change
        Assert.Equal(new[] { "x" }, m.Remember("m3", SortStat.Key, new[] { "x" }));
        Assert.True(m.Contains("m3", SortStat.Key, "x"));
    }

    [Fact] // [AC-gh-19-sort-analysis-9] [EDGE-gh-19-sort-analysis-20]
    public void UncachedRels_WithFailureMemoryPredicate_SkipsRemembered_ButCachedWinsFirst()
    {
        var m = new SortFailureMemory();
        m.Remember("m", SortStat.Bpm, new[] { "bad.scd" });
        var cached = new HashSet<string> { "done.scd" };
        var p = Pl(Song("A", "bad.scd"), Song("B", "new.scd"), Song("C", "done.scd"));
        var result = SortAnalysis.UncachedRels(new[] { p }, RelOf, rel => cached.Contains(rel) || m.Contains("m", SortStat.Bpm, rel));
        Assert.Equal(new[] { "new.scd" }, result);
    }

    [Fact] // [AC-gh-19-sort-analysis-4] [AC-gh-19-sort-analysis-9] [EDGE-gh-19-sort-analysis-5]
    public void TriedFailures_DropsUntriedTail()
    {
        var failed = new[] { "bad", "hung", "n1", "n2" };
        Assert.Equal(new[] { "bad", "hung" }, SortAnalysis.TriedFailures(failed, 2));
        Assert.Equal(failed, SortAnalysis.TriedFailures(failed, 0));
        Assert.Empty(SortAnalysis.TriedFailures(failed, 9));
        Assert.Equal(failed, SortAnalysis.TriedFailures(failed, -1));
    }

    [Fact] // [EDGE-gh-19-sort-analysis-5]
    public void SortLimits_SixtySecondTimeout_StopAfterOne()
    {
        Assert.Equal(new StatsDetectLimits(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), 1), SortAnalysis.Limits);
    }

    [Fact] // [AC-gh-19-sort-analysis-4] [EDGE-gh-19-sort-analysis-5]
    public async Task Loop_StopAfterOneTimeout_RestReportedFailed_TimedOutNoted()
    {
        using var block = new ManualResetEventSlim(false);
        var attempted = new List<string>();
        var notes = new List<(string Rel, StatsSongNote Kind)>();
        int skipped = -1;
        try
        {
            var failed = await StatsDetectLoop.RunAsync(new[] { "a", "b", "c" },
                rel => { lock (attempted) attempted.Add(rel); block.Wait(5000); return true; },
                () => true, _ => Task.CompletedTask, new LibraryReadGate(), CancellationToken.None, null,
                new StatsDetectLimits(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(400), 1),
                new StatsDetectHooks(Note: (rel, _, kind) => notes.Add((rel, kind)), Stopped: s => skipped = s.Skipped));
            Assert.Equal(new[] { "a", "b", "c" }, failed);
            lock (attempted) Assert.Equal(new[] { "a" }, attempted);
            Assert.Contains(("a", StatsSongNote.TimedOut), notes);
            Assert.Equal(2, skipped);
            Assert.Equal(new[] { "a" }, SortAnalysis.TriedFailures(failed, skipped));
        }
        finally { block.Set(); }
    }

    [Fact] // [AC-gh-19-sort-analysis-1] [EDGE-gh-19-sort-analysis-16]
    public async Task ForegroundPriority_DetectRunsOffCallerThread_OutsideBackgroundMode()
    {
        int caller = Environment.CurrentManagedThreadId;
        var seen = new List<(int Thread, bool Background)>();
        bool Probe(string _) { lock (seen) seen.Add((Environment.CurrentManagedThreadId, ThreadPriorityScope.IsBackgroundMode)); return true; }

        await StatsDetectLoop.RunAsync(new[] { "control" }, Probe, () => true, _ => Task.CompletedTask, new LibraryReadGate(), CancellationToken.None);
        bool backgroundAvailable = seen[0].Background; // background mode can be refused; then only the thread is checked
        await StatsDetectLoop.RunAsync(new[] { "sort" }, SortAnalysis.ForegroundPriority(Probe), () => true, _ => Task.CompletedTask,
            new LibraryReadGate(), CancellationToken.None);

        Assert.NotEqual(caller, seen[1].Thread);
        Assert.False(seen[1].Background);
        if (backgroundAvailable) Assert.True(seen[0].Background);
    }

    [Fact] // [AC-gh-19-sort-analysis-7] [EDGE-gh-19-sort-analysis-9] [EDGE-gh-19-sort-analysis-21]
    public async Task Loop_CancelledToken_ThrowsWithoutDetecting()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        int calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StatsDetectLoop.RunAsync(new[] { "a" },
            _ => { calls++; return true; }, () => true, _ => Task.CompletedTask, new LibraryReadGate(), cts.Token));
        Assert.Equal(0, calls);
    }

    [Fact] // [AC-gh-19-sort-analysis-8]
    public void SortKeys_InAllSevenLocales()
    {
        var dirs = Directory.GetDirectories(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings"));
        Assert.Equal(7, dirs.Length);
        Dictionary<string, string> Values(string d) => XDocument.Load(Path.Combine(d, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "");
        var en = Values(dirs.Single(d => d.EndsWith("en-US")));
        Assert.Equal("Analysing songs for sorting {0}/{1}...", en["Prog_SortAnalysingCount"]);
        Assert.Equal("{0} song(s) could not be read and were sorted as unknown.", en["Sort_SongsNotAnalysed"]);
        foreach (var d in dirs)
        {
            var v = Values(d);
            foreach (var key in new[] { "Prog_SortAnalysingCount", "Sort_SongsNotAnalysed" })
            {
                Assert.True(v.TryGetValue(key, out var s) && s.Length > 0, $"{Path.GetFileName(d)} lacks {key}");
                if (!d.EndsWith("en-US")) Assert.NotEqual(en[key], s);
            }
            Assert.Single(Regex.Matches(v["Prog_SortAnalysingCount"], @"\{0\}"));
            Assert.Single(Regex.Matches(v["Prog_SortAnalysingCount"], @"\{1\}"));
            Assert.Single(Regex.Matches(v["Sort_SongsNotAnalysed"], @"\{0\}"));
        }
    }
}

public class SortAnalysisWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        int open = src.IndexOf('{', i), depth = 0;
        for (int j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src[i..(j + 1)];
        }
        return src[i..];
    }

    private static int At(string s, string needle, int from = 0)
    {
        int i = s.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static int Count(string s, string needle) => Regex.Matches(s, Regex.Escape(needle)).Count;

    private static string Main() => Src("ui/MainWindow.cs");
    private static string SortMethod() => Method(Main(), "private async Task SortWithAnalysisAsync(SortStat stat, Action<Playlist> reorder)");

    [Fact] // [AC-gh-19-sort-analysis-1] [AC-gh-19-sort-analysis-5] [EDGE-gh-19-sort-analysis-6] [EDGE-gh-19-sort-analysis-17]
    public void SortHandlers_GuardFirst_ThenToggle_ThenSortWithAnalysis()
    {
        const string guard = "if (_sortAnalysisRunning) return;";
        foreach (var (sig, field, call) in new[]
        {
            ("private void SortByBPM_Click", "_currentSortDirection = direction", "SortWithAnalysisAsync(SortStat.Bpm, pl => pl.Sort(direction))"),
            ("private void SortByBPMZigZag_Click", "_zigZagSortDirection = direction", "SortWithAnalysisAsync(SortStat.Bpm, pl => pl.SortByBpmZigZag(direction))"),
            ("private void SortByCamelot_Click", "_currentSortDirection = direction", "SortWithAnalysisAsync(SortStat.Key, pl => pl.SortByCamelot(direction))"),
        })
        {
            string h = Method(Main(), sig);
            Assert.True(At(h, guard) < At(h, "var direction"), sig);
            Assert.True(At(h, field) < At(h, call), sig);
            Assert.DoesNotContain("RunPlaylistReorder", h);
        }
        foreach (var sig in new[] { "private void ShuffleButton_Click", "private void SortByName_Click" })
        {
            string h = Method(Main(), sig);
            Assert.True(At(h, guard) < At(h, "RunPlaylistReorder("), sig);
        }
        string ai = Method(Src("ui/MainWindow.AiScore.cs"), "private void SortByAi_Click");
        Assert.True(At(ai, guard) < At(ai, "_aiSortDirection"));
    }

    [Fact] // [AC-gh-19-sort-analysis-3] [EDGE-gh-19-sort-analysis-1] [EDGE-gh-19-sort-analysis-21]
    public void SortWithAnalysis_ExitPendingAndCachedPaths_SynchronousBeforeFirstAwait()
    {
        string m = SortMethod();
        int exit = At(m, "if (_closingCts.IsCancellationRequested)");
        Assert.True(exit < At(m, "Sort: exit pending; sorting from cache only"));
        Assert.True(At(m, "RunPlaylistReorder(names, reorder);", exit) < At(m, "UncachedRels("));
        int cached = At(m, "if (toDetect.Count == 0) { RunPlaylistReorder(names, reorder); return; }");
        Assert.True(At(m, "UncachedRels(") < cached);
        Assert.True(cached < At(m, "await "));
        Assert.True(cached < At(m, "SetProgressBarText"));
    }

    [Fact] // [AC-gh-19-sort-analysis-1] [AC-gh-19-sort-analysis-2] [EDGE-gh-19-sort-analysis-12] [EDGE-gh-19-sort-analysis-14] [EDGE-gh-19-sort-analysis-19]
    public void SortWithAnalysis_Order_FlagOverlayLoopClearSort_NameSnapshotOnly()
    {
        string m = SortMethod();
        int flag = At(m, "_sortAnalysisRunning = true");
        int text = At(m, "SetProgressBarText(AppStrings.ProgSortAnalysing(");
        int loop = At(m, "await StatsDetectLoop.RunAsync(");
        int fin = At(m, "finally", loop);
        int clear = At(m, "ClearProgressDisplay()", fin);
        int sort = At(m, "RunPlaylistReorder(names, reorder);", clear);
        Assert.True(flag < text && text < loop && loop < fin && fin < clear && clear < sort);
        Assert.True(flag < At(m, "await ")); // set synchronously, so a second click is refused
        Assert.True(At(m, "try", At(m, "if (toDetect.Count == 0)")) < flag); // inside the try its finally resets
        Assert.Contains("Math.Min(99,", m);
        Assert.Contains("SortAnalysis.Detector(stat)", m);
        Assert.Equal(1, Count(m, "SelectedPlaylistNames()"));
        Assert.True(At(m, "SelectedPlaylistNames()") < At(m, "await "));
        Assert.DoesNotContain("SelectedNodes(", m);
        Assert.DoesNotContain("ConfigureAwait(false)", m);
    }

    [Fact] // [AC-gh-19-sort-analysis-6] [AC-gh-19-sort-analysis-7] [EDGE-gh-19-sort-analysis-7] [EDGE-gh-19-sort-analysis-8]
    public void SortWithAnalysis_DedicatedGate_ClosingToken_SortLimits_ForegroundIdle()
    {
        string m = SortMethod();
        foreach (var s in new[] { "_sortReadGate", "_closingCts.Token", "SortAnalysis.Limits", "() => true", "new StatsDetectHooks(Note:" })
            Assert.Contains(s, m);
        Assert.DoesNotContain("LibraryReadGate.Shared", m);
        Assert.Contains("private readonly LibraryReadGate _sortReadGate = new();", Main());
        string stats = Src("ui/MainWindow.Stats.cs");
        Assert.Contains("_busyOverlayVisible", Method(stats, "private bool IsForegroundBusy"));
        string run = Method(stats, "private async Task RunStatsPassAsync");
        Assert.Contains("() => !IsForegroundBusy()", run);
        Assert.Contains("WaitUntilIdleAsync", run);
    }

    [Fact] // [AC-gh-19-sort-analysis-7] [EDGE-gh-19-sort-analysis-9] [EDGE-gh-19-sort-analysis-10] [EDGE-gh-19-sort-analysis-15]
    public void SortWithAnalysis_CancelAndErrorPaths_NeverSort()
    {
        string m = SortMethod();
        int loop = At(m, "await StatsDetectLoop.RunAsync(");
        Assert.Contains("catch (OperationCanceledException) { return; }", m);
        int fin = At(m, "finally", loop);
        string finBlock = m[fin..At(m, "if (_closingCts.IsCancellationRequested) return;", fin)];
        Assert.Contains("_sortAnalysisRunning = false", finBlock);
        Assert.True(At(finBlock, "try") < At(finBlock, "ClearProgressDisplay()"));
        int post = At(m, "if (_closingCts.IsCancellationRequested) return;", fin);
        Assert.True(post < At(m, "RunPlaylistReorder(names, reorder);", post));
        Assert.Contains("Logger.LogError(\"Sort failed: {Error}\", ex)", m);
    }

    [Fact] // [AC-gh-19-sort-analysis-4] [AC-gh-19-sort-analysis-9] [EDGE-gh-19-sort-analysis-4] [EDGE-gh-19-sort-analysis-5] [EDGE-gh-19-sort-analysis-20]
    public void SortWithAnalysis_RememberTriedFailures_ThenSort_ThenNoticeThisRunOnly()
    {
        string m = SortMethod();
        int post = At(m, "if (_closingCts.IsCancellationRequested) return;", At(m, "await StatsDetectLoop.RunAsync("));
        int tried = At(m, "var tried = SortAnalysis.TriedFailures(failed, skipped);", post);
        int remember = At(m, "_sortFailures.Remember(modKey, stat, tried)", tried);
        int sort = At(m, "RunPlaylistReorder(names, reorder);", remember);
        int notice = At(m, "if (tried.Count > 0) ShowStatusNotice(AppStrings.SortSongsNotAnalysed(tried.Count));", sort);
        Assert.True(post < tried && tried < remember && remember < sort && sort < notice);
        Assert.Contains("Stopped: stop => skipped = stop.Skipped", m);
        Assert.DoesNotContain("Remember(modKey, stat, failed)", m);
        Assert.DoesNotContain("SortSongsNotAnalysed(failed.Count)", m);
        Assert.Contains("if (skipped > 0)", m);
        Assert.Contains("SortAnalysis.IsCached(stat, rel) || _sortFailures.Contains(modKey, stat, rel)", m);
        Assert.True(At(m, "string modKey = ModKey();") < At(m, "UncachedRels("));
    }

    [Fact] // [AC-gh-19-sort-analysis-2] [AC-gh-19-sort-analysis-4] [EDGE-gh-19-sort-analysis-4]
    public void PlaylistSorts_CacheOnly_NoDetectorCalls()
    {
        string pl = Src("Playlist.cs");
        foreach (var (sig, helper, cache) in new[]
        {
            ("internal void Sort(SortDirection direction)", "OrderByBpm(", "CachedBpm"),
            ("internal void SortByBpmZigZag(SortDirection direction)", "OrderByBpmZigZag(", "CachedBpm"),
            ("internal void SortByCamelot(SortDirection direction)", "OrderByCamelot(", "TryGetCachedKey"),
        })
        {
            string s = Method(pl, sig);
            Assert.Contains(helper, s);
            Assert.Contains(cache, s);
            Assert.DoesNotContain("GetBPMFromSCD", s);
            Assert.DoesNotContain("GetKeyFromSCD", s);
        }
        Assert.Contains("BPMDetector.TryGetCachedBpm(GetScdPath(o))", Method(pl, "private static int CachedBpm(Option o)"));
        Assert.DoesNotContain("GetBPMFromSCD", Main());
        Assert.DoesNotContain("GetKeyFromSCD", Main());
    }

    [Fact] // [EDGE-gh-19-sort-analysis-11] [EDGE-gh-19-sort-analysis-12]
    public void RunPlaylistReorder_ByName_SkipsMissing_ReloadsOnFailure()
    {
        string byName = Method(Main(), "private void RunPlaylistReorder(IReadOnlyList<string> names, Action<Playlist> reorder)");
        Assert.Contains("if (!Playlists.TryGetValue(name, out var pl)) continue;", byName);
        Assert.True(At(byName, "Playlists = Playlist.GetAll();") < At(byName, "LoadPlaylists();"));
        Assert.Contains("=> RunPlaylistReorder(SelectedPlaylistNames(), reorder);", Main());
        Assert.Contains("n.Level == 1 && Playlists.ContainsKey(n.Name)", Method(Main(), "private List<string> SelectedPlaylistNames()"));
        Assert.DoesNotContain("Playlists[", SortMethod());
        Assert.Contains("Playlists.TryGetValue(n, out var p)", SortMethod());
    }

    [Fact] // [EDGE-gh-19-sort-analysis-16] [EDGE-gh-19-sort-analysis-17] [EDGE-gh-19-sort-analysis-18]
    public void SortAnalysis_AnalyseByStat_DetectorAtForegroundPriority()
    {
        string src = Src("Tools/SortAnalysis.cs");
        string analyse = Method(src, "public static bool Analyse(SortStat stat, string rel)");
        Assert.Equal(1, Count(analyse, "BPMDetector.GetBPMFromSCD(rel)"));
        Assert.Equal(1, Count(analyse, "KeyDetector.GetKeyFromSCD(rel)"));
        Assert.True(At(analyse, "SortStat.Bpm") < At(analyse, "GetBPMFromSCD") && At(analyse, "GetBPMFromSCD") < At(analyse, "GetKeyFromSCD"));
        Assert.Contains("ThreadPriorityScope.SuspendBackground()", Method(src, "public static Func<string, bool> ForegroundPriority"));
        string cached = Method(src, "public static bool IsCached(SortStat stat, string rel)");
        Assert.Contains("TryGetCachedBpm(rel).HasValue", cached);
        Assert.Contains("TryGetCachedKey(rel) != null", cached);
        Assert.Contains("return IsCached(stat, rel);", analyse); // false when nothing was cached: feeds the notice and the memory
    }

    [Fact] // [AC-gh-19-sort-analysis-5] [EDGE-gh-19-sort-analysis-6]
    public void BusyOverlay_DisablesCommandBar_ForKeyboard()
    {
        Assert.Contains("<CommandBar x:Name=\"MainCommandBar\"", Src("ui/MainWindow.xaml"));
        string set = Method(Src("ui/MainWindowCore.cs"), "private void SetBusyOverlayVisible(bool visible)");
        Assert.Contains("MainCommandBar.IsEnabled = !visible;", set);
        string revert = Method(Src("ui/MainWindow.ModFolderNotices.cs"), "private async void RevertUndoButton_Click");
        Assert.True(At(revert, "_busyOverlayVisible) return;") < At(revert, "_pendingRevert = null;"));
    }

    [Fact] // [AC-gh-19-sort-analysis-1]
    public void StatsFile_HasNoSortOrOverlayCalls()
    {
        string stats = Src("ui/MainWindow.Stats.cs");
        Assert.DoesNotContain("SortWithAnalysisAsync", stats);
        Assert.DoesNotContain("ProgSortAnalysing", stats);
    }

    [Fact] // [AC-ple-issue-batch-10] [EDGE-ple-issue-batch-15] [EDGE-ple-issue-batch-16]
    public void Sort_CancelButton_LinkedToken_NoReorder()
    {
        string m = SortMethod();
        Assert.True(At(m, "CreateLinkedTokenSource(_closingCts.Token)") < At(m, "ShowBusyCancel("));
        Assert.Contains("_sortReadGate, cts.Token,", m);
        int mine = At(m, "catch (OperationCanceledException) when (cts.IsCancellationRequested && !_closingCts.IsCancellationRequested)");
        Assert.True(mine < At(m, "catch (OperationCanceledException) { return; }"));
        int cleared = At(m, "ClearProgressDisplay()", mine);
        int closing = At(m, "if (_closingCts.IsCancellationRequested) return;", cleared);
        int cancelled = At(m, "if (cts.IsCancellationRequested)", closing); // read after the loop, so a cancel on the last song counts
        int undo = At(m, "_undoSortDirection?.Invoke();", cancelled);
        int notice = At(m, "ShowStatusNotice(AppStrings.Sort_Cancelled);", undo);
        Assert.True(At(m, "return;", notice) < At(m, "RunPlaylistReorder(names, reorder);", notice));
    }

    [Fact] // [EDGE-ple-issue-batch-17]
    public void Cancel_UndoesTheRightDirection()
    {
        foreach (var (sig, field) in new[] { ("private void SortByBPM_Click", "_currentSortDirection"),
                     ("private void SortByBPMZigZag_Click", "_zigZagSortDirection"), ("private void SortByCamelot_Click", "_currentSortDirection") })
        {
            string h = Method(Main(), sig);
            Assert.True(At(h, $"var before = {field};") < At(h, $"{field} = direction;"), sig);
            Assert.True(At(h, $"_undoSortDirection = () => {field} = before;") < At(h, "SortWithAnalysisAsync("), sig);
        }
    }
}
