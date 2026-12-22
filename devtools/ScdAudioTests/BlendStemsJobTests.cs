using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils.Blend;
using System.Security.Cryptography;
using VfxEditor.ScdFormat;
using Xunit;

namespace ScdAudioTests;

/// <summary>BlendJob with AI stems: when the resolver is asked, what each answer renders, progress and cleanup.</summary>
[Collection(BlendRenderCollection.Name)]
public sealed class BlendStemsJobTests : IDisposable
{
    private readonly AdpcmScdFixture fx = new();
    private readonly string _mod;

    public BlendStemsJobTests()
    {
        _mod = fx.PathFor("mod");
        Directory.CreateDirectory(Path.Combine(_mod, "Music"));
    }

    public void Dispose() => fx.Dispose();

    private sealed class SyncProgress : IProgress<BlendProgress>
    {
        public readonly List<BlendProgress> Reports = new();
        public Action<BlendProgress>? OnReport;
        public void Report(BlendProgress value) { lock (Reports) Reports.Add(value); OnReport?.Invoke(value); }
    }

    private BlendSource Song(string name, BlendTrack track)
    {
        string wav = track.WriteWav(fx.Dir, name);
        var scd = ScdFile.Import(wav, false);
        string rel = Path.Combine("Music", name + ".scd");
        using (var fs = File.Create(Path.Combine(_mod, rel)))
        using (var bw = new BinaryWriter(fs))
            scd.Write(bw);
        return new BlendSource(name, "pl", rel);
    }

    private List<BlendSource> Two() => [Song("a", new BlendTrack { Bpm = 124, Seconds = 40 }), Song("b", new BlendTrack { Bpm = 124, Seconds = 40, TickHz = 3000 })];

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static HashSet<string> JobDirs() =>
        Directory.Exists(BlendTemp.Root) ? Directory.GetDirectories(BlendTemp.Root).ToHashSet() : new HashSet<string>();

    private BlendRender Run(IReadOnlyList<BlendSource> sources, bool aiStems, Func<CancellationToken, StemsRequest>? resolve,
        Func<string, IStemSeparator>? factory = null, SyncProgress? p = null, CancellationToken ct = default, BlendOptions? o = null,
        long avail = long.MaxValue) =>
        BlendJob.Run(new BlendRequest("Mix", sources, o ?? new BlendOptions(Bars: 4, DrumsFirst: true), aiStems), _mod, p ?? new SyncProgress(), ct,
            _ => long.MaxValue, new LibraryReadGate(), resolve, factory ?? (_ => new FakeSeparator()), () => avail);

    private static Func<CancellationToken, StemsRequest> Answer(StemsFallback reason, string? path = null) => _ => new StemsRequest(path, reason);

    [Fact] // [AC-blend-ai-stems-1]
    public void Unticked_NoResolverNoSeparator_BytesEqualFallback()
    {
        var songs = Two();
        using var off = Run(songs, false, _ => throw new Xunit.Sdk.XunitException("resolver called"), _ => throw new Xunit.Sdk.XunitException("separator built"));
        Assert.Empty(off.StemTransitions);
        Assert.Equal(StemsFallback.None, off.StemsFallback);
        using var declined = Run(songs, true, Answer(StemsFallback.Declined));
        Assert.Equal(StemsFallback.Declined, declined.StemsFallback);
        Assert.Equal(Hash(off.Wav), Hash(declined.Wav)); // the fallback is today's engine, byte for byte
        // And the job without any stems arguments is the same render.
        using var plain = BlendJob.Run(new BlendRequest("Mix", songs, new BlendOptions(Bars: 4, DrumsFirst: true)), _mod, new SyncProgress(), default, _ => long.MaxValue, new LibraryReadGate());
        Assert.Equal(Hash(off.Wav), Hash(plain.Wav));
    }

    [Fact] // [AC-blend-ai-stems-2]
    public void ResolverCalledAfterPlan_OnlyWithBeatMatched()
    {
        var p = new SyncProgress();
        int calls = 0, reportsAtCall = -1;
        using var r = Run(Two(), true, _ => { calls++; reportsAtCall = p.Reports.Count; return new StemsRequest("m.onnx", StemsFallback.None); }, p: p);
        Assert.Equal(1, calls);
        Assert.Contains(p.Reports.Take(reportsAtCall), x => x.Phase == BlendPhase.Analysing);
        Assert.DoesNotContain(p.Reports.Take(reportsAtCall), x => x.Phase is BlendPhase.Separating or BlendPhase.Rendering);
        Assert.Equal(new[] { 0 }, r.StemTransitions);
        Assert.Equal(StemsFallback.None, r.StemsFallback);
        Assert.Empty(Directory.GetFiles(r.JobDir, "stems-*.f32")); // stems are deleted once the mix is rendered
    }

    [Fact] // [AC-blend-ai-stems-3]
    public void Fallback_RendersHpss_ReportsReason()
    {
        foreach (var reason in new[] { StemsFallback.NotAvailableYet, StemsFallback.DownloadCancelled, StemsFallback.LowDiskDownload })
        {
            using var r = Run(Two(), true, Answer(reason));
            Assert.Equal(reason, r.StemsFallback);
            Assert.False(r.StemsFallbackSilent);
            Assert.Empty(r.StemTransitions);
        }
        using var silent = Run(Two(), true, _ => new StemsRequest(null, StemsFallback.LowMemory, Silent: true));
        Assert.Equal(StemsFallback.LowMemory, silent.StemsFallback);
        Assert.True(silent.StemsFallbackSilent);
        using var low = Run(Two(), true, Answer(StemsFallback.None, "m.onnx"), avail: 1);
        Assert.Equal(StemsFallback.LowMemory, low.StemsFallback);
        Assert.False(low.StemsFallbackSilent);
    }

    [Fact] // [EDGE-blend-ai-stems-1]
    public void BeatMatchOff_NoResolverCall()
    {
        using var r = Run(Two(), true, _ => throw new Xunit.Sdk.XunitException("resolver called"), o: new BlendOptions(Bars: 4, BeatMatch: false));
        Assert.Equal(StemsFallback.None, r.StemsFallback);
        Assert.Empty(r.StemTransitions);
    }

    [Fact] // [EDGE-blend-ai-stems-2]
    public void NoBeatMatchedTransitions_NoPhase()
    {
        var songs = Two();
        var p = new SyncProgress();
        var o = new BlendOptions(Bars: 4, BeatMatch: false);
        using var r = Run(songs, true, _ => throw new Xunit.Sdk.XunitException("resolver called"), p: p, o: o);
        Assert.DoesNotContain(p.Reports, x => x.Phase == BlendPhase.Separating);
        using var off = Run(songs, false, null, o: o);
        Assert.Equal(Hash(off.Wav), Hash(r.Wav));
    }

    [Fact] // [EDGE-blend-ai-stems-3]
    public void MixedTransitions_OnlyBeatMatchedSeparated()
    {
        // 124 → 124 beat-matches; 124 → 90 is too far apart and crossfades.
        var songs = new List<BlendSource>
        {
            Song("a", new BlendTrack { Bpm = 124, Seconds = 40 }),
            Song("b", new BlendTrack { Bpm = 124, Seconds = 40, TickHz = 3000 }),
            Song("c", new BlendTrack { Bpm = 90, Seconds = 40, TickHz = 5000 }),
        };
        var sep = new FakeSeparator();
        using var r = Run(songs, true, Answer(StemsFallback.None, "m.onnx"), _ => sep);
        var modes = r.Plan.Transitions.Select(t => t.Mode).ToList();
        Assert.Equal(TransitionMode.BeatMatched, modes[0]);
        Assert.NotEqual(TransitionMode.BeatMatched, modes[1]);
        Assert.Equal(new[] { 0 }, r.StemTransitions);
        Assert.Equal(2, sep.Calls.Count);
    }

    [Fact] // [EDGE-blend-ai-stems-14]
    public void CancelDuringSeparating_DeletesJobDir()
    {
        var before = JobDirs();
        using var cts = new CancellationTokenSource();
        var sep = new FakeSeparator { DuringSeparate = _ => cts.Cancel() };
        Assert.ThrowsAny<OperationCanceledException>(() => Run(Two(), true, Answer(StemsFallback.None, "m.onnx"), _ => sep, ct: cts.Token));
        Assert.True(sep.Disposed);
        Assert.Empty(JobDirs().Except(before));
    }

    [Fact] // [EDGE-blend-ai-stems-15]
    public void ResolverBlocked_CancelUnblocksJob()
    {
        var before = JobDirs();
        using var cts = new CancellationTokenSource();
        var started = new ManualResetEventSlim();
        var job = Task.Run(() => Run(Two(), true, ct =>
        {
            started.Set();
            ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            ct.ThrowIfCancellationRequested();
            return new StemsRequest(null, StemsFallback.DownloadFailed);
        }, ct: cts.Token));
        Assert.True(started.Wait(TimeSpan.FromSeconds(60)));
        cts.Cancel();
        var ex = Record.Exception(() => job.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsAssignableFrom<OperationCanceledException>(Assert.IsType<AggregateException>(ex).InnerException);
        Assert.Empty(JobDirs().Except(before));
    }

    [Fact] // [EDGE-blend-ai-stems-46]
    public void ResolverCalledOnce_ManyTransitions()
    {
        var songs = new List<BlendSource>
        {
            Song("a", new BlendTrack { Bpm = 124, Seconds = 40 }),
            Song("b", new BlendTrack { Bpm = 124, Seconds = 40, TickHz = 3000 }),
            Song("c", new BlendTrack { Bpm = 124, Seconds = 40, TickHz = 5000 }),
        };
        int calls = 0;
        var sep = new FakeSeparator();
        using var r = Run(songs, true, _ => { calls++; return new StemsRequest("m.onnx", StemsFallback.None); }, _ => sep);
        Assert.Equal(1, calls);
        Assert.Equal(new[] { 0, 1 }, r.StemTransitions.Order());
        Assert.Equal(4, sep.Calls.Count);
    }

    [Fact] // [EDGE-blend-ai-stems-50]
    public void ResolverThrows_FallbackCompletes()
    {
        using var r = Run(Two(), true, _ => throw new InvalidOperationException("dispatcher gone"));
        Assert.Equal(StemsFallback.DownloadFailed, r.StemsFallback);
        Assert.True(File.Exists(r.Wav));
        using var n = Run(Two(), true, null);
        Assert.Equal(StemsFallback.DownloadFailed, n.StemsFallback);
    }

    [Fact] // [EDGE-blend-ai-stems-36]
    public void Progress_WithSeparating_MonotonicPhases()
    {
        var p = new SyncProgress();
        using var r = Run(Two(), true, Answer(StemsFallback.None, "m.onnx"), p: p);
        var pct = p.Reports.Select(x => x.Percent).ToList();
        for (int i = 1; i < pct.Count; i++) Assert.True(pct[i] >= pct[i - 1], $"percent went back at {i}: {pct[i - 1]} → {pct[i]}");
        Assert.All(p.Reports, x => Assert.InRange(x.Percent, 0, 99));
        var sep = p.Reports.Where(x => x.Phase == BlendPhase.Separating).ToList();
        Assert.NotEmpty(sep);
        Assert.All(sep, x => { Assert.InRange(x.Percent, 35, 59); Assert.True(x.CanCancel); });
        Assert.All(p.Reports.Where(x => x.Phase == BlendPhase.Rendering), x => Assert.InRange(x.Percent, 60, 84));
        var phases = p.Reports.Select(x => x.Phase).Distinct().ToList();
        Assert.Equal(new[] { BlendPhase.Preparing, BlendPhase.Analysing, BlendPhase.Separating, BlendPhase.Rendering }, phases);
    }

    [Fact] // [EDGE-blend-ai-stems-36]
    public void Unticked_PercentSequenceUnchanged()
    {
        var p = new SyncProgress();
        using var r = Run(Two(), false, null, p: p);
        var rendering = p.Reports.Where(x => x.Phase == BlendPhase.Rendering).ToList();
        Assert.Equal(35, rendering[0].Percent);
        Assert.All(rendering, x => Assert.Equal(35 + x.Done / 2, x.Percent));
        Assert.DoesNotContain(p.Reports, x => x.Phase == BlendPhase.Separating);
        // A fallback before separation keeps today's mapping too.
        var q = new SyncProgress();
        using var f = Run(Two(), true, Answer(StemsFallback.Declined), p: q);
        Assert.All(q.Reports.Where(x => x.Phase == BlendPhase.Rendering), x => Assert.Equal(35 + x.Done / 2, x.Percent));
    }

    private BlendRender RunH(IReadOnlyList<BlendSource> sources, IReadOnlyDictionary<(string From, string To), Handover>? handovers, bool aiStems = true,
        BlendOptions? o = null, Func<CancellationToken, StemsRequest>? resolve = null, IStemSeparator? sep = null) =>
        BlendJob.Run(new BlendRequest("Mix", sources, o ?? new BlendOptions(Bars: 4, DrumsFirst: true), aiStems) { Handovers = handovers }, _mod,
            new SyncProgress(), default, _ => long.MaxValue, new LibraryReadGate(), resolve ?? Answer(StemsFallback.None, "m.onnx"),
            _ => sep ?? new FakeSeparator(), () => long.MaxValue);

    private static Dictionary<(string From, string To), Handover> One(BlendSource a, BlendSource b, Handover h) => new() { [BlendJob.PairKey(a, b)] = h };

    private static StemMoves Only(Stem s, StemMove m) => default(StemMoves).With(s, m);

    [Fact] // [AC-blend-stem-moves-5] [AC-blend-stem-moves-9]
    public void Handovers_NullEmptyDefault_ByteIdentical()
    {
        var songs = Two();
        using var none = RunH(songs, null);
        using var empty = RunH(songs, new Dictionary<(string, string), Handover>());
        using var dflt = RunH(songs, One(songs[0], songs[1], default));
        Assert.Equal(Hash(none.Wav), Hash(empty.Wav));
        Assert.Equal(Hash(none.Wav), Hash(dflt.Wav));
        using var echo = RunH(songs, One(songs[0], songs[1], new Handover(null, Only(Stem.Other, StemMove.EchoAtHalf))));  // the fake stems are silent: Other is the full signal
        Assert.NotEqual(Hash(none.Wav), Hash(echo.Wav));
        using var len = RunH(songs, One(songs[0], songs[1], new Handover(8, default)));
        Assert.NotEqual(Hash(none.Wav), Hash(len.Wav));
        Assert.Equal(8, Assert.Single(len.Plan.Transitions).Bars);
    }

    [Fact] // [AC-blend-stem-moves-6] [EDGE-blend-stem-moves-2] [EDGE-blend-stem-moves-19]
    public void PairChoices_ByAnalysedPair()
    {
        BlendSource S(string rel) => new(rel, "pl", rel);
        var (a, b, c) = (S(@"Music\a.scd"), S(@"Music\b.scd"), S(@"Music\c.scd"));
        var x = new Handover(null, Only(Stem.Drums, StemMove.CutAtHalf));
        var y = new Handover(16, default);
        var z = new Handover(8, Only(Stem.Vocals, StemMove.EchoAtEnd));
        var hs = new Dictionary<(string, string), Handover> { [("MUSIC/A.SCD", @"music\b.scd")] = x, [(@"Music\b.scd", "music/c.scd")] = y, [(@"music\a.scd", @"music\c.scd")] = z };
        Assert.Equal(new[] { x, y }, BlendJob.PairChoices(new[] { a, b, c }, hs));
        Assert.Equal(new[] { z }, BlendJob.PairChoices(new[] { a, c }, hs));       // b skipped: a meets c on that pair's choice
        Assert.Equal(new Handover[] { default }, BlendJob.PairChoices(new[] { b, a }, hs)); // direction matters
        Assert.Equal(new Handover[] { default, default }, BlendJob.PairChoices(new[] { a, b, c }, null));
        var plan = BlendPlanner.Plan(new[] { BlendPlannerTests.Track(128, 600), BlendPlannerTests.Track(128, 600), BlendPlannerTests.Track(128, 600) }, new BlendOptions(), 44100);
        var applied = BlendJob.ApplyMoves(plan, new[] { x, y });
        Assert.Equal(x.Moves, applied.Transitions[0].Moves);
        Assert.True(applied.Transitions[1].Moves.IsAuto);
        Assert.Same(plan, BlendJob.ApplyMoves(plan, new[] { y, default }));
    }

    [Fact] // [AC-blend-stem-moves-12] [EDGE-blend-stem-moves-28]
    public void AnalysisBars_AndLengthApplied()
    {
        BlendSource S(string rel) => new(rel, "pl", rel);
        var (a, b, c) = (S(@"Music\a.scd"), S(@"Music\b.scd"), S(@"Music\c.scd"));
        var hs = new Dictionary<(string, string), Handover> { [(@"Music\a.scd", @"Music\b.scd")] = new(64, default), [(@"music\B.SCD", @"Music\c.scd")] = new(8, default) };
        Assert.Equal(64, BlendJob.AnalysisBars(a, 16, hs));
        Assert.Equal(64, BlendJob.AnalysisBars(b, 16, hs));   // both songs of the pair widen
        Assert.Equal(16, BlendJob.AnalysisBars(c, 16, hs));   // a shorter choice never narrows the pane's
        Assert.Equal(16, BlendJob.AnalysisBars(c, 16, null));

        var songs = Two();
        foreach (bool stems in new[] { true, false })
        {
            using var r = RunH(songs, One(songs[0], songs[1], new Handover(8, default)), stems);
            Assert.Equal(8, Assert.Single(r.Plan.Transitions).Bars);
        }
        // 64 bars: plan-level only, on the standard engine (fast tempo, short render)
        var fast = new List<BlendSource> { Song("f1", new BlendTrack { Bpm = 180, Seconds = 100 }), Song("f2", new BlendTrack { Bpm = 180, Seconds = 100, TickHz = 3000 }) };
        using var big = RunH(fast, One(fast[0], fast[1], new Handover(64, default)), false);
        var t = Assert.Single(big.Plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(64, t.Bars);
    }

    [Fact] // [EDGE-blend-stem-moves-4]
    public void Fallback_IgnoresMoves_KeepsLength()
    {
        var songs = Two();
        using var moved = RunH(songs, One(songs[0], songs[1], new Handover(8, Only(Stem.Drums, StemMove.EchoAtHalf))), resolve: Answer(StemsFallback.Declined));
        using var plain = RunH(songs, One(songs[0], songs[1], new Handover(8, default)), resolve: Answer(StemsFallback.Declined));
        Assert.Empty(moved.StemTransitions);
        Assert.Equal(8, Assert.Single(moved.Plan.Transitions).Bars);
        Assert.False(moved.Plan.Transitions[0].Moves.IsAuto);                // kept on the plan, so the summary says "not used"
        Assert.Equal(Hash(plain.Wav), Hash(moved.Wav));
    }

    [Fact] // [EDGE-blend-stem-moves-7]
    public void AllFade_NothingSeparated()
    {
        var songs = Two();
        var sep = new FakeSeparator();
        var fade = new StemMoves(StemMove.Fade, StemMove.Fade, StemMove.Fade, StemMove.Fade);
        using var r = RunH(songs, One(songs[0], songs[1], new Handover(null, fade)), o: new BlendOptions(Bars: 4, DrumsFirst: false, BassSwap: false), sep: sep);
        Assert.Empty(sep.Calls);
    }

    [Fact] // [AC-blend-auto-moves-7] [EDGE-blend-auto-moves-10]
    public void AutoContexts_PerAnalysedPair()
    {
        BlendSource S(string rel) => new(rel, "pl", rel);
        var (a, b, c) = (S(@"Music\a.scd"), S(@"Music\b.scd"), S(@"Music\c.scd"));
        var o = new BlendOptions(DrumsFirst: true);
        Assert.Equal(new[] { StemAuto.For(a, b, (124, "8A"), (135, "3B"), o), StemAuto.For(b, c, (135, "3B"), (null, null), o) },
            BlendJob.AutoContexts(new (BlendSource, int?, string?)[] { (a, 124, "8A"), (b, 135, "3B"), (c, null, null) }, o));
        Assert.Equal(new[] { StemAuto.For(a, c, (124, "8A"), (null, null), o) },   // b skipped: a meets c
            BlendJob.AutoContexts(new (BlendSource, int?, string?)[] { (a, 124, "8A"), (c, null, null) }, o));
        Assert.Equal(KeyRelation.Clash, BlendJob.AutoContexts(new (BlendSource, int?, string?)[] { (a, 124, "8A"), (b, 135, "3B") }, o)[0].Key);
    }

    [Fact] // [AC-blend-auto-moves-8] [EDGE-blend-auto-moves-8]
    public void ApplyAuto_BeatMatchedOnly()
    {
        var tracks = new[] { BlendPlannerTests.Track(128, 600), BlendPlannerTests.Track(128, 600), BlendPlannerTests.Track(80, 600) };
        var plan = BlendJob.ApplyMoves(BlendPlanner.Plan(tracks, new BlendOptions(), 44100), new[] { new Handover(null, Only(Stem.Drums, StemMove.Fade)), default });
        Assert.Equal(TransitionMode.BeatMatched, plan.Transitions[0].Mode);
        Assert.NotEqual(TransitionMode.BeatMatched, plan.Transitions[1].Mode);
        var ctx = new[] { new AutoContext(KeyRelation.Compatible, false, true, true, 1), new AutoContext(KeyRelation.Clash, false, true, true, 0) };
        var stamped = BlendJob.ApplyAuto(plan, ctx);
        Assert.Equal(StemAuto.Pick(ctx[0]), stamped.Transitions[0].AutoMoves);
        Assert.Equal(default, stamped.Transitions[1].AutoMoves);
        Assert.Equal(plan.Transitions.Select(t => t.Moves), stamped.Transitions.Select(t => t.Moves));
        Assert.All(BlendJob.ApplyAuto(plan, Array.Empty<AutoContext>()).Transitions, t => Assert.Equal(default, t.AutoMoves));
    }

    [Fact] // [AC-blend-auto-moves-7]
    public void AllAuto_StampsThePick()
    {
        var songs = Two();
        var o = new BlendOptions(Bars: 4, DrumsFirst: true);
        var pick = StemAuto.Pick(StemAuto.For(songs[0], songs[1], (null, null), (null, null), o));
        using var auto = RunH(songs, null, o: o);
        Assert.Equal(pick, Assert.Single(auto.Plan.Transitions).AutoMoves);
        // the fake stems are silent, so this proves the Other stem and the plumbing; the stems render test proves the rest
        using var hand = RunH(songs, One(songs[0], songs[1], new Handover(null, pick)), o: o);
        Assert.Equal(Hash(auto.Wav), Hash(hand.Wav));
    }
}
