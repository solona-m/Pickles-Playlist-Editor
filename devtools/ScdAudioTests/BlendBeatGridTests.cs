using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

public sealed class BlendBeatGridTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "grid-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public BlendBeatGridTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private TrackAnalysis Analyze(BlendTrack t, int? hint, int bars = 16) =>
        TrackAnalyzer.Analyze(t.WriteWav(_dir), "t", 44100, hint, null, bars, CancellationToken.None);

    // Nearest beat-grid line to a true beat time, in seconds.
    private static double PhaseError(BeatGridResult g, IEnumerable<double> beats)
    {
        double period = 60 / g.Bpm, worst = 0;
        foreach (double b in beats)
        {
            double k = Math.Round((b - g.FirstBeatSec) / period);
            worst = Math.Max(worst, Math.Abs(b - (g.FirstBeatSec + k * period)));
        }
        return worst;
    }

    [Theory] // [AC-dj-blend-5]
    [InlineData(128)]
    [InlineData(null)]
    public void BlendBeatGrid_ClickTrack_FractionalBpmAndPhase(int? hint)
    {
        var t = new BlendTrack { Bpm = 127.6, Seconds = 70, FirstBeatSec = 0.37 };
        var a = Analyze(t, hint);
        var g = a.Head!.Value;
        _out.WriteLine($"bpm={g.Bpm:0.0000} first={g.FirstBeatSec:0.0000} z={g.Confidence:0.0} down={g.DownbeatOffset} amb={g.DownbeatAmbiguous}");
        Assert.True(g.IsConfident);
        Assert.InRange(g.Bpm, 127.58, 127.62);
        var headBeats = t.BeatTimes.Where(b => b >= a.PhraseStartSec && b <= a.PhraseStartSec + 30).ToList();
        Assert.InRange(PhaseError(g, headBeats), 0, 0.005);
        Assert.True(a.Tail!.Value.IsConfident);
        Assert.InRange(PhaseError(a.Tail.Value, t.BeatTimes.Where(b => b >= a.PhraseEndSec - 30)), 0, 0.005);
    }

    [Fact] // [AC-dj-blend-5]
    public void BlendBeatGrid_Downbeat_FromAccent()
    {
        var t = new BlendTrack { Bpm = 124, Seconds = 60, FirstBeatSec = 0.2 };
        var a = Analyze(t, 124);
        var g = a.Head!.Value;
        Assert.False(g.DownbeatAmbiguous);
        // The grid's downbeats land on the track's (every 4th beat from beat 0).
        double period = 60 / g.Bpm;
        double down = g.FirstBeatSec + g.DownbeatOffset * period;
        double k = (down - t.BeatTimes[0]) / period;
        Assert.Equal(0, ((int)Math.Round(k) % 4 + 4) % 4);
    }

    [Fact] // [EDGE-dj-blend-23]
    public void BlendBeatGrid_NoAccent_Ambiguous()
    {
        var t = new BlendTrack { Bpm = 124, Seconds = 60, AccentDownbeat = false };
        var g = Analyze(t, 124).Head!.Value;
        Assert.True(g.IsConfident);
        Assert.True(g.DownbeatAmbiguous);
        Assert.Equal(0, g.DownbeatOffset);
    }

    [Theory] // [EDGE-dj-blend-25]
    [InlineData(true, 0.0)]
    [InlineData(false, 0.003)]
    [InlineData(true, -0.003)]
    public void BlendBeatGrid_SyncopatedAndDrifting_Confident_Within10ms(bool syncopated, double drift)
    {
        var t = new BlendTrack { Bpm = 122, Seconds = 90, Syncopated = syncopated, Drift = drift };
        var a = Analyze(t, 122);
        foreach (var (g, beats) in new[] {
            (a.Head!.Value, t.BeatTimes.Where(b => b >= a.PhraseStartSec && b <= a.PhraseStartSec + 30)),
            (a.Tail!.Value, t.BeatTimes.Where(b => b >= a.PhraseEndSec - 30 && b <= a.PhraseEndSec)) })
        {
            _out.WriteLine($"bpm={g.Bpm:0.000} z={g.Confidence:0.0} err={PhaseError(g, beats) * 1000:0.0}ms");
            Assert.True(g.IsConfident);
            Assert.InRange(PhaseError(g, beats), 0, 0.010);
        }
    }

    [Fact] // [EDGE-dj-blend-20]
    public void BlendBeatGrid_NoiseAndSine_NotConfident()
    {
        var t = new BlendTrack { Seconds = 60, NoBeat = true };
        var a = Analyze(t, null);
        _out.WriteLine($"head {a.Head} tail {a.Tail}");
        Assert.False(a.Head is { IsConfident: true });
        Assert.False(a.Tail is { IsConfident: true });
    }
}
