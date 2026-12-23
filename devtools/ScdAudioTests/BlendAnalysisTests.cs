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

    [Fact] // [EDGE-ple-issue-batch-21]
    public void PhraseWindow_Uncut_SoftEdgesJoinTheSilence()
    {
        // 1 s silence, 0.7 s soft, 60 s loud, 0.7 s soft, 2 s silence: the soft edges stay outside the phrase.
        var sub = new[] { (10, 0.0), (7, 1e-4), (600, 0.1), (7, 1e-4), (20, 0.0) }.SelectMany(r => Enumerable.Repeat(r.Item2, r.Item1)).ToList();
        var (start, end) = TrackAnalyzer.PhraseWindow(sub, LoudnessMeter.Lufs(0.1), 0.99, 62.41);
        Assert.Equal(1.7, start, 6);
        Assert.Equal(61.7, end, 6);
    }

    [Fact] // [AC-ple-issue-batch-12]
    public void Analyze_LongGap_KeepsTheLongestPart()
    {
        float[] body = new BlendTrack { Bpm = 128, Seconds = 30 }.Render(), hidden = new BlendTrack { Bpm = 128, Seconds = 12 }.Render();
        string path = Path.Combine(_dir, "gap.wav");
        using (var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(44100, 16, 2)))
        {
            w.WriteSamples(body, 0, body.Length);
            w.WriteSamples(new float[44100 * 10 * 2], 0, 44100 * 10 * 2);
            w.WriteSamples(hidden, 0, hidden.Length);
        }
        var a = TrackAnalyzer.Analyze(path, "gap", 44100, 128, null, 4, CancellationToken.None);
        Assert.InRange(a.ContentStartSec, 0, 0.1);
        Assert.InRange(a.ContentEndSec, 28, 30.2);
        Assert.InRange(a.PhraseEndSec, 25, 30.2);
        Assert.True(a.Shortened);
    }

    [Fact] // [AC-ple-issue-batch-12] the level comes from the part that plays, not a louder one that was left out
    public void Analyze_LongGap_LevelsOnlyThePartUsed()
    {
        TrackAnalysis Of(bool hidden)
        {
            float[] quiet = new BlendTrack { Bpm = 128, Seconds = 20 }.Render().Select(v => v * 0.05f).ToArray(), loud = new BlendTrack { Bpm = 128, Seconds = 12 }.Render();
            string path = Path.Combine(_dir, $"level{hidden}.wav");
            using (var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(44100, 16, 2)))
            {
                w.WriteSamples(quiet, 0, quiet.Length);
                if (hidden) { w.WriteSamples(new float[44100 * 5 * 2], 0, 44100 * 5 * 2); w.WriteSamples(loud, 0, loud.Length); }
            }
            return TrackAnalyzer.Analyze(path, "level", 44100, 128, null, 4, CancellationToken.None);
        }
        TrackAnalysis alone = Of(false), cut = Of(true);
        Assert.False(alone.Shortened);
        Assert.InRange(cut.LoudnessLufs - alone.LoudnessLufs, -0.5, 0.5);
        Assert.InRange(cut.SamplePeakDb - alone.SamplePeakDb, -0.1, 0.1);
    }

    [Fact] // [AC-ple-issue-batch-12] [EDGE-ple-issue-batch-21]
    public void PhraseWindow_StaysInsideTheKeptPart()
    {
        // 20 s loud, 5 s silent, 30 s loud: only the second part is content.
        var sub = Enumerable.Repeat(0.1, 200).Concat(Enumerable.Repeat(0.0, 50)).Concat(Enumerable.Repeat(0.1, 300)).ToList();
        var (start, end) = TrackAnalyzer.PhraseWindow(sub, LoudnessMeter.Lufs(0.1), 25, 55, cut: true);
        Assert.InRange(start, 25, 25.2);
        Assert.InRange(end, 54.8, 55);
        (start, end) = TrackAnalyzer.PhraseWindow(sub, LoudnessMeter.Lufs(0.1), 0, 20, cut: true);
        Assert.InRange(start, 0, 0.2);
        Assert.InRange(end, 19.8, 20);
    }
}
