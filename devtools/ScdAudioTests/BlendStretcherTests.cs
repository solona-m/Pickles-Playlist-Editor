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
}
