using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Lines a stretched beat up with the raw one it is spliced to.</summary>
    internal static class SpliceAlign
    {
        // On a steady tone several lags correlate about as well; peaks this close to the best are ties.
        internal const double TieRatio = 0.8;
        // Peaks this close to the best are whole periods of a steady tone: none is really better, so the nearest to 0 leads.
        internal const double SameRatio = 0.98;
        // How much better a tied peak's attacks must match before it replaces the best one.
        internal const double OnsetGain = 0.1;
        // A rise counts as an attack only beyond this many times the beat's mean rise: a sustained tone ripples steadily.
        internal const double AttackFloor = 3;

        /// <summary>
        /// The lag within ±margin with S(t) ≈ R(t + lag): the best correlation over the splice fade, with ties settled by
        /// where the beat's attacks line up. <paramref name="r"/> starts <paramref name="margin"/> frames before <paramref name="s"/>. Stereo.
        /// </summary>
        internal static int SpliceLag(float[] s, float[] r, int splice, int fade, int margin, int rate)
        {
            int sFrames = s.Length / 2, rFrames = r.Length / 2;
            var corr = new double[2 * margin + 1];
            int best = margin;
            for (int k = 0; k < corr.Length; k++)
            {
                double acc = 0;
                for (int i = Math.Max(0, splice); i < splice + fade && i < sFrames; i++)
                {
                    int ri = i + k;
                    if (ri >= rFrames) break;
                    acc += s[i * 2] * r[ri * 2] + s[i * 2 + 1] * r[ri * 2 + 1];
                }
                corr[k] = acc;
                if (acc > corr[best] + 1e-12 || (Math.Abs(acc - corr[best]) <= 1e-12 && Math.Abs(k - margin) < Math.Abs(best - margin))) best = k;
            }
            if (corr[best] <= 0) return 0;

            var ties = new List<int>();
            for (int k = 0; k < corr.Length; k++)
                if (k != best && corr[k] >= TieRatio * corr[best] && (k == 0 || corr[k] >= corr[k - 1]) && (k == corr.Length - 1 || corr[k] > corr[k + 1]))
                    ties.Add(k);
            if (ties.Count == 0) return best - margin;

            int hop = Math.Max(1, rate / 1000);
            var onsets = Onsets(s, 0, hop);
            int pick = best;
            foreach (int k in ties)
                if (corr[k] >= SameRatio * corr[best] && Math.Abs(k - margin) < Math.Abs(pick - margin)) pick = k;
            double top = Match(onsets, Onsets(r, pick, hop)) + OnsetGain;
            ties.Add(best); // still in the running when a nearer peak leads
            foreach (int k in ties)
            {
                double m = Match(onsets, Onsets(r, k, hop));
                if (m > top) { top = m; pick = k; }
            }
            return pick - margin;
        }

        // Attacks: rises in high-frequency level per hop above the steady ripple, spread one hop either way so near misses still count.
        private static double[] Onsets(float[] x, int from, int hop)
        {
            int n = Math.Max(0, (x.Length / 2 - from) / hop);
            var rise = new double[n];
            double prevLevel = 0, total = 0;
            for (int h = 0; h < n; h++)
            {
                double e = 0;
                for (int i = from + h * hop; i < from + (h + 1) * hop; i++)
                {
                    if (i == 0) continue;
                    double d = x[i * 2] + x[i * 2 + 1] - x[i * 2 - 2] - x[i * 2 - 1];
                    e += d * d;
                }
                double level = Math.Sqrt(e / hop);
                if (h > 0) total += rise[h] = Math.Max(0, level - prevLevel);
                prevLevel = level;
            }
            double floor = n == 0 ? 0 : AttackFloor * total / n;
            for (int h = 0; h < n; h++) rise[h] = Math.Max(0, rise[h] - floor);
            var wide = new double[n];
            for (int h = 0; h < n; h++)
                wide[h] = rise[h] + 0.5 * ((h > 0 ? rise[h - 1] : 0) + (h < n - 1 ? rise[h + 1] : 0));
            return wide;
        }

        // Normalised over the overlap: 1 when the attacks coincide, 0 when there are none.
        private static double Match(double[] a, double[] b)
        {
            double ab = 0, aa = 0, bb = 0;
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) { ab += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
            return aa <= 0 || bb <= 0 ? 0 : ab / Math.Sqrt(aa * bb);
        }
    }
}
