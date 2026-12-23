using System.ComponentModel;
using System.Globalization;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using VfxEditor.ScdFormat;
using VfxEditor.ScdFormat.Music.Data;
using Xunit;

namespace ScdAudioTests;

[Collection("ffmpeg")]
public sealed class WaveformStoreTests : IDisposable
{
    private readonly AdpcmScdFixture fx = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wf-store-" + Guid.NewGuid().ToString("N"));
    private string Folder => Path.Combine(_root, "waveforms");
    private string TempDir => Path.Combine(_root, "tmp");

    public WaveformStoreTests()
    {
        Directory.CreateDirectory(TempDir);
        Directory.CreateDirectory(Path.Combine(_root, "songs"));
    }

    public void Dispose()
    {
        fx.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }

    private WaveformStore Store(TimeSpan? budget = null) => new(Folder, budget, TempDir);

    private string SongPath(string name) => Path.Combine(_root, "songs", name);

    private static WaveformEnvelope Env() =>
        new(44100, 441000, Enumerable.Range(0, 1024).Select(i => (byte)(i % 200)).ToArray(), Enumerable.Range(0, 1024).Select(i => (byte)(i % 90)).ToArray());

    // Any bytes will do for seam tests: the analyse seam never parses them.
    private string FakeSong(string name, string content = "song")
    {
        string p = SongPath(name);
        File.WriteAllText(p, content);
        return p;
    }

    private string VorbisScd(double seconds = 3, int freq = 441)
    {
        string ogg = fx.PathFor($"sine-{Guid.NewGuid():N}.ogg");
        string d = seconds.ToString(CultureInfo.InvariantCulture);
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i \"sine=frequency={freq}:sample_rate=44100:duration={d}\" -ac 2 -c:a libvorbis -q:a 5 \"{ogg}\"");
        var (scd, old) = AdpcmScdFixture.LoadDefault();
        scd.Replace(old, ScdVorbis.ImportOgg(ogg, old, normalize: false)); // not the machine's own Normalize setting
        return WriteScd(scd);
    }

    private string WriteScd(ScdFile scd)
    {
        string path = SongPath($"song-{Guid.NewGuid():N}.scd");
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        scd.Write(bw);
        return path;
    }

    private string[] Envelopes() => Directory.Exists(Folder) ? Directory.GetFiles(Folder) : Array.Empty<string>();

    private static string ShaOf(string path) => WaveformStore.Sha256Hex(File.ReadAllBytes(path));

    private sealed class Counter
    {
        public int Calls;
        public Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?> Returning(Func<WaveformEnvelope?> f) =>
            (_, _, _) => { Calls++; return f(); };
        public Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?> Throwing(Func<Exception> f) =>
            (_, _, _) => { Calls++; throw f(); };
    }

    private static long CountDecodedFrames(string scd)
    {
        string ogg = Path.Combine(Path.GetTempPath(), $"wf-count-{Guid.NewGuid():N}.ogg");
        try
        {
            ScdOggExtractor.ExtractOgg(scd, ogg);
            using var r = new NAudio.Vorbis.VorbisWaveReader(ogg);
            var buf = new float[4096 * r.WaveFormat.Channels];
            long n = 0; int read;
            while ((read = r.Read(buf, 0, buf.Length)) > 0) n += read / r.WaveFormat.Channels;
            return n;
        }
        finally { File.Delete(ogg); }
    }

    [Fact] // [AC-song-waveform-1]
    public void EnsureFor_VorbisScd_WritesSha256NamedV1File()
    {
        string scd = VorbisScd();
        var store = Store();
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(scd, CancellationToken.None));
        var file = Assert.Single(Envelopes());
        Assert.Equal(ShaOf(scd) + ".json", Path.GetFileName(file));
        var env = WaveformFile.TryRead(file)!;
        Assert.Equal(1024, env.Count);
        Assert.Equal(44100, env.SampleRate);
        Assert.Equal(CountDecodedFrames(scd), env.Frames);
        Assert.InRange(env.Peak.Max(), 20, 26); // ffmpeg's sine is 1/8 of full scale, 3 dB less per channel in stereo
        Assert.Empty(Directory.GetFiles(TempDir));
    }

    [Fact] // [AC-song-waveform-1] [EDGE-song-waveform-16]
    public void EnsureFor_AdpcmScdWithLoop_WholeStream()
    {
        string scd = fx.MakeAdpcmScd(loopStart: 1024, loopEnd: 40960);
        File.Copy(scd, SongPath("adpcm.scd"));
        scd = SongPath("adpcm.scd");
        Assert.Equal(WaveformOutcome.Written, Store().EnsureFor(scd, CancellationToken.None));
        var env = WaveformFile.TryRead(Assert.Single(Envelopes()))!;
        Assert.InRange(env.Seconds, 2.9, 3.1); // the 3 s source, not the loop end
    }

    [Fact] // [AC-song-waveform-2]
    public void Backfill_CachedStatsNoEnvelope_PlannedThenSettled()
    {
        string song = FakeSong("a.scd");
        var store = Store();
        var entries = new List<StatsEntry> { new("pl", song, song.ToLowerInvariant(), "A", false) };
        Assert.Equal(new[] { song }, StatsPlan.Build(entries, rel => true && store.IsSettled(rel)).ToDetect);
        var c = new Counter();
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(song, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Empty(StatsPlan.Build(entries, rel => true && store.IsSettled(rel)).ToDetect);
    }

    [Fact] // [AC-song-waveform-3] [EDGE-song-waveform-10]
    public void SameBytesElsewhere_PresentNoAnalyse()
    {
        string a = FakeSong("a.scd", "same");
        var store = Store();
        var c = new Counter();
        store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env));
        string env = Assert.Single(Envelopes());
        var written = File.GetLastWriteTimeUtc(env);
        string moved = Path.Combine(_root, "songs", "renamed.scd");
        File.Copy(a, moved);
        int copies = store.CopiesMade;
        Assert.Equal(WaveformOutcome.Present, store.EnsureFor(moved, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Equal(1, c.Calls);
        Assert.Equal(copies, store.CopiesMade);
        Assert.Equal(written, File.GetLastWriteTimeUtc(env));
        int hashes = store.HashComputations;
        Assert.Equal(WaveformOutcome.Present, store.EnsureFor(a, CancellationToken.None));
        Assert.Equal(hashes, store.HashComputations);
    }

    [Fact] // [AC-song-waveform-3] [EDGE-song-waveform-11]
    public void ChangedBytes_NewHashNewFile_OldKept()
    {
        string a = FakeSong("a.scd", "v1");
        var store = Store();
        var c = new Counter();
        store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env));
        string first = Assert.Single(Envelopes());
        byte[] firstBytes = File.ReadAllBytes(first);
        File.WriteAllText(a, "v2 re-encoded");
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Equal(2, Envelopes().Length);
        Assert.True(File.Exists(Path.Combine(Folder, ShaOf(a) + ".json")));
        Assert.Equal(firstBytes, File.ReadAllBytes(first));
    }

    [Fact] // [AC-song-waveform-4]
    public void TwoRels_BothEnveloped()
    {
        string x = FakeSong("x.scd", "x"), y = FakeSong("y.scd", "y");
        var store = Store();
        var c = new Counter();
        foreach (var f in new[] { x, y }) store.EnsureFor(f, CancellationToken.None, analyse: c.Returning(Env));
        Assert.Equal(2, Envelopes().Length);
        Assert.True(store.IsSettled(x));
        Assert.True(store.IsSettled(y));
    }

    [Fact] // [AC-song-waveform-5] [EDGE-song-waveform-21]
    public void ImportReusedFile_Present_ShortBudgetNotRecorded()
    {
        string a = FakeSong("a.scd");
        var store = Store();
        var c = new Counter();
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(a, CancellationToken.None, WaveformStore.ImportBudget, c.Returning(Env)));
        Assert.Equal(WaveformOutcome.Present, store.EnsureFor(a, CancellationToken.None, WaveformStore.ImportBudget, c.Returning(Env)));
        Assert.Equal(1, c.Calls);

        string b = FakeSong("b.scd", "slow");
        Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?> slow = (_, t, _) =>
        {
            t.WaitHandle.WaitOne(5000);
            t.ThrowIfCancellationRequested();
            return Env();
        };
        Assert.Equal(WaveformOutcome.Failed, store.EnsureFor(b, CancellationToken.None, TimeSpan.FromMilliseconds(50), slow));
        Assert.False(store.IsSettled(b));
        Assert.False(File.Exists(Path.Combine(Folder, ShaOf(b) + ".json")));
    }

    [Fact] // [AC-song-waveform-6]
    public void WriteAtomic_TempThenMove()
    {
        var store = Store();
        string hash = new('a', 64);
        string final = Path.Combine(Folder, hash + ".json");
        store.WriteAtomic(hash, "{\"old\":1}"u8.ToArray());
        store.WriteAtomic(hash, WaveformFile.Serialize(Env()), tmp =>
        {
            Assert.Matches("^" + hash + @"\.json\.tmp-[0-9a-f]{32}$", Path.GetFileName(tmp));
            var files = Directory.GetFiles(Folder).Select(Path.GetFileName).ToArray();
            Assert.Contains(Path.GetFileName(tmp), files);
            Assert.Equal("{\"old\":1}", File.ReadAllText(final)); // the reader still sees the whole old file
        });
        Assert.NotNull(WaveformFile.TryRead(final));
        Assert.Single(Envelopes());
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-13]
    public void WriteAtomic_MoveFails_TempDeletedTargetUntouched_NotRecorded()
    {
        string a = FakeSong("a.scd");
        string target = Path.Combine(Folder, ShaOf(a) + ".json");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "k");
        var store = Store();
        var c = new Counter();
        Assert.Equal(WaveformOutcome.Failed, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp-*"));
        Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
        Assert.False(store.IsSettled(a));
        Directory.Delete(target, true);
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env)));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-4]
    public void OuterCancelled_NoFileNoTemp_NotRecorded()
    {
        string a = FakeSong("a.scd");
        var store = Store();
        var c = new Counter();
        Assert.ThrowsAny<OperationCanceledException>(() => store.EnsureFor(a, new CancellationToken(true), analyse: c.Returning(Env)));
        using var cts = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => store.EnsureFor(a, cts.Token,
            analyse: (_, _, _) => { cts.Cancel(); return Env(); }));
        Assert.Empty(Envelopes());
        Assert.Empty(Directory.GetFiles(TempDir));
        Assert.False(store.IsSettled(a));
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env)));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-5]
    public void FullBudgetExpired_ReturnsNormally_Recorded()
    {
        string a = FakeSong("a.scd");
        var store = Store(TimeSpan.FromMilliseconds(50));
        int calls = 0;
        Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?> slow = (_, t, _) =>
        {
            calls++;
            t.WaitHandle.WaitOne(5000);
            throw new InvalidOperationException("killed");
        };
        Assert.Equal(WaveformOutcome.NoEnvelope, store.EnsureFor(a, CancellationToken.None, analyse: slow));
        Assert.Empty(Envelopes());
        Assert.Empty(Directory.GetFiles(TempDir));
        Assert.True(store.IsSettled(a));
        store.EnsureFor(a, CancellationToken.None, analyse: slow);
        Assert.Equal(1, calls);

        string b = FakeSong("b.scd", "b");
        using var cts = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => store.EnsureFor(b, cts.Token,
            analyse: (_, t, _) => { cts.Cancel(); t.ThrowIfCancellationRequested(); return null; }));
        Assert.False(store.IsSettled(b));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-5]
    public void FfmpegTimeoutAtDeadline_CountsAsLimit_Recorded()
    {
        string a = FakeSong("a.scd");
        var store = Store(TimeSpan.FromMilliseconds(300));
        Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?> killed = (_, _, left) =>
        {
            while (left() > TimeSpan.FromMilliseconds(50)) Thread.Sleep(5); // ffmpeg killed just before the token fires
            throw new InvalidOperationException("Couldn't convert this ADPCM track: x", new TimeoutException());
        };
        Assert.Equal(WaveformOutcome.NoEnvelope, store.EnsureFor(a, CancellationToken.None, analyse: killed));
        Assert.True(store.IsSettled(a));
    }

    [Theory] // [AC-song-waveform-6] [EDGE-song-waveform-5]
    [InlineData(true, false, 0, true)]
    [InlineData(false, true, 59950, true)]
    [InlineData(false, true, 30000, false)]
    [InlineData(false, false, 60000, false)]
    [InlineData(false, false, 59900, false, "ioe")] // a deterministic failure late in the limit is not a timeout
    [InlineData(false, true, 59900, true)]
    [InlineData(false, true, 59899, false)]
    public void LimitRanOut_Rules(bool cancelled, bool ffmpegTimeout, int elapsedMs, bool expected, string? other = null)
    {
        Exception ex = ffmpegTimeout ? new InvalidOperationException("x", new TimeoutException())
            : other == "ioe" ? new InvalidOperationException("no inner") : new IOException();
        Assert.Equal(expected, WaveformStore.LimitRanOut(ex, cancelled, TimeSpan.FromMilliseconds(elapsedMs), TimeSpan.FromSeconds(60)));
    }

    [Theory] // [AC-song-waveform-6] [EDGE-song-waveform-33]
    [InlineData(0, 60.0)]
    [InlineData(120, 45.0)]
    [InlineData(158, 7.0)]
    [InlineData(161, null)]
    [InlineData(200, null)]
    public void StepBudget_Math(int elapsedS, double? expectedS)
    {
        var b = WaveformStore.StepBudget(TimeSpan.FromSeconds(elapsedS), TimeSpan.FromMinutes(3), WaveformStore.Budget);
        Assert.Equal(expectedS, b?.TotalSeconds);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-33]
    public void AdpcmTranscode_GetsTimeLeft()
    {
        string copy = AdpcmScdFixture.CopyOf(fx.MakeAdpcmScd());
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                ScdOggExtractor.WithExtractedOggFromCopy(copy, _ => 0, () => TimeSpan.FromMilliseconds(1), quietFfmpegLog: true));
            Assert.IsType<TimeoutException>(ex.InnerException);
            Assert.False(WaveformStore.IsSessionFailure(ex));
        }
        finally { File.Delete(copy); }
    }

    private string UnsupportedScd(int dataLength, SscfWaveFormat format)
    {
        var (scd, old) = AdpcmScdFixture.LoadDefault();
        scd.Replace(old, new ScdAudioEntry(old, dataLength, 2, 44100, format));
        string p = WriteScd(scd);
        var back = ScdFile.Import(AdpcmScdFixture.CopyOf(p)).Audio[0];
        Assert.Equal(format, back.Format);
        Assert.Null(back.Data);
        return p;
    }

    public static TheoryData<string> RecordedClasses() => new() { "undecodable", "xma", "nodata", "emptyadpcm", "garbage", "seam-invalid", "seam-short" };

    [Theory] // [AC-song-waveform-6] [EDGE-song-waveform-3]
    [MemberData(nameof(RecordedClasses))]
    public void FailureClasses_Recorded(string kind)
    {
        var store = Store();
        var c = new Counter();
        Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?>? seam = null;
        string song;
        switch (kind)
        {
            case "undecodable": song = SongPath("u.scd"); File.Copy(fx.WriteUndecodableScd(), song); break;
            case "xma": song = UnsupportedScd(1000, SscfWaveFormat.Xma); break;
            case "nodata": song = UnsupportedScd(0, SscfWaveFormat.MsAdPcm); break;
            case "emptyadpcm":
                {
                    var (fmt, _) = fx.MakeAdpcm(2, 44100);
                    var (scd, old) = AdpcmScdFixture.LoadDefault();
                    scd.Replace(old, AdpcmScdFixture.AdpcmEntry(old, fmt, Array.Empty<byte>(), 2, 44100, dataLength: 1000));
                    song = WriteScd(scd);
                    break;
                }
            case "garbage": song = SongPath("g.scd"); File.WriteAllBytes(song, Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray()); break;
            case "seam-invalid": song = FakeSong("i.scd"); seam = c.Throwing(() => new InvalidDataException()); break;
            default: song = FakeSong("s.scd"); seam = c.Returning(() => null); break;
        }
        Assert.Equal(WaveformOutcome.NoEnvelope, store.EnsureFor(song, CancellationToken.None, analyse: seam));
        Assert.Empty(Envelopes());
        Assert.True(store.IsSettled(song));
        int before = c.Calls;
        Assert.Equal(WaveformOutcome.NoEnvelope, store.EnsureFor(song, CancellationToken.None, analyse: c.Throwing(() => new Exception("must not run"))));
        Assert.Equal(before, c.Calls);
        Assert.Empty(Directory.GetFiles(TempDir));
    }

    public static TheoryData<string> NotRecordedClasses() => new() { "io", "access", "ffmpeg-timeout", "win32", "locked" };

    [Theory] // [AC-song-waveform-6] [EDGE-song-waveform-7]
    [MemberData(nameof(NotRecordedClasses))]
    public void FailureClasses_NotRecorded(string kind)
    {
        string song = FakeSong(kind + ".scd");
        var store = Store();
        var c = new Counter();
        Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?> seam = kind switch
        {
            "io" => c.Throwing(() => new IOException()),
            "access" => c.Throwing(() => new UnauthorizedAccessException()),
            "ffmpeg-timeout" => c.Throwing(() => new InvalidOperationException("Couldn't convert this ADPCM track: x", new TimeoutException())),
            "win32" => c.Throwing(() => new Win32Exception()),
            _ => c.Returning(Env),
        };
        if (kind == "locked")
        {
            using var hold = new FileStream(song, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Equal(WaveformOutcome.Failed, store.EnsureFor(song, CancellationToken.None, analyse: seam));
        }
        else Assert.Equal(WaveformOutcome.Failed, store.EnsureFor(song, CancellationToken.None, analyse: seam));
        Assert.False(store.IsSettled(song));
        int before = c.Calls;
        store.EnsureFor(song, CancellationToken.None, analyse: c.Returning(Env));
        Assert.Equal(before + 1, c.Calls);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-3] [EDGE-song-waveform-7]
    public void IsSessionFailure_Classifier()
    {
        Assert.True(WaveformStore.IsSessionFailure(new InvalidDataException()));
        Assert.True(WaveformStore.IsSessionFailure(new InvalidOperationException("x")));
        Assert.True(WaveformStore.IsSessionFailure(new InvalidOperationException("x", new InvalidOperationException())));
        Assert.False(WaveformStore.IsSessionFailure(new InvalidOperationException("x", new TimeoutException())));
        Assert.False(WaveformStore.IsSessionFailure(new IOException()));
        Assert.False(WaveformStore.IsSessionFailure(new EndOfStreamException()));
        Assert.False(WaveformStore.IsSessionFailure(new UnauthorizedAccessException()));
        Assert.False(WaveformStore.IsSessionFailure(new Win32Exception()));
        Assert.False(WaveformStore.IsSessionFailure(new OperationCanceledException()));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-3]
    public void ParseWrap_RuntimeErrorsBecomeInvalidData()
    {
        string g = SongPath("garbage.scd");
        File.WriteAllBytes(g, Enumerable.Range(0, 4096).Select(i => (byte)(i * 13)).ToArray());
        var ex = Assert.Throws<InvalidDataException>(() => ScdOggExtractor.WithExtractedOggFromCopy(g, _ => 0));
        Assert.NotNull(ex.InnerException);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-1]
    public void ShortStream_NoFile_NotRetriedThisSession()
    {
        string a = FakeSong("a.scd");
        var store = Store();
        var c = new Counter();
        Assert.Equal(WaveformOutcome.NoEnvelope, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(() => null)));
        Assert.Empty(Envelopes());
        Assert.True(store.IsSettled(a));
        store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(() => null));
        Assert.Equal(1, c.Calls);
    }

    [Fact] // [AC-song-waveform-6]
    public void Recorded_RetriedInNewSession()
    {
        string a = FakeSong("a.scd");
        var c = new Counter();
        Store().EnsureFor(a, CancellationToken.None, analyse: c.Returning(() => null));
        Store().EnsureFor(a, CancellationToken.None, analyse: c.Returning(() => null));
        Assert.Equal(2, c.Calls);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-6]
    public void Over64MB_NeverRead_Recorded()
    {
        string big = SongPath("big.scd");
        using (var fs = File.Create(big)) fs.SetLength(WaveformStore.MaxScdBytes + 1);
        var store = Store();
        var c = new Counter();
        Assert.Equal(WaveformOutcome.NoEnvelope, store.EnsureFor(big, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Equal(0, c.Calls);
        Assert.Equal(0, store.HashComputations);
        Assert.True(store.IsSettled(big));
        Assert.Null(store.TryLoad(big));
        Assert.Equal(0, store.HashComputations);
    }

    [Fact] // [AC-song-waveform-7] [EDGE-song-waveform-32]
    public void NoFileEverDeleted()
    {
        Directory.CreateDirectory(Folder);
        var planted = new Dictionary<string, byte[]>
        {
            [Path.Combine(Folder, new string('b', 64) + ".json")] = WaveformFile.Serialize(Env()),
            [Path.Combine(Folder, new string('c', 64) + ".json")] = "{}"u8.ToArray(),
            [Path.Combine(Folder, new string('D', 64) + ".json")] = "x"u8.ToArray(),
            [Path.Combine(Folder, new string('e', 64) + ".json.tmp-abc")] = "t"u8.ToArray(),
            [Path.Combine(Folder, "notes.txt")] = "n"u8.ToArray(),
            [Path.Combine(Folder, "sub", new string('f', 64) + ".json")] = "s"u8.ToArray(),
        };
        foreach (var (p, b) in planted) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, b); }
        var times = planted.Keys.ToDictionary(p => p, File.GetLastWriteTimeUtc);
        var store = Store();
        var c = new Counter();
        string a = FakeSong("a.scd", "a"), b2 = FakeSong("b.scd", "a"), f = FakeSong("f.scd", "f");
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Equal(WaveformOutcome.Present, store.EnsureFor(b2, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Equal(WaveformOutcome.NoEnvelope, store.EnsureFor(f, CancellationToken.None, analyse: c.Returning(() => null)));
        foreach (var (p, bytes) in planted)
        {
            Assert.Equal(bytes, File.ReadAllBytes(p));
            Assert.Equal(times[p], File.GetLastWriteTimeUtc(p));
        }
    }

    [Fact] // [AC-song-waveform-9] [EDGE-song-waveform-23]
    public void TryLoad_NoRehashOfUnchangedFile()
    {
        string a = FakeSong("a.scd");
        var store = Store();
        Assert.Null(store.TryLoad(a));
        store.WriteAtomic(ShaOf(a), WaveformFile.Serialize(Env()));
        Assert.NotNull(store.TryLoad(a));
        Assert.Equal(1, store.HashComputations);
    }

    [Fact] // [EDGE-song-waveform-8]
    public void FileChangedAfterCopy_NamedByCopyHash()
    {
        string a = FakeSong("a.scd", "original");
        var store = Store();
        string? copyHash = null;
        store.AfterCopied = p => { File.WriteAllText(p, "changed later"); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(1)); };
        store.EnsureFor(a, CancellationToken.None, analyse: (copy, _, _) => { copyHash = ShaOf(copy); return Env(); });
        Assert.Equal(WaveformStore.Sha256Hex("original"u8), copyHash);
        Assert.Equal(copyHash + ".json", Path.GetFileName(Assert.Single(Envelopes())));
        store.AfterCopied = null;
        Assert.False(store.IsSettled(a));
    }

    [Fact] // [EDGE-song-waveform-36]
    public void FileChangedBetweenHashAndCopy_UsesCopyHash()
    {
        string a = FakeSong("a.scd", "first");
        var store = Store();
        store.AfterHashed = p => { File.WriteAllText(p, "second audio"); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(1)); };
        store.EnsureFor(a, CancellationToken.None, analyse: (_, _, _) => Env());
        Assert.Equal(WaveformStore.Sha256Hex("second audio"u8) + ".json", Path.GetFileName(Assert.Single(Envelopes())));
        Assert.NotEqual(WaveformStore.Sha256Hex("first"u8), store.KnownHash(a));
    }

    [Fact] // [EDGE-song-waveform-35]
    public void EnvelopePresent_HashOnly_NoTempCopy()
    {
        string a = FakeSong("a.scd");
        new WaveformStore(Folder).WriteAtomic(ShaOf(a), WaveformFile.Serialize(Env()));
        var store = Store();
        var c = new Counter();
        store.AfterHashed = _ => Assert.Empty(Directory.GetFiles(TempDir));
        Assert.Equal(WaveformOutcome.Present, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Equal(1, store.HashComputations);
        Assert.Equal(0, store.CopiesMade);
        Assert.Equal(0, c.Calls);
        Assert.Empty(Directory.GetFiles(TempDir));
    }

    [Fact] // [EDGE-song-waveform-9]
    public void DuplicateContent_OneFileBothSettled()
    {
        string a = FakeSong("a.scd", "dup"), b = FakeSong("b.scd", "dup");
        var store = Store();
        var c = new Counter();
        store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env));
        store.EnsureFor(b, CancellationToken.None, analyse: c.Returning(Env));
        Assert.Single(Envelopes());
        Assert.True(store.IsSettled(a));
        Assert.True(store.IsSettled(b));
    }

    [Fact] // [EDGE-song-waveform-12]
    public void CorruptExisting_Rewritten()
    {
        string a = FakeSong("a.scd");
        Directory.CreateDirectory(Folder);
        string target = Path.Combine(Folder, ShaOf(a) + ".json");
        File.WriteAllText(target, "{}");
        var store = Store();
        store.TryLoad(a); // caches the hash
        Assert.False(store.IsSettled(a));
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(a, CancellationToken.None, analyse: new Counter().Returning(Env)));
        Assert.NotNull(WaveformFile.TryRead(target));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-13]
    public void FolderCantBeMade_FailsBeforeDecode()
    {
        string a = FakeSong("a.scd");
        File.WriteAllText(Folder, "a file where the folder goes");
        var store = Store();
        var c = new Counter();
        Assert.Equal(WaveformOutcome.Failed, store.EnsureFor(a, CancellationToken.None, analyse: c.Returning(Env)));
        Assert.Equal(0, c.Calls);
        Assert.Equal(0, store.CopiesMade);
        Assert.False(store.IsSettled(a));
    }

    [Fact] // [EDGE-song-waveform-14]
    public void IsSettled_MissingFile_True() => Assert.True(Store().IsSettled(SongPath("nope.scd")));

    [Fact] // [EDGE-song-waveform-18]
    public void SharedOpen_ReadsWhileWriterHoldsFile()
    {
        string a = FakeSong("a.scd");
        var store = Store();
        using (new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            Assert.Equal(WaveformOutcome.Written, store.EnsureFor(a, CancellationToken.None, analyse: new Counter().Returning(Env)));
        string json = Assert.Single(Envelopes());
        using (new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.NotNull(WaveformFile.TryRead(json));
            Assert.NotNull(store.TryLoad(a));
        }
    }

    [Fact] // [EDGE-song-waveform-29]
    public void TryLoad_MissingFile_Throws() =>
        Assert.ThrowsAny<IOException>(() => Store().TryLoad(SongPath("missing.scd")));
}
