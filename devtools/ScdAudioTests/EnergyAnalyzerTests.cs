using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class EnergyAnalyzerTests
{
    private const int Sr = 44100;

    private static EnergyFeatures Measure(float[] x, int channels = 1, int rate = Sr) =>
        EnergyAnalyzer.Analyze(x, channels, rate) ?? throw new Xunit.Sdk.XunitException("unexpectedly silent");

    [Fact] // [AC-energy-score-3] [EDGE-energy-score-1]
    public void Silence_IsSilent_AndNoiseFloorToo()
    {
        Assert.Null(EnergyAnalyzer.Analyze(EnergySynth.Silence(5), 1, Sr));
        Assert.Null(EnergyAnalyzer.Analyze(new EnergySynth(3).Noise(5, -90), 1, Sr));
        Assert.NotNull(EnergyAnalyzer.Analyze(new EnergySynth(3).Noise(5, -30), 1, Sr));
    }

    [Fact] // [EDGE-energy-score-20]
    public void OverflowingDecode_IsAFailure_NotNaN()
    {
        var huge = Enumerable.Range(0, 48000 * 4).Select(i => (float)(i % 2 == 0 ? 1e30 : -1e30)).ToArray();
        Assert.Throws<System.IO.InvalidDataException>(() => EnergyAnalyzer.Analyze(huge, 1, 48000));
    }

    [Fact] // [EDGE-energy-score-3] accepted: a clip under 400 ms has no complete block and reads as Silent.
    public void SubBlockClip_IsSilent_Documented()
    {
        Assert.Null(EnergyAnalyzer.Analyze(EnergySynth.Sine(997, 0.3, -10), 1, Sr));
        Assert.NotNull(EnergyAnalyzer.Analyze(EnergySynth.Sine(997, 0.5, -10), 1, Sr));
    }

    [Fact] // [EDGE-energy-score-40]
    public void ZeroFrames_FinishThrows()
    {
        var a = new EnergyAnalyzer(2, Sr);
        Assert.Throws<InvalidOperationException>(() => a.Finish());
        a.Add(new float[1]); // half a stereo frame: still nothing decoded
        Assert.Throws<InvalidOperationException>(() => a.Finish());
    }

    [Fact] // [AC-energy-score-3]
    public void Loudness_Bs1770Reference_AndLevelSteps()
    {
        var sine = EnergySynth.Sine(997, 5, 0);
        var oneSide = Measure(EnergySynth.Stereo(sine, new float[sine.Length]), 2);
        Assert.InRange(oneSide.Lufs, -3.01 - 0.2, -3.01 + 0.2);

        var a = Measure(EnergySynth.Sine(997, 5, -10));
        var b = Measure(EnergySynth.Sine(997, 5, -20));
        Assert.InRange(a.Lufs - b.Lufs, 9.5, 10.5);
        var levels = new[] { -30, -20, -12, -6 }.Select(db => Measure(new EnergySynth(5).Noise(5, db)).Lufs).ToArray();
        for (int i = 1; i < levels.Length; i++) Assert.True(levels[i] > levels[i - 1]);
    }

    [Fact] // [AC-energy-score-3]
    public void BeatDensity_ClickTrains_OrderedAndNearRate()
    {
        double prev = -1;
        foreach (var rate in new[] { 2.0, 4.0, 8.0 })
        {
            var f = Measure(new EnergySynth(7).Clicks(rate, 20));
            Assert.InRange(f.OnsetsPerSec, rate * 0.85, rate * 1.15);
            Assert.True(f.OnsetsPerSec > prev);
            prev = f.OnsetsPerSec;
        }
        var steady = Measure(EnergySynth.Sine(440, 10, -10));
        Assert.True(steady.OnsetsPerSec * 10 <= 1.0 + 1e-9, $"steady sine gave {steady.OnsetsPerSec * 10} onsets");
    }

    [Fact] // [AC-energy-score-3]
    public void Brightness_SinesAndPinkLikeSweep()
    {
        var low = Measure(EnergySynth.Sine(200, 5, -10)).CentroidHz;
        var mid = Measure(EnergySynth.Sine(1000, 5, -10)).CentroidHz;
        var high = Measure(EnergySynth.Sine(5000, 5, -10)).CentroidHz;
        Assert.True(low < mid && mid < high);
        Assert.InRange(mid, 900, 1100);

        var dark = Measure(new EnergySynth(11).DarkNoise(5, -20, 0.98)).CentroidHz;
        var medium = Measure(new EnergySynth(11).DarkNoise(5, -20, 0.8)).CentroidHz;
        var white = Measure(new EnergySynth(11).Noise(5, -20)).CentroidHz;
        Assert.True(dark < medium && medium < white);
    }

    [Fact] // [AC-energy-score-3]
    public void LowEndPunch_LowSinePulses_BeatSteadyAndHigh()
    {
        var pulses = Measure(EnergySynth.Pulses(60, 120, 10)).Punch;
        var steady = Measure(EnergySynth.Sine(60, 10, -6)).Punch;
        var highPulses = Measure(EnergySynth.Pulses(2000, 120, 10)).Punch;
        Assert.True(pulses > steady, $"pulses {pulses} vs steady {steady}");
        Assert.True(pulses > highPulses, $"pulses {pulses} vs high {highPulses}");
        Assert.True(steady < 0.1);
    }

    [Fact] // [AC-energy-score-3]
    public void Dynamics_CompressedVsDynamic_Lra()
    {
        var noise = new EnergySynth(13).Noise(40, 0);
        var constant = Measure(EnergySynth.Alternate(noise, -12, -12, 4)).LraLu;
        var dynamic = Measure(EnergySynth.Alternate(noise, -6, -18, 4)).LraLu;
        Assert.True(dynamic > constant + 8, $"dynamic {dynamic} vs constant {constant}");
    }

    [Fact] // [AC-energy-score-3]
    public void Dynamics_Crest_Order_AndSparseFallback()
    {
        var sine = Measure(EnergySynth.Sine(440, 5, -6)).CrestDb;
        var gauss = Measure(new EnergySynth(17).Noise(5, -20)).CrestDb;
        var clicks = Measure(EnergySynth.SquareClicks(4, 10)).CrestDb;
        Assert.True(sine < gauss && gauss < clicks, $"sine {sine}, gauss {gauss}, clicks {clicks}");
        Assert.InRange(sine, 2.5, 3.5);

        // Clicks on under 0.1% of samples: P99.9 is 0, so the peak is used and the crest stays finite and large.
        var f = Measure(EnergySynth.SquareClicks(1, 10, clickMs: 0.2));
        Assert.True(double.IsFinite(f.CrestDb) && f.CrestDb > gauss, $"sparse {f.CrestDb}");
    }

    [Fact] // [EDGE-energy-score-3]
    public void ShortClips_NoThrow_LraZeroUnder3s()
    {
        var f = Measure(new EnergySynth(23).Noise(2, -20));
        Assert.Equal(0, f.LraLu);
        Assert.True(double.IsFinite(f.Lufs) && double.IsFinite(f.CentroidHz));
    }

    [Fact] // [EDGE-energy-score-20]
    public void NaNInfAndOverRange_StayFinite()
    {
        var x = new EnergySynth(29).Noise(5, -10);
        x[100] = float.NaN; x[2000] = float.PositiveInfinity; x[3000] = float.NegativeInfinity; x[4000] = 3.5f;
        var f = Measure(x);
        foreach (var v in new[] { f.Lufs, f.OnsetsPerSec, f.CentroidHz, f.Punch, f.LraLu, f.CrestDb })
            Assert.True(double.IsFinite(v));
    }

    [Fact] // [EDGE-energy-score-21]
    public void RateAndChannelInvariance()
    {
        var mono = new EnergySynth(31).Clicks(4, 10);
        var m = Measure(mono);
        var s = Measure(EnergySynth.Stereo(mono, mono), 2);
        Assert.InRange(m.Lufs - s.Lufs, -0.2, 0.2);
        Assert.InRange(m.OnsetsPerSec - s.OnsetsPerSec, -0.01, 0.01);

        var at48 = Measure(new EnergySynth(31).Clicks(4, 10, rate: 48000), rate: 48000);
        Assert.InRange(at48.OnsetsPerSec, 4 * 0.85, 4 * 1.15);
        var sine44 = Measure(EnergySynth.Sine(997, 5, -10));
        var sine48 = Measure(EnergySynth.Sine(997, 5, -10, 48000), rate: 48000);
        Assert.InRange(sine44.Lufs - sine48.Lufs, -0.2, 0.2);
        Assert.InRange(sine48.CentroidHz, 900, 1100);
    }

    [Fact] // [AC-energy-score-3]
    public void Streaming_EqualsOneShot()
    {
        var x = new EnergySynth(37).Clicks(4, 8);
        var one = Measure(x);
        var a = new EnergyAnalyzer(1, Sr);
        for (int i = 0; i < x.Length; i += 4096) a.Add(x.AsSpan(i, Math.Min(4096, x.Length - i)));
        Assert.Equal(one, a.Finish());
    }
}
