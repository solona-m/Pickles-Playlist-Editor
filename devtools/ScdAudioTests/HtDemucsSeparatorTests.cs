using NAudio.Wave;
using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

/// <summary>The separator's chunking, normalisation, STFT round trip and alignment, with fake model cores (no model needed).</summary>
public sealed class HtDemucsSeparatorTests : IDisposable
{
    private const int Seg = HtDemucsSeparator.Segment, Planes = 2048 * 336;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "sep-" + Guid.NewGuid().ToString("N"));

    public HtDemucsSeparatorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>Copies the chosen branch of the input to every source: Time (mix) or Spec (spectrogram).</summary>
    private sealed class IdentityCore(bool spec, float scale = 1f) : IHtDemucsCore
    {
        public int Calls;
        public Func<int, CancellationToken, bool>? Before; // return false to skip running

        public (float[] Time, float[] Spec) Run(float[] mix, float[] s, CancellationToken ct)
        {
            Calls++;
            Before?.Invoke(Calls, ct);
            var time = new float[4 * 2 * Seg];
            var so = new float[4 * 4 * Planes];
            for (int src = 0; src < 4; src++)
            {
                if (spec) Array.Copy(s, 0, so, src * 4 * Planes, 4 * Planes);
                else Array.Copy(mix, 0, time, src * 2 * Seg, 2 * Seg);
            }
            if (scale != 1f) { for (int i = 0; i < time.Length; i++) time[i] *= scale; for (int i = 0; i < so.Length; i++) so[i] *= scale; }
            return (time, so);
        }
    }

    private string Wav(float[] stereo, int rate, int channels = 2, string name = "src.wav")
    {
        string path = Path.Combine(_dir, name);
        using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(rate, channels));
        if (channels == 2) w.WriteSamples(stereo, 0, stereo.Length);
        else { var m = StemsSynth.Channel(stereo, 0); w.WriteSamples(m, 0, m.Length); }
        return path;
    }

    private static float[] Signal(int rate, double sec)
    {
        // The fixture formula at any rate.
        int n = (int)(sec * rate);
        var x = new float[n * 2];
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)rate;
            double tb = t % 0.5, to = (t + 0.25) % 0.5;
            double common = 0.5 * Math.Exp(-30 * tb) * Math.Sin(2 * Math.PI * 55 * tb) + 0.15 * Math.Exp(-200 * to) * Math.Sin(2 * Math.PI * 3000 * to)
                + 0.2 * Math.Sin(2 * Math.PI * 110 * t) + 0.05;
            double pad = 0.08 * Math.Sin(2 * Math.PI * 261.63 * t), voice = 0.15 * Math.Sin(2 * Math.PI * 700 * t);
            x[i * 2] = (float)(common + pad + voice);
            x[i * 2 + 1] = (float)(common + 1.2 * pad + 0.6 * voice);
        }
        return x;
    }

    private static float[] Full(string path, int rate, long from, long to)
    {
        using var src = AudioSource.Open(path, rate);
        var buf = new float[(to - from) * 2];
        for (long off = 0; off < to - from; off += 4096)
        {
            int len = (int)Math.Min(4096, to - from - off);
            src.ReadAt(from + off, buf.AsSpan((int)off * 2, len * 2));
        }
        return buf;
    }

    private static float[] Stem(string file, long from, long to, int stem)
    {
        using var r = new StemFile.Reader(file, from);
        Assert.Equal(to - from, r.Frames);
        var all = new float[(to - from) * 6];
        r.Read(from, all);
        var o = new float[(to - from) * 2];
        for (long i = 0; i < to - from; i++) { o[i * 2] = all[i * 6 + stem * 2]; o[i * 2 + 1] = all[i * 6 + stem * 2 + 1]; }
        return o;
    }

    private static (double ResidualDb, int Lag) Compare(float[] want, float[] got, double mean, double maxHz = 0, int rate = 44100)
    {
        double e = 0, p = 0;
        for (int i = 0; i < want.Length; i++) { double w = want[i] - mean; e += (got[i] - w) * (got[i] - w); p += w * w; }
        int bestLag = 0; double best = double.NegativeInfinity;
        for (int lag = -8; lag <= 8; lag++)
        {
            double c = 0;
            for (int i = 1000; i < want.Length / 2 - 1000; i++) c += (want[i * 2] - mean) * got[(i + lag) * 2];
            if (c > best) { best = c; bestLag = lag; }
        }
        return (10 * Math.Log10(e / p), bestLag);
    }

    private static double MeanOf(string path, int rate, long a, long b)
    {
        var x = Full(path, rate, a, b);
        double s = 0;
        for (int i = 0; i < x.Length / 2; i++) s += (x[i * 2] + x[i * 2 + 1]) * 0.5;
        return s / (x.Length / 2);
    }

    private (double Db, int Lag) Reconstruct(bool spec, int rate, double residualLimit)
    {
        string path = Wav(Signal(rate, 30), rate);
        long from = 6 * rate, to = 20 * rate;
        using var sep = new HtDemucsSeparator(new IdentityCore(spec));
        string outFile = Path.Combine(_dir, $"stems-{spec}-{rate}.f32");
        sep.Separate(path, rate, from, to, outFile, _ => { }, CancellationToken.None);
        long ctx = (long)Math.Round(HtDemucsSeparator.ContextSec * rate);
        double mean = MeanOf(path, rate, from - ctx, to + ctx); // the span's mean stays in the residual
        var full = Full(path, rate, from, to);
        foreach (int stem in new[] { 0, 1, 2 })
        {
            var (db, lag) = Compare(full, Stem(outFile, from, to, stem), mean);
            Assert.True(db < residualLimit, $"stem {stem}: residual {db:F1} dB");
            Assert.Equal(0, lag);
        }
        return Compare(full, Stem(outFile, from, to, 0), mean);
    }

    [Fact] // [AC-blend-ai-stems-4]
    public void TimeIdentityCore_ReconstructsMix_44k() => Reconstruct(spec: false, 44100, -80);

    [Fact] // [AC-blend-ai-stems-4]
    public void SpecIdentityCore_ReconstructsMix_44k() => Reconstruct(spec: true, 44100, -80);

    [Fact] // [EDGE-blend-ai-stems-16]
    public void TimeIdentityCore_ReconstructsMix_48k() => Reconstruct(spec: false, 48000, -50);

    [Fact] // [EDGE-blend-ai-stems-16]
    public void SpecIdentityCore_ReconstructsMix_48k() => Reconstruct(spec: true, 48000, -50);

    [Fact] // [AC-blend-ai-stems-4] [EDGE-blend-ai-stems-21]
    public void ChunkPlan_MatchesFixture()
    {
        var r = StemsSynth.Reference;
        Assert.Equal(r.GetProperty("segment").GetInt32(), HtDemucsSeparator.Segment);
        Assert.Equal(r.GetProperty("stride").GetInt32(), HtDemucsSeparator.Stride);
        var want = r.GetProperty("chunks").EnumerateArray()
            .Select(c => (c.GetProperty("offset").GetInt32(), c.GetProperty("length").GetInt32(), c.GetProperty("start").GetInt32())).ToList();
        Assert.Equal(want, HtDemucsSeparator.ChunkPlan(r.GetProperty("frames").GetInt32()));
    }

    [Fact] // [EDGE-blend-ai-stems-12]
    public void NaNCore_Throws_SeparationFailure()
    {
        string path = Wav(Signal(44100, 12), 44100);
        using var sep = new HtDemucsSeparator(new IdentityCore(false, float.NaN));
        Assert.Throws<InvalidDataException>(() => sep.Separate(path, 44100, 44100, 5 * 44100, Path.Combine(_dir, "n.f32"), _ => { }, CancellationToken.None));
    }

    [Fact] // [EDGE-blend-ai-stems-14]
    public void Cancel_StopsWithinOneSecond()
    {
        string path = Wav(Signal(44100, 40), 44100);
        using var cts = new CancellationTokenSource();
        var core = new IdentityCore(false) { Before = (call, ct) => { if (call == 1) cts.Cancel(); ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)); return true; } };
        using var sep = new HtDemucsSeparator(core);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => sep.Separate(path, 44100, 2 * 44100, 38 * 44100, Path.Combine(_dir, "c.f32"), _ => { }, cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());
        Assert.Equal(1, core.Calls);
        string model = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Tools", "HtDemucsModel.cs"));
        Assert.Contains("ct.Register(() => runOptions.Terminate = true)", model);
    }

    [Fact] // [EDGE-blend-ai-stems-17]
    public void MonoSource_StereoStems()
    {
        var x = Signal(44100, 12);
        string path = Wav(x, 44100, channels: 1, name: "mono.wav");
        using var sep = new HtDemucsSeparator(new IdentityCore(false));
        string outFile = Path.Combine(_dir, "m.f32");
        sep.Separate(path, 44100, 3 * 44100, 9 * 44100, outFile, _ => { }, CancellationToken.None);
        var d = Stem(outFile, 3 * 44100, 9 * 44100, 0);
        for (int i = 0; i < d.Length / 2; i++) Assert.Equal(d[i * 2], d[i * 2 + 1]);
    }

    [Fact] // [EDGE-blend-ai-stems-18]
    public void SilentSpan_ZeroStems_NoCoreCall()
    {
        string path = Wav(new float[20 * 44100 * 2], 44100);
        var core = new IdentityCore(false);
        using var sep = new HtDemucsSeparator(core);
        string outFile = Path.Combine(_dir, "s.f32");
        int reported = 0;
        sep.Separate(path, 44100, 4 * 44100, 10 * 44100, outFile, n => reported += n, CancellationToken.None);
        Assert.Equal(0, core.Calls);
        Assert.Equal(sep.Segments(6 * 44100, 44100), reported);
        Assert.All(Stem(outFile, 4 * 44100, 10 * 44100, 0), v => Assert.Equal(0f, v));
    }

    [Fact] // [EDGE-blend-ai-stems-19]
    public void SpanAtFileEdges_ZeroPadded()
    {
        string path = Wav(Signal(44100, 10), 44100);
        using var sep = new HtDemucsSeparator(new IdentityCore(false));
        string outFile = Path.Combine(_dir, "e.f32");
        long from = -44100, to = 11 * 44100;
        sep.Separate(path, 44100, from, to, outFile, _ => { }, CancellationToken.None);
        double mean = MeanOf(path, 44100, from - 88200, to + 88200);
        var full = Full(path, 44100, 0, 10 * 44100);
        var d = Stem(outFile, from, to, 0);
        for (int i = 0; i < full.Length; i += 97) Assert.Equal(full[i] - mean, d[44100 * 2 + i], 1e-4);
    }

    [Fact] // [EDGE-blend-ai-stems-20]
    public void ShortSpan_OneChunk()
    {
        string path = Wav(Signal(44100, 10), 44100);
        var core = new IdentityCore(false);
        using var sep = new HtDemucsSeparator(core);
        sep.Separate(path, 44100, 3 * 44100, 4 * 44100, Path.Combine(_dir, "o.f32"), _ => { }, CancellationToken.None);
        Assert.Equal(1, core.Calls);
        Assert.Equal(1, sep.Segments(44100, 44100));
    }

    [Fact] // [EDGE-blend-ai-stems-22]
    public void LongSpan_OneChunkInFlight()
    {
        string path = Wav(Signal(44100, 130), 44100);
        var core = new IdentityCore(false);
        using var sep = new HtDemucsSeparator(core);
        int segs = 0;
        sep.Separate(path, 44100, 5 * 44100, 125 * 44100, Path.Combine(_dir, "l.f32"), n => segs += n, CancellationToken.None);
        Assert.Equal(sep.Segments(120 * 44100, 44100), segs);
        Assert.Equal(segs, core.Calls);
        Assert.True(sep.PeakBufferedFrames <= 2 * Seg, sep.PeakBufferedFrames.ToString());
    }

    [Fact] // [EDGE-blend-ai-stems-54] drums, bass, vocals come from source indexes 0, 1, 3
    public void SourceOrder_DrumsBassVocals()
    {
        string path = Wav(Signal(44100, 12), 44100);
        using var sep = new HtDemucsSeparator(new MarkerCore());
        string outFile = Path.Combine(_dir, "o.f32");
        sep.Separate(path, 44100, 3 * 44100, 9 * 44100, outFile, _ => { }, CancellationToken.None);
        double Level(int stem) => Stem(outFile, 3 * 44100, 9 * 44100, stem).Average(v => (double)v);
        long ctx = 88200;
        double std = Std(path, 3 * 44100 - ctx, 9 * 44100 + ctx);
        Assert.Equal(1 * std, Level(0), 1e-3);
        Assert.Equal(2 * std, Level(1), 1e-3);
        Assert.Equal(4 * std, Level(2), 1e-3);
        Assert.Equal(new[] { "mix", "spec" }, Pickles_Playlist_Editor.Tools.HtDemucsModel.Inputs.Select(i => i.Name));
        Assert.Equal(new[] { "time", "spec_out" }, Pickles_Playlist_Editor.Tools.HtDemucsModel.Outputs.Select(i => i.Name));
    }

    private static double Std(string path, long a, long b)
    {
        var x = Full(path, 44100, a, b);
        int n = x.Length / 2;
        double m = 0; for (int i = 0; i < n; i++) m += (x[i * 2] + x[i * 2 + 1]) * 0.5; m /= n;
        double ss = 0; for (int i = 0; i < n; i++) { double d = (x[i * 2] + x[i * 2 + 1]) * 0.5 - m; ss += d * d; }
        return Math.Sqrt(ss / (n - 1)) + 1e-8;
    }

    // Source s outputs the constant s + 1 (vocals 4) in the time branch.
    private sealed class MarkerCore : IHtDemucsCore
    {
        public (float[] Time, float[] Spec) Run(float[] mix, float[] s, CancellationToken ct)
        {
            var time = new float[4 * 2 * Seg];
            for (int src = 0; src < 4; src++) Array.Fill(time, src == 3 ? 4f : src + 1f, src * 2 * Seg, 2 * Seg);
            return (time, new float[4 * 4 * Planes]);
        }
    }
}
