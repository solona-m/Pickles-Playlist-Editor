using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Fractional tempo, beat phase and downbeat from an onset envelope (one value per hop).</summary>
    internal static class BeatGrid
    {
        internal const double DownbeatRatioMin = 1.15, MinBpm = 60, MaxBpm = 200;
        internal const double MinConfidence = 4.0, MaxRmsSec = 0.015, InlierSec = 0.020;
        internal const int MinInliers = 16;
        internal const double MinInlierFraction = 0.6, OffbeatDoubling = 0.4;

        /// <summary>Null when no tempo candidate exists. <paramref name="windowStartSec"/> is the time of onset[0].</summary>
        public static BeatGridResult? Estimate(ReadOnlySpan<float> onset, ReadOnlySpan<float> lowOnset,
            double hopSec, double windowStartSec, int? bpmHint)
        {
            int n = onset.Length;
            if (n < 8) return null;
            var e = onset.ToArray();
            ClipOutliers(e);

            var candidates = new List<double>();
            if (bpmHint is int h && h > 0) AddFamily(candidates, h);
            double? ac = AutocorrelationBpm(e, hopSec);
            if (ac is double a) AddFamily(candidates, a);
            if (candidates.Count == 0) return null;

            double bestScore = double.NegativeInfinity, bestBpm = 0, bestPhase = 0, bestZ = 0;
            foreach (double c in candidates)
            {
                for (double bpm = c * 0.96; bpm <= c * 1.04; bpm += 0.05)
                {
                    if (bpm < MinBpm || bpm > MaxBpm) continue;
                    double period = 60.0 / bpm / hopSec;
                    var (score, phase, z) = BestPhase(e, period);
                    double weighted = score * Prior(bpm);
                    if (weighted > bestScore) { bestScore = weighted; bestBpm = bpm; bestPhase = phase; bestZ = z; }
                }
            }
            if (bestBpm == 0) return null;

            // Strong off-beats mean the faster level is the beat (syncopated kicks otherwise read as half time).
            if (bestBpm * 2 <= MaxBpm)
            {
                double half = 60.0 / bestBpm / hopSec / 2;
                if (CombScore(e, bestPhase + half, 2 * half) >= OffbeatDoubling * CombScore(e, bestPhase, 2 * half))
                {
                    double target = bestBpm * 2;
                    bestScore = double.NegativeInfinity;
                    for (double bpm = target * 0.99; bpm <= target * 1.01; bpm += 0.05)
                    {
                        var (score, phase, z) = BestPhase(e, 60.0 / bpm / hopSec);
                        if (score > bestScore) { bestScore = score; bestBpm = bpm; bestPhase = phase; bestZ = z; }
                    }
                }
            }

            // Hats can out-flux the beat; kicks sit on beats, so the low band picks between phase and off-phase.
            {
                var lowArr = lowOnset.ToArray();
                double p = 60.0 / bestBpm / hopSec;
                if (CombScore(lowArr, bestPhase + p / 2, p) > CombScore(lowArr, bestPhase, p))
                    bestPhase = (bestPhase + p / 2) % p;
            }

            // Refine: local peaks near each predicted beat, then a robust line t_k = t0 + k·P.
            double p0 = 60.0 / bestBpm / hopSec;
            var ks = new List<double>();
            var ts = new List<double>();
            for (int k = 0; bestPhase + k * p0 < n - 1; k++)
            {
                double pred = bestPhase + k * p0;
                int lo = Math.Max(1, (int)Math.Floor(pred - 0.1 * p0)), hi = Math.Min(n - 2, (int)Math.Ceiling(pred + 0.1 * p0));
                int arg = -1; float max = 0;
                for (int i = lo; i <= hi; i++) if (e[i] > max) { max = e[i]; arg = i; }
                if (arg < 0) continue;
                double d = e[arg - 1] - 2 * e[arg] + e[arg + 1];
                double off = d != 0 ? 0.5 * (e[arg - 1] - e[arg + 1]) / d : 0;
                ks.Add(k);
                ts.Add(arg + Math.Clamp(off, -0.5, 0.5));
            }
            var (t0, period1, inliers, rms) = RobustFit(ks, ts, InlierSec / hopSec);
            if (inliers.Count < 2 || period1 <= 0) return null;
            double bpmOut = 60.0 / (period1 * hopSec);
            bool confident = bestZ >= MinConfidence && inliers.Count >= MinInliers && rms * hopSec <= MaxRmsSec
                && inliers.Count >= MinInlierFraction * Math.Max(1, ks.Count)
                && bpmOut >= MinBpm * 0.95 && bpmOut <= MaxBpm * 1.05;

            // Downbeat: the beat offset mod 4 with the most low-band onset.
            var sums = new double[4];
            for (int k = 0; t0 + k * period1 < n; k++)
            {
                double t = t0 + k * period1;
                int i = (int)Math.Round(t);
                float v = 0;
                for (int j = Math.Max(0, i - 2); j <= Math.Min(lowOnset.Length - 1, i + 2); j++) v = Math.Max(v, lowOnset[j]);
                sums[k % 4] += v;
            }
            int down = 0;
            for (int o = 1; o < 4; o++) if (sums[o] > sums[down]) down = o;
            double second = sums.Where((_, i) => i != down).Max();
            bool ambiguous = !(sums[down] > 0) || (second > 0 && sums[down] / second < DownbeatRatioMin);
            if (ambiguous) down = 0;

            return new BeatGridResult(bpmOut, windowStartSec + t0 * hopSec, down, ambiguous, bestZ, confident);
        }

        private static void AddFamily(List<double> list, double bpm)
        {
            foreach (double f in new[] { 1.0, 2.0, 0.5 })
            {
                double b = bpm * f;
                if (b < MinBpm || b > MaxBpm) continue;
                if (list.Any(x => Math.Abs(x / b - 1) < 0.02)) continue;
                list.Add(b);
            }
        }

        private static double Prior(double bpm)
        {
            double o = Math.Log2(bpm / 120.0);
            return Math.Exp(-0.5 * o * o);
        }

        internal static double? AutocorrelationBpm(float[] e, double hopSec)
        {
            int minLag = (int)Math.Floor(60.0 / MaxBpm / hopSec), maxLag = (int)Math.Ceiling(60.0 / MinBpm / hopSec);
            if (maxLag >= e.Length / 2) maxLag = e.Length / 2 - 1;
            if (maxLag <= minLag) return null;
            double best = 0; int arg = -1;
            var r = new double[maxLag + 2];
            for (int lag = minLag; lag <= maxLag + 1 && lag < e.Length; lag++)
            {
                double s = 0;
                for (int i = 0; i + lag < e.Length; i++) s += e[i] * e[i + lag];
                r[lag] = s / (e.Length - lag);
            }
            for (int lag = minLag + 1; lag <= maxLag; lag++)
            {
                double w = r[lag] * Prior(60.0 / (lag * hopSec));
                if (r[lag] >= r[lag - 1] && r[lag] >= r[lag + 1] && w > best) { best = w; arg = lag; }
            }
            if (arg < 0 || best <= 0) return null;
            double d = r[arg - 1] - 2 * r[arg] + r[arg + 1];
            double lagF = arg + (d != 0 ? Math.Clamp(0.5 * (r[arg - 1] - r[arg + 1]) / d, -0.5, 0.5) : 0);
            return 60.0 / (lagF * hopSec);
        }

        // Caps values at the 98th percentile so one huge onset (a song's first hit) can't carry the comb.
        private static void ClipOutliers(float[] e)
        {
            var sorted = (float[])e.Clone();
            Array.Sort(sorted);
            float cap = sorted[(int)(0.98 * (sorted.Length - 1))];
            if (cap <= 0) return;
            for (int i = 0; i < e.Length; i++) if (e[i] > cap) e[i] = cap;
        }

        private static double CombScore(float[] e, double phase, double period)
        {
            double acc = 0; int cnt = 0;
            for (double t = phase; t < e.Length - 1; t += period)
            {
                if (t < 0) continue;
                int i = (int)t; double f = t - i;
                acc += e[i] * (1 - f) + e[i + 1] * f;
                cnt++;
            }
            return cnt > 0 ? acc / cnt : 0;
        }

        // Best mean envelope at predicted beats over phases in quarter-hop steps; z = (best - mean) / std over phases.
        private static (double Score, double Phase, double Z) BestPhase(float[] e, double period)
        {
            int steps = Math.Max(4, (int)(period * 4));
            double best = double.NegativeInfinity, bestPhase = 0, sum = 0, sq = 0;
            for (int s = 0; s < steps; s++)
            {
                double phase = s * period / steps;
                double acc = 0; int cnt = 0;
                for (double t = phase; t < e.Length - 1; t += period)
                {
                    int i = (int)t; double f = t - i;
                    acc += e[i] * (1 - f) + e[i + 1] * f;
                    cnt++;
                }
                double score = cnt > 0 ? acc / cnt : 0;
                sum += score; sq += score * score;
                if (score > best) { best = score; bestPhase = phase; }
            }
            double mean = sum / steps, std = Math.Sqrt(Math.Max(1e-18, sq / steps - mean * mean));
            return (best, bestPhase, (best - mean) / std);
        }

        internal static (double T0, double Period, List<int> Inliers, double Rms) RobustFit(List<double> ks, List<double> ts, double inlierTol)
        {
            var idx = Enumerable.Range(0, ks.Count).ToList();
            double t0 = 0, p = 0, rms = double.PositiveInfinity;
            for (int iter = 0; iter < 4 && idx.Count >= 2; iter++)
            {
                (t0, p) = Fit(ks, ts, idx);
                var next = idx.Where(i => Math.Abs(ts[i] - (t0 + p * ks[i])) <= inlierTol).ToList();
                if (iter > 0 && next.Count == idx.Count) { idx = next; break; }
                if (next.Count < 2) break;
                idx = next;
            }
            if (idx.Count >= 2)
            {
                (t0, p) = Fit(ks, ts, idx);
                rms = Math.Sqrt(idx.Average(i => Math.Pow(ts[i] - (t0 + p * ks[i]), 2)));
            }
            return (t0, p, idx, rms);
        }

        private static (double T0, double P) Fit(List<double> ks, List<double> ts, List<int> idx)
        {
            double mk = idx.Average(i => ks[i]), mt = idx.Average(i => ts[i]);
            double num = 0, den = 0;
            foreach (int i in idx) { num += (ks[i] - mk) * (ts[i] - mt); den += (ks[i] - mk) * (ks[i] - mk); }
            double p = den > 0 ? num / den : 0;
            return (mt - p * mk, p);
        }
    }
}
