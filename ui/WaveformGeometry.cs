using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor
{
    /// <summary>Pure maths for the seek-bar waveform: time → bucket → column → outline.</summary>
    internal static class WaveformGeometry
    {
        internal readonly record struct Column(double Peak, double Rms);

        /// <summary>The bucket drawn at time t, or null outside the envelope.</summary>
        internal static int? BucketAt(double t, double envSeconds, int n)
        {
            if (envSeconds <= 0 || n < 1 || t < 0 || t >= envSeconds || double.IsNaN(t)) return null;
            return Math.Min(n - 1, (int)Math.Floor(t / envSeconds * n));
        }

        /// <summary>One column per pixel over the bar's length, stopping at the envelope's end; values 0–1.</summary>
        internal static Column[] Columns(WaveformEnvelope env, double barSeconds, int columns)
        {
            if (barSeconds <= 0 || columns < 1 || env.Count < 1 || env.Seconds <= 0) return Array.Empty<Column>();
            int n = env.Count;
            double L = env.Seconds;
            int maxPeak = 1;
            foreach (byte p in env.Peak) if (p > maxPeak) maxPeak = p;
            var result = new List<Column>(columns);
            for (int c = 0; c < columns; c++)
            {
                double t0 = c * barSeconds / columns, t1 = (c + 1) * barSeconds / columns;
                if (BucketAt(t0, L, n) is not int first) break;
                int last = Math.Min(n - 1, (int)Math.Ceiling(t1 / L * n) - 1);
                if (last < first) last = first;
                int peak = 0, rms = 0;
                for (int b = first; b <= last; b++)
                {
                    if (env.Peak[b] > peak) peak = env.Peak[b];
                    if (env.Rms[b] > rms) rms = env.Rms[b];
                }
                result.Add(new Column(peak / (double)maxPeak, Math.Min(1, rms / (double)maxPeak)));
            }
            return result.ToArray();
        }

        /// <summary>A closed outline mirrored about the vertical centre: top edge left to right, bottom edge back.</summary>
        internal static List<(double X, double Y)> Outline(IReadOnlyList<Column> cols, bool rms, int totalColumns, double width, double height)
        {
            var pts = new List<(double X, double Y)>();
            if (cols.Count == 0 || totalColumns < 1 || width < 1 || height < 1) return pts;
            double colW = width / totalColumns, mid = height / 2;
            for (int c = 0; c < cols.Count; c++)
            {
                double v = rms ? cols[c].Rms : cols[c].Peak;
                pts.Add((c * colW, mid - v * mid));
                pts.Add(((c + 1) * colW, mid - v * mid));
            }
            for (int c = cols.Count - 1; c >= 0; c--)
            {
                double v = rms ? cols[c].Rms : cols[c].Peak;
                pts.Add(((c + 1) * colW, mid + v * mid));
                pts.Add((c * colW, mid + v * mid));
            }
            return pts;
        }
    }
}
