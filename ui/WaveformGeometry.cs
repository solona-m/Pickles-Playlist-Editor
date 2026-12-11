using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    /// <summary>Pure maths for the seek-bar waveform (drawn as Cue-cumber does): time → bucket → column → bars.</summary>
    internal static class WaveformGeometry
    {
        internal readonly record struct Column(double Peak, double Rms);

        /// <summary>One column every this many pixels.</summary>
        public const double Pitch = 2;

        /// <summary>The scale's floor (of 255), so a near-silent song isn't blown up to full height.</summary>
        public const int ScaleFloor = 64;

        /// <summary>How many columns fit across a strip this wide.</summary>
        internal static int ColumnsFor(double width) => width >= Pitch ? (int)(width / Pitch) : 0;

        /// <summary>The bucket drawn at time t, or null outside the envelope.</summary>
        internal static int? BucketAt(double t, double envSeconds, int n)
        {
            if (envSeconds <= 0 || n < 1 || t < 0 || t >= envSeconds || double.IsNaN(t)) return null;
            return Math.Min(n - 1, (int)Math.Floor(t / envSeconds * n));
        }

        /// <summary>Columns over the bar's length, stopping at the envelope's end; values 0–1 of the song's max peak.</summary>
        internal static Column[] Columns(WaveformEnvelope env, double barSeconds, int columns)
        {
            if (barSeconds <= 0 || columns < 1 || env.Count < 1 || env.Seconds <= 0) return Array.Empty<Column>();
            int n = env.Count;
            double L = env.Seconds;
            int maxPeak = ScaleFloor;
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

        /// <summary>One bar per column, centred vertically: x, y, width, height. Never thinner than 1 px tall.</summary>
        internal static List<(double X, double Y, double W, double H)> Bars(IReadOnlyList<Column> cols, bool rms, double height)
        {
            var bars = new List<(double, double, double, double)>(cols.Count);
            if (height < 2) return bars;
            double mid = height / 2, half = height / 2 - 1;
            foreach (var (c, i) in cols.Select((c, i) => (c, i)))
            {
                double h = Math.Max(0.5, (rms ? c.Rms : c.Peak) * half);
                bars.Add((i * Pitch, mid - h, Pitch - 0.5, 2 * h));
            }
            return bars;
        }

        /// <summary>How far the played colour reaches: the playhead's x, clamped to the strip.</summary>
        internal static double PlayedWidth(double width, double position, double duration) =>
            width <= 0 || duration <= 0 || !double.IsFinite(position) || !double.IsFinite(duration) ? 0
                : width * Math.Clamp(position / duration, 0, 1);

        /// <summary>Where an arrow-key step lands, kept inside the song.</summary>
        internal static TimeSpan StepTarget(TimeSpan position, TimeSpan duration, double seconds)
        {
            var t = position + TimeSpan.FromSeconds(seconds);
            return t < TimeSpan.Zero ? TimeSpan.Zero : t > duration ? duration : t;
        }

        /// <summary>The fraction of the song at x on a strip this wide.</summary>
        internal static double FractionAt(double x, double width) =>
            width <= 0 || !double.IsFinite(x) ? 0 : Math.Clamp(x / width, 0, 1);
    }
}
