using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

/// <summary>The stems path end to end, with songs whose stems are known exactly (no model).</summary>
[Collection(BlendRenderCollection.Name)]
public sealed class BlendRendererStemsTests : IDisposable
{
    private const int R = 44100;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "stems-render-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public BlendRendererStemsTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(_dir); }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static StemTrack A(double bpm = 124, double sec = 50) => new() { Bpm = bpm, Seconds = sec, TickHz = 1000, BassHz = 150, VoxHz = 400, PadHz = 1500 };
    private static StemTrack B(double bpm = 124, double sec = 50) => new() { Bpm = bpm, Seconds = sec, TickHz = 6000, BassHz = 190, VoxHz = 600, PadHz = 2200 };
    private static StemTrack C(double bpm = 124, double sec = 50) => new() { Bpm = bpm, Seconds = sec, TickHz = 8000, BassHz = 240, VoxHz = 800, PadHz = 2400 };

    private sealed record Run(BlendPlan Plan, float[] Mix, byte[] Bytes, List<string> Wavs, List<string> Stems);

    private Run Render(BlendOptions o, StemTrack[] tracks, bool stems = true, string?[]? camelot = null,
        Func<BlendPlan, List<string>, IReadOnlyDictionary<int, TransitionStems>?>? custom = null, StemMoves moves = default, Func<BlendPlan, BlendPlan>? edit = null)
    {
        var files = tracks.Select((t, i) => t.Write(_dir, $"t{i}-{Guid.NewGuid():N}")).ToList();
        var wavs = files.Select(f => f.Wav).ToList();
        var an = wavs.Select((p, i) => TrackAnalyzer.Analyze(p, "t" + i, R, (int)Math.Round(tracks[i].Bpm), camelot?[i], o.Bars, CancellationToken.None)).ToList();
        var plan = BlendPlanner.Plan(an, o, R);
        if (!moves.IsAuto) plan = plan with { Transitions = plan.Transitions.Select(t => t with { Moves = moves }).ToList() };
        if (edit != null) plan = edit(plan);
        IReadOnlyDictionary<int, TransitionStems>? dict = null;
        if (custom != null) dict = custom(plan, files.Select(f => f.Stems).ToList());
        else if (stems)
            dict = plan.Transitions.Select((t, j) => (t, j)).Where(x => x.t.Mode == TransitionMode.BeatMatched)
                .ToDictionary(x => x.j, x => new TransitionStems(files[x.t.From].Stems, 0, long.MaxValue / 4, files[x.t.To].Stems, 0, long.MaxValue / 4));
        string wav = Path.Combine(_dir, $"mix-{Guid.NewGuid():N}.wav");
        BlendRenderer.Render(plan, wavs, wav, _ => { }, CancellationToken.None, dict);
        var (mix, rate, ch) = BlendWav.Read(wav);
        Assert.Equal(R, rate);
        Assert.Equal(2, ch);
        return new Run(plan, mix, File.ReadAllBytes(wav), wavs, files.Select(f => f.Stems).ToList());
    }

    private static long Beat(TransitionPlan t, int k) => t.OutStart + t.BeatOutOffsets[k];

    // A sustained tone's level in the quiet part of a beat (from 250 ms after it to the next beat).
    private static double Tone(float[] mix, double hz, long beat, long next) => BlendWav.ToneDb(mix, R, hz, beat + R / 4, (int)(next - beat - R / 4));

    private static double ToneAt(float[] mix, double hz, TransitionPlan t, int k) => Tone(mix, hz, Beat(t, k), Beat(t, k + 1));

    private static double TickDb(float[] mix, double hz, long beat)
    {
        double best = double.NegativeInfinity;
        int len = R * 12 / 1000;
        for (long s = beat - R * 20 / 1000; s <= beat + R * 20 / 1000; s += R / 2000)
            best = Math.Max(best, BlendWav.ToneDb(mix, R, hz, s, len));
        return best;
    }

    private static double Median(IEnumerable<double> xs) { var l = xs.OrderBy(x => x).ToList(); return l[l.Count / 2]; }

    // A song's level alone: A's beats before the transition, B's after it.
    private static double SoloA(float[] mix, TransitionPlan t, Func<long, long, double> level)
    {
        double la = 60.0 / t.TempoFrom * R;
        return Median(Enumerable.Range(2, 6).Select(m => (long)Math.Round(t.OutStart - m * la)).Select(x => level(x, x + (long)la)));
    }

    private static double SoloB(float[] mix, TransitionPlan t, Func<long, long, double> level)
    {
        double lb = 60.0 / t.TempoTo / t.BTempoMultiplier * R;
        long end = t.OutStart + t.OutFrames;
        return Median(Enumerable.Range(2, 6).Select(m => (long)Math.Round(end + m * lb)).Select(x => level(x, x + (long)lb)));
    }

    private static double Db(double x) => 20 * Math.Log10(Math.Max(x, 1e-9));

    // Hann-weighted mean of a gain over a beat's tone window, as dB.
    private static double WindowDb(TransitionPlan t, int k, Func<long, float> gain)
    {
        long from = t.BeatOutOffsets[k] + R / 4, n = t.BeatOutOffsets[k + 1] - from;
        double ws = 0, wg = 0;
        for (long i = 0; i < n; i++) { double h = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n); ws += h; wg += h * gain(from + i); }
        return Db(wg / ws);
    }

    [Fact] // [AC-blend-ai-stems-5]
    public void DrumsFirst_FirstHalf_OnlyBDrumsFromB()
    {
        var r = Render(new BlendOptions(Bars: 4, BassSwap: false, DrumsFirst: true), [A(), B()]);
        var t = Assert.Single(r.Plan.Transitions);
        Assert.Equal(8, t.DrumSwapBeat);
        var w = new StemWeights(t);
        double tickB = Median(Enumerable.Range(2, 6).Select(m => TickDb(r.Mix, 6000, (long)Math.Round(t.OutStart + t.OutFrames + m * 60.0 / t.TempoTo * R))));
        double tickA = Median(Enumerable.Range(2, 6).Select(m => TickDb(r.Mix, 1000, (long)Math.Round(t.OutStart - m * 60.0 / t.TempoFrom * R))));
        var soloA = new[] { 150.0, 400, 1500 }.ToDictionary(hz => hz, hz => SoloA(r.Mix, t, (a, b) => Tone(r.Mix, hz, a, b)));
        var soloB = new[] { 190.0, 600, 2200 }.ToDictionary(hz => hz, hz => SoloB(r.Mix, t, (a, b) => Tone(r.Mix, hz, a, b)));
        for (int k = 1; k < 8; k++)
        {
            double tb = TickDb(r.Mix, 6000, Beat(t, k)) - tickB, expect = Db(w.At(t.BeatOutOffsets[k]).B.D);
            _out.WriteLine($"beat {k}: tick B {tb:0.0} (expect {expect:0.0}) tick A {TickDb(r.Mix, 1000, Beat(t, k)) - tickA:0.0}");
            if (k % 4 != 0) // on downbeats both kicks coincide and the limiter ducks the ticks
            {
                Assert.InRange(tb - expect, -1.5, 1.5);
                Assert.InRange(TickDb(r.Mix, 1000, Beat(t, k)) - tickA, -1.5, 1.5);
            }
            foreach (double hz in new[] { 190.0, 600, 2200 })
                Assert.True(ToneAt(r.Mix, hz, t, k) <= soloB[hz] - 30, $"B {hz} Hz on beat {k}: {ToneAt(r.Mix, hz, t, k) - soloB[hz]:0.0} dB");
            Assert.InRange(ToneAt(r.Mix, 1500, t, k) - soloA[1500], -1.0, 1.0);
            Assert.InRange(ToneAt(r.Mix, 150, t, k) - soloA[150], -1.0, 1.0); // A's bass at full: no shelving
            if (k < 4) Assert.InRange(ToneAt(r.Mix, 400, t, k) - soloA[400], -1.0, 1.0);
        }
    }

    [Fact] // [AC-blend-ai-stems-5]
    public void DrumsFirst_AKickLeavesAtSwap_ABassNotShelved()
    {
        var r = Render(new BlendOptions(Bars: 4, BassSwap: false, DrumsFirst: true), [A(), B()]);
        var t = Assert.Single(r.Plan.Transitions);
        var w = new StemWeights(t);
        double tickA = Median(Enumerable.Range(2, 6).Select(m => TickDb(r.Mix, 1000, (long)Math.Round(t.OutStart - m * 60.0 / t.TempoFrom * R))));
        double bassA = SoloA(r.Mix, t, (a, b) => Tone(r.Mix, 150, a, b));
        for (int k = 9; k < 12; k++)
        {
            double tick = TickDb(r.Mix, 1000, Beat(t, k)) - tickA;
            _out.WriteLine($"beat {k}: A tick {tick:0.0} dB");
            Assert.True(tick <= -30, $"A tick on beat {k}: {tick:0.0} dB");
            double expect = WindowDb(t, k, i => w.At(i).A.B), got = ToneAt(r.Mix, 150, t, k) - bassA;
            _out.WriteLine($"beat {k}: A bass {got:0.0} (expect {expect:0.0})");
            Assert.InRange(got - expect, -1.5, 1.5);
        }
        for (int k = 12; k < 16; k++) Assert.True(ToneAt(r.Mix, 150, t, k) <= bassA - 30, $"A bass on beat {k}");
    }

    [Fact] // [AC-blend-ai-stems-6]
    public void BassSwap_SwapsBassStems_DrumsUntouched()
    {
        var r = Render(new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: false), [A(), B()]);
        var t = Assert.Single(r.Plan.Transitions);
        int bs = t.BassSwapBeat!.Value;
        var w = new StemWeights(t);
        double bassA = SoloA(r.Mix, t, (a, b) => Tone(r.Mix, 150, a, b)), bassB = SoloB(r.Mix, t, (a, b) => Tone(r.Mix, 190, a, b));
        double padB = SoloB(r.Mix, t, (a, b) => Tone(r.Mix, 2200, a, b));
        double tickA = Median(Enumerable.Range(2, 6).Select(m => TickDb(r.Mix, 1000, (long)Math.Round(t.OutStart - m * 60.0 / t.TempoFrom * R))));
        for (int k = 1; k < 16; k++)
        {
            double ba = ToneAt(r.Mix, 150, t, k) - bassA, bb = ToneAt(r.Mix, 190, t, k) - bassB;
            _out.WriteLine($"beat {k}: A bass {ba:0.0} B bass {bb:0.0}");
            if (k < bs)
            {
                Assert.True(bb <= -30, $"B bass before the swap, beat {k}");
                Assert.InRange(ba - WindowDb(t, k, i => w.At(i).A.B), -1.5, 1.5);
                Assert.InRange(ToneAt(r.Mix, 2200, t, k) - padB - WindowDb(t, k, i => w.At(i).B.O), -1.5, 1.5);
            }
            if (k > bs)
            {
                Assert.True(ba <= -30, $"A bass after the swap, beat {k}");
                Assert.InRange(bb - WindowDb(t, k, i => w.At(i).B.B), -1.5, 1.5);
            }
            if (k is > 1 and < 14 && k % 4 != 0) // A's drums follow the plain equal-power fade (downbeats: limiter, as above)
                Assert.InRange(TickDb(r.Mix, 1000, Beat(t, k)) - tickA - Db(w.At(t.BeatOutOffsets[k]).A.D), -1.5, 1.5);
        }
    }

    [Theory] // [AC-blend-ai-stems-7] [EDGE-blend-ai-stems-39]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Render_VocalTonesNeverOverlap(bool drumsFirst, bool bassSwap)
    {
        var r = Render(new BlendOptions(Bars: 4, BassSwap: bassSwap, DrumsFirst: drumsFirst), [A(), B()]);
        var t = Assert.Single(r.Plan.Transitions);
        double va = SoloA(r.Mix, t, (a, b) => Tone(r.Mix, 400, a, b)), vb = SoloB(r.Mix, t, (a, b) => Tone(r.Mix, 600, a, b));
        for (int k = 0; k < 16; k++)
        {
            double a = ToneAt(r.Mix, 400, t, k) - va, b = ToneAt(r.Mix, 600, t, k) - vb;
            Assert.True(Math.Min(a, b) <= -30, $"beat {k}: vocals A {a:0.0} B {b:0.0}");
        }
    }

    [Fact] // [AC-ple-issue-batch-14]
    public void EarlyBeats_OnGrid_WithPad_Stems()
    {
        StemTrack Low(StemTrack t) => new() { Bpm = t.Bpm, Seconds = t.Seconds, TickHz = t.TickHz, BassHz = t.BassHz, VoxHz = t.VoxHz, PadHz = 220 };
        var r = Render(new BlendOptions(Bars: 8, BassSwap: false, DrumsFirst: true), [Low(A()), Low(B())]);
        var t = Assert.Single(r.Plan.Transitions);
        var late = BlendRendererTests.EarlyLateness(r.Mix, t, 1000);
        _out.WriteLine("beats 0-2 ms: " + string.Join(", ", late.Select(x => (x * 1000).ToString("0.0"))));
        Assert.All(late, x => Assert.InRange(x, -0.004, 0.004));
    }

    [Fact] // [AC-blend-ai-stems-8] [EDGE-ple-issue-batch-27]
    public void TimelineSplicesAndSolosMatch()
    {
        var o = new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true);
        var hpss = Render(o, [A(), B()], stems: false);
        var hpssSplices = BlendRenderer.LastSplices.ToList();
        var r = Render(o, [A(), B()]);
        var t = Assert.Single(r.Plan.Transitions);
        Assert.Equal(hpss.Plan.TotalFrames, r.Plan.TotalFrames);
        Assert.Equal(r.Plan.TotalFrames, r.Mix.Length / 2);
        Assert.Equal(hpssSplices, BlendRenderer.LastSplices);
        Assert.Single(BlendRenderer.LastStemPeaks);
        Assert.All(BlendRenderer.LastPadEvents, x => Assert.Equal(0, x));

        // A's solo up to a beat before the transition (clear of the limiter's lookahead) is the same samples.
        long soloEnd = t.OutStart - 2 * (long)(60.0 / t.TempoFrom * R);
        for (long i = 0; i < soloEnd * 2; i++) Assert.Equal(hpss.Mix[i], r.Mix[i]);

        // B's solo is the raw source at the recorded splice lag.
        var (_, lagB) = Assert.Single(BlendRenderer.LastSpliceLags);
        var span = r.Plan.Tracks[1];
        using var src = AudioSource.Open(r.Wavs[1], R);
        long from = t.OutStart + t.OutFrames + 2 * (long)(60.0 / t.TempoTo * R);
        var raw = new float[R * 2];
        src.ReadAt(span.SoloSrcStart + (from - span.SoloOutStart) + lagB, raw);
        float g = (float)Math.Pow(10, span.GainDb / 20);
        double maxErr = 0;
        for (int i = 0; i < R * 2; i++) maxErr = Math.Max(maxErr, Math.Abs(raw[i] * g - r.Mix[from * 2 + i]));
        _out.WriteLine($"lagB {lagB}, B solo max error {maxErr:G3}");
        Assert.True(maxErr <= 3e-3, "B solo error " + maxErr);
    }

    [Fact] // [AC-blend-ai-stems-1]
    public void Dispatch_StemsOnlyWithEntry_ExistingBodiesUntouched()
    {
        var o = new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true);
        var none = Render(o, [A(), B()], stems: false);
        var empty = Render(o, [A(), B()], custom: (_, _) => new Dictionary<int, TransitionStems>());
        Assert.Equal(none.Bytes, empty.Bytes);
        Assert.Empty(BlendRenderer.LastStemPeaks);

        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "BlendRenderer.cs")).Replace("\r\n", "\n");
        int stems = src.IndexOf("if (next is { Mode: TransitionMode.BeatMatched } && _stems != null && _stems.TryGetValue(j, out var ts)) BeatMatchedStems(next, extraA, ts);", StringComparison.Ordinal);
        int layered = src.IndexOf("else if (next is { Mode: TransitionMode.BeatMatched, DrumSwapBeat: int }) BeatMatchedLayered(next, extraA);", StringComparison.Ordinal);
        Assert.True(stems >= 0 && layered > stems);
        int s = src.IndexOf("private void BeatMatchedStems(", StringComparison.Ordinal);
        string body = src[s..src.IndexOf("\n            private ", s + 10, StringComparison.Ordinal)];
        foreach (string bad in new[] { "LowShelf", "PercussiveSource", "KillDb", "LayerWeights" }) Assert.DoesNotContain(bad, body);
        foreach (string need in new[] { "new TempoStretcher(_rate, 8)", "new StemSource(a, ts.AFile, ts.AFrom)", "MixStemBeat(" }) Assert.Contains(need, body);
    }

    [Fact] // [EDGE-blend-ai-stems-31]
    public void KeyClash_StemsApplied_EightBars()
    {
        var r = Render(new BlendOptions(Bars: 32, BassSwap: true, DrumsFirst: true), [A(124, 120), B(124, 120)], camelot: ["8A", "3B"]);
        var t = Assert.Single(r.Plan.Transitions);
        Assert.Equal(TransitionReason.KeyClashShortened, t.Reason);
        Assert.Equal(8, t.Bars);
        Assert.Single(BlendRenderer.LastStemPeaks);
        double va = SoloA(r.Mix, t, (a, b) => Tone(r.Mix, 400, a, b)), vb = SoloB(r.Mix, t, (a, b) => Tone(r.Mix, 600, a, b));
        for (int k = 0; k < 32; k++)
            Assert.True(Math.Min(ToneAt(r.Mix, 400, t, k) - va, ToneAt(r.Mix, 600, t, k) - vb) <= -30, $"vocals overlap on beat {k}");
    }

    [Fact] // [EDGE-blend-ai-stems-23]
    public void ShortSong_OverlappingSpans()
    {
        // The middle song is short: what the separator reads for its head (B of transition 0) and its tail (A of
        // transition 1), context included, overlaps; each still gets its own file.
        var o = new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true);
        var spans = new List<(long, long, long, long)>();
        var r = Render(o, [A(), B(124, 21), C()], custom: (plan, stems) =>
        {
            var d = new Dictionary<int, TransitionStems>();
            for (int j = 0; j < plan.Transitions.Count; j++)
            {
                var t = plan.Transitions[j];
                var sp = StemRegions.For(t, R, new StemWeights(t));
                spans.Add(sp);
                string a = Cut(stems[t.From], sp.AFrom, sp.ATo, $"stems-{j:00}-a.f32"), b = Cut(stems[t.To], sp.BFrom, sp.BTo, $"stems-{j:00}-b.f32");
                d[j] = new TransitionStems(a, sp.AFrom, sp.ATo, b, sp.BFrom, sp.BTo);
            }
            return d;
        });
        Assert.Equal(2, r.Plan.Transitions.Count);
        long ctx = (long)(HtDemucsSeparator.ContextSec * R);
        Assert.True(spans[0].Item4 + ctx > spans[1].Item1 - ctx, $"reads don't overlap: B0 ends {spans[0].Item4}, A1 starts {spans[1].Item1}");
        Assert.All(r.Plan.Transitions, t => Assert.Equal(TransitionMode.BeatMatched, t.Mode));
        Assert.Equal(2, BlendRenderer.LastStemPeaks.Count);
        Assert.All(BlendRenderer.LastPadEvents, x => Assert.Equal(0, x));
        Assert.Equal(r.Plan.TotalFrames, r.Mix.Length / 2);
        var t0 = r.Plan.Transitions[0];
        double pad = ToneAt(r.Mix, 2200, t0, 15);
        Assert.True(pad > -40, "middle song missing: " + pad);
    }

    // Copies frames [from, to) of a whole-song stems file into a span file (zeros outside the song).
    private string Cut(string whole, long from, long to, string name)
    {
        string path = Path.Combine(_dir, name);
        using var rd = new StemFile.Reader(whole, 0);
        using var w = new StemFile.Writer(path);
        var buf = new float[4096 * 6];
        for (long f = from; f < to; f += 4096)
        {
            int n = (int)Math.Min(4096, to - f);
            rd.Read(f, buf.AsSpan(0, n * 6));
            w.Write(buf.AsSpan(0, n * 6));
        }
        return path;
    }

    private static double? Onset(float[] mix, long beat, double hz)
    {
        var on = BlendWav.ToneOnsets(mix.AsSpan((int)(beat - R * 30 / 1000) * 2, R * 80 / 1000 * 2).ToArray(), R, hz);
        return on.Count == 0 ? null : on[0] - 0.030;
    }

    // B's ticks land where today's (HPSS) render puts them: the stems path keeps the timeline.
    private void AssertTicksAsHpss(float[] mix, float[] hpss, TransitionPlan t, double hz, int fromBeat, int minFound)
    {
        int found = 0;
        for (int k = fromBeat; k < t.Bars * 4; k++)
        {
            double? a = Onset(mix, Beat(t, k), hz), b = Onset(hpss, Beat(t, k), hz);
            if (a == null || b == null || Math.Abs(b.Value) > 0.015) continue; // no tick on this beat (half time)
            _out.WriteLine($"beat {k}: {hz} Hz tick {a * 1000:0.0} ms, HPSS {b * 1000:0.0} ms");
            Assert.InRange(a.Value - b.Value, -0.005, 0.005); // within SoundTouch's splice jitter, well inside its 15 ms seek window
            found++;
        }
        Assert.True(found >= minFound, $"only {found} ticks found");
    }

    [Fact] // [EDGE-blend-ai-stems-24]
    public void HalfTime_Aligns()
    {
        var o = new BlendOptions(Bars: 4, BassSwap: false, DrumsFirst: true);
        var hpss = Render(o, [A(124), B(62)], stems: false);
        var r = Render(o, [A(124), B(62)]);
        var t = Assert.Single(r.Plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.NotEqual(1.0, t.BTempoMultiplier);
        Assert.Single(BlendRenderer.LastStemPeaks);
        AssertTicksAsHpss(r.Mix, hpss.Mix, t, 6000, 9, 3);
    }

    [Fact] // [EDGE-blend-ai-stems-25]
    public void ThreeTracks_SecondTransitionAligns()
    {
        var o = new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true);
        var hpss = Render(o, [A(124), B(126), C(122)], stems: false);
        var r = Render(o, [A(124), B(126), C(122)]);
        Assert.Equal(2, r.Plan.Transitions.Count);
        Assert.Equal(2, BlendRenderer.LastStemPeaks.Count);
        Assert.Equal(hpss.Plan.TotalFrames, r.Plan.TotalFrames);
        AssertTicksAsHpss(r.Mix, hpss.Mix, r.Plan.Transitions[1], 8000, 9, 5);
    }

    [Fact] // [EDGE-blend-ai-stems-35]
    public void Stems_LoudnessWithinCeiling()
    {
        var r = Render(new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true), [A(), B()]);
        float peak = r.Mix.Max(Math.Abs);
        Assert.True(peak <= Math.Pow(10, BlendPlanner.CeilingDb / 20) + 1e-3, "peak " + peak);
        var t = Assert.Single(r.Plan.Transitions);
        double soloPeakA = Enumerable.Range(0, (int)(t.OutStart - R) * 2).Max(i => Math.Abs(r.Mix[i]));
        _out.WriteLine($"stems body peak {BlendRenderer.LastStemPeaks[0]:0.000}, A solo peak {soloPeakA:0.000}");
        Assert.True(BlendRenderer.LastStemPeaks[0] <= soloPeakA * 2.0, "stems body too loud");
    }

    private static readonly BlendOptions Plain = new(Bars: 4, BassSwap: false, DrumsFirst: false);

    private static StemMoves Only(Stem s, StemMove m) => default(StemMoves).With(s, m);

    // A tone's level on beat k relative to the song's solo level.
    private static double RelA(Run r, TransitionPlan t, double hz, int k) => ToneAt(r.Mix, hz, t, k) - SoloA(r.Mix, t, (a, b) => Tone(r.Mix, hz, a, b));
    private static double RelB(Run r, TransitionPlan t, double hz, int k) => ToneAt(r.Mix, hz, t, k) - SoloB(r.Mix, t, (a, b) => Tone(r.Mix, hz, a, b));

    [Fact] // [AC-blend-stem-moves-3]
    public void Render_BassFade_FollowsEqualPower()
    {
        var r = Render(Plain, [A(), B()], moves: Only(Stem.Bass, StemMove.Fade));
        var t = Assert.Single(r.Plan.Transitions);
        var w = new StemWeights(t);
        for (int k = 1; k < 15; k++)
        {
            double ea = WindowDb(t, k, i => w.At(i).A.B), eb = WindowDb(t, k, i => w.At(i).B.B);
            double ga = RelA(r, t, 150, k), gb = RelB(r, t, 190, k);
            _out.WriteLine($"beat {k}: A bass {ga:0.0} ({ea:0.0}), B bass {gb:0.0} ({eb:0.0})");
            if (ea > -20) Assert.InRange(ga - ea, -1.5, 1.5);
            if (eb > -20) Assert.InRange(gb - eb, -1.5, 1.5);
        }
    }

    [Fact] // [AC-blend-stem-moves-4]
    public void Render_DrumsCutAtQuarter_TicksSwap()
    {
        var r = Render(Plain, [A(), B()], moves: Only(Stem.Drums, StemMove.CutAtQuarter));
        var t = Assert.Single(r.Plan.Transitions);
        double tickA = Median(Enumerable.Range(2, 6).Select(m => TickDb(r.Mix, 1000, (long)Math.Round(t.OutStart - m * 60.0 / t.TempoFrom * R))));
        double tickB = Median(Enumerable.Range(2, 6).Select(m => TickDb(r.Mix, 6000, (long)Math.Round(t.OutStart + t.OutFrames + m * 60.0 / t.TempoTo * R))));
        foreach (int k in new[] { 1, 2, 3 })
        {
            Assert.InRange(TickDb(r.Mix, 1000, Beat(t, k)) - tickA, -1.5, 1.5);
            Assert.True(TickDb(r.Mix, 6000, Beat(t, k)) - tickB <= -30, $"B tick on beat {k}");
        }
        foreach (int k in new[] { 5, 6, 7, 9, 10, 11 })
        {
            Assert.True(TickDb(r.Mix, 1000, Beat(t, k)) - tickA <= -30, $"A tick on beat {k}");
            Assert.InRange(TickDb(r.Mix, 6000, Beat(t, k)) - tickB, -1.5, 1.5);
        }
    }

    [Fact] // [AC-blend-stem-moves-4]
    public void Render_VocalsCutAtThreeQuarters_MelodyCutAtEnd()
    {
        var r = Render(Plain, [A(), B()], moves: Only(Stem.Vocals, StemMove.CutAtThreeQuarters).With(Stem.Other, StemMove.CutAtEnd));
        var t = Assert.Single(r.Plan.Transitions);
        for (int k = 1; k < 16; k++)
        {
            Assert.InRange(RelA(r, t, 1500, k), -1.0, 1.0);                    // A's melody plays to the end
            Assert.True(RelB(r, t, 2200, k) <= -30, $"B melody on beat {k}");
            if (k < 12) { Assert.InRange(RelA(r, t, 400, k), -1.0, 1.0); Assert.True(RelB(r, t, 600, k) <= -30, $"B vocal on beat {k}"); }
            else { Assert.True(RelA(r, t, 400, k) <= -30, $"A vocal on beat {k}"); Assert.InRange(RelB(r, t, 600, k), -1.0, 1.0); }
        }
    }

    [Fact] // [AC-blend-stem-moves-5]
    public void Render_NoEcho_EmitUntouched()
    {
        var auto = Render(Plain, [A(), B()], moves: new StemMoves(StemMove.Auto, StemMove.Auto, StemMove.Auto, StemMove.Auto));
        Assert.Empty(BlendRenderer.LastEchoTails);
        var dflt = Render(Plain, [A(), B()]);
        Assert.Equal(dflt.Bytes, auto.Bytes);
        var cut = Render(Plain, [A(), B()], moves: Only(Stem.Drums, StemMove.CutAtHalf));
        Assert.Empty(BlendRenderer.LastEchoTails);
        Assert.NotEqual(dflt.Bytes, cut.Bytes);
    }

    [Fact] // [AC-blend-stem-moves-7]
    public void Render_MovesKeepTimeline()
    {
        var auto = Render(Plain, [A(), B()]);
        var splices = BlendRenderer.LastSplices.ToList();
        var lags = BlendRenderer.LastSpliceLags.ToList();
        var moved = Render(Plain, [A(), B()], moves: new StemMoves(StemMove.CutAtStart, StemMove.Fade, StemMove.EchoAtEnd, StemMove.EchoAtQuarter));
        Assert.Equal(auto.Plan.TotalFrames, moved.Plan.TotalFrames);
        Assert.Equal(auto.Mix.Length, moved.Mix.Length);
        Assert.Equal(splices, BlendRenderer.LastSplices);
        Assert.Equal(lags, BlendRenderer.LastSpliceLags);
        var t = Assert.Single(moved.Plan.Transitions);
        int solo = (int)(t.OutStart - R) * 2;
        Assert.True(auto.Mix.AsSpan(0, solo).SequenceEqual(moved.Mix.AsSpan(0, solo)));
    }

    [Fact] // [AC-blend-stem-moves-11]
    public void Render_VocalsEchoAtHalf()
    {
        var r = Render(Plain, [A(), B()], moves: Only(Stem.Vocals, StemMove.EchoAtHalf));
        var t = Assert.Single(r.Plan.Transitions);
        Assert.Equal(Enumerable.Range(8, 4).Select(k => t.OutStart + t.BeatOutOffsets[k]), BlendRenderer.LastEchoRepeatStarts);
        double[] expect = { 20 * Math.Log10(0.6), 20 * Math.Log10(0.3), 20 * Math.Log10(0.15), 20 * Math.Log10(0.075) };
        for (int k = 0; k < 4; k++)
        {
            double got = RelA(r, t, 400, 8 + k);
            _out.WriteLine($"beat {8 + k}: A vocal echo {got:0.0} dB (expect {expect[k]:0.0})");
            Assert.InRange(got - expect[k], -1.5, 1.5);
        }
        for (int k = 12; k < 16; k++) Assert.True(RelA(r, t, 400, k) <= -30, $"A vocal on beat {k}");
        Assert.True(RelB(r, t, 600, 8) >= -3, "B vocal on the cut line");
        for (int k = 9; k < 16; k++) Assert.InRange(RelB(r, t, 600, k), -1.5, 1.5);
        for (int k = 1; k < 8; k++) Assert.InRange(RelA(r, t, 400, k), -1.0, 1.0);
    }

    [Fact] // [AC-blend-stem-moves-11] [EDGE-blend-stem-moves-14]
    public void Render_EchoOnGlide()
    {
        var r = Render(Plain, [A(124), B(130)], moves: Only(Stem.Drums, StemMove.EchoAtHalf));
        var t = Assert.Single(r.Plan.Transitions);
        Assert.Equal(TransitionMode.BeatMatched, t.Mode);
        Assert.NotEqual(t.TempoFrom, t.TempoTo);
        Assert.Equal(Enumerable.Range(8, 4).Select(k => t.OutStart + t.BeatOutOffsets[k]), BlendRenderer.LastEchoRepeatStarts);
    }

    [Fact] // [EDGE-blend-stem-moves-14]
    public void Render_HalfTimeB_CutAligns()
    {
        var r = Render(Plain, [A(124), B(62)], moves: Only(Stem.Drums, StemMove.CutAtHalf));
        var t = Assert.Single(r.Plan.Transitions);
        Assert.NotEqual(1.0, t.BTempoMultiplier);
        double tickA = Median(Enumerable.Range(2, 6).Select(m => TickDb(r.Mix, 1000, (long)Math.Round(t.OutStart - m * 60.0 / t.TempoFrom * R))));
        foreach (int k in new[] { 5, 6, 7 }) Assert.InRange(TickDb(r.Mix, 1000, Beat(t, k)) - tickA, -1.5, 1.5);
        foreach (int k in new[] { 9, 10, 11 }) Assert.True(TickDb(r.Mix, 1000, Beat(t, k)) - tickA <= -30, $"A tick on beat {k}");
    }

    [Fact] // [EDGE-blend-stem-moves-16]
    public void Render_EchoesAllStems_PeakWithinCeiling()
    {
        var all = new StemMoves(StemMove.EchoAtHalf, StemMove.EchoAtHalf, StemMove.EchoAtHalf, StemMove.EchoAtHalf);
        var r = Render(new BlendOptions(Bars: 4, BassSwap: true, DrumsFirst: true), [A(), B()], moves: all);
        var t = Assert.Single(r.Plan.Transitions);
        float peak = r.Mix.Max(Math.Abs);
        Assert.True(peak <= Math.Pow(10, BlendPlanner.CeilingDb / 20) + 1e-3, "peak " + peak);
        Assert.Equal(4, BlendRenderer.LastEchoTails.Count);
        double soloPeakA = Enumerable.Range(0, (int)(t.OutStart - R) * 2).Max(i => Math.Abs(r.Mix[i]));
        float sum = BlendRenderer.LastEchoTails.Sum(x => x.Peak);
        _out.WriteLine($"tail peaks {string.Join(", ", BlendRenderer.LastEchoTails.Select(x => x.Peak.ToString("0.000")))}, A solo peak {soloPeakA:0.000}");
        Assert.True(sum <= 0.6 * soloPeakA * 1.25, "tails louder than 0.6 x the send");
    }

    [Fact] // [EDGE-blend-stem-moves-20]
    public void Render_VocalsEchoAtStart()
    {
        var r = Render(Plain, [A(), B()], moves: Only(Stem.Vocals, StemMove.EchoAtStart));
        var t = Assert.Single(r.Plan.Transitions);
        double prev = double.PositiveInfinity;
        for (int k = 0; k < 4; k++)
        {
            double got = RelA(r, t, 400, k);
            _out.WriteLine($"beat {k}: A vocal echo {got:0.0} dB");
            Assert.InRange(got - 20 * Math.Log10(0.6 * Math.Pow(0.5, k)), -1.5, 1.5);
            Assert.True(got < prev);
            prev = got;
        }
        for (int k = 4; k < 16; k++) Assert.True(RelA(r, t, 400, k) <= -30, $"A vocal on beat {k}");
    }

    [Fact] // [EDGE-blend-stem-moves-21]
    public void Render_VocalsEchoAtEnd_SpillsIntoSolo()
    {
        var r = Render(Plain, [A(), B()], moves: Only(Stem.Vocals, StemMove.EchoAtEnd));
        var t = Assert.Single(r.Plan.Transitions);
        long end = t.OutStart + t.OutFrames, beatB = (long)Math.Round(60.0 / t.TempoTo * R);
        Assert.Equal(end, BlendRenderer.LastEchoRepeatStarts[0]);
        double soloA = SoloA(r.Mix, t, (a, b) => Tone(r.Mix, 400, a, b));
        for (int k = 1; k < 16; k++) Assert.InRange(RelA(r, t, 400, k), -1.0, 1.0);
        var send = BlendRenderer.LastEchoTails[0];
        Assert.Equal(end, send.Start);
        for (int k = 0; k < 4; k++)
        {
            long at = BlendRenderer.LastEchoRepeatStarts[k];
            double got = Tone(r.Mix, 400, at, at + beatB) - soloA;
            _out.WriteLine($"repeat {k}: {got:0.0} dB");
            Assert.InRange(got - 20 * Math.Log10(0.6 * Math.Pow(0.5, k)), -1.5, 1.5);
        }
        long after = BlendRenderer.LastEchoRepeatStarts[3] + beatB;
        Assert.True(Tone(r.Mix, 400, after, after + beatB) - soloA <= -30, "tail ends after 4 repeats");
    }

    // B's solo cut to half a second: the mix ends inside the echo tail.
    private static BlendPlan EndSoon(BlendPlan p)
    {
        var last = p.Tracks[^1];
        long keep = R / 2;
        return p with { Tracks = p.Tracks.Take(p.Tracks.Count - 1).Append(last with { SoloSrcEnd = last.SoloSrcStart + keep }).ToList(), TotalFrames = last.SoloOutStart + keep };
    }

    [Fact] // [EDGE-blend-stem-moves-22]
    public void Echo_TruncatedAtMixEnd()
    {
        var plain = Render(Plain, [A(), B()], edit: EndSoon);
        var r = Render(Plain, [A(), B()], moves: Only(Stem.Other, StemMove.EchoAtEnd), edit: EndSoon);
        var tail = Assert.Single(BlendRenderer.LastEchoTails);
        Assert.True(tail.Start + tail.Frames > r.Plan.TotalFrames, "the tail should reach past the end");
        Assert.Equal(plain.Mix.Length, r.Mix.Length);
        Assert.Equal(r.Plan.TotalFrames * 2, r.Mix.Length);
        Assert.False(plain.Bytes.SequenceEqual(r.Bytes)); // the tail's start is in the mix
    }

    [Fact] // [EDGE-blend-stem-moves-23]
    public void Render_AllStemsEchoAtHalf_EqualsFullEcho()
    {
        var all = new StemMoves(StemMove.EchoAtHalf, StemMove.EchoAtHalf, StemMove.EchoAtHalf, StemMove.EchoAtHalf);
        var r = Render(Plain, [A(), B()], moves: all);
        var t = Assert.Single(r.Plan.Transitions);
        Assert.Equal(4, BlendRenderer.LastEchoTails.Count);
        foreach (double hz in new[] { 150.0, 400, 1500 }) // every part of A echoes at the same level
            Assert.InRange(RelA(r, t, hz, 8) - 20 * Math.Log10(0.6), -1.5, 1.5);
    }

    [Fact] // [EDGE-blend-stem-moves-3]
    public void Render_NonBeatMatched_IgnoresMoves()
    {
        var plain = Render(Plain, [A(124), B(90)]);
        Assert.NotEqual(TransitionMode.BeatMatched, Assert.Single(plain.Plan.Transitions).Mode);
        var moved = Render(Plain, [A(124), B(90)], moves: new StemMoves(StemMove.EchoAtHalf, StemMove.CutAtStart, StemMove.Fade, StemMove.EchoAtEnd));
        Assert.Empty(BlendRenderer.LastEchoTails);
        Assert.Equal(plain.Bytes, moved.Bytes);
    }

    private static BlendPlan WithAuto(BlendPlan p, StemMoves m) => p with { Transitions = p.Transitions.Select(t => t with { AutoMoves = m }).ToList() };

    private static StemMoves AutoPick(KeyRelation k, bool wide, int flavour) => StemAuto.Pick(new AutoContext(k, wide, false, true, flavour));

    [Fact] // [AC-blend-auto-moves-7]
    public void Render_AutoMovesEqualExplicit()
    {
        var o = new BlendOptions(Bars: 4);
        foreach (var m in new[] { AutoPick(KeyRelation.Compatible, false, 0), AutoPick(KeyRelation.Compatible, false, 1),
                     AutoPick(KeyRelation.Clash, false, 0), AutoPick(KeyRelation.Compatible, true, 0) })
        {
            var auto = Render(o, [A(), B()], edit: p => WithAuto(p, m));
            var hand = Render(o, [A(), B()], moves: m);
            Assert.Equal(TransitionMode.BeatMatched, Assert.Single(auto.Plan.Transitions).Mode);
            Assert.True(auto.Bytes.SequenceEqual(hand.Bytes), m.ToString());
        }
    }

    [Fact] // [AC-blend-auto-moves-8]
    public void Render_ExplicitIgnoresAutoMoves()
    {
        var all = new StemMoves(StemMove.Fade, StemMove.CutAtQuarter, StemMove.EchoAtHalf, StemMove.CutAtEnd);
        var plain = Render(Plain, [A(), B()], moves: all);
        var stamped = Render(Plain, [A(), B()], moves: all, edit: p => WithAuto(p, AutoPick(KeyRelation.Compatible, true, 1)));
        Assert.True(plain.Bytes.SequenceEqual(stamped.Bytes));
    }

    [Fact] // [AC-blend-auto-moves-8] [EDGE-blend-auto-moves-9]
    public void Render_StandardEngine_IgnoresAutoMoves()
    {
        var plain = Render(Plain, [A(), B()], stems: false);
        var stamped = Render(Plain, [A(), B()], stems: false, edit: p => WithAuto(p, AutoPick(KeyRelation.Compatible, true, 1)));
        Assert.True(plain.Bytes.SequenceEqual(stamped.Bytes));
    }
}
