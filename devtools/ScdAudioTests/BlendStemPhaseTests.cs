using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

/// <summary>A separator that writes zero stems; counts calls and can fail on the Nth Separate.</summary>
internal sealed class FakeSeparator : IStemSeparator
{
    public int SegmentsPerSpan { get; init; } = 2;
    public int FailOnCall { get; init; } = -1;
    public Action<CancellationToken>? DuringSeparate { get; init; }
    public List<(string Source, long From, long To, string Out)> Calls { get; } = new();
    public bool Disposed { get; private set; }

    public int Segments(long frames, int planRate) => SegmentsPerSpan;

    public void Separate(string sourcePath, int planRate, long from, long to, string outFile, Action<int> segmentDone, CancellationToken ct)
    {
        Calls.Add((sourcePath, from, to, outFile));
        if (Calls.Count == FailOnCall) throw new InvalidDataException("boom");
        DuringSeparate?.Invoke(ct);
        using (var w = new StemFile.Writer(outFile)) w.WriteSilence(to - from);
        for (int i = 0; i < SegmentsPerSpan; i++) { ct.ThrowIfCancellationRequested(); segmentDone(1); }
    }

    public void Dispose() => Disposed = true;
}

public sealed class BlendStemPhaseTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "phase-" + Guid.NewGuid().ToString("N"));

    public BlendStemPhaseTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // Three songs, two beat-matched transitions and a crossfade between songs 2 and 3.
    private static BlendPlan Plan()
    {
        var t0 = BlendStemWeightsTests.Plan(4, 8, 8, beat: 20000);
        var t1 = BlendStemWeightsTests.Plan(4, null, 8, beat: 20000) with { From = 1, To = 2 };
        var t2 = t1 with { From = 2, To = 3, Mode = TransitionMode.Crossfade, BeatOutOffsets = Array.Empty<long>() };
        return new BlendPlan(44100, Array.Empty<TrackSpan>(), [t0, t1, t2], 10_000_000);
    }

    private static readonly string[] Sources = ["s0", "s1", "s2", "s3"];
    private static readonly StemsRequest Ready = new("model.onnx", StemsFallback.None);

    private StemPhaseResult Run(StemsRequest req, Func<string, IStemSeparator> factory, long avail = long.MaxValue, long free = long.MaxValue,
        List<StemProgress>? progress = null, CancellationToken ct = default) =>
        StemPhase.Run(Plan(), Sources, _dir, req, factory, () => avail, _ => free, p => progress?.Add(p), ct);

    [Fact] // [AC-blend-ai-stems-4]
    public void Separating_ProgressAndEta()
    {
        var sep = new FakeSeparator();
        var progress = new List<StemProgress>();
        var r = Run(Ready, _ => sep, progress: progress);
        Assert.Equal(StemsFallback.None, r.Fallback);
        Assert.True(r.Entered);
        Assert.Equal(new[] { 0, 1 }, r.Stems.Keys.Order());
        Assert.Equal(4, sep.Calls.Count); // A and B of each beat-matched transition; the crossfade is never separated
        Assert.Equal(new[] { "s0", "s1", "s1", "s2" }, sep.Calls.Select(c => c.Source));
        Assert.True(sep.Disposed);
        Assert.All(r.Stems.Values, s => { Assert.True(File.Exists(s.AFile)); Assert.True(File.Exists(s.BFile)); });
        Assert.Equal(Path.Combine(_dir, "stems-00-a.f32"), r.Stems[0].AFile);
        Assert.Equal(Path.Combine(_dir, "stems-01-b.f32"), r.Stems[1].BFile);
        Assert.Equal(8, progress[^1].Total);
        Assert.Equal(8, progress[^1].Done);
        for (int i = 1; i < progress.Count; i++)
        {
            Assert.True(progress[i].Done >= progress[i - 1].Done);
            Assert.True(progress[i].Index >= progress[i - 1].Index);
        }
        Assert.Contains(progress, p => p.Index == 1);
    }

    [Fact] // [EDGE-blend-ai-stems-41]
    public void Eta_NullBeforeFirst_DecreasesToZero()
    {
        Assert.Null(StemEta.Remaining(0, 10, TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(45), StemEta.Remaining(1, 10, TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(5), StemEta.Remaining(9, 10, TimeSpan.FromSeconds(45)));
        Assert.Equal(TimeSpan.Zero, StemEta.Remaining(10, 10, TimeSpan.FromSeconds(50)));
        var progress = new List<StemProgress>();
        Run(Ready, _ => new FakeSeparator(), progress: progress);
        Assert.Null(progress[0].Eta);
        Assert.Equal(TimeSpan.Zero, progress[^1].Eta);
    }

    [Fact] // [EDGE-blend-ai-stems-10]
    public void FactoryThrows_ModelLoadFailed_AllHpss()
    {
        var r = Run(Ready, _ => throw new InvalidOperationException("Unexpected stems model"));
        Assert.Equal(StemsFallback.ModelLoadFailed, r.Fallback);
        Assert.Empty(r.Stems);
        Assert.False(r.Entered);
    }

    [Fact] // [EDGE-blend-ai-stems-11]
    public void SecondTransitionThrows_FirstKeepsStems()
    {
        var sep = new FakeSeparator { FailOnCall = 3 };
        var r = Run(Ready, _ => sep);
        Assert.Equal(StemsFallback.SeparationFailed, r.Fallback);
        Assert.Equal(new[] { 0 }, r.Stems.Keys);
        Assert.True(File.Exists(r.Stems[0].AFile));
        Assert.True(sep.Disposed);
        Assert.Equal(2, Directory.GetFiles(_dir, "stems-*.f32").Length);
    }

    [Fact] // [EDGE-blend-ai-stems-11] B fails after A was written: A's file is an orphan and goes
    public void SecondTransitionBFails_OrphanADeleted()
    {
        var sep = new FakeSeparator { FailOnCall = 4 };
        var r = Run(Ready, _ => sep);
        Assert.Equal(StemsFallback.SeparationFailed, r.Fallback);
        Assert.Equal(new[] { 0 }, r.Stems.Keys);
        Assert.False(File.Exists(sep.Calls[2].Out));
        Assert.Equal(new[] { r.Stems[0].AFile, r.Stems[0].BFile }.Select(Path.GetFileName).Order(),
            Directory.GetFiles(_dir, "stems-*.f32").Select(Path.GetFileName).Order());
    }

    [Fact] // a cancellation nobody asked for falls back instead of failing the blend
    public void ForeignOce_FallsBack()
    {
        var r = Run(Ready, _ => new FakeSeparator { DuringSeparate = _ => throw new TaskCanceledException() });
        Assert.Equal(StemsFallback.SeparationFailed, r.Fallback);
        Assert.Empty(r.Stems);
        Assert.Equal(StemsFallback.ModelLoadFailed, Run(Ready, _ => throw new TaskCanceledException()).Fallback);
    }

    [Fact] // unknown free space doesn't block the stems
    public void UnknownFreeSpace_Separates() =>
        Assert.Equal(StemsFallback.None, Run(Ready, _ => new FakeSeparator(), free: -1).Fallback);

    [Fact] // [EDGE-blend-ai-stems-13]
    public void LowTempDisk_LowDiskTemp_NoSeparation()
    {
        bool built = false;
        var r = Run(Ready, _ => { built = true; return new FakeSeparator(); }, free: 1000);
        Assert.Equal(StemsFallback.LowDiskTemp, r.Fallback);
        Assert.False(built);
    }

    [Fact] // [EDGE-blend-ai-stems-47]
    public void LowAvailableMemory_FallbackNoLoad()
    {
        bool built = false;
        var r = Run(Ready, _ => { built = true; return new FakeSeparator(); }, avail: StemThreading.MinAvailableBytes - 1);
        Assert.Equal(StemsFallback.LowMemory, r.Fallback);
        Assert.False(built);
        Assert.Equal(StemsFallback.None, Run(Ready, _ => new FakeSeparator(), avail: StemThreading.MinAvailableBytes).Fallback);
        Assert.Equal(StemsFallback.None, Run(Ready, _ => new FakeSeparator(), avail: -1).Fallback); // unknown: try
    }

    [Fact] // [AC-blend-ai-stems-3]
    public void ResolverReason_PassesThrough_NoLoad()
    {
        bool built = false;
        foreach (var reason in new[] { StemsFallback.Declined, StemsFallback.NotAvailableYet, StemsFallback.LowMemory })
        {
            var r = Run(new StemsRequest(null, reason), _ => { built = true; return new FakeSeparator(); });
            Assert.Equal(reason, r.Fallback);
        }
        Assert.Equal(StemsFallback.DownloadFailed, Run(new StemsRequest(null, StemsFallback.None), _ => { built = true; return new FakeSeparator(); }).Fallback);
        Assert.False(built);
    }

    [Theory] // [EDGE-blend-ai-stems-40]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    [InlineData(8, 4)]
    [InlineData(20, 6)]
    [InlineData(64, 6)]
    public void Threading_IntraOpRule(int physical, int expected)
    {
        Assert.Equal(expected, StemThreading.IntraOp(physical));
        Assert.InRange(StemThreading.PhysicalCores(), 1, Environment.ProcessorCount);
        string model = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Tools", "HtDemucsModel.cs"));
        foreach (var need in new[] { "InterOpNumThreads = 1", "ExecutionMode.ORT_SEQUENTIAL", "EnableCpuMemArena = false", "EnableMemoryPattern = false",
                     "\"session.intra_op.allow_spinning\", \"0\"", "lock (_runLock)" })
            Assert.Contains(need, model);
        string phase = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "StemPhase.cs"));
        Assert.True(phase.IndexOf("using var priority = ThreadPriorityScope.BelowNormal();", StringComparison.Ordinal)
            < phase.IndexOf("separator = separatorFactory(", StringComparison.Ordinal));
        Assert.Contains("StemThreading.IntraOp(StemThreading.PhysicalCores())", phase);
    }

    [Fact] // [EDGE-blend-ai-stems-2]
    public void NoBeatMatched_NotEntered()
    {
        var plan = Plan();
        var cross = new BlendPlan(44100, plan.Tracks, [plan.Transitions[2]], plan.TotalFrames);
        bool built = false;
        var r = StemPhase.Run(cross, Sources, _dir, Ready, _ => { built = true; return new FakeSeparator(); }, () => long.MaxValue, _ => long.MaxValue, _ => { }, default);
        Assert.Equal(StemsFallback.None, r.Fallback);
        Assert.False(r.Entered);
        Assert.False(built);
    }
}
