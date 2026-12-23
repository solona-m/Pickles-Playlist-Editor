using System.Collections.Concurrent;
using System.Security.Cryptography;
using NAudio.Wave;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using VfxEditor.Formats.ScdFormat.Utils;
using VfxEditor.ScdFormat;
using VfxEditor.ScdFormat.Music.Data;
using Xunit;

namespace ScdAudioTests;

/// <summary>5.1 and other surround songs play, import and re-encode as stereo (WaveBadFormat on play).</summary>
[Collection("ffmpeg")]
public sealed class SurroundToStereoTests : IDisposable
{
    private readonly AdpcmScdFixture _scd = new(); // sets the current directory for ffmpeg.exe and default.scd
    private readonly AudioFixtures _fx = new();
    private readonly ConcurrentQueue<string> _warnings = new();
    private readonly List<FakeAudioOutput> _outputs = new();

    public void Dispose() { _fx.Dispose(); _scd.Dispose(); }

    private PlaybackEngine NewEngine(Func<string, WaveStream>? readers = null) =>
        new(() => { var o = new FakeAudioOutput(); lock (_outputs) _outputs.Add(o); return o; }, w => _warnings.Enqueue(w), readers);
    private FakeAudioOutput Last { get { lock (_outputs) return _outputs[^1]; } }

    private static ScdAudioEntry Old() => AdpcmScdFixture.LoadDefault().Old;
    private static byte[] StoredOgg(ScdAudioEntry e) => ((ScdVorbis)e.Data).Data;

    /// <summary>A copy named like Player's extracted file, so the playback helpers treat it as one.</summary>
    private string AsNowPlaying(string ogg)
    {
        string path = Path.Combine(_fx.Dir, $"song_now_playing_{Guid.NewGuid():N}.ogg");
        File.Copy(ogg, path);
        return path;
    }

    /// <summary>L/R RMS of what the engine would hand the sound device for <paramref name="path"/>.</summary>
    private double[] PlayedRms(string path)
    {
        var engine = NewEngine();
        engine.Open(path, null);
        Assert.Equal(2, Last.Source!.WaveFormat.Channels);
        return AudioFixtures.Measure(Last.Source).Rms;
    }

    private static double Db(double a, double b) => 20 * Math.Log10(Math.Max(a, 1e-9) / Math.Max(b, 1e-9));

    private static string Src(string rel) =>
        File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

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

    private static int Count(string s, string needle) => (s.Length - s.Replace(needle, "").Length) / needle.Length;

    private static void InOrder(string body, params string[] parts)
    {
        int at = -1;
        foreach (string p in parts)
        {
            int i = body.IndexOf(p, at + 1, StringComparison.Ordinal);
            Assert.True(i > at, $"'{p}' missing or out of order");
            at = i;
        }
    }

    // ---- Playback ----

    [Fact] // [AC-surround-to-stereo-1]
    public void LegacySurroundSong_PlaysAsStereo()
    {
        // A 5.1 song imported the old way, then Player.Play's steps.
        var (scd, old) = AdpcmScdFixture.LoadDefault();
        scd.Replace(old, ScdVorbis.ImportOggAsIs(_fx.MakeChannelOgg("5.1", "FL", 1), old));
        string scdPath = Path.Combine(_fx.Dir, "legacy.scd");
        using (var w = new BinaryWriter(File.Create(scdPath))) scd.Write(w);

        string extracted = Path.Combine(_fx.Dir, $"legacy_now_playing_{Guid.NewGuid():N}.ogg");
        ScdOggExtractor.ExtractOgg(scdPath, extracted);
        Assert.Equal(6, AudioFixtures.Channels(extracted));
        string played = Player.PrepareForPlayback(extracted);
        Assert.EndsWith(".wav", played);

        var engine = NewEngine();
        int ended = 0;
        engine.Open(played, _ => Interlocked.Increment(ref ended));
        Assert.Equal(2, Last.Source!.WaveFormat.Channels);
        var rms = AudioFixtures.Measure(Last.Source).Rms;
        Assert.True(Db(rms[0], rms[1]) > 20, "FL should play on the left");
        Last.FireStopped(null);
        Assert.True(SpinWait.SpinUntil(() => ended == 1, 5000));
        Assert.Empty(_warnings);
    }

    [Fact] // [AC-surround-to-stereo-1] [EDGE-surround-to-stereo-12]
    public void PlayerPlay_PreparesBeforePlaying()
    {
        string play = Method(Src("Utils/Player.cs"), "public static void Play(");
        InOrder(play, "ScdOggExtractor.ExtractOgg(", "extractedTempOggPath = PrepareForPlayback(extractedOgg, PlaybackPrepareTimeout);",
            "PlayOgg(extractedTempOggPath, onEnded);");
        Assert.Equal(TimeSpan.FromSeconds(30), Player.PlaybackPrepareTimeout);
    }

    [SkippableFact] // [AC-surround-to-stereo-1]
    public void RealOutput_PlaysSurroundSong_WhenDeviceExists()
    {
        Skip.If(WaveOut.DeviceCount == 0, "no audio output device");
        string wav = Player.PrepareForPlayback(AsNowPlaying(_fx.MakeChannelOgg("5.1", "FC", 0.5)));
        var engine = new PlaybackEngine(() => new WaveOutAudioOutput(), w => _warnings.Enqueue(w)) { Volume = 0 };
        int ended = 0;
        engine.Open(wav, _ => Interlocked.Increment(ref ended));
        Assert.True(SpinWait.SpinUntil(() => ended == 1, 10000));
        engine.Stop();
        Assert.Empty(_warnings);
    }

    [Theory] // [AC-surround-to-stereo-4] [EDGE-surround-to-stereo-1]
    [InlineData(1)] [InlineData(2)]
    public void Prepare_MonoAndStereo_Unchanged(int channels)
    {
        string ogg = AsNowPlaying(_fx.MakeClickOgg(120, 1, channels));
        byte[] before = File.ReadAllBytes(ogg);
        Assert.Equal(ogg, Player.PrepareForPlayback(ogg));
        Assert.Equal(before, File.ReadAllBytes(ogg));
        Assert.False(File.Exists(Path.ChangeExtension(ogg, ".wav")));
    }

    public static TheoryData<string, string> Placements()
    {
        var data = new TheoryData<string, string>();
        foreach (var (layout, chans) in new[]
        {
            ("3.0", "FL FR FC"), ("quad", "FL FR"), ("5.0", "FL FR FC"),
            ("5.1", "FL FR FC LFE"), ("6.1", "FL FR FC LFE"), ("7.1", "FL FR FC LFE"),
        })
            foreach (string c in chans.Split(' ')) data.Add(layout, c);
        return data;
    }

    [Theory] // [EDGE-surround-to-stereo-4]
    [MemberData(nameof(Placements))]
    public void Prepare_ChannelPlacement(string layout, string channel)
    {
        var rms = PlayedRms(Player.PrepareForPlayback(AsNowPlaying(_fx.MakeChannelOgg(layout, channel, 1))));
        double lr = Db(rms[0], rms[1]);
        switch (channel)
        {
            case "FL": Assert.True(lr > 20, $"L-R {lr:0.0} dB"); break;
            case "FR": Assert.True(lr < -20, $"L-R {lr:0.0} dB"); break;
            case "FC": Assert.InRange(lr, -1, 1); Assert.True(rms[0] > 0.05, $"L {rms[0]:0.###}"); break;
            default: Assert.True(rms[0] < 0.01 && rms[1] < 0.01, $"LFE heard: {rms[0]:0.###}/{rms[1]:0.###}"); break;
        }
    }

    [Fact] // [EDGE-surround-to-stereo-5]
    public void Prepare_InPhaseSixChannel_NotClipped()
    {
        string wav = Player.PrepareForPlayback(AsNowPlaying(_fx.MakeInPhaseOgg(1, 0.9f)));
        Assert.InRange(Db(AudioFixtures.Peak(wav), 0.9), -1, 1);
    }

    [Fact] // [EDGE-surround-to-stereo-8]
    public void PreparedWav_SeekPositionVolume()
    {
        string ogg = AsNowPlaying(_fx.MakeChannelOgg("5.1", "FL", 3));
        TimeSpan length;
        using (var r = new NVorbis.VorbisReader(ogg)) length = r.TotalTime;
        string wav = Player.PrepareForPlayback(ogg);

        var engine = NewEngine();
        engine.Open(wav, null);
        Assert.InRange(engine.Duration.TotalSeconds, length.TotalSeconds - 0.1, length.TotalSeconds + 0.1);
        engine.Seek(TimeSpan.FromSeconds(1));
        Last.Source!.Read(new float[2048]);
        Assert.InRange(engine.Position.TotalSeconds, 0.9, 1.3);

        engine.Volume = 0;
        var buf = new float[8192];
        int got;
        while ((got = Last.Source.Read(buf)) > 0)
            Assert.All(buf.Take(got), s => Assert.Equal(0f, s));
        engine.Stop();
    }

    [Fact] // [EDGE-surround-to-stereo-12]
    public void Prepare_ReplacesOggWithMatchingWav()
    {
        string ogg = AsNowPlaying(_fx.MakeChannelOgg("5.1", "FC", 1));
        string wav = Player.PrepareForPlayback(ogg);
        Assert.False(File.Exists(ogg));
        Assert.True(File.Exists(wav));
        Assert.Equal(Path.ChangeExtension(ogg, ".wav"), wav);
        Assert.True(Player.IsExtractedPlaybackFile(wav));
    }

    [Fact] // [EDGE-surround-to-stereo-12]
    public void PurgeStalePlaybackFiles_RemovesWavAndOgg_SkipsInUse()
    {
        string dir = Path.Combine(_fx.Dir, "playback");
        Directory.CreateDirectory(dir);
        string Make(string name) { string p = Path.Combine(dir, name); File.WriteAllText(p, "x"); return p; }
        string staleOgg = Make("a_now_playing_1.ogg"), staleWav = Make("b_now_playing_2.wav"), inUse = Make("c_now_playing_3.wav");
        string other = Make("notes.txt");

        Assert.Equal((2, 0), Player.PurgeStalePlaybackFiles(dir, inUse));
        Assert.False(File.Exists(staleOgg));
        Assert.False(File.Exists(staleWav));
        Assert.True(File.Exists(inUse));
        Assert.True(File.Exists(other));
    }

    [Fact] // [EDGE-surround-to-stereo-12]
    public void PurgeStalePlaybackFiles_SkipsLockedFile()
    {
        string dir = Path.Combine(_fx.Dir, "playback-locked");
        Directory.CreateDirectory(dir);
        string locked = Path.Combine(dir, "a_now_playing_1.wav");
        File.WriteAllText(locked, "x");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal((0, 1), Player.PurgeStalePlaybackFiles(dir, null));
        Assert.True(File.Exists(locked));
    }

    public static TheoryData<string> PrepareFailures() => new() { "blocked", "timeout", "partial" };

    [Theory] // [EDGE-surround-to-stereo-13]
    [MemberData(nameof(PrepareFailures))]
    public void Prepare_Failure_NoPartialWav(string how)
    {
        string ogg = AsNowPlaying(_fx.MakeChannelOgg("5.1", "FL", how == "timeout" ? 30 : 1));
        string wav = Path.ChangeExtension(ogg, ".wav");
        if (how == "blocked") Directory.CreateDirectory(wav); // ffmpeg can't write its output
        if (how == "partial") File.WriteAllText(wav, "partial"); // a file sits at the target when ffmpeg is killed

        var ex = Assert.Throws<InvalidOperationException>(() =>
            Player.PrepareForPlayback(ogg, how == "blocked" ? null : TimeSpan.FromMilliseconds(1)));
        Assert.Contains("surround", ex.Message);
        Assert.False(File.Exists(wav));
        Assert.True(File.Exists(ogg)); // still Player's tracked temp file, cleaned on the next Stop/Play
    }

    private sealed class TrackingReader(string path) : WaveFileReader(path)
    {
        public bool Disposed;
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    [Fact] // [EDGE-surround-to-stereo-14]
    public void Open_MoreThanTwoChannels_Refused()
    {
        TrackingReader? reader = null;
        var engine = NewEngine(p => reader = new TrackingReader(p));
        var ex = Assert.Throws<InvalidOperationException>(() => engine.Open(_fx.MakeInPhaseWav(0.5), null));
        Assert.Contains("6 audio channels", ex.Message);
        Assert.Empty(_outputs);
        Assert.True(reader!.Disposed);
        Assert.False(engine.IsPlaying);
    }

    // ---- Import ----

    [Theory] // [AC-surround-to-stereo-3]
    [InlineData(false)] [InlineData(true)]
    public void ImportOgg_SixChannel_BecomesStereo(bool normalize)
    {
        var entry = ScdVorbis.ImportOgg(_fx.MakeChannelOgg("5.1", "FL", 1), Old(), normalize);
        Assert.Equal(2, entry.NumChannels);
        using var r = new NVorbis.VorbisReader(new MemoryStream(StoredOgg(entry)), true);
        Assert.Equal(2, r.Channels);
    }

    [Theory] // [AC-surround-to-stereo-3]
    [InlineData(false)] [InlineData(true)]
    public void ConvertToOgg_SixChannel_Stereo(bool normalize)
    {
        string wav = _fx.MakeInPhaseWav(1);
        Assert.Equal(2, AudioFixtures.Channels(ScdUtils.ConvertWavToOgg(wav, normalize, trimSilence: false)));

        foreach (string ext in new[] { "flac", "m4a" })
        {
            string src = Path.Combine(_fx.Dir, $"six-{Guid.NewGuid():N}.{ext}");
            AdpcmScdFixture.RunFfmpeg($"-y -v error -i \"{wav}\" \"{src}\"");
            Assert.Equal(2, AudioFixtures.Channels(ScdUtils.Convertmp3toOgg(src, normalize)));
        }
    }

    [Fact] // [AC-surround-to-stereo-3]
    public void ScdFileImport_SixChannelOgg_IsStereo()
    {
        // Under whichever Normalize setting is current: both branches cap.
        var scd = ScdFile.Import(_fx.MakeChannelOgg("5.1", "FR", 1));
        Assert.Equal(2, scd.Audio[0].NumChannels);
    }

    [Theory] // [AC-surround-to-stereo-4] [EDGE-surround-to-stereo-1]
    [InlineData(1, false)] [InlineData(1, true)] [InlineData(2, false)] [InlineData(2, true)]
    public void Import_MonoAndStereo_KeepChannelCount(int channels, bool normalize)
    {
        string ogg = _fx.MakeClickOgg(120, 1, channels);
        Assert.Equal(channels, ScdVorbis.ImportOgg(ogg, Old(), normalize).NumChannels);

        string wav = Path.Combine(_fx.Dir, $"src{channels}-{Guid.NewGuid():N}.wav");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i sine=frequency=440:duration=1 -ac {channels} \"{wav}\"");
        Assert.Equal(channels, AudioFixtures.Channels(ScdUtils.ConvertWavToOgg(wav, normalize, trimSilence: false)));
    }

    [Theory] // [EDGE-surround-to-stereo-1]
    [InlineData(false)] [InlineData(true)]
    public void Import_Mono_StaysMono(bool normalize)
    {
        string ogg = _fx.MakeClickOgg(120, 1, channels: 1);
        Assert.Equal(1, ScdVorbis.ImportOgg(ogg, Old(), normalize).NumChannels);
        string copy = Path.Combine(_fx.Dir, $"mono-{Guid.NewGuid():N}.ogg");
        File.Copy(ogg, copy);
        FFMpeg.CapToStereo(copy);
        Assert.Equal(1, AudioFixtures.Channels(copy));
    }

    [Fact] // [EDGE-surround-to-stereo-2]
    public void ImportOgg_StereoNoNormalize_BytesUnchanged()
    {
        string ogg = _fx.MakeSineOgg(1);
        Assert.Equal(File.ReadAllBytes(ogg), StoredOgg(ScdVorbis.ImportOgg(ogg, Old(), normalize: false)));
    }

    [Theory] // [EDGE-surround-to-stereo-3]
    [InlineData(false)] [InlineData(true)]
    public void Import_SixChannelWavNoMask_IsStereo(bool normalize)
    {
        string wav = _fx.MakeInPhaseWav(1, withMask: false);
        Assert.Equal(2, AudioFixtures.Channels(ScdUtils.ConvertWavToOgg(wav, normalize, trimSilence: false)));
    }

    [Fact] // [EDGE-surround-to-stereo-5]
    public void Import_InPhaseFullScaleSixChannel_NoClip()
    {
        string ogg = ScdUtils.ConvertWavToOgg(_fx.MakeInPhaseWav(1), normalize: false, trimSilence: false);
        Assert.InRange(AudioFixtures.Peak(ogg), 0.9f, 1.05f);

        string six = _fx.MakeInPhaseOgg(1, 1.0f);
        FFMpeg.CapToStereo(six);
        Assert.InRange(AudioFixtures.Peak(six), 0.9f, 1.05f);
    }

    [Fact] // [EDGE-surround-to-stereo-9]
    public void ImportOgg_SixChannel_KeepsLoopTags()
    {
        string ogg = _fx.MakeChannelOgg("5.1", "FL", 3, extraArgs: "-metadata LoopStart=4800 -metadata LoopEnd=96000");
        var entry = ScdVorbis.ImportOgg(ogg, Old(), normalize: false);
        Assert.Equal(2, entry.NumChannels);

        using var r = new NVorbis.VorbisReader(new MemoryStream(StoredOgg(entry)), true);
        Assert.Equal(4800, int.Parse(r.Tags.GetTagSingle("LoopStart")));
        Assert.Equal(96000, int.Parse(r.Tags.GetTagSingle("LoopEnd")));
        var vorbis = (ScdVorbis)entry.Data;
        Assert.Equal(vorbis.SamplesToBytes(4800), entry.LoopStart);
        Assert.Equal(vorbis.SamplesToBytes(96000), entry.LoopEnd);
    }

    [Fact] // [EDGE-surround-to-stereo-11]
    public void ImportOgg_SixChannel_SourceUntouchedTempCleaned()
    {
        string ogg = _fx.MakeChannelOgg("5.1", "FL", 1);
        byte[] hash = SHA256.HashData(File.ReadAllBytes(ogg));
        string root = Path.Combine(Path.GetTempPath(), "pickles-normalize");
        var before = Directory.Exists(root) ? Directory.GetDirectories(root).ToHashSet() : new HashSet<string>();

        ScdVorbis.ImportOgg(ogg, Old(), normalize: false);

        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(ogg)));
        var after = Directory.Exists(root) ? Directory.GetDirectories(root) : [];
        Assert.All(after, d => Assert.Contains(d, before));
    }

    // ---- Context-menu rewrites ----

    [Fact] // [AC-surround-to-stereo-5]
    public void Normalize_ExistingSurroundSong_BecomesStereo()
    {
        string ogg = _fx.MakeChannelOgg("5.1", "FL", 1);
        FFMpeg.NormalizeVolume(ogg);
        Assert.Equal(2, AudioFixtures.Channels(ogg));
        var entry = ScdVorbis.ImportOgg(ogg, Old(), normalize: false);
        Assert.Equal(2, entry.NumChannels);
        Assert.Equal(File.ReadAllBytes(ogg), StoredOgg(entry)); // one encode
    }

    [Fact] // [AC-surround-to-stereo-5]
    public void Equalize_ExistingSurroundSong_BecomesStereo()
    {
        string ogg = _fx.MakeChannelOgg("5.1", "FL", 1);
        FFMpeg.Equalize(ogg, "equalizer=f=1000:t=q:w=1:g=3");
        Assert.Equal(2, AudioFixtures.Channels(ogg));
        var entry = ScdVorbis.ImportOgg(ogg, Old(), normalize: false);
        Assert.Equal(2, entry.NumChannels);
        Assert.Equal(File.ReadAllBytes(ogg), StoredOgg(entry)); // one encode
    }

    [Fact] // [AC-surround-to-stereo-5]
    public void ContextMenuHandlers_ReimportThroughImportOgg()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        InOrder(Method(menu, "private static void NormalizeSongAudio("), "FFMpeg.NormalizeVolume(ogg)", "ReplaceSongAudio(fullScdPath, ogg)");
        InOrder(Method(menu, "private static void ApplyEqualizerSettingsToSongAudio("), "FFMpeg.Equalize(ogg, filterChain)", "ReplaceSongAudio(fullScdPath, ogg)");
        // [AC-ple-issue-batch-8] [EDGE-ple-issue-batch-30] encoded once, and BPM and key are measured again
        string replace = Method(menu, "private static void ReplaceSongAudio(");
        InOrder(replace, "ScdVorbis.ImportOgg(ogg, old, normalize: false)", "EnergyDetector.Forget(");
        foreach (var helper in new[] { "private static void NormalizeSongAudio(", "private static void ApplyEqualizerSettingsToSongAudio(" })
            InOrder(Method(menu, helper), "ReplaceSongAudio(fullScdPath, ogg);", "ForgetBpmAndKey(option, modRoot!);");
        InOrder(Method(menu, "private static void ForgetBpmAndKey("), "Path.Combine(modRoot, Playlist.GetScdPath(option))", "BPMDetector.Forget(key)", "KeyDetector.Forget(key)");
        Assert.DoesNotContain("Settings.NormalizeVolume", menu);
    }

    // ---- Placement ----

    [Fact] // [EDGE-surround-to-stereo-10]
    public void StereoCap_Placement()
    {
        string ffmpeg = Src("Utils/FFMpeg.cs");
        string convert = Method(ffmpeg, "public static void ConvertToOgg(");
        Assert.Equal(1, Count(convert, "StereoCap"));
        Assert.Contains("filter = StereoCap + \",\" + filter;", convert);
        Assert.Contains("-af \\\"{filter}\\\"", convert);
        Assert.Equal(1, Count(convert, "Run("));
        Assert.Equal(1, Count(convert, "libvorbis"));

        foreach (string sig in new[] { "public static void NormalizeVolume(", "public static void Equalize(",
                     "public static void CapToStereo(", "internal static void DecodeToStereoWav(" })
        {
            string body = sig.StartsWith("internal") ? ffmpeg[ffmpeg.IndexOf(sig, StringComparison.Ordinal)..] : Method(ffmpeg, sig);
            if (sig.StartsWith("internal")) body = body[..body.IndexOf(';')];
            Assert.Equal(1, Count(body, "StereoCap"));
            Assert.Contains("-af \\\"{StereoCap}", body);
        }

        string build = Method(ffmpeg, "private static string BuildNormalizeFilter(");
        Assert.Equal(1, Count(build, "StereoCap"));
        Assert.Contains("-af \\\"{StereoCap},loudnorm=", build);
        Assert.DoesNotContain("StereoCap", Method(ffmpeg, "public static void TranscodeToOgg("));
        Assert.Equal("aresample=rematrix_maxval=1,aformat=channel_layouts=mono|stereo", FFMpeg.StereoCap);
    }

    // ---- yt-dlp ----

    private static string Args() =>
        YtDlpService.BuildDownloadArgs("https://www.youtube.com/watch?v=5QCBkwmsOk0", YtDownloadMode.Single, "", "-o x", "", "", "");

    [Fact] // [AC-surround-to-stereo-2]
    public void DownloadArgs_PreferStereo() =>
        Assert.StartsWith("-f \"bestaudio[audio_channels<=?2]/bestaudio/best\" -x --audio-format vorbis", Args());

    [Fact] // [EDGE-surround-to-stereo-6]
    public void DownloadArgs_UnknownChannelsAllowed() => Assert.Contains("audio_channels<=?2", Args());

    [Fact] // [EDGE-surround-to-stereo-7]
    public void DownloadArgs_FallbackChain() => Assert.Contains("<=?2]/bestaudio/best\"", Args());

    private string SurroundScd(string name, double seconds = 1)
    {
        var (scd, old) = AdpcmScdFixture.LoadDefault();
        scd.Replace(old, ScdVorbis.ImportOggAsIs(_fx.MakeChannelOgg("5.1", "FL", seconds), old));
        string path = Path.Combine(_fx.Dir, name + ".scd");
        using (var w = new BinaryWriter(File.Create(path))) scd.Write(w);
        return path;
    }

    [Fact] // [AC-ple-issue-batch-15] [EDGE-ple-issue-batch-28]
    public void StoredSurround_ExtractedAsStereo_StoredBytesUntouched()
    {
        string scd = SurroundScd("sur");
        void LeftOnly(string ogg)
        {
            Assert.Equal(2, AudioFixtures.Channels(ogg));
            var rms = AudioFixtures.ChannelRms(ogg);
            Assert.True(Db(rms[0], rms[1]) > 20, "FL should land on the left");
        }
        ScdOggExtractor.WithExtractedOgg(scd, ogg => { LeftOnly(ogg); return 0; });
        string copy = Path.Combine(_fx.Dir, "sur-copy.scd");
        File.Copy(scd, copy);
        ScdOggExtractor.WithExtractedOggFromCopy(copy, ogg => { LeftOnly(ogg); return 0; });

        string wav = ScdOggExtractor.ExtractForDecode(scd, Path.Combine(_fx.Dir, "dec"), out bool surround);
        Assert.True(surround);
        Assert.Equal(".wav", Path.GetExtension(wav));
        using (var r = new WaveFileReader(wav)) Assert.Equal(2, r.WaveFormat.Channels);
        Assert.False(File.Exists(Path.Combine(_fx.Dir, "dec.ogg")));

        using var stored = new NVorbis.VorbisReader(new MemoryStream(ScdOggExtractor.GetOggBytes(scd)), true);
        Assert.Equal(6, stored.Channels);
    }

    [Fact] // [EDGE-ple-issue-batch-29] [EDGE-ple-issue-batch-39]
    public void CapToStereo_Timeout_KeepsOriginal_NoTempLeft()
    {
        string ogg = _fx.MakeChannelOgg("5.1", "FL", 20);
        byte[] before = File.ReadAllBytes(ogg);
        Assert.Throws<TimeoutException>(() => FFMpeg.CapToStereo(ogg, TimeSpan.FromMilliseconds(1)));
        Assert.Equal(before, File.ReadAllBytes(ogg));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(ogg)!, "tmp_" + Path.GetFileName(ogg))));

        string copy = Path.Combine(_fx.Dir, "slow.scd");
        File.Copy(SurroundScd("slow-src", 20), copy);
        var ex = Assert.Throws<InvalidOperationException>(() => ScdOggExtractor.WithExtractedOggFromCopy(copy, _ => 0, () => TimeSpan.FromMilliseconds(1), quietFfmpegLog: true));
        Assert.IsType<TimeoutException>(ex.InnerException); // what the waveform pass recognises as "out of time"
    }
}
