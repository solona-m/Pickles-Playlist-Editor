using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

public class OfflineResamplerTests
{
    [Fact] // [EDGE-blend-ai-stems-16]
    public void RoundTrip48k_ZeroLag_LowError()
    {
        int n = 48000 * 3;
        var x = new float[n * 2];
        for (int i = 0; i < n; i++)
        {
            double t = i / 48000.0;
            double sweep = Math.Sin(2 * Math.PI * (50 * t + 2800 * t * t)); // 50 Hz → about 17 kHz
            x[i * 2] = (float)(0.4 * sweep);
            x[i * 2 + 1] = (float)(0.3 * Math.Sin(2 * Math.PI * 1000 * t));
        }
        var down = OfflineResampler.Resample(x, 2, 48000, 44100);
        Assert.Equal(OfflineResampler.OutFrames(n, 48000, 44100) * 2, down.Length);
        var back = OfflineResampler.Resample(down, 2, 44100, 48000);
        double e = 0, p = 0;
        for (int i = 4800; i < back.Length / 2 - 4800; i++)
            for (int c = 0; c < 2; c++) { double d = back[i * 2 + c] - x[i * 2 + c]; e += d * d; p += x[i * 2 + c] * x[i * 2 + c]; }
        Assert.True(10 * Math.Log10(e / p) < -60, "error " + 10 * Math.Log10(e / p));
        int bestLag = 0; double best = double.NegativeInfinity;
        for (int lag = -5; lag <= 5; lag++)
        {
            double c = 0;
            for (int i = 4800; i < back.Length / 2 - 4800; i++) c += x[i * 2 + 1] * back[(i + lag) * 2 + 1];
            if (c > best) { best = c; bestLag = lag; }
        }
        Assert.Equal(0, bestLag);
    }

    [Fact]
    public void SameRate_Copies()
    {
        var x = new float[] { 1, 2, 3, 4 };
        Assert.Equal(x, OfflineResampler.Resample(x, 2, 44100, 44100));
    }
}
