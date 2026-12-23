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

    private static (int, int) Part(params (int Blocks, bool Loud)[] runs)
    {
        var peaks = runs.SelectMany(r => Enumerable.Repeat(r.Loud ? 0.5f : 0f, r.Blocks)).ToList();
        return TrackAnalyzer.LongestPart(peaks, 0.003f, peaks.FindIndex(p => p > 0), peaks.FindLastIndex(p => p > 0), 400);
    }

    [Fact] // [AC-ple-issue-batch-12] [EDGE-ple-issue-batch-20]
    public void LongestPart_CutsLongGapsOnly()
    {
        Assert.Equal((0, 2999), Part((3000, true), (1000, false), (500, true)));    // a hidden track after the gap
        Assert.Equal((1500, 4499), Part((500, true), (1000, false), (3000, true))); // a short intro before it
        Assert.Equal((0, 3898), Part((3000, true), (399, false), (500, true)));     // under 4 s is kept
        Assert.Equal((0, 2999), Part((3000, true), (400, false), (500, true)));
        Assert.Equal((10, 109), Part((10, false), (100, true), (50, false)));
    }

    [Fact] // [AC-ple-issue-batch-12] [EDGE-ple-issue-batch-21]
    public void PhraseWindow_StaysInsideTheKeptPart()
    {
        // 20 s loud, 5 s silent, 30 s loud: only the second part is content.
        var sub = Enumerable.Repeat(0.1, 200).Concat(Enumerable.Repeat(0.0, 50)).Concat(Enumerable.Repeat(0.1, 300)).ToList();
        var (start, end) = TrackAnalyzer.PhraseWindow(sub, LoudnessMeter.Lufs(0.1), 25, 55);
        Assert.InRange(start, 25, 25.2);
        Assert.InRange(end, 54.8, 55);
        (start, end) = TrackAnalyzer.PhraseWindow(sub, LoudnessMeter.Lufs(0.1), 0, 20);
        Assert.InRange(start, 0, 0.2);
        Assert.InRange(end, 19.8, 20);
    }
}
