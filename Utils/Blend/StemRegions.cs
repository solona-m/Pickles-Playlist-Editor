using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// The source spans a stems transition reads with partial weights: wherever a side's drum, bass or vocal gain
    /// differs from its "other" gain, mapped through the beat grid and widened for the stretcher's preroll, the splice
    /// search and drift, plus each echo's send beat. Outside them the stems' coefficients are exactly 0.
    /// </summary>
    internal static class StemRegions
    {
        internal const double PadSec = 1.0;
        private const int Step = 16;

        /// <summary>Source frames [AFrom, ATo) and [BFrom, BTo); an empty side has From == To.</summary>
        public static (long AFrom, long ATo, long BFrom, long BTo) For(TransitionPlan t, int rate, StemWeights w)
        {
            long aLo = long.MaxValue, aHi = long.MinValue, bLo = long.MaxValue, bHi = long.MinValue;
            for (long i = 0; i < t.OutFrames; i += Step)
            {
                var (a, b) = w.At(i);
                if (!a.Uniform) { aLo = Math.Min(aLo, i); aHi = Math.Max(aHi, i); }
                if (!b.Uniform) { bLo = Math.Min(bLo, i); bHi = Math.Max(bHi, i); }
            }
            long pad = (long)Math.Ceiling((TempoStretcher.PrerollSec + BlendRenderer.SpliceSearchSec + PadSec) * rate);
            double beatA = 60.0 / t.TempoFrom * rate, beatB = 60.0 / t.TempoTo * rate;
            (long, long) Span(long lo, long hi, long start, double beat)
            {
                if (lo > hi) return (start, start);
                long from = (long)Math.Floor(start + Beats(t, lo - Step) * beat) - pad;
                long to = (long)Math.Ceiling(start + Beats(t, hi + Step) * beat) + pad;
                return (from, to);
            }
            var (af, at) = Span(aLo, aHi, t.ASrcStart, beatA);
            foreach (var (_, c) in w.Echoes)
            {
                // an echo's send is A's beat before the cut (the extra beat for a cut at the start), uniform gains or not
                long from = (long)Math.Floor(t.ASrcStart + (c - 1) * beatA) - pad, to = (long)Math.Ceiling(t.ASrcStart + c * beatA) + pad;
                if (af == at) (af, at) = (from, to);
                else (af, at) = (Math.Min(af, from), Math.Max(at, to));
            }
            var (bf, bt) = Span(bLo, bHi, t.BSrcStart, beatB);
            return (af, at, bf, bt);
        }

        // Output frame of the transition as a fractional beat index.
        private static double Beats(TransitionPlan t, long i)
        {
            var off = t.BeatOutOffsets;
            int n = off.Count - 1;
            i = Math.Clamp(i, 0, off[n]);
            int k = 0;
            while (k < n - 1 && off[k + 1] <= i) k++;
            return k + (i - off[k]) / (double)Math.Max(1, off[k + 1] - off[k]);
        }
    }

    /// <summary>
    /// A song plus its stems as 8 channels for one stretcher: [full, drums, bass, vocals] (L, R each), stems scaled by
    /// <see cref="PercussiveSource.PScale"/> so the full signal drives the splices. Stems are zero outside their file.
    /// Doesn't own the inner source.
    /// </summary>
    internal sealed class StemSource : IStretchSource, IDisposable
    {
        private readonly AudioSource _inner;
        private readonly StemFile.Reader? _stems;
        private float[] _x = Array.Empty<float>(), _s = Array.Empty<float>();

        public StemSource(AudioSource inner, string? stemFile, long stemFrom)
        {
            _inner = inner;
            _stems = stemFile != null ? new StemFile.Reader(stemFile, stemFrom) : null;
        }

        public int Channels => 8;
        public long Position => _inner.Position;
        public bool Ended => _inner.Ended;

        public int ReadAt(long fromFrame, Span<float> frames)
        {
            int n = frames.Length / 8;
            if (_x.Length < n * 2) _x = new float[n * 2];
            if (_s.Length < n * 6) _s = new float[n * 6];
            var x = _x.AsSpan(0, n * 2);
            var s = _s.AsSpan(0, n * 6);
            int real = _inner.ReadAt(fromFrame, x);
            if (_stems != null) _stems.Read(fromFrame, s);
            else s.Clear();
            for (int i = 0; i < n; i++)
            {
                frames[i * 8] = x[i * 2];
                frames[i * 8 + 1] = x[i * 2 + 1];
                for (int c = 0; c < 6; c++) frames[i * 8 + 2 + c] = s[i * 6 + c] * PercussiveSource.PScale;
            }
            return real;
        }

        public void Dispose() => _stems?.Dispose();
    }
}
