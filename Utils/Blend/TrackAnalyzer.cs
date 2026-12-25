using NAudio.Dsp;
using System;
using System.Collections.Generic;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>One forward pass over a prepared song: content and phrase bounds, loudness, onset envelopes, head and tail grids.</summary>
    internal static class TrackAnalyzer
    {
        internal const int FftSize = 1024, Hop = 256;
        internal const double SilenceDb = -50, PhraseBelowLu = 15, QuietRunSec = 1.0, SilentGapSec = 4.0;

        public static TrackAnalysis Analyze(string path, string name, int outRate, int? bpmHint, string? camelot, int bars, CancellationToken ct)
        {
            using var src = AudioSource.Open(path, outRate);
            var meter = new LoudnessMeter(outRate);
            int peakBlock = outRate / 100;
            var peaks = new List<float>();
            float blockPeak = 0; int blockFill = 0;

            var onset = new List<float>();
            var low = new List<float>();
            var ring = new float[FftSize];   // mono history
            int ringFill = 0, ringPos = 0, sinceHop = 0;
            var fft = new Complex[FftSize];
            var window = new float[FftSize];
            for (int i = 0; i < FftSize; i++) window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FftSize));
            int bins = FftSize / 2, lowBins = Math.Max(2, (int)Math.Floor(150.0 * FftSize / outRate));
            var prevMag = new float[bins];
            var buf = new float[8192];

            int n;
            while ((n = src.Read(buf)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                var span = buf.AsSpan(0, n * 2);
                meter.Add(span);
                for (int f = 0; f < n; f++)
                {
                    float l = span[f * 2], r = span[f * 2 + 1];
                    float pk = Math.Max(Math.Abs(l), Math.Abs(r));
                    if (pk > blockPeak) blockPeak = pk;
                    if (++blockFill == peakBlock) { peaks.Add(blockPeak); blockPeak = 0; blockFill = 0; }

                    // Shift-in mono sample; every Hop samples take one spectral-flux frame.
                    ring[ringPos] = (l + r) * 0.5f;
                    ringPos = (ringPos + 1) & (FftSize - 1);
                    if (ringFill < FftSize) ringFill++;
                    if (ringFill == FftSize && ++sinceHop >= Hop)
                    {
                        sinceHop = 0;
                        for (int i = 0; i < FftSize; i++) { fft[i].X = ring[(ringPos + i) & (FftSize - 1)] * window[i]; fft[i].Y = 0; }
                        FastFourierTransform.FFT(true, 10, fft);
                        float flux = 0, lowFlux = 0;
                        for (int b = 1; b < bins; b++)
                        {
                            float mag = (float)Math.Log(1 + 1000 * Math.Sqrt(fft[b].X * fft[b].X + fft[b].Y * fft[b].Y));
                            float d = mag - prevMag[b];
                            if (d > 0) { flux += d; if (b <= lowBins) lowFlux += d; }
                            prevMag[b] = mag;
                        }
                        onset.Add(flux);
                        low.Add(lowFlux);
                    }
                }
            }
            long totalFrames = src.Position;
            double hopSec = (double)Hop / outRate;
            // Onset index i is the frame ending at sample FftSize + i·Hop - 1 (first full frame, then one per Hop); time its centre.
            double onsetT0 = (FftSize / 2.0) / outRate + hopSec;

            float thr = (float)Math.Pow(10, SilenceDb / 20);
            int first = peaks.FindIndex(p => p > thr), last = peaks.FindLastIndex(p => p > thr);
            if (first < 0) throw new InvalidOperationException("no audio");
            var whole = (first, last);
            (first, last) = LongestPart(peaks, thr, first, last, (int)Math.Round(SilentGapSec / 0.01));
            double contentStart = Math.Max(0, first * 0.01 - 0.01);
            double contentEnd = Math.Min(totalFrames / (double)outRate, (last + 1) * 0.01 + 0.01);

            bool cut = (first, last) != whole;
            double lufs = meter.IntegratedLufs, peakDb = meter.SamplePeakDb;
            if (cut)
            {
                // Level the part that plays, not the one that was left out.
                int from = (int)(contentStart / 0.1), to = (int)Math.Ceiling(contentEnd / 0.1);
                double partLufs = LoudnessMeter.Integrated(meter.SubBlocks.Skip(from).Take(to - from).ToList());
                if (!double.IsNegativeInfinity(partLufs)) lufs = partLufs;
                peakDb = 20 * Math.Log10(peaks.Skip(first).Take(last - first + 1).Max());
            }
            var (phraseStart, phraseEnd) = PhraseWindow(meter.SubBlocks, lufs, contentStart, contentEnd, cut);

            var onsetN = Normalize(onset, hopSec);
            var lowN = Normalize(low, hopSec);

            double guess = bpmHint is int h && h > 0 ? h : 120;
            double w = Math.Clamp(bars * 4 * 60.0 / guess + 8, 30, 90);
            w = Math.Min(w, Math.Max(1, (phraseEnd - phraseStart) / 2));
            var head = Grid(onsetN, lowN, onsetT0, hopSec, phraseStart, phraseStart + w, bpmHint);
            var tail = Grid(onsetN, lowN, onsetT0, hopSec, phraseEnd - w, phraseEnd, bpmHint);

            return new TrackAnalysis(name, outRate, totalFrames, contentStart, contentEnd, phraseStart, phraseEnd,
                lufs, peakDb, camelot, head, tail) { Shortened = cut };
        }

        /// <summary>The longest stretch between silences of at least <paramref name="gapBlocks"/>, so a hidden track's gap never plays. Ties keep the first.</summary>
        internal static (int First, int Last) LongestPart(IReadOnlyList<float> peaks, float thr, int first, int last, int gapBlocks)
        {
            int bestFirst = first, bestLast = first, start = first, lastLoud = first;
            for (int i = first; i <= last; i++)
            {
                if (peaks[i] <= thr) continue;
                if (i - lastLoud - 1 >= gapBlocks) start = i;
                lastLoud = i;
                if (i - start > bestLast - bestFirst) (bestFirst, bestLast) = (start, i);
            }
            return (bestFirst, bestLast);
        }

        /// <summary>First and last points where 3 s short-term loudness reaches integrated − 15 LU, walked out to the nearest 1 s quiet run.</summary>
        internal static (double Start, double End) PhraseWindow(IReadOnlyList<double> sub, double lufs, double contentStart, double contentEnd, bool cut = false)
        {
            if (sub.Count < 2 || double.IsNegativeInfinity(lufs)) return (contentStart, contentEnd);
            double thr = lufs - PhraseBelowLu, quiet = thr; // an ambient intro under the threshold is outside the phrase
            int run = (int)Math.Round(QuietRunSec / 0.1);

            // After a cut, only the content's own blocks: the rest of the file holds the part that was left out.
            int lo = cut ? Math.Clamp((int)Math.Floor(contentStart / 0.1), 0, sub.Count - 1) : 0;
            int hi = cut ? Math.Clamp((int)Math.Ceiling(contentEnd / 0.1), lo + 1, sub.Count) : sub.Count;

            int j = -1;
            for (int i = lo; i < hi; i++) if (LoudnessMeter.ShortTerm(sub, i) >= thr) { j = i; break; }
            double start = contentStart;
            if (j >= 0)
            {
                int quietCount = 0, s = j;
                for (int i = j; i >= lo; i--)
                {
                    if (LoudnessMeter.Lufs(sub[i]) < quiet) { if (++quietCount >= run) { s = i + run; break; } }
                    else quietCount = 0;
                    if (i == lo) s = lo;
                }
                start = Math.Max(contentStart, s * 0.1);
            }

            int k = -1;
            for (int i = hi - 1; i >= lo; i--) if (LeadingShortTerm(sub, i) >= thr) { k = i; break; }
            double end = contentEnd;
            if (k >= 0)
            {
                int quietCount = 0, e = hi;
                for (int i = k; i < hi; i++)
                {
                    if (LoudnessMeter.Lufs(sub[i]) < quiet) { if (++quietCount >= run) { e = i - run + 1; break; } }
                    else quietCount = 0;
                }
                end = Math.Min(contentEnd, e * 0.1);
            }
            if (end - start < 1) return (contentStart, contentEnd);
            return (start, end);
        }

        private static double LeadingShortTerm(IReadOnlyList<double> sub, int startIdx)
        {
            int end = Math.Min(sub.Count - 1, startIdx + 29);
            double s = 0;
            for (int i = startIdx; i <= end; i++) s += sub[i];
            return LoudnessMeter.Lufs(s / (end - startIdx + 1));
        }

        // Subtract a 0.5 s moving mean, half-wave rectify.
        private static float[] Normalize(List<float> x, double hopSec)
        {
            int half = Math.Max(1, (int)(0.25 / hopSec));
            var outp = new float[x.Count];
            double sum = 0; int lo = 0, hi = -1;
            for (int i = 0; i < x.Count; i++)
            {
                while (hi < Math.Min(x.Count - 1, i + half)) sum += x[++hi];
                while (lo < i - half) sum -= x[lo++];
                float v = x[i] - (float)(sum / (hi - lo + 1));
                outp[i] = v > 0 ? v : 0;
            }
            return outp;
        }

        private static BeatGridResult? Grid(float[] onset, float[] low, double t0, double hopSec, double fromSec, double toSec, int? hint)
        {
            int a = Math.Max(0, (int)Math.Floor((fromSec - t0) / hopSec));
            int b = Math.Min(onset.Length, (int)Math.Ceiling((toSec - t0) / hopSec));
            if (b - a < 8) return null;
            return BeatGrid.Estimate(onset.AsSpan(a, b - a), low.AsSpan(a, b - a), hopSec, t0 + a * hopSec, hint);
        }
    }
}
