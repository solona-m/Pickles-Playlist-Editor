using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

public sealed class BlendAnalysisTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "analysis-" + Guid.NewGuid().ToString("N"));

    public BlendAnalysisTests() { Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact] // [AC-dj-blend-8] [EDGE-dj-blend-16]
    public void BlendAnalysis_TrimsLeadAndTail()
    {
        var t = new BlendTrack { Bpm = 128, Seconds = 30, LeadSilenceSec = 3, TailSilenceSec = 4 };
        var a = TrackAnalyzer.Analyze(t.WriteWav(_dir), "t", 44100, 128, null, 16, CancellationToken.None);
        Assert.InRange(a.ContentStartSec, 2.95, 3.05);
        double lastBeat = t.BeatTimes[^1];
        Assert.InRange(a.ContentEndSec, lastBeat, lastBeat + 0.6); // the last kick's decay
        Assert.True(a.TotalFrames >= (long)((3 + 30 + 4) * 44100) - 44100);
    }

    [Fact] // [EDGE-dj-blend-17]
    public void BlendAnalysis_GridWindowsAnchoredAtPhraseBounds()
    {
        var t = new BlendTrack { Bpm = 126, Seconds = 90, AmbientIntroSec = 20, FadeTailSec = 15 };
        var a = TrackAnalyzer.Analyze(t.WriteWav(_dir), "t", 44100, 126, null, 16, CancellationToken.None);
        Assert.InRange(a.PhraseStartSec, t.BeatStartSec - 0.5, t.BeatStartSec + 0.5);
        double beatsEnd = t.BeatTimes[^1] + 60 / 126.0;
        Assert.InRange(a.PhraseEndSec, beatsEnd - 0.5, beatsEnd + 0.5);
        Assert.True(a.Head is { IsConfident: true }, "head grid");
        Assert.True(a.Tail is { IsConfident: true }, "tail grid");
        Assert.InRange(a.Head!.Value.Bpm, 125.95, 126.05);
        Assert.InRange(a.Tail!.Value.Bpm, 125.95, 126.05);
    }
}
