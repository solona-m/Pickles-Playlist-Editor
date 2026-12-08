using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Simplified BS.1770: K-weighting, 100 ms sub-blocks, gated 400 ms blocks. Stereo interleaved input.</summary>
    internal sealed class LoudnessMeter
    {
        private readonly Biquad[] _shelf = new Biquad[2], _hp = new Biquad[2];
        private readonly int _subBlockFrames;
        private readonly List<double> _subBlocks = new();
        private double _acc;
        private int _accFrames;
        private float _peak;

        public LoudnessMeter(int rate)
        {
            _subBlockFrames = rate / 10;
            for (int c = 0; c < 2; c++)
            {
                _shelf[c] = Biquad.KShelf(rate);
                _hp[c] = Biquad.KHighPass(rate);
            }
        }

        /// <summary>Mean square (summed over channels) of each completed 100 ms sub-block.</summary>
        public IReadOnlyList<double> SubBlocks => _subBlocks;

        public double SubBlockSec => 0.1;

        public void Add(ReadOnlySpan<float> stereo)
        {
            for (int i = 0; i + 1 < stereo.Length; i += 2)
            {
                float l = stereo[i], r = stereo[i + 1];
                float al = Math.Abs(l), ar = Math.Abs(r);
                if (al > _peak) _peak = al;
                if (ar > _peak) _peak = ar;
                double kl = _hp[0].Next(_shelf[0].Next(l));
                double kr = _hp[1].Next(_shelf[1].Next(r));
                _acc += kl * kl + kr * kr;
                if (++_accFrames == _subBlockFrames)
                {
                    _subBlocks.Add(_acc / _subBlockFrames);
                    _acc = 0;
                    _accFrames = 0;
                }
            }
        }

        public double SamplePeakDb => _peak > 0 ? 20 * Math.Log10(_peak) : double.NegativeInfinity;

        public double IntegratedLufs => Integrated(_subBlocks);

        internal static double Lufs(double meanSquare) => meanSquare > 0 ? -0.691 + 10 * Math.Log10(meanSquare) : double.NegativeInfinity;

        /// <summary>Loudness of the 3 s window ending at sub-block <paramref name="end"/> (inclusive).</summary>
        internal static double ShortTerm(IReadOnlyList<double> sub, int end)
        {
            int start = Math.Max(0, end - 29);
            double s = 0;
            for (int i = start; i <= end; i++) s += sub[i];
            return Lufs(s / (end - start + 1));
        }

        internal static double Integrated(IReadOnlyList<double> sub)
        {
            var blocks = new List<double>();
            for (int i = 0; i + 3 < sub.Count; i++)
                blocks.Add((sub[i] + sub[i + 1] + sub[i + 2] + sub[i + 3]) / 4);
            if (blocks.Count == 0 && sub.Count > 0)
            {
                double s = 0;
                foreach (var v in sub) s += v;
                blocks.Add(s / sub.Count);
            }
            double sum = 0; int n = 0;
            foreach (var b in blocks)
                if (Lufs(b) > -70) { sum += b; n++; }
            if (n == 0) return double.NegativeInfinity;
            double rel = Lufs(sum / n) - 10;
            sum = 0; n = 0;
            foreach (var b in blocks)
                if (Lufs(b) > -70 && Lufs(b) > rel) { sum += b; n++; }
            return n == 0 ? double.NegativeInfinity : Lufs(sum / n);
        }

        private struct Biquad
        {
            private double b0, b1, b2, a1, a2, x1, x2, y1, y2;

            public double Next(double x)
            {
                double y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = y;
                return y;
            }

            // libebur128's rate-independent K-weighting design.
            public static Biquad KShelf(int rate)
            {
                double f0 = 1681.974450955533, g = 3.999843853973347, q = 0.7071752369554196;
                double k = Math.Tan(Math.PI * f0 / rate), vh = Math.Pow(10, g / 20), vb = Math.Pow(vh, 0.4996667741545416);
                double a0 = 1 + k / q + k * k;
                return new Biquad
                {
                    b0 = (vh + vb * k / q + k * k) / a0,
                    b1 = 2 * (k * k - vh) / a0,
                    b2 = (vh - vb * k / q + k * k) / a0,
                    a1 = 2 * (k * k - 1) / a0,
                    a2 = (1 - k / q + k * k) / a0,
                };
            }

            public static Biquad KHighPass(int rate)
            {
                double f0 = 38.13547087602444, q = 0.5003270373238773;
                double k = Math.Tan(Math.PI * f0 / rate);
                double d = 1 + k / q + k * k;
                return new Biquad { b0 = 1, b1 = -2, b2 = 1, a1 = 2 * (k * k - 1) / d, a2 = (1 - k / q + k * k) / d };
            }
        }
    }
}
