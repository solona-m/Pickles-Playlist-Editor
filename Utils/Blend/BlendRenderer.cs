using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// Streams a <see cref="BlendPlan"/> into a 16-bit stereo WAV in constant memory. Solo spans are raw decode; beat-matched
    /// transitions run both songs through stretchers with a beat of factor 1.0 on each side, where the raw/stretched splice
    /// sits at the quietest point between beats, cross-correlated and crossfaded over 30 ms.
    /// </summary>
    internal static class BlendRenderer
    {
        internal const double SpliceFadeSec = 0.030, SpliceSearchSec = 0.015, SpliceWindowSec = 0.025;
        internal const float KillDb = -26f;
        private const int Block = 4096;

        /// <summary>Splice positions chosen in the last render (output frame), for tests.</summary>
        internal static List<long> LastSplices { get; } = new();

        internal static List<int> LastPadEvents { get; } = new();

        /// <summary>Pre-limiter peak of each drums-first transition body in the last render, for tests.</summary>
        internal static List<float> LastLayeredPeaks { get; } = new();

        /// <summary>Pre-limiter peak of each stems transition body in the last render, for tests.</summary>
        internal static List<float> LastStemPeaks { get; } = new();

        /// <summary>(output start, frames, peak) of each echo tail in the last render, for tests.</summary>
        internal static List<(long Start, int Frames, float Peak)> LastEchoTails { get; } = new();

        /// <summary>Output frame of every echo repeat in the last render, for tests.</summary>
        internal static List<long> LastEchoRepeatStarts { get; } = new();

        /// <summary>(lagA, lagB) of each stems transition's splices in the last render, for tests.</summary>
        internal static List<(int A, int B)> LastSpliceLags { get; } = new();

        /// <summary>Transitions with an entry in <paramref name="stems"/> (beat-matched only) mix real stems.</summary>
        public static void Render(BlendPlan plan, IReadOnlyList<string> sources, string wavPath, Action<int> percent, CancellationToken ct,
            IReadOnlyDictionary<int, TransitionStems>? stems = null)
        {
            LastSplices.Clear();
            LastPadEvents.Clear();
            LastLayeredPeaks.Clear();
            LastStemPeaks.Clear();
            LastEchoTails.Clear();
            LastEchoRepeatStarts.Clear();
            LastSpliceLags.Clear();
            using var job = new Job(plan, sources, wavPath, percent, ct, stems);
            job.Run();
        }

        /// <summary>
        /// Drums-first layer weights at transition frame <paramref name="i"/>: A's rest and drums, B's rest and drums.
        /// B's drums fade in until the swap beat; across it A's drums and B's rest swap (equal power); A's rest fades
        /// from the swap beat's start to <paramref name="fadeEnd"/>. Power stays within 0..+3 dB for uncorrelated songs.
        /// </summary>
        internal static (float AH, float AP, float BH, float BP) LayerWeights(long i, long swapStart, long swapEnd, long fadeEnd)
        {
            if (i >= fadeEnd) return (0f, 0f, 1f, 1f);
            if (i < swapStart) return (1f, 1f, 0f, (float)Math.Sin(Math.PI / 2 * i / swapStart));
            float ah = (float)Math.Cos(Math.PI / 2 * (i - swapStart) / (fadeEnd - swapStart));
            if (i >= swapEnd) return (ah, 0f, 1f, 1f);
            double v = (i - swapStart) / (double)(swapEnd - swapStart);
            return (ah, (float)Math.Cos(Math.PI / 2 * v), (float)Math.Sin(Math.PI / 2 * v), 1f);
        }

        // One beat of layered A and B (4-channel stretched) mixed to stereo; beatOff is the beat's frame in the transition.
        internal static float[] MixLayeredBeat(float[] a4, float[] b4, long beatOff, long swapStart, long swapEnd, long fadeEnd,
            LowShelf shelfA, LowShelf shelfB, float ga, float gb)
        {
            int len = a4.Length / 4;
            var a = new float[len * 2];
            var b = new float[len * 2];
            for (int f = 0; f < len; f++)
            {
                var (ah, ap, bh, bp) = LayerWeights(beatOff + f, swapStart, swapEnd, fadeEnd);
                for (int c = 0; c < 2; c++)
                {
                    // full·H + drums·(P − H) = rest·H + drums·P
                    a[f * 2 + c] = ah * a4[f * 4 + c] + (ap - ah) * a4[f * 4 + 2 + c] * 256f;
                    b[f * 2 + c] = bh * b4[f * 4 + c] + (bp - bh) * b4[f * 4 + 2 + c] * 256f;
                }
            }
            shelfA.Process(a);
            shelfB.Process(b);
            for (int i = 0; i < a.Length; i++) a[i] = a[i] * ga + b[i] * gb;
            return a;
        }

        // One beat of 8-channel A and B ([full, drums, bass, vocals]) mixed to stereo: full·O + Σ stem·(gain − O).
        internal static float[] MixStemBeat(float[] a8, float[] b8, long beatOff, StemWeights w, float ga, float gb)
        {
            int len = a8.Length / 8;
            var o = new float[len * 2];
            for (int f = 0; f < len; f++)
            {
                var (a, b) = w.At(beatOff + f);
                for (int c = 0; c < 2; c++)
                {
                    int i = f * 8 + c;
                    float va = a.O * a8[i] + ((a.D - a.O) * a8[i + 2] + (a.B - a.O) * a8[i + 4] + (a.V - a.O) * a8[i + 6]) * 256f;
                    float vb = b.O * b8[i] + ((b.D - b.O) * b8[i + 2] + (b.B - b.O) * b8[i + 4] + (b.V - b.O) * b8[i + 6]) * 256f;
                    o[f * 2 + c] = va * ga + vb * gb;
                }
            }
            return o;
        }

        private sealed class Job : IDisposable
        {
            private readonly BlendPlan _plan;
            private readonly IReadOnlyDictionary<int, TransitionStems>? _stems;
            private readonly IReadOnlyList<string> _sources;
            private readonly Action<int> _percent;
            private readonly CancellationToken _ct;
            private readonly int _rate;
            private readonly WaveFileWriter _writer;
            private readonly PeakLimiter _limiter;
            private readonly AudioSource?[] _readers;
            private readonly long[] _rawLag;
            private readonly long[] _consumed;
            private long _emitted, _skipLimiter;
            private readonly List<(long Start, float[] Wet)> _tails = new(); // echo tails still ringing, by output frame
            private int _lastPercent = -1;
            private byte[] _pcm = new byte[Block * 4];

            public Job(BlendPlan plan, IReadOnlyList<string> sources, string wavPath, Action<int> percent, CancellationToken ct,
                IReadOnlyDictionary<int, TransitionStems>? stems)
            {
                _plan = plan;
                _stems = stems;
                _sources = sources;
                _percent = percent;
                _ct = ct;
                _rate = plan.SampleRate;
                _writer = new WaveFileWriter(wavPath, new WaveFormat(_rate, 16, 2));
                _limiter = new PeakLimiter(_rate, (float)BlendPlanner.CeilingDb);
                _skipLimiter = _limiter.LatencyFrames;
                _readers = new AudioSource?[plan.Tracks.Count];
                _rawLag = new long[plan.Tracks.Count];
                _consumed = new long[plan.Tracks.Count];
            }

            private AudioSource Reader(int j) => _readers[j] ??= AudioSource.Open(_sources[j], _rate);

            private void Close(int j)
            {
                _readers[j]?.Dispose();
                _readers[j] = null;
            }

            private float Gain(int j) => (float)Math.Pow(10, _plan.Tracks[j].GainDb / 20);

            public void Run()
            {
                int last = _plan.Tracks.Count - 1;
                for (int j = 0; j <= last; j++)
                {
                    var span = _plan.Tracks[j];
                    TransitionPlan? next = j < last ? _plan.Transitions[j] : null;
                    long extraA = next is { Mode: TransitionMode.BeatMatched } ? Frames(60.0 / next.TempoFrom) : 0;
                    long from = span.SoloSrcStart + _consumed[j], to = span.SoloSrcEnd - extraA;
                    EmitRaw(j, from, to);
                    if (next == null) break;
                    if (next is { Mode: TransitionMode.BeatMatched } && _stems != null && _stems.TryGetValue(j, out var ts)) BeatMatchedStems(next, extraA, ts);
                    else if (next is { Mode: TransitionMode.BeatMatched, DrumSwapBeat: int }) BeatMatchedLayered(next, extraA);
                    else if (next.Mode == TransitionMode.BeatMatched) BeatMatched(next, extraA);
                    else if (next.Mode == TransitionMode.Cut) Cut(next);
                    else Crossfade(next);
                    Close(j);
                }
                Close(last);
                // Flush the limiter's lookahead so the file holds exactly TotalFrames.
                var zeros = new float[_limiter.LatencyFrames * 2];
                WriteLimited(zeros, flush: true);
                _percent(99);
            }

            private void EmitRaw(int j, long from, long to)
            {
                var src = Reader(j);
                float g = Gain(j);
                var buf = new float[Block * 2];
                for (long pos = from; pos < to; pos += Block)
                {
                    _ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(Block, to - pos);
                    var s = buf.AsSpan(0, n * 2);
                    src.ReadAt(pos + _rawLag[j], s);
                    Scale(s, g);
                    Emit(s);
                }
            }

            private void Crossfade(TransitionPlan t)
            {
                var a = Reader(t.From);
                var b = Reader(t.To);
                float ga = Gain(t.From), gb = Gain(t.To);
                var ba = new float[Block * 2];
                var bb = new float[Block * 2];
                for (long i = 0; i < t.OutFrames; i += Block)
                {
                    _ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(Block, t.OutFrames - i);
                    var sa = ba.AsSpan(0, n * 2);
                    var sb = bb.AsSpan(0, n * 2);
                    a.ReadAt(t.ASrcStart + i + _rawLag[t.From], sa);
                    b.ReadAt(t.BSrcStart + i, sb);
                    for (int f = 0; f < n; f++)
                    {
                        double x = (i + f) / (double)t.OutFrames;
                        float wa = (float)Math.Cos(Math.PI / 2 * x) * ga, wb = (float)Math.Sin(Math.PI / 2 * x) * gb;
                        sa[f * 2] = sa[f * 2] * wa + sb[f * 2] * wb;
                        sa[f * 2 + 1] = sa[f * 2 + 1] * wa + sb[f * 2 + 1] * wb;
                    }
                    Emit(sa);
                }
                _consumed[t.To] = 0;
                _rawLag[t.To] = 0;
            }

            // A fades out to its bar line; B is silent until a short linear de-click into its downbeat.
            private void Cut(TransitionPlan t)
            {
                var a = Reader(t.From);
                var b = Reader(t.To);
                float ga = Gain(t.From), gb = Gain(t.To);
                long rB = t.BSrcEnd - t.BSrcStart, bFrom = t.OutFrames - rB;
                var ba = new float[Block * 2];
                var bb = new float[Block * 2];
                for (long i = 0; i < t.OutFrames; i += Block)
                {
                    _ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(Block, t.OutFrames - i);
                    var sa = ba.AsSpan(0, n * 2);
                    a.ReadAt(t.ASrcStart + i + _rawLag[t.From], sa);
                    long jFirst = Math.Max(0, bFrom - i);
                    var sb = bb.AsSpan(0, n * 2);
                    if (rB > 0 && jFirst < n) b.ReadAt(t.BSrcStart + (i + jFirst - bFrom), sb.Slice((int)jFirst * 2));
                    for (int f = 0; f < n; f++)
                    {
                        float wa = (float)Math.Cos(Math.PI / 2 * ((i + f) / (double)t.OutFrames)) * ga;
                        long j = i + f - bFrom;
                        float wb = rB > 0 && j >= 0 ? (float)(j / (double)rB) * gb : 0f;
                        float l = sa[f * 2] * wa, rr = sa[f * 2 + 1] * wa;
                        if (wb != 0f) { l += sb[f * 2] * wb; rr += sb[f * 2 + 1] * wb; }
                        sa[f * 2] = l;
                        sa[f * 2 + 1] = rr;
                    }
                    Emit(sa);
                }
                _consumed[t.To] = 0;
                _rawLag[t.To] = 0;
            }

            private void BeatMatched(TransitionPlan t, long extraA)
            {
                var a = Reader(t.From);
                var b = Reader(t.To);
                float ga = Gain(t.From), gb = Gain(t.To);
                int n = t.Bars * 4;
                double srcBeatA = 60.0 / t.TempoFrom * _rate, srcBeatB = 60.0 / t.TempoTo * _rate;
                int margin = (int)Frames(SpliceSearchSec);

                // A: raw → stretched (factor 1.0) inside the beat before the transition.
                var stA = new TempoStretcher(_rate);
                long aExtraStart = t.ASrcStart - extraA;
                stA.Begin(a, aExtraStart, 1.0);
                var sA = new float[(extraA + margin) * 2];
                stA.Read(sA);
                var rA = new float[extraA * 2];
                a.ReadAt(aExtraStart + _rawLag[t.From], rA);
                int splice = QuietestPoint(rA, (int)extraA);
                int lag = BestLag(sA, rA, splice, margin);   // S(t) ≈ R(t + lag)
                var outA = new float[extraA * 2];
                int fade = (int)Frames(SpliceFadeSec);
                for (int f = 0; f < extraA; f++)
                {
                    int si = f - lag;
                    float sl = si >= 0 && si < sA.Length / 2 ? sA[si * 2] : 0, sr = si >= 0 && si < sA.Length / 2 ? sA[si * 2 + 1] : 0;
                    float w = f < splice ? 0 : f >= splice + fade ? 1 : (float)(f - splice) / fade;
                    outA[f * 2] = (rA[f * 2] * (1 - w) + sl * w) * ga;
                    outA[f * 2 + 1] = (rA[f * 2 + 1] * (1 - w) + sr * w) * ga;
                }
                LastSplices.Add(_emitted + splice);
                Emit(outA);
                // Stretched frames already produced past the extra beat carry into the transition.
                // |lag| <= margin < extraA, so carryFrom is never negative.
                int carryFrom = (int)extraA - lag;
                var carry = new Queue<float>();
                for (int i = carryFrom * 2; i < sA.Length; i++) carry.Enqueue(sA[i]);

                var stB = new TempoStretcher(_rate);
                stB.Begin(b, t.BSrcStart, BlendPlanner.GlideTempo(t.TempoFrom, t.TempoTo, 0, n) / t.TempoTo);

                var shelfA = new LowShelf(_rate);
                var shelfB = new LowShelf(_rate);
                bool swap = t.BassSwapBeat is int;
                if (swap) shelfB.RampTo(KillDb, 0);

                for (int k = 0; k < n; k++)
                {
                    _ct.ThrowIfCancellationRequested();
                    int len = (int)(t.BeatOutOffsets[k + 1] - t.BeatOutOffsets[k]);
                    double tempo = BlendPlanner.GlideTempo(t.TempoFrom, t.TempoTo, k, n);
                    double fA = tempo / t.TempoFrom, fB = tempo / t.TempoTo;
                    stA.SetBeat(fA, t.ASrcStart + k * srcBeatA + carry.Count / 2 * fA, srcBeatA);
                    stB.SetBeat(fB, t.BSrcStart + k * srcBeatB, srcBeatB);
                    var bufA = new float[len * 2];
                    int c = 0;
                    while (c < bufA.Length && carry.Count > 0) bufA[c++] = carry.Dequeue();
                    if (c < bufA.Length) stA.Read(bufA.AsSpan(c));
                    var bufB = new float[len * 2];
                    stB.Read(bufB);
                    if (swap && k == t.BassSwapBeat)
                    {
                        shelfA.RampTo(KillDb, len);
                        shelfB.RampTo(0, len);
                    }
                    shelfA.Process(bufA);
                    shelfB.Process(bufB);
                    for (int f = 0; f < len; f++)
                    {
                        double x = (t.BeatOutOffsets[k] + f) / (double)t.OutFrames;
                        float wa = (float)Math.Cos(Math.PI / 2 * x) * ga, wb = (float)Math.Sin(Math.PI / 2 * x) * gb;
                        bufA[f * 2] = bufA[f * 2] * wa + bufB[f * 2] * wb;
                        bufA[f * 2 + 1] = bufA[f * 2 + 1] * wa + bufB[f * 2 + 1] * wb;
                    }
                    Emit(bufA);
                }
                LastPadEvents.Add(stA.PadEvents + stB.PadEvents);

                // B: stretched (factor 1.0) → raw inside the beat after the transition.
                long extraB = Frames(60.0 / t.TempoTo);
                stB.SetBeat(1.0, t.BSrcEnd, 0); // exactly 1.0: no nudge on the splice-out beat
                var sB = new float[(extraB + margin) * 2];
                stB.Read(sB);
                shelfB.Process(sB);
                var rB = new float[(extraB + 2 * margin) * 2];
                b.ReadAt(t.BSrcEnd - margin, rB);
                var rBView = new float[extraB * 2];
                Array.Copy(rB, margin * 2, rBView, 0, rBView.Length);
                int spliceB = QuietestPoint(rBView, (int)extraB);
                int lagB = BestLag(sB, rBView, spliceB, margin);   // S(t) ≈ R(t + lagB)
                var outB = new float[extraB * 2];
                for (int f = 0; f < extraB; f++)
                {
                    int ri = f + lagB + margin;
                    float rl = ri >= 0 && ri < rB.Length / 2 ? rB[ri * 2] : 0, rr = ri >= 0 && ri < rB.Length / 2 ? rB[ri * 2 + 1] : 0;
                    float w = f < spliceB ? 0 : f >= spliceB + fade ? 1 : (float)(f - spliceB) / fade;
                    outB[f * 2] = (sB[f * 2] * (1 - w) + rl * w) * gb;
                    outB[f * 2 + 1] = (sB[f * 2 + 1] * (1 - w) + rr * w) * gb;
                }
                LastSplices.Add(_emitted + spliceB);
                Emit(outB);
                _consumed[t.To] = extraB;
                _rawLag[t.To] = lagB;
            }

            // Drums first: both songs as [full, drums] through 4-channel stretchers. Before the swap beat B's drums
            // come in under all of A; on it A's drums leave as B's rest enters; A's rest is gone by 3/4 of the way.
            // The splices on either side are full-signal, as in BeatMatched.
            private void BeatMatchedLayered(TransitionPlan t, long extraA)
            {
                var a = Reader(t.From);
                var b = Reader(t.To);
                float ga = Gain(t.From), gb = Gain(t.To);
                int n = t.Bars * 4, sw = t.DrumSwapBeat!.Value;
                double srcBeatA = 60.0 / t.TempoFrom * _rate, srcBeatB = 60.0 / t.TempoTo * _rate;
                int margin = (int)Frames(SpliceSearchSec);

                var stA = new TempoStretcher(_rate, 4);
                long aExtraStart = t.ASrcStart - extraA;
                stA.Begin(new PercussiveSource(a), aExtraStart, 1.0);
                var sA = new float[(extraA + margin) * stA.Channels];
                stA.Read(sA);
                var xA = Full(sA);
                var rA = new float[extraA * 2];
                a.ReadAt(aExtraStart + _rawLag[t.From], rA);
                int splice = QuietestPoint(rA, (int)extraA);
                int lag = BestLag(xA, rA, splice, margin);
                var outA = new float[extraA * 2];
                int fade = (int)Frames(SpliceFadeSec);
                for (int f = 0; f < extraA; f++)
                {
                    int si = f - lag;
                    bool inS = si >= 0 && si < xA.Length / 2;
                    float sl = inS ? xA[si * 2] : 0, sr = inS ? xA[si * 2 + 1] : 0;
                    float w = f < splice ? 0 : f >= splice + fade ? 1 : (float)(f - splice) / fade;
                    outA[f * 2] = (rA[f * 2] * (1 - w) + sl * w) * ga;
                    outA[f * 2 + 1] = (rA[f * 2 + 1] * (1 - w) + sr * w) * ga;
                }
                LastSplices.Add(_emitted + splice);
                Emit(outA);
                int carryFrom = (int)extraA - lag;
                var carry = new Queue<float>();
                for (int i = carryFrom * stA.Channels; i < sA.Length; i++) carry.Enqueue(sA[i]);

                var stB = new TempoStretcher(_rate, 4);
                stB.Begin(new PercussiveSource(b), t.BSrcStart, BlendPlanner.GlideTempo(t.TempoFrom, t.TempoTo, 0, n) / t.TempoTo);

                var shelfA = new LowShelf(_rate);
                var shelfB = new LowShelf(_rate);
                // The splitter leaves a kick's body in the rest layer: A's lows always leave with its drums.
                if (t.BassSwapBeat is int) shelfB.RampTo(KillDb, 0);
                long s0 = t.BeatOutOffsets[sw], s1 = t.BeatOutOffsets[sw + 1], q = t.BeatOutOffsets[n * 3 / 4];
                float peak = 0;

                for (int k = 0; k < n; k++)
                {
                    _ct.ThrowIfCancellationRequested();
                    int len = (int)(t.BeatOutOffsets[k + 1] - t.BeatOutOffsets[k]);
                    double tempo = BlendPlanner.GlideTempo(t.TempoFrom, t.TempoTo, k, n);
                    double fA = tempo / t.TempoFrom, fB = tempo / t.TempoTo;
                    stA.SetBeat(fA, t.ASrcStart + k * srcBeatA + carry.Count / stA.Channels * fA, srcBeatA);
                    stB.SetBeat(fB, t.BSrcStart + k * srcBeatB, srcBeatB);
                    var bufA = new float[len * stA.Channels];
                    int c = 0;
                    while (c < bufA.Length && carry.Count > 0) bufA[c++] = carry.Dequeue();
                    if (c < bufA.Length) stA.Read(bufA.AsSpan(c));
                    var bufB = new float[len * stB.Channels];
                    stB.Read(bufB);
                    if (k == sw)
                    {
                        shelfA.RampTo(KillDb, len);
                        shelfB.RampTo(0, len);
                    }
                    var mixed = MixLayeredBeat(bufA, bufB, t.BeatOutOffsets[k], s0, s1, q, shelfA, shelfB, ga, gb);
                    foreach (float v in mixed) peak = Math.Max(peak, Math.Abs(v));
                    Emit(mixed);
                }
                LastPadEvents.Add(stA.PadEvents + stB.PadEvents);
                LastLayeredPeaks.Add(peak);

                long extraB = Frames(60.0 / t.TempoTo);
                stB.SetBeat(1.0, t.BSrcEnd, 0); // exactly 1.0: no nudge on the splice-out beat
                var sB4 = new float[(extraB + margin) * stB.Channels];
                stB.Read(sB4);
                var sB = Full(sB4);
                shelfB.Process(sB);
                var rB = new float[(extraB + 2 * margin) * 2];
                b.ReadAt(t.BSrcEnd - margin, rB);
                var rBView = new float[extraB * 2];
                Array.Copy(rB, margin * 2, rBView, 0, rBView.Length);
                int spliceB = QuietestPoint(rBView, (int)extraB);
                int lagB = BestLag(sB, rBView, spliceB, margin);
                var outB = new float[extraB * 2];
                for (int f = 0; f < extraB; f++)
                {
                    int ri = f + lagB + margin;
                    bool inR = ri >= 0 && ri < rB.Length / 2;
                    float rl = inR ? rB[ri * 2] : 0, rr = inR ? rB[ri * 2 + 1] : 0;
                    float w = f < spliceB ? 0 : f >= spliceB + fade ? 1 : (float)(f - spliceB) / fade;
                    outB[f * 2] = (sB[f * 2] * (1 - w) + rl * w) * gb;
                    outB[f * 2 + 1] = (sB[f * 2 + 1] * (1 - w) + rr * w) * gb;
                }
                LastSplices.Add(_emitted + spliceB);
                Emit(outB);
                _consumed[t.To] = extraB;
                _rawLag[t.To] = lagB;
            }

            // Real stems: both songs as [full, drums, bass, vocals] through 8-channel stretchers, mixed by StemWeights with
            // no shelving. The splices on either side are full-signal, as in BeatMatched.
            private void BeatMatchedStems(TransitionPlan t, long extraA, TransitionStems ts)
            {
                var a = Reader(t.From);
                var b = Reader(t.To);
                using var srcA = new StemSource(a, ts.AFile, ts.AFrom);
                using var srcB = new StemSource(b, ts.BFile, ts.BFrom);
                float ga = Gain(t.From), gb = Gain(t.To);
                int n = t.Bars * 4;
                double srcBeatA = 60.0 / t.TempoFrom * _rate, srcBeatB = 60.0 / t.TempoTo * _rate;
                int margin = (int)Frames(SpliceSearchSec);
                var weights = new StemWeights(t);

                var stA = new TempoStretcher(_rate, 8);
                long aExtraStart = t.ASrcStart - extraA;
                stA.Begin(srcA, aExtraStart, 1.0);
                var sA = new float[(extraA + margin) * stA.Channels];
                stA.Read(sA);
                var xA = Pair(sA, stA.Channels);
                var rA = new float[extraA * 2];
                a.ReadAt(aExtraStart + _rawLag[t.From], rA);
                int splice = QuietestPoint(rA, (int)extraA);
                int lag = BestLag(xA, rA, splice, margin);
                var outA = new float[extraA * 2];
                int fade = (int)Frames(SpliceFadeSec);
                for (int f = 0; f < extraA; f++)
                {
                    int si = f - lag;
                    bool inS = si >= 0 && si < xA.Length / 2;
                    float sl = inS ? xA[si * 2] : 0, sr = inS ? xA[si * 2 + 1] : 0;
                    float w = f < splice ? 0 : f >= splice + fade ? 1 : (float)(f - splice) / fade;
                    outA[f * 2] = (rA[f * 2] * (1 - w) + sl * w) * ga;
                    outA[f * 2 + 1] = (rA[f * 2 + 1] * (1 - w) + sr * w) * ga;
                }
                LastSplices.Add(_emitted + splice);
                Emit(outA);
                foreach (var (stem, beat) in weights.Echoes)
                    if (beat == 0) AddEcho(t, 0, EchoSend(sA, -lag, (int)extraA, stem, ga)); // send: A's extra beat, bounds-checked
                int carryFrom = (int)extraA - lag;
                var carry = new Queue<float>();
                for (int i = carryFrom * stA.Channels; i < sA.Length; i++) carry.Enqueue(sA[i]);

                var stB = new TempoStretcher(_rate, 8);
                stB.Begin(srcB, t.BSrcStart, BlendPlanner.GlideTempo(t.TempoFrom, t.TempoTo, 0, n) / t.TempoTo);
                float peak = 0;

                for (int k = 0; k < n; k++)
                {
                    _ct.ThrowIfCancellationRequested();
                    int len = (int)(t.BeatOutOffsets[k + 1] - t.BeatOutOffsets[k]);
                    double tempo = BlendPlanner.GlideTempo(t.TempoFrom, t.TempoTo, k, n);
                    double fA = tempo / t.TempoFrom, fB = tempo / t.TempoTo;
                    stA.SetBeat(fA, t.ASrcStart + k * srcBeatA + carry.Count / stA.Channels * fA, srcBeatA);
                    stB.SetBeat(fB, t.BSrcStart + k * srcBeatB, srcBeatB);
                    var bufA = new float[len * stA.Channels];
                    int c = 0;
                    while (c < bufA.Length && carry.Count > 0) bufA[c++] = carry.Dequeue();
                    if (c < bufA.Length) stA.Read(bufA.AsSpan(c));
                    var bufB = new float[len * stB.Channels];
                    stB.Read(bufB);
                    var mixed = MixStemBeat(bufA, bufB, t.BeatOutOffsets[k], weights, ga, gb);
                    foreach (float v in mixed) peak = Math.Max(peak, Math.Abs(v));
                    Emit(mixed);
                    foreach (var (stem, beat) in weights.Echoes)
                        if (beat == k + 1) AddEcho(t, beat, EchoSend(bufA, 0, len, stem, ga)); // send: the beat before the cut
                }
                LastPadEvents.Add(stA.PadEvents + stB.PadEvents);
                LastStemPeaks.Add(peak);

                long extraB = Frames(60.0 / t.TempoTo);
                stB.SetBeat(1.0, t.BSrcEnd, 0); // exactly 1.0: no nudge on the splice-out beat
                var sB8 = new float[(extraB + margin) * stB.Channels];
                stB.Read(sB8);
                var sB = Pair(sB8, stB.Channels);
                var rB = new float[(extraB + 2 * margin) * 2];
                b.ReadAt(t.BSrcEnd - margin, rB);
                var rBView = new float[extraB * 2];
                Array.Copy(rB, margin * 2, rBView, 0, rBView.Length);
                int spliceB = QuietestPoint(rBView, (int)extraB);
                int lagB = BestLag(sB, rBView, spliceB, margin);
                var outB = new float[extraB * 2];
                for (int f = 0; f < extraB; f++)
                {
                    int ri = f + lagB + margin;
                    bool inR = ri >= 0 && ri < rB.Length / 2;
                    float rl = inR ? rB[ri * 2] : 0, rr = inR ? rB[ri * 2 + 1] : 0;
                    float w = f < spliceB ? 0 : f >= spliceB + fade ? 1 : (float)(f - spliceB) / fade;
                    outB[f * 2] = (sB[f * 2] * (1 - w) + rl * w) * gb;
                    outB[f * 2 + 1] = (sB[f * 2 + 1] * (1 - w) + rr * w) * gb;
                }
                LastSplices.Add(_emitted + spliceB);
                LastSpliceLags.Add((lag, lagB));
                Emit(outB);
                _consumed[t.To] = extraB;
                _rawLag[t.To] = lagB;
            }

            // The full-signal pair (channels 0-1) of an interleaved buffer.
            private static float[] Pair(float[] buf, int channels)
            {
                var o = new float[buf.Length / channels * 2];
                for (int f = 0; f < o.Length / 2; f++)
                {
                    o[f * 2] = buf[f * channels];
                    o[f * 2 + 1] = buf[f * channels + 1];
                }
                return o;
            }

            // The full-signal pair (channels 0-1) of a 4-channel buffer.
            private static float[] Full(float[] four)
            {
                var o = new float[four.Length / 2];
                for (int f = 0; f < o.Length / 2; f++)
                {
                    o[f * 2] = four[f * 4];
                    o[f * 2 + 1] = four[f * 4 + 1];
                }
                return o;
            }

            // Start of the lowest-energy 25 ms window between 20 % and 80 % of the beat.
            private int QuietestPoint(float[] stereo, int frames)
            {
                int win = (int)Frames(SpliceWindowSec), step = Math.Max(1, _rate / 1000);
                int lo = (int)(frames * 0.2), hi = (int)(frames * 0.8) - win;
                if (hi <= lo) return Math.Max(0, frames / 2 - win / 2);
                double best = double.PositiveInfinity; int arg = lo;
                for (int s = lo; s <= hi; s += step)
                {
                    double e = 0;
                    for (int i = s; i < s + win; i++) e += stereo[i * 2] * stereo[i * 2] + stereo[i * 2 + 1] * stereo[i * 2 + 1];
                    if (e < best) { best = e; arg = s; }
                }
                return arg;
            }

            // Lag within ±margin maximising Σ S[t]·R[t+lag] over the splice fade.
            private int BestLag(float[] s, float[] r, int splice, int margin)
            {
                int fade = (int)Frames(SpliceFadeSec);
                int sFrames = s.Length / 2, rFrames = r.Length / 2;
                double best = double.NegativeInfinity; int arg = 0;
                for (int lag = -margin; lag <= margin; lag++)
                {
                    double acc = 0;
                    for (int i = splice; i < splice + fade; i++)
                    {
                        int ri = i + lag;
                        if (i < 0 || i >= sFrames || ri < 0 || ri >= rFrames) continue;
                        acc += s[i * 2] * r[ri * 2] + s[i * 2 + 1] * r[ri * 2 + 1];
                    }
                    if (acc > best + 1e-12 || (Math.Abs(acc - best) <= 1e-12 && Math.Abs(lag) < Math.Abs(arg))) { best = acc; arg = lag; }
                }
                return best > 0 ? arg : 0;
            }

            private static void Scale(Span<float> s, float g)
            {
                if (g == 1f) return;
                for (int i = 0; i < s.Length; i++) s[i] *= g;
            }

            private void Emit(Span<float> stereo)
            {
                if (_tails.Count > 0) MixTails(stereo);
                _emitted += stereo.Length / 2;
                WriteLimited(stereo, flush: false);
                int pct = (int)Math.Min(99, _emitted * 100 / Math.Max(1, _plan.TotalFrames));
                if (pct != _lastPercent) { _lastPercent = pct; _percent(pct); }
            }

            // Adds the part of each tail that overlaps [_emitted, _emitted + frames); finished tails are dropped.
            private void MixTails(Span<float> stereo)
            {
                long from = _emitted, to = _emitted + stereo.Length / 2;
                for (int j = _tails.Count - 1; j >= 0; j--)
                {
                    var (start, wet) = _tails[j];
                    long lo = Math.Max(from, start), hi = Math.Min(to, start + wet.Length / 2);
                    for (long f = lo; f < hi; f++)
                    {
                        stereo[(int)(f - from) * 2] += wet[(f - start) * 2];
                        stereo[(int)(f - from) * 2 + 1] += wet[(f - start) * 2 + 1];
                    }
                    if (start + wet.Length / 2 <= to) _tails.RemoveAt(j);
                }
            }

            // Echo out: the stem's send (one beat, stereo) becomes a tail starting at the cut, at the current output frame.
            private void AddEcho(TransitionPlan t, int cutBeat, float[] send)
            {
                int d = send.Length / 2;
                if (d == 0) return;
                var spans = StemEcho.RepeatSpans(t.BeatOutOffsets, cutBeat, d);
                var tail = StemEcho.Tail(send, spans);
                foreach (var (start, _) in spans) LastEchoRepeatStarts.Add(_emitted + start);
                float peak = 0;
                foreach (float v in tail) peak = Math.Max(peak, Math.Abs(v));
                _tails.Add((_emitted, tail));
                LastEchoTails.Add((_emitted, tail.Length / 2, peak));
            }

            private static float[] EchoSend(float[] buf8, int from, int frames, Stem stem, float gain)
            {
                var send = new float[frames * 2];
                for (int f = 0; f < frames; f++)
                {
                    int si = from + f;
                    if (si < 0 || si >= buf8.Length / 8) continue;
                    StemEcho.Send(buf8, si, stem, gain, send.AsSpan(f * 2, 2));
                }
                return send;
            }

            private void WriteLimited(Span<float> stereo, bool flush)
            {
                for (int off = 0; off < stereo.Length; off += Block * 2)
                {
                    var chunk = stereo.Slice(off, Math.Min(Block * 2, stereo.Length - off));
                    _limiter.Process(chunk);
                    int skip = (int)Math.Min(_skipLimiter, chunk.Length / 2);
                    _skipLimiter -= skip;
                    var keep = chunk.Slice(skip * 2);
                    if (_pcm.Length < keep.Length * 2) _pcm = new byte[keep.Length * 2];
                    for (int i = 0; i < keep.Length; i++)
                    {
                        short v = (short)Math.Clamp(Math.Round(keep[i] * 32767f), short.MinValue, short.MaxValue);
                        _pcm[i * 2] = (byte)v;
                        _pcm[i * 2 + 1] = (byte)(v >> 8);
                    }
                    _writer.Write(_pcm, 0, keep.Length * 2);
                }
                _ = flush;
            }

            private long Frames(double sec) => (long)Math.Round(sec * _rate);

            public void Dispose()
            {
                for (int j = 0; j < _readers.Length; j++) Close(j);
                _writer.Dispose();
            }
        }
    }
}
