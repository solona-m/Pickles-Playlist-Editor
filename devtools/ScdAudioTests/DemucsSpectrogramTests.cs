using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

public class DemucsSpectrogramTests
{
    [Fact] // [AC-blend-ai-stems-4]
    public void Spec_MatchesFixture()
    {
        var r = StemsSynth.Reference;
        int n = (int)(1.5 * StemsSynth.Rate);
        var x = StemsSynth.Fixture(n);
        int le = DemucsSpectrogram.Frames(n);
        Assert.Equal(r.GetProperty("specFrames").GetInt32(), le);
        var planes = new (float[] Re, float[] Im)[2];
        for (int c = 0; c < 2; c++)
        {
            planes[c] = (new float[DemucsSpectrogram.Bins * le], new float[DemucsSpectrogram.Bins * le]);
            DemucsSpectrogram.Spec(StemsSynth.Channel(x, c), planes[c].Re, planes[c].Im);
        }
        var points = r.GetProperty("spec").EnumerateArray().Select(p => p.EnumerateArray().Select(v => v.GetDouble()).ToArray()).ToList();
        double maxMag = points.Max(p => Math.Sqrt(p[3] * p[3] + p[4] * p[4]));
        foreach (var p in points)
        {
            int c = (int)p[0], b = (int)p[1], f = (int)p[2];
            Assert.True(Math.Abs(planes[c].Re[b * le + f] - p[3]) <= 1e-4 * maxMag, $"re ({c},{b},{f}): {planes[c].Re[b * le + f]} vs {p[3]}");
            Assert.True(Math.Abs(planes[c].Im[b * le + f] - p[4]) <= 1e-4 * maxMag, $"im ({c},{b},{f}): {planes[c].Im[b * le + f]} vs {p[4]}");
        }
    }

    [Theory] // [AC-blend-ai-stems-4]
    [InlineData(66150)]
    [InlineData(343980)]
    [InlineData(5000)]
    public void Ispec_RoundTrip(int n)
    {
        var x = StemsSynth.Channel(StemsSynth.Fixture(n), 0);
        int le = DemucsSpectrogram.Frames(n);
        var re = new float[DemucsSpectrogram.Bins * le];
        var im = new float[DemucsSpectrogram.Bins * le];
        DemucsSpectrogram.Spec(x, re, im);
        var y = new float[n];
        DemucsSpectrogram.Ispec(re, im, le, y);
        // Exact away from the ends; demucs' own round trip is off within ~2 hops of each end (its zero edge frames).
        double err = 0;
        for (int i = 2048; i < n - 2048; i++) err = Math.Max(err, Math.Abs(y[i] - x[i]));
        Assert.True(err <= 1e-5, "max error " + err);
    }
}
