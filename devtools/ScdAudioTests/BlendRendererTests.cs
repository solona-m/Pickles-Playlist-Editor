using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

public sealed class BlendRendererTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "render-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public BlendRendererTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    internal (BlendPlan Plan, float[] Mix, List<string> Paths, List<TrackAnalysis> Analyses) Render(BlendOptions o, params BlendTrack[] tracks)
    {
        var paths = tracks.Select(t => t.WriteWav(_dir)).ToList();
        var an = paths.Select((p, i) => TrackAnalyzer.Analyze(p, "t" + i, 44100, (int)Math.Round(tracks[i].Bpm), null, o.Bars, CancellationToken.None)).ToList();
        var plan = BlendPlanner.Plan(an, o, 44100);
        string wav = Path.Combine(_dir, "mix.wav");
        BlendRenderer.Render(plan, paths, wav, _ => { }, CancellationToken.None);
        var (mix, rate, ch) = BlendWav.Read(wav);
        Assert.Equal(44100, rate);
        Assert.Equal(2, ch);
        return (plan, mix, paths, an);
    }

    private static float[] Slice(float[] stereo, long fromFrame, long frames) => stereo.AsSpan((int)fromFrame * 2, (int)frames * 2).ToArray();

    [Fact] // [AC-dj-blend-5]
    public void BlendRenderer_BeatMatched_TicksAlign()
    {
        var a = new BlendTrack { Bpm = 124, Seconds = 50, TickHz = 1000 };
        var b = new BlendTrack { Bpm = 128, Seconds = 50, TickHz = 3000 };
        var (plan, mix, _, _) = Render(new BlendOptions(Bars: 4), a, b);
        var t = Assert.Single(plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.Equal(plan.TotalFrames, mix.Length / 2);

        // Middle 60 % of the transition, where both tracks are clearly audible.
        long from = t.OutStart + t.OutFrames / 5, len = t.OutFrames * 3 / 5;
        var seg = Slice(mix, from, len);
        var ta = BlendWav.ToneOnsets(seg, 44100, 1000);
        var tb = BlendWav.ToneOnsets(seg, 44100, 3000);
        Assert.True(ta.Count >= 6 && tb.Count >= 6, $"{ta.Count} / {tb.Count}");
        var diffs = ta.Select(x => tb.Min(y => Math.Abs(x - y))).ToList();
        _out.WriteLine("diffs ms: " + string.Join(", ", diffs.Select(d => (d * 1000).ToString("0.0"))));
        Assert.True(diffs.Max() <= 0.010, $"max {diffs.Max() * 1000:0.0} ms");
        Assert.True(diffs.Average() <= 0.004, $"mean {diffs.Average() * 1000:0.0} ms");

        // Solo spans at native tempo: tick spacing before the transition is A's, after it B's.
        var soloA = BlendWav.ToneOnsets(Slice(mix, t.OutStart - 44100 * 10, 44100 * 8), 44100, 1000);
        var gapsA = soloA.Zip(soloA.Skip(1), (x, y) => y - x).ToList();
        Assert.InRange(gapsA.Average(), 60 / 124.0 - 0.002, 60 / 124.0 + 0.002);
        long bSolo = t.OutStart + t.OutFrames + 44100 * 2;
        var soloB = BlendWav.ToneOnsets(Slice(mix, bSolo, 44100 * 8), 44100, 3000);
        var gapsB = soloB.Zip(soloB.Skip(1), (x, y) => y - x).ToList();
        Assert.InRange(gapsB.Average(), 60 / 128.0 - 0.002, 60 / 128.0 + 0.002);
    }
}
