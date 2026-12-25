using NAudio.Wave;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils.Blend;
using System.Security.Cryptography;
using VfxEditor.ScdFormat;
using Xunit;

namespace ScdAudioTests;

[Collection(BlendRenderCollection.Name)]
public sealed class BlendJobTests : IDisposable
{
    private readonly AdpcmScdFixture fx = new();
    private readonly string _mod;

    public BlendJobTests()
    {
        _mod = fx.PathFor("mod");
        Directory.CreateDirectory(Path.Combine(_mod, "Music"));
    }

    public void Dispose() => fx.Dispose();

    private sealed class SyncProgress : IProgress<BlendProgress>
    {
        public readonly List<BlendProgress> Reports = new();
        public Action<BlendProgress>? OnReport;
        public void Report(BlendProgress value) { Reports.Add(value); OnReport?.Invoke(value); }
    }

    /// <summary>A song .scd under the fake mod; returns its BlendSource.</summary>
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

    private BlendSource Copy(string name, string scdPath)
    {
        string rel = Path.Combine("Music", name + ".scd");
        File.Copy(scdPath, Path.Combine(_mod, rel), true);
        return new BlendSource(name, "pl", rel);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static HashSet<string> JobDirs() =>
        Directory.Exists(BlendTemp.Root) ? Directory.GetDirectories(BlendTemp.Root).ToHashSet() : new HashSet<string>();

    private BlendRender Run(IReadOnlyList<BlendSource> sources, SyncProgress? p = null, CancellationToken ct = default,
        Func<string, long>? free = null, LibraryReadGate? gate = null, BlendOptions? o = null) =>
        BlendJob.Run(new BlendRequest("Mix", sources, o ?? new BlendOptions(Bars: 4)), _mod, p ?? new SyncProgress(), ct, free ?? (_ => long.MaxValue), gate ?? new LibraryReadGate());

    [Fact] // [AC-dj-blend-4]
    public void BlendJob_Run_SingleWav_SourcesUntouched()
    {
        var a = Song("a", new BlendTrack { Bpm = 124, Seconds = 40 });
        var b = Song("b", new BlendTrack { Bpm = 126, Seconds = 40, TickHz = 3000 });
        var before = new[] { a, b }.Select(s => Hash(Path.Combine(_mod, s.ScdRel))).ToList();
        string jobDir;
        using (var render = Run(new[] { a, b }))
        {
            jobDir = render.JobDir;
            Assert.Equal(new[] { "mix.wav" }, Directory.GetFiles(jobDir).Select(Path.GetFileName));
            using (var r = new WaveFileReader(render.Wav))
            {
                Assert.Equal(16, r.WaveFormat.BitsPerSample);
                Assert.Equal(2, r.WaveFormat.Channels);
                Assert.Equal(render.Plan.TotalFrames, r.SampleCount);
            }
            var (from, to, t) = Assert.Single(render.Transitions);
            Assert.Equal(("a", "b"), (from, to));
            Assert.Equal(TransitionMode.BeatMatched, t.Mode);
            Assert.Empty(render.Skipped);
        }
        Assert.False(Directory.Exists(jobDir));
        Assert.Equal(before, new[] { a, b }.Select(s => Hash(Path.Combine(_mod, s.ScdRel))));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_mod, "Music")).Length);
    }

    [Fact] // [AC-dj-blend-9]
    public void BlendJob_Progress_WholePercent_Monotonic_NeverHundred()
    {
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 35 });
        var b = Song("b", new BlendTrack { Bpm = 128, Seconds = 35 });
        var p = new SyncProgress();
        using (Run(new[] { a, b }, p)) { }
        Assert.NotEmpty(p.Reports);
        for (int i = 1; i < p.Reports.Count; i++)
        {
            Assert.True(p.Reports[i].Percent >= p.Reports[i - 1].Percent);
            Assert.True(p.Reports[i].Phase >= p.Reports[i - 1].Phase);
        }
        Assert.All(p.Reports, r => { Assert.InRange(r.Percent, 0, 99); Assert.True(r.CanCancel); Assert.NotEqual(BlendPhase.Saving, r.Phase); Assert.False(r.Waiting); });
        Assert.Contains(p.Reports, r => r.Phase == BlendPhase.Rendering);
    }

    [Fact] // [AC-dj-blend-9] [EDGE-dj-blend-10]
    public void BlendJob_Run_CancelMidRender_DeletesJobDir()
    {
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 40 });
        var b = Song("b", new BlendTrack { Bpm = 128, Seconds = 40 });
        var dirs = JobDirs();
        using var cts = new CancellationTokenSource();
        var p = new SyncProgress { OnReport = r => { if (r.Phase == BlendPhase.Rendering && r.Done >= 10) cts.Cancel(); } };
        Assert.ThrowsAny<OperationCanceledException>(() => Run(new[] { a, b }, p, cts.Token));
        Assert.True(JobDirs().IsSubsetOf(dirs), "a job folder was left behind");
    }

    [Fact] // [EDGE-dj-blend-30]
    public void BlendJob_InsufficientDisk_Refuses()
    {
        var a = Song("a", new BlendTrack { Seconds = 20 });
        var b = Song("b", new BlendTrack { Seconds = 20 });
        var dirs = JobDirs();
        var ex = Assert.Throws<BlendNoDiskSpaceException>(() => Run(new[] { a, b }, free: _ => 1000));
        long sources = new[] { a, b }.Sum(s => new FileInfo(Path.Combine(_mod, s.ScdRel)).Length);
        Assert.Equal((long)(sources * BlendJob.WavBytesPerSourceByte * BlendJob.SpaceMargin) + sources * 4, ex.NeededBytes);
        Assert.True(JobDirs().IsSubsetOf(dirs));
    }

    [Fact] // [EDGE-dj-blend-34]
    public async Task BlendJob_Prepare_WaitsOnGate_ThenImmuneToSourceDeletion()
    {
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 35 });
        var b = Song("b", new BlendTrack { Bpm = 128, Seconds = 35 });
        var gate = new LibraryReadGate();
        gate.Enter(CancellationToken.None, "test");
        var p = new SyncProgress();
        bool deleted = false;
        p.OnReport = r =>
        {
            // Once analysis starts every source has been copied: the library can change freely.
            if (r.Phase == BlendPhase.Analysing && !deleted)
            {
                foreach (var s in new[] { a, b }) File.Delete(Path.Combine(_mod, s.ScdRel));
                deleted = true;
            }
        };
        var job = Task.Run(() => Run(new[] { a, b }, p, gate: gate));
        await Task.Delay(500);
        Assert.False(job.IsCompleted);
        Assert.DoesNotContain(p.Reports, r => r.Phase != BlendPhase.Preparing);
        Assert.Contains(p.Reports, r => r.Waiting);   // the overlay says it is waiting for the library scan
        gate.Exit();
        using var render = await job;
        Assert.True(deleted);
        Assert.Single(render.Transitions);
        Assert.True(gate.IsFree);
    }

    [Fact] // [AC-dj-blend-10] [EDGE-dj-blend-13]
    public void BlendJob_Run_SkipsUndecodableAndSilent()
    {
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 35 });
        var bad = Copy("bad", fx.WriteUndecodableScd());
        var quiet = Song("quiet", new BlendTrack { Seconds = 10, PeakDb = -200, NoBeat = true });
        var b = Song("b", new BlendTrack { Bpm = 128, Seconds = 35 });
        using var render = Run(new[] { a, bad, quiet, b });
        Assert.Equal(new[] { "bad", "quiet" }, render.Skipped.Select(s => s.Name));
        Assert.Equal(BlendSkipReason.Silent, render.Skipped[1].Reason);
        Assert.Equal(BlendSkipReason.Unreadable, render.Skipped[0].Reason);
        Assert.False(string.IsNullOrWhiteSpace(render.Skipped[0].Error));
        var (from, to, _) = Assert.Single(render.Transitions);
        Assert.Equal(("a", "b"), (from, to));
    }

    [Fact] // [EDGE-dj-blend-14]
    public void BlendJob_Run_FewerThanTwoReadable_Throws()
    {
        var a = Song("a", new BlendTrack { Seconds = 20 });
        var bad = Copy("bad", fx.WriteUndecodableScd());
        var outside = new BlendSource("outside", "pl", Path.Combine("..", "elsewhere.scd"));
        var dirs = JobDirs();
        var ex = Assert.Throws<BlendNotEnoughSongsException>(() => Run(new[] { a, bad, outside }));
        Assert.Equal(new[] { "bad", "outside" }, ex.Skipped.Select(s => s.Name).OrderBy(n => n));
        Assert.Equal(BlendSkipReason.OutsideMod, ex.Skipped.Single(s => s.Name == "outside").Reason);
        Assert.True(JobDirs().IsSubsetOf(dirs));
    }

    [Fact] // [EDGE-dj-blend-31]
    public void BlendJob_Run_DuplicateSource_TwoTracks()
    {
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 35 });
        using var render = Run(new[] { a, a });
        Assert.Equal(2, render.Plan.Tracks.Count);
        Assert.Single(render.Transitions);
    }

    [Fact] // [EDGE-dj-blend-15]
    public void BlendExtract_Vorbis_StoredBytes_Adpcm_PcmWav()
    {
        string vorbis = ScdOggExtractor.ExtractForDecode(AdpcmScdFixture.DefaultScd, fx.PathFor("v"));
        Assert.Equal(".ogg", Path.GetExtension(vorbis));
        Assert.Equal(ScdOggExtractor.GetOggBytes(AdpcmScdFixture.DefaultScd), File.ReadAllBytes(vorbis));

        string pcm = ScdOggExtractor.ExtractForDecode(fx.MakeAdpcmScd(2, 44100), fx.PathFor("p"));
        Assert.Equal(".wav", Path.GetExtension(pcm));
        using (var r = new WaveFileReader(pcm))
        {
            Assert.Equal(WaveFormatEncoding.Pcm, r.WaveFormat.Encoding);
            Assert.Equal(16, r.WaveFormat.BitsPerSample);
            Assert.InRange(r.TotalTime.TotalSeconds, 2.9, 3.1);
        }
        Assert.False(File.Exists(fx.PathFor("v.scd")) || File.Exists(fx.PathFor("p.scd")) || File.Exists(fx.PathFor("p.adpcm.wav")));
        Assert.ThrowsAny<Exception>(() => ScdOggExtractor.ExtractForDecode(fx.WriteUndecodableScd(), fx.PathFor("u")));
    }

    [Fact]
    public void BlendJob_OutputRate_MajorityThen44100()
    {
        Assert.Equal(48000, BlendJob.OutputRate(new[] { 48000, 48000, 44100 }));
        Assert.Equal(44100, BlendJob.OutputRate(new[] { 48000, 44100 }));
        Assert.Equal(48000, BlendJob.OutputRate(new[] { 48000, 22050 }));
        Assert.Equal(44100, BlendJob.OutputRate(new[] { 0 }));
    }

    [Fact] // [EDGE-dj-blend-11] [EDGE-dj-blend-12]
    public void BlendTemp_PurgeStale_AgeGated()
    {
        string root = fx.PathFor("blend-temp");
        string old = Path.Combine(root, "old"), young = Path.Combine(root, "young"), locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(Path.Combine(old, "ogg"));
        File.WriteAllText(Path.Combine(old, "ogg", "mix.ogg"), "x");
        Directory.CreateDirectory(young);
        File.WriteAllText(Path.Combine(young, "mix.wav"), "x");
        Directory.CreateDirectory(locked);
        string lockedFile = Path.Combine(locked, "mix.wav");
        File.WriteAllText(lockedFile, "x");
        var now = DateTime.UtcNow;
        foreach (var f in new[] { Path.Combine(old, "ogg", "mix.ogg"), lockedFile }) File.SetLastWriteTimeUtc(f, now.AddHours(-13));
        foreach (var d in new[] { Path.Combine(old, "ogg"), old, locked }) Directory.SetLastWriteTimeUtc(d, now.AddHours(-13));
        File.SetLastWriteTimeUtc(Path.Combine(young, "mix.wav"), now.AddHours(-1));
        Directory.SetLastWriteTimeUtc(young, now.AddHours(-1));

        int deleted;
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
            deleted = BlendTemp.PurgeStale(now, BlendTemp.StaleAge, root);
        Assert.Equal(1, deleted);
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(young));
        Assert.True(File.Exists(lockedFile));
        Assert.Equal(0, BlendTemp.PurgeStale(now, BlendTemp.StaleAge, fx.PathFor("missing")));
    }

    [Fact] // [AC-ple-issue-batch-11] [EDGE-ple-issue-batch-19]
    public void TooShortSongs_Skipped_RestBlended_HandoversRebuilt()
    {
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 35 });
        var tiny = Song("tiny", new BlendTrack { Bpm = 128, Seconds = 0.05 });
        var b = Song("b", new BlendTrack { Bpm = 128, Seconds = 35 });
        var tiny2 = Song("tiny2", new BlendTrack { Bpm = 128, Seconds = 0.05 });
        var c = Song("c", new BlendTrack { Bpm = 128, Seconds = 35 });
        var pairs = new Dictionary<(string From, string To), Handover> { [BlendJob.PairKey(a, b)] = new Handover { Bars = 8 } };
        var req = new BlendRequest("Mix", new[] { a, tiny, b, tiny2, c }, new BlendOptions(Bars: 4)) { Handovers = pairs };
        using var render = BlendJob.Run(req, _mod, new SyncProgress(), default, _ => long.MaxValue, new LibraryReadGate());
        Assert.Equal(new[] { "tiny", "tiny2" }, render.Skipped.Select(s => s.Name).OrderBy(n => n));
        Assert.All(render.Skipped, s => Assert.Equal(BlendSkipReason.TooShort, s.Reason));
        Assert.Equal(new[] { ("a", "b"), ("b", "c") }, render.Transitions.Select(t => (t.From, t.To)));
        Assert.Equal(new[] { 8, 4 }, render.Transitions.Select(t => t.T.Bars));
    }

    [Fact] // [EDGE-ple-issue-batch-18]
    public void OnlyOneLongEnough_NamesEveryShortSong()
    {
        var tiny = Song("tiny", new BlendTrack { Bpm = 128, Seconds = 0.05 });
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 35 });
        var tiny2 = Song("tiny2", new BlendTrack { Bpm = 128, Seconds = 0.05 });
        var ex = Assert.Throws<BlendNotEnoughSongsException>(() => Run(new[] { tiny, a, tiny2 }));
        Assert.Equal(new[] { "tiny", "tiny2" }, ex.Skipped.Select(s => s.Name).OrderBy(n => n));
    }

    [Fact] // [EDGE-ple-issue-batch-18]
    public void TwoSongs_OneTooShort_Throws()
    {
        var a = Song("a", new BlendTrack { Bpm = 128, Seconds = 35 });
        var tiny = Song("tiny", new BlendTrack { Bpm = 128, Seconds = 0.05 });
        Assert.Equal("tiny", Assert.Throws<BlendTrackTooShortException>(() => Run(new[] { a, tiny })).Track);
    }

    [Fact] // [EDGE-ple-issue-batch-36] wiring: the live stat caches are never touched from tests
    public void SurroundSource_IgnoresCachedBpmAndKey()
    {
        string job = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils/Blend/BlendJob.cs"));
        Assert.Contains("out surround)", job);
        Assert.Contains("prepared.Add(surround ? (src, path, null, null)", job);
        Assert.Contains(": (src, path, BPMDetector.TryGetCachedBpmAt(cacheKey), Camelot.Code(KeyDetector.TryGetCachedKeyAt(cacheKey))));", job);
    }
}
