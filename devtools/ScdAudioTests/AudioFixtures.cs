using NAudio.Wave;

namespace ScdAudioTests;

/// <summary>Synthetic OGGs made with the bundled ffmpeg, in a per-test temp folder.</summary>
public sealed class AudioFixtures : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "ogg-" + Guid.NewGuid().ToString("N"));

    public AudioFixtures() => Directory.CreateDirectory(Dir);

    /// <summary>A 1 kHz click on every beat.</summary>
    public string MakeClickOgg(int bpm, double seconds, int channels = 2, int rate = 44100)
    {
        string path = Path.Combine(Dir, $"click{bpm}-{Guid.NewGuid():N}.ogg");
        string period = (60.0 / bpm).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i \"aevalsrc='if(lt(mod(t,{period}),0.03),0.8*sin(2*PI*1000*t),0)':s={rate}:d={seconds}\" -ac {channels} -c:a libvorbis -q:a 5 \"{path}\"");
        return path;
    }

    public string MakeSilenceOgg(double seconds)
    {
        string path = Path.Combine(Dir, $"silence-{Guid.NewGuid():N}.ogg");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i anullsrc=r=44100:cl=stereo -t {seconds} -c:a libvorbis \"{path}\"");
        return path;
    }

    public string MakeSineOgg(double seconds)
    {
        string path = Path.Combine(Dir, $"sine-{Guid.NewGuid():N}.ogg");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i sine=frequency=440:duration={seconds} -ac 2 -c:a libvorbis \"{path}\"");
        return path;
    }

    /// <summary>A sine at <paramref name="amp"/> on ffmpeg channel <paramref name="channel"/> (e.g. "FC") of
    /// <paramref name="layout"/> (e.g. "5.1"), silence elsewhere, as Vorbis. Checked with an ffmpeg decode.</summary>
    public string MakeChannelOgg(string layout, string channel, double seconds, float amp = 0.5f, string extraArgs = "")
    {
        string path = Path.Combine(Dir, $"ch-{layout}-{channel}-{Guid.NewGuid():N}.ogg");
        int hz = channel == "LFE" ? 60 : 440; // libvorbis band-limits the LFE channel
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i \"aevalsrc={F(amp)}*sin(2*PI*{hz}*t):s=48000:d={F(seconds)}\" " +
            $"-af \"pan={layout}|{channel}=c0\" {extraArgs} -c:a libvorbis -q:a 6 \"{path}\"");
        var rms = ChannelRms(path);
        if (rms.Count(r => r > amp / 2) != 1 || rms.Count(r => r < 0.01) != rms.Length - 1)
            throw new InvalidOperationException($"fixture {layout}/{channel}: rms {string.Join(",", rms.Select(r => r.ToString("0.###")))}");
        return path;
    }

    /// <summary>The same sine at <paramref name="amp"/> on all six channels of a 5.1 Vorbis file.</summary>
    public string MakeInPhaseOgg(double seconds, float amp)
    {
        string path = Path.Combine(Dir, $"inphase-{Guid.NewGuid():N}.ogg");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i \"aevalsrc={F(amp)}*sin(2*PI*440*t):s=48000:d={F(seconds)}\" " +
            $"-af \"pan=5.1|c0=c0|c1=c0|c2=c0|c3=c0|c4=c0|c5=c0\" -c:a libvorbis -q:a 6 \"{path}\"");
        return path;
    }

    /// <summary>The same full-scale sine on every channel of a 5.1 float WAV; <paramref name="withMask"/> false:
    /// 16-bit plain PCM at half scale, no channel mask.</summary>
    public string MakeInPhaseWav(double seconds, bool withMask = true)
    {
        string path = Path.Combine(Dir, $"inphase-{Guid.NewGuid():N}.wav");
        if (withMask)
        {
            AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i \"aevalsrc=sin(2*PI*440*t):s=48000:d={F(seconds)}\" " +
                $"-af \"pan=5.1|c0=c0|c1=c0|c2=c0|c3=c0|c4=c0|c5=c0\" -c:a pcm_f32le \"{path}\"");
            return path;
        }
        using var w = new WaveFileWriter(path, new WaveFormat(48000, 16, 6));
        var frame = new float[6];
        for (int f = 0; f < (int)(48000 * seconds); f++)
        {
            Array.Fill(frame, 0.5f * (float)Math.Sin(2 * Math.PI * 440 * f / 48000.0));
            w.WriteSamples(frame, 0, 6);
        }
        return path;
    }

    private static string F(double v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Per-channel RMS, decoded by ffmpeg (NVorbis decodes more than 2 channels wrongly).</summary>
    public static double[] ChannelRms(string audio) => Measure(audio).Rms;

    public static float Peak(string audio) => Measure(audio).Peak;

    private static (double[] Rms, float Peak) Measure(string audio)
    {
        string wav = Path.Combine(Path.GetTempPath(), $"scd-audio-measure-{Guid.NewGuid():N}.wav");
        try
        {
            AdpcmScdFixture.RunFfmpeg($"-y -v error -i \"{audio}\" -c:a pcm_f32le \"{wav}\"");
            using var r = new WaveFileReader(wav);
            return Measure(r.ToSampleProvider());
        }
        finally { try { File.Delete(wav); } catch { } }
    }

    internal static (double[] Rms, float Peak) Measure(ISampleProvider p)
    {
        int ch = p.WaveFormat.Channels;
        var sum = new double[ch];
        long frames = 0;
        float peak = 0;
        var buf = new float[4096 * ch];
        int got;
        while ((got = p.Read(buf)) > 0)
        {
            for (int i = 0; i < got; i++) { sum[i % ch] += buf[i] * (double)buf[i]; peak = Math.Max(peak, Math.Abs(buf[i])); }
            frames += got / ch;
        }
        return (sum.Select(x => Math.Sqrt(x / Math.Max(1, frames))).ToArray(), peak);
    }

    /// <summary>Channel count from the Vorbis header (header reads are reliable).</summary>
    public static int Channels(string ogg)
    {
        using var r = new NVorbis.VorbisReader(ogg);
        return r.Channels;
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch { }
    }
}

/// <summary>Stands in for the sound device: the test pulls samples and decides when Stopped fires.</summary>
internal sealed class FakeAudioOutput : Pickles_Playlist_Editor.Utils.IAudioOutput
{
    public ISampleProvider? Source;
    public bool Playing, Paused, Disposed;
    public bool ThrowOnInit, ThrowOnPlay, ThrowOnPause;
    public int StopCalls;
    public event Action<Exception?>? Stopped;

    public void Init(ISampleProvider source)
    {
        if (ThrowOnInit) throw new InvalidOperationException("no device");
        Source = source;
    }
    public void Play()
    {
        if (ThrowOnPlay) throw new InvalidOperationException("device busy");
        Playing = true; Paused = false; _played = true;
    }
    public int RestartCalls;
    public void Restart() { RestartCalls++; Playing = true; Paused = false; }
    public void Pause()
    {
        if (ThrowOnPause) throw new InvalidOperationException("pause refused");
        Paused = true;
    }
    public void Stop() { StopCalls++; Playing = false; }

    /// <summary>
    /// Behave like NAudio 3.4's WaveOut: once played, Dispose waits for the playback thread, which raises
    /// Stopped on its way out. Waits at most 2 s, so a deadlock shows as <see cref="DisposeTimedOut"/>, not a hang.
    /// </summary>
    public bool DisposeWaitsForStopped;
    public volatile bool DisposeTimedOut;
    private bool _played;

    /// <summary>When set, Dispose blocks until it is signalled, like WaveOut's join on a decoder stuck inside Read.</summary>
    public ManualResetEventSlim? DisposeBlocksUntil;

    public void Dispose()
    {
        DisposeBlocksUntil?.Wait();
        Disposed = true;
        if (!DisposeWaitsForStopped || !_played) return;
        var playbackThread = FireStoppedAsync(null);
        if (!playbackThread.Join(2000)) DisposeTimedOut = true;
    }

    /// <summary>Reads until the source ends, then raises Stopped(null) on another thread, as WaveOut does.</summary>
    public void DrainAndEnd()
    {
        var buf = new float[8192];
        while (Source!.Read(buf) > 0) { }
        FireStopped(null);
    }

    public void FireStopped(Exception? ex)
    {
        var t = new Thread(() => Stopped?.Invoke(ex));
        t.Start();
        t.Join();
    }

    public Thread FireStoppedAsync(Exception? ex)
    {
        var t = new Thread(() => Stopped?.Invoke(ex)) { IsBackground = true };
        t.Start();
        return t;
    }
}
