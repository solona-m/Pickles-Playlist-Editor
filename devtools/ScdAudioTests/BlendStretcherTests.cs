using Pickles_Playlist_Editor.Utils.Blend;
using SoundTouch;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

public sealed class BlendStretcherTests : IDisposable
{
    private const int Rate = 44100;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "stretch-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public BlendStretcherTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory] // [AC-dj-blend-5]
    [InlineData(44100)]
    [InlineData(48000)]
    public void BlendStretcher_Calibration_092_100_108_AndGlide(int rate)
    {
        var track = new BlendTrack { Rate = rate, Bpm = 120, Seconds = 40, FirstBeatSec = 1.0, AccentDownbeat = false };
        string wav = track.WriteWav(_dir);
        long start = (long)Math.Round(track.BeatTimes[10] * rate);

        var probe = new TempoStretcher(rate);
        Assert.Equal(TempoStretcher.SequenceMs, probe.GetSetting(SettingId.SequenceDurationMs));
        Assert.Equal(TempoStretcher.SeekWindowMs, probe.GetSetting(SettingId.SeekWindowDurationMs));
        Assert.Equal(TempoStretcher.OverlapMs, probe.GetSetting(SettingId.OverlapDurationMs));
        Assert.Equal(0, probe.GetSetting(SettingId.UseQuickSeek));

        foreach (double f in new[] { 0.92, 1.0, 1.08 })
        {
            using var src = AudioSource.Open(wav, rate);
            var st = new TempoStretcher(rate);
            st.Begin(src, start, f);
            var buf = new float[rate * 4 * 2];
            st.Read(buf);
            var on = BlendWav.ToneOnsets(buf, rate, 1000);
            _out.WriteLine($"f={f}: " + string.Join(", ", on.Take(4).Select(t => (t * 1000).ToString("0.0"))));
            Assert.True(on.Count >= 6);
            // Every tick sits on the expected stretched grid, which starts at output 0 (the start beat).
            foreach (double t in on) Assert.InRange(t - Math.Round(t * f / 0.5) * 0.5 / f, -0.005, 0.005);
            Assert.InRange(Math.Round(on[0] * f / 0.5), 0, 1); // a tick right at 0 may go undetected
            Assert.Equal(0, st.PadEvents);
        }

        // Glide 120 → 126 over 16 beats: each output beat lands where GlideOffsets says.
        using (var src = AudioSource.Open(wav, rate))
        {
            int n = 16;
            var offsets = BlendPlanner.GlideOffsets(120, 126, n, rate);
            var st = new TempoStretcher(rate);
            st.Begin(src, start, 1.0);
            var outBuf = new float[offsets[^1] * 2];
            double beatSrc = 0.5 * rate;
            for (int k = 0; k < n; k++)
            {
                st.SetBeat(BlendPlanner.GlideTempo(120, 126, k, n) / 120, start + k * beatSrc, beatSrc);
                st.Read(outBuf.AsSpan((int)offsets[k] * 2, (int)(offsets[k + 1] - offsets[k]) * 2));
            }
            var on = BlendWav.ToneOnsets(outBuf, rate, 1000);
            Assert.True(on.Count >= n - 1);
            foreach (double t in on)
            {
                double nearest = offsets.Select(o => o / (double)rate).MinBy(o => Math.Abs(o - t));
                Assert.InRange(t - nearest, -0.006, 0.006);
            }
        }
    }

    [Fact] // [EDGE-dj-blend-36]
    public void BlendStretcher_SteadyState_NoPadHold_DriftBounded()
    {
        var track = new BlendTrack { Bpm = 125, Seconds = 60, AccentDownbeat = false };
        string wav = track.WriteWav(_dir);
        using var src = AudioSource.Open(wav, Rate);
        var st = new TempoStretcher(Rate);
        long start = Rate * 2;
        st.Begin(src, start, 1.04);
        double beatSrc = 60.0 / 125 * Rate;
        var buf = new float[(int)Math.Round(beatSrc / 1.04) * 2];
        double worst = 0;
        int beatOut = buf.Length / 2;
        var all = new float[64 * beatOut * 2];
        for (int k = 0; k < 64; k++)
        {
            double planned = start + k * beatSrc;
            worst = Math.Max(worst, Math.Abs(st.DriftFrames(planned)));
            st.SetBeat(1.04, planned, beatSrc);
            st.Read(buf);
            buf.CopyTo(all, k * beatOut * 2);
        }
        // Measured, not just estimated: the ticks heard stay on the planned output grid (one tick per output beat).
        var ticks = BlendWav.ToneOnsets(all, Rate, 1000);
        Assert.True(ticks.Count >= 60);
        double firstTick = track.BeatTimes.First(b => b * Rate >= start) * Rate - start;
        foreach (double t in ticks)
        {
            double k = Math.Round((t * Rate - firstTick / 1.04) / beatOut);
            Assert.InRange(t - (firstTick / 1.04 + k * beatOut) / Rate, -0.006, 0.006);
        }
        _out.WriteLine($"worst drift {worst / Rate * 1000:0.00} ms");
        Assert.Equal(0, st.PadEvents);
        Assert.True(worst / Rate <= 0.010, $"drift {worst / Rate * 1000:0.0} ms");
    }

    [Theory] // [AC-blend-drag-13] [EDGE-blend-drag-30]
    [InlineData(44100)]
    [InlineData(48000)]
    public void BlendStretcher_Calibration_085_115_118(int rate)
    {
        var track = new BlendTrack { Rate = rate, Bpm = 120, Seconds = 40, FirstBeatSec = 1.0, AccentDownbeat = false };
        string wav = track.WriteWav(_dir);
        long start = (long)Math.Round(track.BeatTimes[10] * rate);
        foreach (double f in new[] { 0.85, 1.15, 1.18 })
        {
            using var src = AudioSource.Open(wav, rate);
            var st = new TempoStretcher(rate);
            st.Begin(src, start, f);
            var buf = new float[rate * 4 * 2];
            st.Read(buf);
            var on = BlendWav.ToneOnsets(buf, rate, 1000);
            _out.WriteLine($"f={f}: " + string.Join(", ", on.Select(t => ((t - Math.Round(t * f / 0.5) * 0.5 / f) * 1000).ToString("0.0"))));
            Assert.True(on.Count >= 6);
            double tol = f < 1 ? 0.010 : 0.005; // a strong slow-down lands up to ~9 ms early (start alignment); the mix bound is 10 ms
            foreach (double t in on) Assert.InRange(t - Math.Round(t * f / 0.5) * 0.5 / f, -tol, tol);
            Assert.Equal(0, st.PadEvents);
        }
    }

    [Theory] // [AC-blend-drag-13] [EDGE-blend-drag-31]
    [InlineData(136, 16)]
    [InlineData(104, 16)]
    [InlineData(136, 64)]
    [InlineData(104, 64)]
    public void BlendStretcher_GlideWithinLimit(double to, int n)
    {
        var track = new BlendTrack { Bpm = 120, Seconds = 60, FirstBeatSec = 1.0, AccentDownbeat = false };
        string wav = track.WriteWav(_dir);
        long start = (long)Math.Round(track.BeatTimes[4] * Rate);
        using var src = AudioSource.Open(wav, Rate);
        var offsets = BlendPlanner.GlideOffsets(120, to, n, Rate);
        var st = new TempoStretcher(Rate);
        st.Begin(src, start, 1.0);
        var outBuf = new float[offsets[^1] * 2];
        double beatSrc = 0.5 * Rate, worst = 0;
        for (int k = 0; k < n; k++)
        {
            worst = Math.Max(worst, Math.Abs(st.DriftFrames(start + k * beatSrc)));
            st.SetBeat(BlendPlanner.GlideTempo(120, to, k, n) / 120, start + k * beatSrc, beatSrc);
            st.Read(outBuf.AsSpan((int)offsets[k] * 2, (int)(offsets[k + 1] - offsets[k]) * 2));
        }
        var on = BlendWav.ToneOnsets(outBuf, Rate, 1000);
        Assert.True(on.Count >= n - 1, $"{on.Count} ticks");
        double tol = to < 120 ? 0.010 : 0.006; // slowing glides drift early, as in the calibration
        foreach (double t in on)
        {
            double nearest = offsets.Select(o => o / (double)Rate).MinBy(o => Math.Abs(o - t));
            Assert.InRange(t - nearest, -tol, tol);
        }
        Assert.Equal(0, st.PadEvents);
        Assert.True(worst / Rate <= 0.010, $"drift {worst / Rate * 1000:0.0} ms");
    }

    // A decaying tone burst like the synth's tick, added in place.
    private static void Burst(float[] x, int channels, int ch, int at, double hz, int rate, float amp = 0.35f, float scale = 1f)
    {
        for (int i = 0; i < (int)(0.012 * rate) && at + i < x.Length / channels; i++)
            x[(at + i) * channels + ch] += scale * amp * (float)(Math.Exp(-i / (0.003 * rate)) * Math.Sin(2 * Math.PI * hz * i / rate));
    }

    [Fact] // [AC-blend-drums-first-8] [EDGE-blend-drums-first-25]
    public void Stretcher_FourChannels_SharedTimeline()
    {
        int frames = Rate * 20;
        var x = new float[frames * 4];
        var rng = new Random(11);
        float noise = (float)(0.0316 * Math.Sqrt(3)); // uniform with -30 dBFS rms
        for (int i = 0; i < frames; i++)
        {
            x[i * 4 + 2] = (float)(rng.NextDouble() * 2 - 1) * noise * PercussiveSource.PScale;
            x[i * 4 + 3] = (float)(rng.NextDouble() * 2 - 1) * noise * PercussiveSource.PScale;
        }
        for (double t = 1.0; t < 20; t += 0.5)
            for (int c = 0; c < 2; c++) Burst(x, 4, c, (int)Math.Round(t * Rate), 1000, Rate);
        for (double t = 0.11; t < 20; t += 0.37)
        {
            int at = (int)Math.Round(t * Rate);
            for (int c = 0; c < 2; c++)
            {
                Burst(x, 4, c, at, 2000, Rate);
                Burst(x, 4, c + 2, at, 3000, Rate, scale: PercussiveSource.PScale);
            }
        }
        long start = 6 * Rate; // a tick
        foreach (double f in new[] { 0.85, 1.0, 1.18 })
        {
            var st = new TempoStretcher(Rate, 4);
            st.Begin(new ArraySource(x, 4), start, f);
            var buf = new float[Rate * 6 * 4];
            st.Read(buf);
            var xs = BlendWav.Pair(buf, 4, 0, 1);
            var ps = BlendWav.Pair(buf, 4, 2, 3, 1 / PercussiveSource.PScale);
            var twins = BlendWav.ToneOnsets(xs, Rate, 2000);
            var marks = BlendWav.ToneOnsets(ps, Rate, 3000);
            Assert.True(marks.Count >= 12, $"{marks.Count} markers");
            double worst = marks.Max(m => twins.Min(w => Math.Abs(w - m)));
            _out.WriteLine($"f={f}: {marks.Count} markers, worst twin gap {worst * 1000:0.00} ms");
            Assert.True(worst <= 0.001, $"f={f}: {worst * 1000:0.00} ms");

            // The scaled drum channels barely move the splices: the full channels land as a 2-channel stretch of them does.
            // (Absolute timing against the grid is Stretcher_FourChannels_Calibration_AndGlide's; on this content a
            // 0.85 slow-down lands up to ~11 ms early either way, #68.)
            var two = new TempoStretcher(Rate);
            two.Begin(new ArraySource(BlendWav.Pair(x, 4, 0, 1), 2), start, f);
            var buf2 = new float[Rate * 6 * 2];
            two.Read(buf2);
            var ticks = BlendWav.ToneOnsets(xs, Rate, 1000);
            var ticks2 = BlendWav.ToneOnsets(buf2, Rate, 1000);
            Assert.True(ticks.Count >= 6);
            Assert.Equal(ticks2.Count, ticks.Count);
            for (int i = 0; i < ticks.Count; i++) Assert.True(Math.Abs(ticks[i] - ticks2[i]) <= 0.001, $"f={f}: tick {i} {(ticks[i] - ticks2[i]) * 1000:0.00} ms off the 2-channel stretch");
            Assert.Equal(0, st.PadEvents);
        }
    }

    [Fact] // [AC-blend-drums-first-2] [AC-blend-drums-first-8]
    public void Stretcher_FourChannels_HarmonicResidue()
    {
        var track = new BlendTrack { Bpm = 120, Seconds = 30, FirstBeatSec = 1.0, TickHz = 3000, PadHz = 330 };
        string wav = track.WriteWav(_dir);
        long start = (long)Math.Round(track.BeatTimes[10] * Rate);
        foreach (double f in new[] { 0.85, 1.18 })
        {
            using var src = AudioSource.Open(wav, Rate);
            var st = new TempoStretcher(Rate, 4);
            st.Begin(new PercussiveSource(src), start, f);
            var buf = new float[Rate * 4 * 4];
            st.Read(buf);
            var xs = BlendWav.Pair(buf, 4, 0, 1);
            var ps = BlendWav.Pair(buf, 4, 2, 3, 1 / PercussiveSource.PScale);
            var hs = new float[xs.Length];
            for (int i = 0; i < xs.Length; i++) hs[i] = xs[i] - ps[i];
            var ticks = BlendWav.ToneOnsets(xs, Rate, 3000);
            Assert.True(ticks.Count >= 6);
            foreach (double t in ticks)
            {
                long at = (long)(t * Rate) - (int)(0.003 * Rate);
                int len = (int)(0.015 * Rate);
                double xt = BlendWav.ToneDb(xs, Rate, 3000, at, len), ht = BlendWav.ToneDb(hs, Rate, 3000, at, len);
                Assert.True(ht <= xt - 15, $"f={f}: tick residue {ht - xt:0.0} dB at {t:0.000}s");
            }
            double xp = BlendWav.ToneDb(xs, Rate, 330, 0, xs.Length / 2), hp = BlendWav.ToneDb(hs, Rate, 330, 0, xs.Length / 2);
            _out.WriteLine($"f={f}: pad X {xp:0.00} H {hp:0.00}");
            Assert.InRange(hp - xp, -1.0, 1.0);
            Assert.Equal(0, st.PadEvents);
        }
    }

    [Theory] // [EDGE-blend-drums-first-25]
    [InlineData(44100)]
    [InlineData(48000)]
    public void Stretcher_FourChannels_Calibration_AndGlide(int rate)
    {
        var track = new BlendTrack { Rate = rate, Bpm = 120, Seconds = 60, FirstBeatSec = 1.0, AccentDownbeat = false };
        string wav = track.WriteWav(_dir);
        long start = (long)Math.Round(track.BeatTimes[10] * rate);
        foreach (double f in new[] { 0.85, 1.0, 1.15, 1.18 })
        {
            using var src = AudioSource.Open(wav, rate);
            var st = new TempoStretcher(rate, 4);
            st.Begin(new PercussiveSource(src), start, f);
            var buf = new float[rate * 4 * 4];
            st.Read(buf);
            var on = BlendWav.ToneOnsets(BlendWav.Pair(buf, 4, 0, 1), rate, 1000);
            Assert.True(on.Count >= 6);
            double tol = f < 1 ? 0.010 : 0.005;
            foreach (double t in on) Assert.InRange(t - Math.Round(t * f / 0.5) * 0.5 / f, -tol, tol);
            Assert.Equal(0, st.PadEvents);
        }
        foreach (double to in new[] { 104.0, 136.0 })
        {
            using var src = AudioSource.Open(wav, rate);
            int n = 16;
            var offsets = BlendPlanner.GlideOffsets(120, to, n, rate);
            var st = new TempoStretcher(rate, 4);
            st.Begin(new PercussiveSource(src), start, 1.0);
            var outBuf = new float[offsets[^1] * 4];
            double beatSrc = 0.5 * rate;
            for (int k = 0; k < n; k++)
            {
                st.SetBeat(BlendPlanner.GlideTempo(120, to, k, n) / 120, start + k * beatSrc, beatSrc);
                st.Read(outBuf.AsSpan((int)offsets[k] * 4, (int)(offsets[k + 1] - offsets[k]) * 4));
            }
            var on = BlendWav.ToneOnsets(BlendWav.Pair(outBuf, 4, 0, 1), rate, 1000);
            Assert.True(on.Count >= n - 1);
            double tol = to < 120 ? 0.010 : 0.006;
            foreach (double t in on)
            {
                double nearest = offsets.Select(o => o / (double)rate).MinBy(o => Math.Abs(o - t));
                Assert.InRange(t - nearest, -tol, tol);
            }
            Assert.Equal(0, st.PadEvents);
        }
    }

    [Fact] // [EDGE-blend-drums-first-19] [EDGE-blend-drums-first-26]
    public void Stretcher_FeedFrames_AndChannelCheck()
    {
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "TempoStretcher.cs")).Replace("\r\n", "\n");
        string line = src.Split('\n').Single(l => l.Contains("overflows above 1024 frames"));
        Assert.Contains("2048", line); // the measured overflow threshold sits beside the pin
        Assert.Equal(1024, TempoStretcher.FeedFramesFor(4));

        var track = new BlendTrack { Seconds = 5 };
        using var audio = AudioSource.Open(track.WriteWav(_dir), Rate);
        Assert.Equal(2, audio.Channels);
        Assert.Throws<ArgumentException>(() => new TempoStretcher(Rate, 4).Begin(audio, 0, 1.0));
        Assert.Equal(4, new TempoStretcher(Rate, 4).Channels);
        Assert.Equal(2, new TempoStretcher(Rate).Channels);
    }

    [Fact] // [AC-blend-ai-stems-1] [EDGE-blend-ai-stems-26]
    public void FeedFrames_UnchangedUpTo4Channels_8ChSmallStackHighRateExtremeFactors()
    {
        Assert.Equal(1024, TempoStretcher.FeedFramesFor(1));
        Assert.Equal(1024, TempoStretcher.FeedFramesFor(2));
        Assert.Equal(1024, TempoStretcher.FeedFramesFor(4));
        Assert.Equal(512, TempoStretcher.FeedFramesFor(8));

        const int rate = 192000;
        int frames = rate * 4;
        var x = new float[frames * 8];
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)rate;
            float v = (float)(0.3 * Math.Sin(2 * Math.PI * 220 * t) + 0.2 * Math.Sin(2 * Math.PI * 3100 * t) * Math.Exp(-((t % 0.25) * 40)));
            x[i * 8] = x[i * 8 + 1] = v;
            for (int c = 2; c < 8; c++) x[i * 8 + c] = v * (1f / 256);
        }
        Exception? error = null;
        var outs = new List<float[]>();
        var thread = new Thread(() =>
        {
            try
            {
                foreach (double f in new[] { 0.85 * 0.995, 1.15 * 1.005 })
                {
                    var st = new TempoStretcher(rate, 8);
                    st.Begin(new ArraySource(x, 8), rate / 2, f);
                    var o = new float[(int)(rate * 2.5 / f) * 8];
                    st.Read(o);
                    outs.Add(o);
                }
            }
            catch (Exception ex) { error = ex; }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        foreach (var o in outs)
        {
            double peak = 0;
            for (int i = 0; i < o.Length / 8; i++)
            {
                peak = Math.Max(peak, Math.Abs(o[i * 8]));
                for (int c = 2; c < 8; c++) Assert.Equal(o[i * 8], o[i * 8 + c] * 256, 1e-4); // one timeline for all pairs
            }
            Assert.True(peak > 0.2, "peak " + peak);
        }
    }
}
