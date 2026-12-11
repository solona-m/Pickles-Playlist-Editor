using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class WaveformGeometryTests
{
    private static WaveformEnvelope Env(Func<int, byte> peak, Func<int, byte>? rms = null, double seconds = 100) =>
        new(1000, (long)(seconds * 1000), Enumerable.Range(0, 1024).Select(peak).ToArray(),
            Enumerable.Range(0, 1024).Select(rms ?? (i => (byte)(peak(i) / 2))).ToArray());

    [Fact] // [AC-song-waveform-8] [EDGE-song-waveform-26]
    public void BucketAt_MapsByTime()
    {
        Assert.Equal(0, WaveformGeometry.BucketAt(0, 100, 1024));
        Assert.Equal(512, WaveformGeometry.BucketAt(50, 100, 1024));
        Assert.Equal(1023, WaveformGeometry.BucketAt(99.9999, 100, 1024));
        Assert.Null(WaveformGeometry.BucketAt(100, 100, 1024));
        Assert.Null(WaveformGeometry.BucketAt(-0.1, 100, 1024));
        Assert.Null(WaveformGeometry.BucketAt(1, 0, 1024));
        Assert.Null(WaveformGeometry.BucketAt(1, -5, 1024));
    }

    [Fact] // [AC-song-waveform-8] [EDGE-song-waveform-26]
    public void Columns_StopAtEnvelopeEnd_AndAtBar()
    {
        var env = Env(i => (byte)(i % 200));
        Assert.Equal(50, WaveformGeometry.Columns(env, 200, 100).Length);

        // Bar half the envelope: only buckets 0–511 are seen, so the loud bucket 600 never shows.
        var loudLate = Env(i => (byte)(i == 600 ? 255 : 10));
        var half = WaveformGeometry.Columns(loudLate, 50, 64);
        Assert.Equal(64, half.Length);
        Assert.All(half, c => Assert.Equal(10 / 255.0, c.Peak, 6));

        // Each column is the max of its buckets: 1024 buckets in 128 columns, 8 each.
        var spike = Env(i => (byte)(i == 13 ? 200 : 20));
        var cols = WaveformGeometry.Columns(spike, 100, 128);
        Assert.Equal(1.0, cols[1].Peak, 6);
        Assert.Equal(20 / 200.0, cols[0].Peak, 6);
    }

    [Fact] // [AC-song-waveform-8]
    public void Outline_MirroredAndScaled()
    {
        var env = Env(i => (byte)(i < 512 ? 100 : 250), i => (byte)(i < 512 ? 40 : 120));
        var cols = WaveformGeometry.Columns(env, 100, 50);
        var peak = WaveformGeometry.Outline(cols, false, 50, 200, 20);
        var rms = WaveformGeometry.Outline(cols, true, 50, 200, 20);
        Assert.Equal(0, peak.Min(p => p.Y), 6);
        Assert.Equal(20, peak.Max(p => p.Y), 6);
        int half = peak.Count / 2;
        for (int i = 0; i < half; i++)
        {
            var top = peak[i];
            var bottom = peak[peak.Count - 1 - i];
            Assert.Equal(top.X, bottom.X, 6);
            Assert.Equal(20 - top.Y, bottom.Y, 6);
            if (i > 0) Assert.True(peak[i].X >= peak[i - 1].X);
            Assert.True(rms[i].Y >= peak[i].Y - 1e-9);
        }
    }

    [Fact] // [AC-song-waveform-10] [EDGE-song-waveform-27]
    public void Degenerate_NothingDrawn()
    {
        var env = Env(i => 100);
        Assert.Empty(WaveformGeometry.Columns(env, 0, 100));
        Assert.Empty(WaveformGeometry.Columns(env, 100, 0));
        var cols = WaveformGeometry.Columns(env, 100, 10);
        Assert.Empty(WaveformGeometry.Outline(cols, false, 10, 0.5, 20));
        Assert.Empty(WaveformGeometry.Outline(cols, false, 10, 100, 0.5));
        Assert.Empty(WaveformGeometry.Outline(Array.Empty<WaveformGeometry.Column>(), false, 10, 100, 20));
    }

    [Fact] // [EDGE-song-waveform-28]
    public void SilentEnvelope_NoDivideByZero()
    {
        var cols = WaveformGeometry.Columns(Env(i => 0, i => 0), 100, 20);
        Assert.All(cols, c => { Assert.Equal(0, c.Peak); Assert.Equal(0, c.Rms); });
        var pts = WaveformGeometry.Outline(cols, false, 20, 100, 20);
        Assert.All(pts, p => { Assert.True(double.IsFinite(p.Y)); Assert.Equal(10, p.Y, 6); });
    }
}
