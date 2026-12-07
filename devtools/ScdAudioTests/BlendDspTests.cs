using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

public class BlendDspTests
{
    private const int Rate = 44100;

    private static float[] Sine(double hz, double seconds, double amp = 0.5)
    {
        int n = (int)(seconds * Rate);
        var s = new float[n * 2];
        for (int i = 0; i < n; i++) s[2 * i] = s[2 * i + 1] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / Rate));
        return s;
    }

    private static double RmsDb(ReadOnlySpan<float> s)
    {
        double sum = 0;
        foreach (var x in s) sum += x * x;
        return 10 * Math.Log10(sum / s.Length + 1e-30);
    }

    private static double ShelfChangeDb(double hz)
    {
        var shelf = new LowShelf(Rate);
        shelf.RampTo(-26, 0);
        var x = Sine(hz, 1);
        var y = (float[])x.Clone();
        shelf.Process(y);
        int half = x.Length / 2;
        return RmsDb(y.AsSpan(half)) - RmsDb(x.AsSpan(half));
    }

    [Fact] // [AC-dj-blend-6] [EDGE-dj-blend-38]
    public void BlendDsp_LowShelf_KillAndBypass()
    {
        Assert.True(ShelfChangeDb(50) <= -20, $"50 Hz {ShelfChangeDb(50):0.0} dB");
        Assert.InRange(ShelfChangeDb(2000), -1, 1);

        var shelf = new LowShelf(Rate);
        Assert.True(shelf.IsBypassed);
        shelf.RampTo(-26, 0);
        var x = Sine(60, 2);
        var y = (float[])x.Clone();
        int beat = Rate / 2;
        shelf.Process(y.AsSpan(0, Rate / 2 * 2));
        shelf.RampTo(0, beat);
        int switchedAt = -1;
        for (int f = Rate / 2; f < x.Length / 2; f += 32)
        {
            int len = Math.Min(32, x.Length / 2 - f);
            shelf.Process(y.AsSpan(f * 2, len * 2));
            if (switchedAt < 0 && shelf.IsBypassed) switchedAt = f + len;
        }
        Assert.True(switchedAt > 0 && switchedAt <= Rate / 2 + beat + Rate / 20 + 64, $"bypass at {switchedAt}");
        for (int i = switchedAt * 2; i < x.Length; i++) Assert.Equal(x[i], y[i]);

        double maxDx = 0;
        for (int i = 2; i < x.Length; i += 2) maxDx = Math.Max(maxDx, Math.Abs(x[i] - x[i - 2]));
        for (int f = switchedAt - 64; f < switchedAt + 64; f++)
            Assert.True(Math.Abs(y[f * 2] - y[f * 2 - 2]) <= 1.05 * maxDx, $"step at {f}");
    }

    [Fact] // [AC-dj-blend-6]
    public void BlendDsp_LowShelf_NoZipper()
    {
        var shelf = new LowShelf(Rate);
        var x = Sine(60, 1.5);
        var y = (float[])x.Clone();
        shelf.RampTo(-26, Rate / 2);
        shelf.Process(y);
        double maxDx = 0;
        for (int i = 2; i < x.Length; i += 2) maxDx = Math.Max(maxDx, Math.Abs(x[i] - x[i - 2]));
        for (int i = 2; i < y.Length; i += 2) Assert.True(Math.Abs(y[i] - y[i - 2]) <= 1.05 * maxDx, $"step at frame {i / 2}");
    }

    [Fact] // [AC-dj-blend-8]
    public void BlendDsp_Loudness_RelativeAndGated()
    {
        double Measure(float[] s) { var m = new LoudnessMeter(Rate); m.Add(s); return m.IntegratedLufs; }
        // A 1 kHz stereo sine at −20 dBFS peak reads about −20 LUFS (K-weighting is ~0 dB at 1 kHz; stereo adds 3 dB to the sine's −3 dB RMS).
        double a = Measure(Sine(1000, 5, Math.Pow(10, -20 / 20.0)));
        Assert.InRange(a, -20.7, -19.3);
        // 6 dB quieter reads 6 LU lower.
        Assert.Equal(a - 6, Measure(Sine(1000, 5, Math.Pow(10, -26 / 20.0))), 1);
        // Gating: 5 s of appended silence is gated out (only the blocks straddling the edge count, as in BS.1770).
        var withGap = Sine(1000, 5, Math.Pow(10, -20 / 20.0)).Concat(new float[Rate * 2 * 5]).ToArray();
        Assert.InRange(Measure(withGap) - a, -0.3, 0.01);
        // K-weighting: 3 kHz reads about 3 dB above 1 kHz, 50 Hz below it.
        double k3 = Measure(Sine(3000, 5, Math.Pow(10, -20 / 20.0))), k50 = Measure(Sine(50, 5, Math.Pow(10, -20 / 20.0)));
        Assert.InRange(k3 - a, 2.5, 4);
        Assert.True(k50 < a - 0.5, $"50 Hz {k50:0.0} vs 1 kHz {a:0.0}");
        var peakMeter = new LoudnessMeter(Rate);
        peakMeter.Add(Sine(1000, 1, 0.5));
        Assert.Equal(-6.02, peakMeter.SamplePeakDb, 1);
    }

    [Fact] // [AC-dj-blend-8] [EDGE-dj-blend-27]
    public void BlendDsp_Limiter_CeilingUnityAndTransient()
    {
        var lim = new PeakLimiter(Rate);
        int L = lim.LatencyFrames;
        var quiet = Sine(440, 1, 0.5);
        var q = (float[])quiet.Clone();
        lim.Process(q);
        for (int f = L; f < quiet.Length / 2; f++) Assert.Equal(quiet[(f - L) * 2], q[f * 2]);

        var x = Sine(440, 1.5, 0.5);
        int t0 = Rate / 4, tl = Rate / 50;
        for (int f = t0; f < t0 + tl; f++) { x[2 * f] *= 4; x[2 * f + 1] *= 4; } // +12 dB over −6 dBFS = +6 dBFS
        var y = (float[])x.Clone();
        lim.Process(y);
        Assert.All(y, v => Assert.True(Math.Abs(v) <= 0.8913f + 1e-6f, v.ToString()));
        // 300 ms after the transient the gain is back within 0.1 dB.
        int check = t0 + tl + L + (int)(0.3 * Rate);
        double ratio = RmsDb(y.AsSpan(check * 2, 4410 * 2)) - RmsDb(x.AsSpan((check - L) * 2, 4410 * 2));
        Assert.InRange(ratio, -0.1, 0.01);
    }
}
