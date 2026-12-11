using System.Diagnostics;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.Wave;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

/// <summary>Where the real HTDemucs model is: PICKLES_STEMS_DIR (e.g. E:\tmp\aiscan-v2). Tests skip without it.</summary>
internal static class StemsModelDir
{
    public static string Require()
    {
        string? d = Environment.GetEnvironmentVariable("PICKLES_STEMS_DIR");
        Skip.If(d == null || !File.Exists(Path.Combine(d, AiAssets.StemsModel.Name)), "PICKLES_STEMS_DIR does not hold the stems model");
        return Path.Combine(d!, AiAssets.StemsModel.Name);
    }

    public static string FixtureWav(string dir)
    {
        int n = StemsSynth.Reference.GetProperty("frames").GetInt32();
        var x = StemsSynth.Fixture(n);
        string path = Path.Combine(dir, "fixture.wav");
        using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(StemsSynth.Rate, 2));
        w.WriteSamples(x, 0, x.Length);
        return path;
    }
}

/// <summary>The real model on ONNX Runtime against the PyTorch reference (go/no-go gate, part a).</summary>
public sealed class HtDemucsModelTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "htd-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [SkippableFact] // [AC-blend-ai-stems-4] [EDGE-blend-ai-stems-54]
    public void Signature_And_Parity()
    {
        string model = StemsModelDir.Require();
        Directory.CreateDirectory(_dir);
        var r = StemsSynth.Reference;
        Assert.Equal(r.GetProperty("sources").EnumerateArray().Select(s => s.GetString()), HtDemucsSeparator.Sources);
        string wav = StemsModelDir.FixtureWav(_dir);
        int n = r.GetProperty("frames").GetInt32();
        var idx = r.GetProperty("indices").EnumerateArray().Select(i => i.GetInt32()).ToArray();

        var got = new float[4][][];
        using (var core = HtDemucsModel.Load(model, StemThreading.IntraOp(StemThreading.PhysicalCores())))
        {
            var sw = Stopwatch.StartNew();
            foreach (var (kept, map) in new[] { (new[] { 0, 1, 3 }, new[] { 0, 1, 3 }), (new[] { 2, 2, 2 }, new[] { 2, -1, -1 }) })
            {
                string outFile = Path.Combine(_dir, $"p{kept[0]}{kept[1]}{kept[2]}.f32");
                using (var sep = new HtDemucsSeparator(core, contextSec: 0, kept: kept))
                    sep.Separate(wav, StemsSynth.Rate, 0, n, outFile, _ => { }, CancellationToken.None);
                using var rd = new StemFile.Reader(outFile, 0);
                var all = new float[n * 6];
                rd.Read(0, all);
                for (int k = 0; k < 3; k++)
                {
                    if (map[k] < 0) continue;
                    got[map[k]] = [new float[n], new float[n]];
                    for (int i = 0; i < n; i++) { got[map[k]][0][i] = all[i * 6 + k * 2]; got[map[k]][1][i] = all[i * 6 + k * 2 + 1]; }
                }
            }
            log.WriteLine($"two separations of {n / 44100.0:F0} s: {sw.Elapsed.TotalSeconds:F1} s");
        }

        var refStems = r.GetProperty("stems");
        var refRms = r.GetProperty("rms").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        for (int s = 0; s < 4; s++)
        {
            double e = 0, p = 0, maxErr = 0, peak = 0;
            for (int c = 0; c < 2; c++)
            {
                var want = refStems[s][c].EnumerateArray().Select(v => v.GetDouble()).ToArray();
                for (int j = 0; j < idx.Length; j++)
                {
                    double d = got[s][c][idx[j]] - want[j];
                    e += d * d; p += want[j] * want[j];
                    maxErr = Math.Max(maxErr, Math.Abs(d)); peak = Math.Max(peak, Math.Abs(want[j]));
                }
            }
            double ss = 0;
            for (int c = 0; c < 2; c++) foreach (var v in got[s][c]) ss += (double)v * v;
            double rms = Math.Sqrt(ss / (2.0 * n));
            double snr = 10 * Math.Log10(p / Math.Max(e, 1e-30));
            log.WriteLine($"{HtDemucsSeparator.Sources[s]}: SNR {snr:F1} dB, RMS {rms:G4} vs {refRms[s]:G4}, max err {maxErr:G3}, ref peak {peak:G3}");
            if (s == 3)
            {
                Assert.True(Math.Abs(rms - refRms[s]) <= 1e-4, $"vocals RMS {rms} vs {refRms[s]}");
                Assert.True(maxErr <= Math.Max(0.1 * peak, 2e-4), $"vocals max error {maxErr}");
            }
            else
            {
                Assert.True(snr >= 50, $"{HtDemucsSeparator.Sources[s]} SNR {snr:F1} dB");
                Assert.True(Math.Abs(20 * Math.Log10(rms / refRms[s])) <= 0.1, $"{HtDemucsSeparator.Sources[s]} RMS {rms} vs {refRms[s]}");
            }
        }
    }

    [Fact] // [EDGE-blend-ai-stems-11]
    public void ValidateSignature_RejectsWrongShapes()
    {
        Dictionary<string, (TensorElementType, int[])> Io((string Name, int[] Dims)[] set) =>
            set.ToDictionary(x => x.Name, x => (TensorElementType.Float, x.Dims));
        var inputs = Io(HtDemucsModel.Inputs);
        var outputs = Io(HtDemucsModel.Outputs);
        Assert.Null(HtDemucsModel.ValidateSignature(inputs, outputs));
        var bad = new Dictionary<string, (TensorElementType, int[])>(inputs) { ["mix"] = (TensorElementType.Float, [1, 2, 44100]) };
        Assert.NotNull(HtDemucsModel.ValidateSignature(bad, outputs));
        var half = new Dictionary<string, (TensorElementType, int[])>(outputs) { ["time"] = (TensorElementType.Float16, [1, 4, 2, HtDemucsModel.Segment]) };
        Assert.NotNull(HtDemucsModel.ValidateSignature(inputs, half));
        Assert.NotNull(HtDemucsModel.ValidateSignature(inputs, new Dictionary<string, (TensorElementType, int[])>()));
    }
}

/// <summary>Speed and memory on this machine (go/no-go gate, part b). Logs only; the limits are the plan's.</summary>
public sealed class HtDemucsPerfTests(ITestOutputHelper log)
{
    [SkippableFact] // [AC-blend-ai-stems-4]
    public void Measure()
    {
        string model = StemsModelDir.Require();
        var mix = new float[2 * HtDemucsModel.Segment];
        var x = StemsSynth.Fixture(HtDemucsModel.Segment);
        for (int i = 0; i < HtDemucsModel.Segment; i++) { mix[i] = x[i * 2] * 5; mix[HtDemucsModel.Segment + i] = x[i * 2 + 1] * 5; }
        var spec = new float[4 * DemucsSpectrogram.Bins * HtDemucsModel.SpecFrames];
        var re = new float[DemucsSpectrogram.Bins * HtDemucsModel.SpecFrames];
        var im = new float[re.Length];
        for (int c = 0; c < 2; c++)
        {
            DemucsSpectrogram.Spec(mix.AsSpan(c * HtDemucsModel.Segment, HtDemucsModel.Segment), re, im);
            re.CopyTo(spec, c * 2 * re.Length);
            im.CopyTo(spec, (c * 2 + 1) * re.Length);
        }
        int physical = StemThreading.PhysicalCores(), rule = StemThreading.IntraOp(physical);
        log.WriteLine($"physical cores {physical}, logical {Environment.ProcessorCount}, rule IntraOp {rule}");
        double perSeg2 = 0;
        long peakAbove = 0;
        string? only = Environment.GetEnvironmentVariable("PICKLES_STEMS_THREADS");
        foreach (int threads in only != null ? [int.Parse(only)] : new[] { 2, rule }.Distinct())
        {
            var proc = Process.GetCurrentProcess();
            GC.Collect(); GC.WaitForPendingFinalizers();
            using var core = HtDemucsModel.Load(model, threads);
            proc.Refresh();
            long loaded = proc.PrivateMemorySize64, peak = loaded, wsLoaded = proc.WorkingSet64, wsPeak = wsLoaded;
            using var stop = new CancellationTokenSource();
            var sampler = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    proc.Refresh();
                    peak = Math.Max(peak, proc.PrivateMemorySize64);
                    wsPeak = Math.Max(wsPeak, proc.WorkingSet64);
                    Thread.Sleep(20);
                }
            });
            core.Run(mix, spec, CancellationToken.None); // warm-up
            var sw = Stopwatch.StartNew();
            const int runs = 3;
            for (int i = 0; i < runs; i++) core.Run(mix, spec, CancellationToken.None);
            double perSeg = sw.Elapsed.TotalSeconds / runs;
            stop.Cancel();
            sampler.Wait();
            log.WriteLine($"IntraOp {threads}: {perSeg:F2} s/segment, private bytes loaded {loaded / 1e9:F2} GB, peak above loaded {(peak - loaded) / 1e9:F2} GB; working set {wsLoaded / 1e9:F2} → peak +{(wsPeak - wsLoaded) / 1e9:F2} GB");
            if (threads == 2) perSeg2 = perSeg;
            peakAbove = Math.Max(peakAbove, wsPeak - wsLoaded);
        }
        // A 16-bar 128 BPM drums-first transition: A ≈ 12 bars + 2 s context each side, B ≈ 13 bars + context.
        double bar = 4 * 60.0 / 128;
        var sep = new HtDemucsSeparator(new NoCore());
        int segs = sep.Segments((long)((12 * bar + 1) * 44100), 44100) + sep.Segments((long)((13 * bar + 1) * 44100), 44100);
        double estimate = perSeg2 * 2 * segs;
        long perRun = peakAbove + new FileInfo(model).Length;
        log.WriteLine($"transition estimate at IntraOp 2 ×2: {segs} segments → {estimate:F0} s (limit 180 s)");
        log.WriteLine($"PerRunBytes measured {perRun / 1e9:F2} GB (limit 3 GB; StemThreading.PerRunBytes = {StemThreading.PerRunBytes / 1e9:F1} GB)");
    }

    private sealed class NoCore : IHtDemucsCore
    {
        public (float[] Time, float[] Spec) Run(float[] mix, float[] spec, CancellationToken ct) => throw new NotSupportedException();
    }
}
