using System.Collections.Concurrent;
using System.Reflection;
using NAudio.Wave;
using Pickles_Playlist_Editor.Utils;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

[Collection("ffmpeg")]
public sealed class PlaybackEngineTests : IDisposable
{
    private readonly AudioFixtures _fx = new();
    private readonly ITestOutputHelper _log;
    private readonly List<FakeAudioOutput> _outputs = new();
    private readonly ConcurrentQueue<string> _warnings = new();

    public PlaybackEngineTests(ITestOutputHelper log)
    {
        _log = log;
        Environment.CurrentDirectory = AppContext.BaseDirectory;
    }

    public void Dispose() => _fx.Dispose();

    private PlaybackEngine NewEngine() => new(() => { var o = new FakeAudioOutput(); lock (_outputs) _outputs.Add(o); return o; }, w => _warnings.Enqueue(w));

    private FakeAudioOutput Last { get { lock (_outputs) return _outputs[^1]; } }

    private static bool WaitFor(Func<bool> cond, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond()) { if (sw.ElapsedMilliseconds > ms) return false; Thread.Sleep(10); }
        return true;
    }

    [Fact] // [AC-x64-naudio-3]
    public void TrackEnd_InvokesOnEndedOnce()
    {
        var engine = NewEngine();
        var ended = new ConcurrentQueue<long>();
        string ogg = _fx.MakeSineOgg(1);

        long genA = engine.Open(ogg, g => ended.Enqueue(g));
        Last.DrainAndEnd();
        Assert.True(WaitFor(() => ended.Count == 1));
        Thread.Sleep(200);
        Assert.Equal(new[] { genA }, ended.ToArray());
        Assert.False(engine.IsPlaying);
        Assert.True(engine.IsCurrent(genA));

        // A later session reports its own generation, never a stale or fresh read.
        long genB = engine.Open(ogg, g => ended.Enqueue(g));
        Assert.NotEqual(genA, genB);
        Last.DrainAndEnd();
        Assert.True(WaitFor(() => ended.Count == 2));
        Assert.Equal(new[] { genA, genB }, ended.ToArray());
    }

    [Fact] // [AC-x64-naudio-3] [EDGE-x64-naudio-2]
    public void Stop_NeverInvokesOnEnded()
    {
        var engine = NewEngine();
        int ended = 0;
        engine.Open(_fx.MakeSineOgg(2), _ => Interlocked.Increment(ref ended));
        var output = Last;
        engine.Stop();
        output.FireStopped(null); // the device reports the stop after the fact
        Thread.Sleep(300);
        Assert.Equal(0, ended);
        Assert.False(engine.IsPlaying);
        Assert.True(output.Disposed);
    }

    [Fact] // [AC-x64-naudio-3] [EDGE-x64-naudio-24]
    public void TrackEnd_ThenOpenOrStop_BeforeQueuedAdvance_IsNotCurrent()
    {
        string ogg = _fx.MakeSineOgg(1);
        foreach (var variant in new[] { "open", "stop", "none" })
        {
            var engine = NewEngine();
            var queue = new ConcurrentQueue<long>(); // stands in for DispatcherQueue.TryEnqueue
            long genA = engine.Open(ogg, g => queue.Enqueue(g));
            Last.DrainAndEnd();
            Assert.True(WaitFor(() => queue.Count == 1));
            Assert.False(engine.IsPlaying);

            long genB = 0;
            if (variant == "open") genB = engine.Open(ogg, _ => { });
            if (variant == "stop") engine.Stop();

            Assert.True(queue.TryDequeue(out long queued));
            Assert.Equal(genA, queued);
            Assert.Equal(variant == "none", engine.IsCurrent(queued));
            if (variant == "open") Assert.True(engine.IsCurrent(genB));
            engine.Stop();
        }
    }

    [Fact] // [AC-x64-naudio-3] [EDGE-x64-naudio-31] [EDGE-x64-naudio-1]
    public void StoppedA_DuringOpenB_AfterGenBump_NoOnEndedForA()
    {
        string ogg = _fx.MakeSineOgg(2);
        var engine = NewEngine();
        int endedA = 0;
        long genA = engine.Open(ogg, _ => Interlocked.Increment(ref endedA));
        var outA = Last;

        using var atHook = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        engine.TestHook = p => { if (p == "open-after-gen") { atHook.Set(); release.Wait(); } };
        long genB = 0;
        var t1 = new Thread(() => genB = engine.Open(ogg, _ => { }));
        t1.Start();
        Assert.True(atHook.Wait(5000));
        engine.TestHook = null;

        outA.FireStopped(null);
        release.Set();
        t1.Join();

        Thread.Sleep(300);
        Assert.Equal(0, endedA);
        Assert.True(engine.IsPlaying);
        Assert.True(engine.IsCurrent(genB));
        Assert.False(engine.IsCurrent(genA));
    }

    [Fact] // [AC-x64-naudio-3] [EDGE-x64-naudio-31]
    public void StoppedA_HeldBetweenCheckAndWrite_OpenBBlocks_BEndsPlaying()
    {
        string ogg = _fx.MakeSineOgg(2);
        var engine = NewEngine();
        var endedA = new ConcurrentQueue<long>();
        long genA = engine.Open(ogg, g => endedA.Enqueue(g));
        var outA = Last;
        int factoryCallsBefore;
        lock (_outputs) factoryCallsBefore = _outputs.Count;

        using var atHook = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        engine.TestHook = p => { if (p == "stopped-after-check") { atHook.Set(); release.Wait(); } };
        var t2 = outA.FireStoppedAsync(null);
        Assert.True(atHook.Wait(5000));

        long genB = 0;
        var t1 = new Thread(() => genB = engine.Open(ogg, _ => { }));
        t1.Start();
        Thread.Sleep(200);
        lock (_outputs) Assert.Equal(factoryCallsBefore, _outputs.Count); // Open(B) waits on the state lock

        release.Set();
        t2.Join();
        t1.Join();
        engine.TestHook = null;

        Assert.True(WaitFor(() => endedA.Count == 1));
        Assert.Equal(genA, endedA.Single());
        Assert.False(engine.IsCurrent(genA));
        Assert.True(engine.IsPlaying);
        Assert.True(engine.IsCurrent(genB));
    }

    [Fact] // [AC-x64-naudio-3]
    public void StopDuringOpenIo_OpenDoesNotSetPlaying()
    {
        string ogg = _fx.MakeSineOgg(2);
        string copy = Path.Combine(_fx.Dir, "deletable.ogg");
        File.Copy(ogg, copy);
        var engine = NewEngine();
        using var atHook = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        engine.TestHook = p => { if (p == "open-after-gen") { atHook.Set(); release.Wait(); } };
        var t1 = new Thread(() => engine.Open(copy, _ => { }));
        t1.Start();
        Assert.True(atHook.Wait(5000));
        engine.Stop();
        release.Set();
        t1.Join();

        Assert.False(engine.IsPlaying);
        Assert.True(Last.Disposed);
        File.Delete(copy); // the reader was closed
        Assert.False(File.Exists(copy));
    }

    [Fact] // NAudio 3.4: WaveOut.Dispose waits for its playback thread, whose Stopped handler takes the engine's lock
    public void SwitchAndStop_WithAnOutputWhoseDisposeWaitsForStopped_DoNotDeadlock()
    {
        var made = new List<FakeAudioOutput>();
        var engine = new PlaybackEngine(() =>
        {
            var o = new FakeAudioOutput { DisposeWaitsForStopped = true };
            lock (made) made.Add(o);
            return o;
        }, w => _warnings.Enqueue(w));
        int ended = 0;
        string ogg = _fx.MakeSineOgg(2);

        engine.Open(ogg, _ => Interlocked.Increment(ref ended));
        engine.Open(ogg, _ => Interlocked.Increment(ref ended)); // switching songs disposes the first output
        engine.Stop();
        Thread.Sleep(200);

        Assert.Equal(2, made.Count);
        Assert.All(made, o => Assert.True(o.Disposed));
        Assert.All(made, o => Assert.False(o.DisposeTimedOut));
        Assert.Equal(0, ended); // the late Stopped events are stale: no onEnded
        Assert.False(engine.IsPlaying);
        Assert.Empty(_warnings);
    }

    [Fact] // NAudio 3.4: WaveOut.Dispose never returns while the decoder is stuck inside Read
    public void StopAndSwitch_WithAStuckDispose_ReturnWithinTheBound_AndWarnOnceEach()
    {
        using var stuck = new ManualResetEventSlim();
        var made = new List<FakeAudioOutput>();
        var engine = new PlaybackEngine(() =>
        {
            var o = new FakeAudioOutput { DisposeBlocksUntil = stuck };
            lock (made) made.Add(o);
            return o;
        }, w => _warnings.Enqueue(w)) { DisposeTimeout = TimeSpan.FromMilliseconds(300) };
        string ogg = _fx.MakeSineOgg(2);

        engine.Open(ogg, _ => { });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        engine.Open(ogg, _ => { }); // switching songs releases the first output
        engine.Stop();
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 3000, $"took {sw.ElapsedMilliseconds} ms");
        Assert.False(engine.IsPlaying);
        Assert.Equal(2, _warnings.Count(w => w.StartsWith("Releasing the audio device timed out")));
        Assert.All(made, o => Assert.False(o.Disposed));

        stuck.Set(); // the decoder returns: the devices are released
        Assert.True(WaitFor(() => made.All(o => o.Disposed)));
        Assert.Equal(2, _warnings.Count);
    }

    [Fact] // a pause that lands as the song runs out: the device's Stopped arrives, and is handled, while paused
    public void StoppedWhilePaused_ResumeRestartsTheDevice_WhichThenEndsTheSong()
    {
        var engine = NewEngine();
        var ended = new ConcurrentQueue<long>();
        long gen = engine.Open(_fx.MakeSineOgg(1), g => ended.Enqueue(g));
        var output = Last;

        engine.TogglePause();
        Assert.True(engine.IsPaused);
        output.FireStopped(null); // the device ran out just before the pause took effect
        Thread.Sleep(200);
        Assert.Empty(ended);
        Assert.True(engine.IsPaused);

        engine.TogglePause(); // resume: the device is restarted, not resumed
        Assert.Equal(1, output.RestartCalls);
        Assert.True(engine.IsPlaying);
        Assert.False(engine.IsPaused);

        output.DrainAndEnd(); // the restarted run reads to the end (or from a seek) and reports it
        Assert.True(WaitFor(() => ended.Count == 1));
        Assert.Equal(new[] { gen }, ended.ToArray());
        Assert.False(engine.IsPlaying);

        // The flag belongs to that song: the next one pauses and resumes normally.
        engine.Open(_fx.MakeSineOgg(2), g => ended.Enqueue(g));
        engine.TogglePause();
        engine.TogglePause();
        Assert.True(engine.IsPlaying);
        Assert.Equal(0, Last.RestartCalls);
        Assert.Single(ended);
        engine.Stop();
    }

    [Fact] // a device error that lands just after a pause: the resume restarts it and a repeat error is reported
    public void ErrorWhilePaused_ResumeRestarts_ARepeatErrorIsWarned()
    {
        var engine = NewEngine();
        int ended = 0;
        engine.Open(_fx.MakeSineOgg(2), _ => Interlocked.Increment(ref ended));
        var output = Last;

        engine.TogglePause();
        output.FireStopped(new IOException("unplugged"));
        engine.TogglePause();
        Assert.Equal(1, output.RestartCalls);

        output.FireStopped(new IOException("unplugged")); // still unplugged
        Assert.False(engine.IsPlaying);
        Assert.Single(_warnings, w => w.Contains("unplugged"));
        Thread.Sleep(200);
        Assert.Equal(0, ended);
    }

    [Fact] // [EDGE-x64-naudio-9]
    public void SeekWhilePaused_UpdatesPosition_StaysPaused()
    {
        var engine = NewEngine();
        engine.Open(_fx.MakeSineOgg(6), _ => { });
        engine.TogglePause();
        Assert.True(engine.IsPaused);
        engine.Seek(TimeSpan.FromSeconds(3));
        Assert.InRange(engine.Position.TotalMilliseconds, 2999, 3001);
        Assert.True(engine.IsPaused);
        engine.TogglePause();
        Assert.False(engine.IsPaused);
        Assert.True(engine.IsPlaying);
    }

    [Fact] // [EDGE-x64-naudio-7]
    public void Seek_IsClampedShortOfTheEnd()
    {
        var engine = NewEngine();
        engine.Open(_fx.MakeSineOgg(30), _ => { });
        engine.Seek(TimeSpan.FromSeconds(99));
        Assert.InRange(engine.Position.TotalSeconds, engine.Duration.TotalSeconds - 0.51, engine.Duration.TotalSeconds - 0.49);
        engine.Seek(TimeSpan.FromSeconds(-5));
        Assert.Equal(TimeSpan.Zero, engine.Position);

        // NAudio.Vorbis 3 throws seeking into a final page longer than the clamp (a short file's is ~0.9 s):
        // the seek steps back instead of failing, still lands near the end and warns nothing.
        engine.Open(_fx.MakeSineOgg(4), _ => { });
        engine.Seek(TimeSpan.FromSeconds(99));
        Assert.InRange(engine.Position.TotalSeconds, engine.Duration.TotalSeconds - 1.51, engine.Duration.TotalSeconds - 0.49);
        Assert.Empty(_warnings);
    }

    private static float Peak(ISampleProvider source)
    {
        var buf = new float[44100];
        int got = 0, n;
        while (got < buf.Length && (n = source.Read(buf.AsSpan(got))) > 0) got += n;
        return buf.Take(got).Max(Math.Abs);
    }

    [Fact] // [AC-x64-naudio-4] [EDGE-x64-naudio-10]
    public void Volume_ScalesTheSamples_BeforeAndDuringPlayback()
    {
        string ogg = _fx.MakeSineOgg(6);
        var engine = NewEngine();
        engine.Open(ogg, _ => { });
        float full = Peak(Last.Source!);
        Assert.True(full > 0.05f, $"full peak {full}");

        engine.Volume = 40; // live change
        Assert.InRange(Peak(Last.Source!) / full, 0.38f, 0.42f);
        engine.Volume = 0;
        Assert.Equal(0f, Peak(Last.Source!));

        engine.Volume = 150; // clamped
        Assert.Equal(100, engine.Volume);
        engine.Volume = -5;
        Assert.Equal(0, engine.Volume);
        engine.Volume = 25; // carried into the next song
        engine.Open(ogg, _ => { });
        Assert.InRange(Peak(Last.Source!) / full, 0.23f, 0.27f);
    }

    [Fact] // [AC-x64-naudio-4]
    public void Duration_IsTheTrackLength_AndZeroWhenStopped()
    {
        var engine = NewEngine();
        engine.Open(_fx.MakeSineOgg(3), _ => { });
        Assert.InRange(engine.Duration.TotalSeconds, 2.9, 3.1);
        engine.Stop();
        Assert.Equal(TimeSpan.Zero, engine.Duration);
    }

    [Fact] // [EDGE-x64-naudio-8]
    public void NothingOpen_EveryCallIsANoOp()
    {
        var engine = NewEngine();
        engine.Seek(TimeSpan.FromSeconds(3));
        engine.TogglePause();
        engine.Stop();
        engine.Volume = 50;
        Assert.Equal(TimeSpan.Zero, engine.Position);
        Assert.Equal(TimeSpan.Zero, engine.Duration);
        Assert.False(engine.IsPlaying);
        Assert.False(engine.IsPaused);
        Assert.Empty(_warnings);
    }

    [Fact] // [EDGE-x64-naudio-7]
    public void Seek_OnTrackShorterThanOneSecond_GoesToStart()
    {
        var engine = NewEngine();
        engine.Open(_fx.MakeSineOgg(0.6), _ => { });
        engine.Seek(TimeSpan.FromSeconds(0.4));
        Assert.Equal(TimeSpan.Zero, engine.Position);
        Assert.True(engine.IsPlaying);
    }

    [Fact] // [EDGE-x64-naudio-12]
    public void AfterNaturalEnd_StopOrOpen_ReleasesTheFile()
    {
        foreach (bool reopen in new[] { false, true })
        {
            string copy = Path.Combine(_fx.Dir, $"ended-{reopen}.ogg");
            File.Copy(_fx.MakeSineOgg(1), copy);
            var engine = NewEngine();
            int ended = 0;
            engine.Open(copy, _ => Interlocked.Increment(ref ended));
            Last.DrainAndEnd();
            Assert.True(WaitFor(() => ended == 1));
            Assert.ThrowsAny<IOException>(() => File.Delete(copy)); // held until the next call
            if (reopen) engine.Open(_fx.MakeSineOgg(1), _ => { }); else engine.Stop();
            File.Delete(copy);
            Assert.False(File.Exists(copy));
        }
    }

    [Fact] // [EDGE-x64-naudio-12] Play tears the old song down before it deletes the old temp file.
    public void PlayerPlay_StopsBeforeCleaningUp()
    {
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Player.cs"));
        string play = src[src.IndexOf("public static void Play(", StringComparison.Ordinal)..];
        play = play[..play.IndexOf("ExtractOgg", StringComparison.Ordinal)];
        int stop = play.IndexOf("Stop();", StringComparison.Ordinal);
        Assert.True(stop >= 0 && stop < play.IndexOf("CleanupExtractedTempFile();", StringComparison.Ordinal));
        Assert.DoesNotContain("if (IsPlaying) Stop();", play);
    }

    [Fact] // [AC-x64-naudio-4] [EDGE-x64-naudio-4]
    public void InitThrows_ReportsPlaybackCouldNotStart_AndReleasesEverything()
    {
        string copy = Path.Combine(_fx.Dir, "init.ogg");
        File.Copy(_fx.MakeSineOgg(2), copy);
        FakeAudioOutput? made = null;
        var engine = new PlaybackEngine(() => made = new FakeAudioOutput { ThrowOnInit = true }, w => _warnings.Enqueue(w));
        var ex = Assert.Throws<InvalidOperationException>(() => engine.Open(copy, _ => { }));
        Assert.StartsWith("Playback could not be started", ex.Message);
        Assert.False(engine.IsPlaying);
        Assert.True(made!.Disposed);
        File.Delete(copy);
    }

    [Fact] // [AC-x64-naudio-4] [EDGE-x64-naudio-4]
    public void PlayThrows_ReportsPlaybackCouldNotStart_AndTearsDown()
    {
        string copy = Path.Combine(_fx.Dir, "play.ogg");
        File.Copy(_fx.MakeSineOgg(2), copy);
        FakeAudioOutput? made = null;
        var engine = new PlaybackEngine(() => made = new FakeAudioOutput { ThrowOnPlay = true }, w => _warnings.Enqueue(w));
        var ex = Assert.Throws<InvalidOperationException>(() => engine.Open(copy, _ => { }));
        Assert.StartsWith("Playback could not be started", ex.Message);
        Assert.False(engine.IsPlaying);
        Assert.True(made!.Disposed);
        File.Delete(copy);
    }

    [Fact] // [AC-x64-naudio-4] [EDGE-x64-naudio-5]
    public void Open_GarbageFile_ThrowsDecoderMessage()
    {
        string junk = Path.Combine(_fx.Dir, "junk.ogg");
        File.WriteAllBytes(junk, Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray());
        var ex = Assert.Throws<InvalidOperationException>(() => NewEngine().Open(junk, _ => { }));
        Assert.StartsWith("The audio decoder could not open this track", ex.Message);
    }

    [Fact] // [AC-x64-naudio-3] [EDGE-x64-naudio-3]
    public void DeviceError_LogsAndStops_WithoutAdvancing()
    {
        var engine = NewEngine();
        int ended = 0;
        engine.Open(_fx.MakeSineOgg(2), _ => Interlocked.Increment(ref ended));
        Last.FireStopped(new IOException("device unplugged"));
        Thread.Sleep(300);
        Assert.Equal(0, ended);
        Assert.False(engine.IsPlaying);
        Assert.Single(_warnings, w => w.Contains("device unplugged"));
    }

    [Fact] // [EDGE-x64-naudio-11]
    public void PauseRefused_StateUnchanged_Logged()
    {
        var engine = NewEngine();
        engine.Open(_fx.MakeSineOgg(2), _ => { });
        Last.ThrowOnPause = true;
        engine.TogglePause();
        Assert.False(engine.IsPaused);
        Assert.True(engine.IsPlaying);
        Assert.Single(_warnings, w => w.StartsWith("Pause/resume refused"));
    }

    [Fact] // [AC-x64-naudio-10]
    public void RealtimeEqualizer_IsGone()
    {
        var names = typeof(OggAnalysis).Assembly.GetType("Pickles_Playlist_Editor.Player")!
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Select(m => m.Name).ToList();
        Assert.DoesNotContain("ApplyRealtimeEqualizer", names);
        Assert.DoesNotContain("DisableRealtimeEqualizer", names);
    }

    [Fact] // [AC-x64-naudio-4] [EDGE-x64-naudio-5]
    public void Open_MissingFile_ThrowsDecoderMessage()
    {
        var engine = NewEngine();
        var ex = Assert.Throws<InvalidOperationException>(() => engine.Open(Path.Combine(_fx.Dir, "nope.ogg"), _ => { }));
        Assert.StartsWith("The audio decoder could not open this track", ex.Message);
        Assert.False(engine.IsPlaying);
    }

    [Fact] // [EDGE-x64-naudio-26] [EDGE-x64-naudio-6]
    public void ReadAfterStop_Silent_DecoderFailure_WarnsOnce()
    {
        var engine = NewEngine();
        engine.Open(_fx.MakeSineOgg(2), _ => { });
        var source = Last.Source!;
        engine.Stop();
        Assert.Equal(0, source.Read(new float[1024]));
        Assert.Empty(_warnings);

        // NVorbis skips corrupt pages without throwing, so the failure comes from a reader that throws mid-stream.
        var failing = new PlaybackEngine(() => { var o = new FakeAudioOutput(); lock (_outputs) _outputs.Add(o); return o; },
            w => _warnings.Enqueue(w), path => new ThrowingReader(path, readsBeforeFailure: 3));
        int ended = 0;
        failing.Open(_fx.MakeSineOgg(5), _ => Interlocked.Increment(ref ended));
        Last.DrainAndEnd();
        Assert.Equal(0, Last.Source!.Read(new float[1024]));
        Assert.True(WaitFor(() => ended == 1));
        Assert.Single(_warnings, w => w.StartsWith("Playback decoder failure"));
        Assert.Single(_warnings);
    }

    [Fact] // [EDGE-x64-naudio-27]
    public void WaveOutAudioOutput_CapturesNoSyncContext()
    {
        var saved = SynchronizationContext.Current;
        var recording = new RecordingContext();
        SynchronizationContext.SetSynchronizationContext(recording);
        try
        {
            using var output = new WaveOutAudioOutput();
            var inner = typeof(WaveOutAudioOutput).GetField("_out", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(output)!;
            var ctx = typeof(WaveOut).GetField("syncContext", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.Null(ctx.GetValue(inner));
            Assert.Same(recording, SynchronizationContext.Current);
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); }
    }

    [SkippableFact] // [AC-x64-naudio-4] [EDGE-x64-naudio-27]
    public void RealOutput_PlaysAndStops_WhenDeviceExists()
    {
        Skip.If(WaveOut.DeviceCount == 0, "no audio output device");
        var saved = SynchronizationContext.Current;
        var recording = new RecordingContext();
        SynchronizationContext.SetSynchronizationContext(recording);
        try
        {
            var engine = new PlaybackEngine(() => new WaveOutAudioOutput(), w => _warnings.Enqueue(w));
            engine.Volume = 0;
            int ended = 0;
            engine.Open(_fx.MakeSineOgg(1), _ => Interlocked.Increment(ref ended));
            Assert.True(WaitFor(() => ended == 1, 10000));
            Thread.Sleep(200);
            Assert.Equal(1, ended);
            Assert.Equal(0, recording.Posts);

            engine.Open(_fx.MakeSineOgg(2), _ => { });
            engine.Stop();
            Assert.False(engine.IsPlaying);
            _log.WriteLine("Ran on a real audio device.");
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); }
    }

    [SkippableFact] // NAudio 3.4: a pause that reached WinMM just before the device stopped by itself
    public void RealOutput_RestartAfterStoppingWhilePaused_PlaysOn_WhenDeviceExists()
    {
        Skip.If(WaveOut.DeviceCount == 0, "no audio output device");
        using var stopped = new ManualResetEventSlim(); // outlives the output: its last Stopped may Set it on dispose
        using var output = new WaveOutAudioOutput();
        output.Stopped += _ => stopped.Set();
        var silence = new NAudio.Wave.SampleProviders.SignalGenerator(44100, 2) { Gain = 0 }.Take(TimeSpan.FromSeconds(2));
        output.Init(silence);
        output.Play();
        output.Pause(); // waveOutPause: the handle is paused

        // What WaveOut's playback thread does when it finds the song over just as the pause lands.
        var inner = (WaveOut)typeof(WaveOutAudioOutput).GetField("_out", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(output)!;
        typeof(WaveOut).GetField("playbackState", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(inner, PlaybackState.Stopped);
        Assert.True(stopped.Wait(5000));
        stopped.Reset();

        output.Restart(); // the rest of the source plays on a fresh handle, then the run ends by itself
        Assert.True(stopped.Wait(10000), "the restarted run never finished: its buffers sat on a paused handle");
    }

    private sealed class ThrowingReader : WaveStream, ISampleProvider
    {
        private readonly NAudio.Vorbis.VorbisWaveReader _inner;
        private int _left;
        public ThrowingReader(string path, int readsBeforeFailure) { _inner = new(path); _left = readsBeforeFailure; }
        public override WaveFormat WaveFormat => _inner.WaveFormat;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public int Read(Span<float> buffer)
        {
            if (_left-- <= 0) throw new InvalidDataException("bad packet");
            return _inner.Read(buffer);
        }
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }

    private sealed class RecordingContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback d, object? state) { Interlocked.Increment(ref Posts); base.Post(d, state); }
        public override void Send(SendOrPostCallback d, object? state) { Interlocked.Increment(ref Posts); base.Send(d, state); }
    }
}
