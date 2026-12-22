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
    public void Bars_CentredOnePerColumn_TwoPixelPitch()
    {
        var env = Env(i => (byte)(i < 512 ? 100 : 250), i => (byte)(i < 512 ? 40 : 120));
        var cols = WaveformGeometry.Columns(env, 100, WaveformGeometry.ColumnsFor(201));
        Assert.Equal(100, cols.Length);
        var peak = WaveformGeometry.Bars(cols, false, 60);
        var rms = WaveformGeometry.Bars(cols, true, 60);
        Assert.Equal(100, peak.Count);
        for (int i = 0; i < peak.Count; i++)
        {
            Assert.Equal(i * 2.0, peak[i].X, 6);
            Assert.Equal(1.5, peak[i].W, 6);
            Assert.Equal(60, peak[i].Y * 2 + peak[i].H, 6); // centred
            Assert.True(rms[i].H <= peak[i].H + 1e-9);
        }
        Assert.Equal(58, peak[^1].H, 6); // the loudest column fills the strip less a pixel each side
        Assert.Equal(100 / 250.0 * 58, peak[0].H, 6);
    }

    [Fact] // [AC-song-waveform-8]
    public void Scale_FloorKeepsQuietSongsQuiet()
    {
        var cols = WaveformGeometry.Columns(Env(i => 16, i => 8), 100, 10);
        Assert.All(cols, c => Assert.Equal(16 / 64.0, c.Peak, 6));
    }

    [Fact] // [AC-song-waveform-8]
    public void Playhead_AndSeekFraction()
    {
        Assert.Equal(50, WaveformGeometry.PlayedWidth(200, 30, 120), 6);
        Assert.Equal(200, WaveformGeometry.PlayedWidth(200, 500, 120), 6);
        Assert.Equal(0, WaveformGeometry.PlayedWidth(200, -3, 120), 6);
        Assert.Equal(0, WaveformGeometry.PlayedWidth(200, 30, 0), 6);
        Assert.Equal(0, WaveformGeometry.PlayedWidth(200, double.NaN, 120), 6);
        Assert.Equal(0.25, WaveformGeometry.FractionAt(50, 200), 6);
        Assert.Equal(1, WaveformGeometry.FractionAt(250, 200), 6);
        Assert.Equal(0, WaveformGeometry.FractionAt(-5, 200), 6);
        Assert.Equal(0, WaveformGeometry.FractionAt(5, 0), 6);
        var d = TimeSpan.FromSeconds(100);
        Assert.Equal(TimeSpan.FromSeconds(15), WaveformGeometry.StepTarget(TimeSpan.FromSeconds(10), d, 5));
        Assert.Equal(TimeSpan.Zero, WaveformGeometry.StepTarget(TimeSpan.FromSeconds(3), d, -5));
        Assert.Equal(d, WaveformGeometry.StepTarget(TimeSpan.FromSeconds(98), d, 5));
        Assert.Equal(0, WaveformGeometry.ColumnsFor(1.9));
        Assert.Equal(3, WaveformGeometry.ColumnsFor(7));
    }

    [Fact] // [AC-song-waveform-10] [EDGE-song-waveform-27]
    public void Degenerate_NothingDrawn()
    {
        var env = Env(i => 100);
        Assert.Empty(WaveformGeometry.Columns(env, 0, 100));
        Assert.Empty(WaveformGeometry.Columns(env, 100, 0));
        var cols = WaveformGeometry.Columns(env, 100, 10);
        Assert.Empty(WaveformGeometry.Bars(cols, false, 1.5));
        Assert.Empty(WaveformGeometry.Bars(Array.Empty<WaveformGeometry.Column>(), false, 60));
    }

    [Fact] // [EDGE-song-waveform-28]
    public void SilentEnvelope_NoDivideByZero()
    {
        var cols = WaveformGeometry.Columns(Env(i => 0, i => 0), 100, 20);
        Assert.All(cols, c => { Assert.Equal(0, c.Peak); Assert.Equal(0, c.Rms); });
        var bars = WaveformGeometry.Bars(cols, false, 20);
        Assert.All(bars, b => { Assert.True(double.IsFinite(b.Y)); Assert.Equal(1, b.H, 6); }); // a hairline, never nothing
    }
}
