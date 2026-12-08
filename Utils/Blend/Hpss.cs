using NAudio.Dsp;
using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// Streaming harmonic/percussive split of stereo audio (median filtering, soft mask), one hop in and one
    /// percussive hop out. One mask from the power of both channels is applied to each, so the stereo image holds.
    /// </summary>
    internal sealed class Hpss
    {
        internal const int FftSize = 2048, Hop = 512, TimeKernel = 17, FreqKernel = 17;
        internal const int DelayHops = 11, DelayFrames = DelayHops * Hop;
        internal const int WarmupFrames = FftSize + TimeKernel / 2 * Hop;
        private const int Bins = FftSize / 2 + 1, Log2 = 11;
        private const float OlaNorm = 1f / 1.5f; // periodic Hann² summed at 75 % overlap

        private readonly float[] _win = new float[FftSize];
        private readonly float[] _inL = new float[FftSize], _inR = new float[FftSize];
        private readonly Complex[][] _spec = new Complex[TimeKernel][]; // L + iR spectra, by push index
        private readonly float[][] _pow = new float[TimeKernel][];      // |L|² + |R|² per bin, by push index
        private readonly float[] _sel = new float[Math.Max(TimeKernel, FreqKernel)];
        private readonly float[] _mask = new float[Bins];
        private readonly float[] _olaL = new float[FftSize], _olaR = new float[FftSize];
        private readonly float[] _out = new float[Hop * 2];
        private long _pushed;
        private bool _ready;

        public Hpss()
        {
            for (int i = 0; i < FftSize; i++) _win[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FftSize));
            for (int f = 0; f < TimeKernel; f++)
            {
                _spec[f] = new Complex[FftSize];
                _pow[f] = new float[Bins];
            }
        }

        public void Reset()
        {
            Array.Clear(_inL);
            Array.Clear(_inR);
            Array.Clear(_olaL);
            Array.Clear(_olaR);
            for (int f = 0; f < TimeKernel; f++)
            {
                Array.Clear(_spec[f]);
                Array.Clear(_pow[f]);
            }
            _pushed = 0;
            _ready = false;
        }

        /// <summary>Takes exactly <see cref="Hop"/> interleaved stereo frames.</summary>
        public void Push(ReadOnlySpan<float> stereoHop)
        {
            if (stereoHop.Length != Hop * 2) throw new ArgumentException("one hop of stereo frames", nameof(stereoHop));
            Array.Copy(_inL, Hop, _inL, 0, FftSize - Hop);
            Array.Copy(_inR, Hop, _inR, 0, FftSize - Hop);
            for (int i = 0; i < Hop; i++)
            {
                _inL[FftSize - Hop + i] = stereoHop[i * 2];
                _inR[FftSize - Hop + i] = stereoHop[i * 2 + 1];
            }

            // Both channels in one transform: z = L + iR.
            int slot = (int)(_pushed % TimeKernel);
            var z = _spec[slot];
            for (int i = 0; i < FftSize; i++)
            {
                z[i].X = _inL[i] * _win[i];
                z[i].Y = _inR[i] * _win[i];
            }
            FastFourierTransform.FFT(true, Log2, z);
            var pow = _pow[slot];
            for (int k = 0; k < Bins; k++)
            {
                var a = z[k];
                var b = z[(FftSize - k) & (FftSize - 1)];
                pow[k] = a.X * a.X + a.Y * a.Y + b.X * b.X + b.Y * b.Y; // 2(|L|² + |R|²)
            }
            _pushed++;

            // The window pushed TimeKernel/2 hops ago now has its full time context.
            Synthesize((int)((_pushed - 1 - TimeKernel / 2 + TimeKernel) % TimeKernel));
            _ready = _pushed > DelayHops;
            for (int i = 0; i < Hop; i++)
            {
                _out[i * 2] = _olaL[i];
                _out[i * 2 + 1] = _olaR[i];
            }
            Array.Copy(_olaL, Hop, _olaL, 0, FftSize - Hop);
            Array.Copy(_olaR, Hop, _olaR, 0, FftSize - Hop);
            Array.Clear(_olaL, FftSize - Hop, Hop);
            Array.Clear(_olaR, FftSize - Hop, Hop);
        }

        /// <summary>The percussive hop for the input hop pushed <see cref="DelayHops"/> pushes before the last one.</summary>
        public bool TryPop(Span<float> percussiveHop)
        {
            if (!_ready) return false;
            _out.AsSpan().CopyTo(percussiveHop);
            _ready = false;
            return true;
        }

        private void Synthesize(int target)
        {
            var tp = _pow[target];
            for (int k = 0; k < Bins; k++)
            {
                for (int f = 0; f < TimeKernel; f++) _sel[f] = _pow[f][k];
                float h = Select(_sel, TimeKernel);
                for (int d = 0; d < FreqKernel; d++)
                {
                    int b = k + d - FreqKernel / 2;
                    _sel[d] = b < 0 || b >= Bins ? 0f : tp[b]; // zero-padded edges
                }
                float p = Select(_sel, FreqKernel);
                _mask[k] = (float)(p / ((double)p + h + 1e-12));
            }

            var z = _spec[target];
            for (int i = 0; i < FftSize; i++)
            {
                float m = _mask[i <= FftSize / 2 ? i : FftSize - i];
                z[i].X *= m;
                z[i].Y *= m;
            }
            FastFourierTransform.FFT(false, Log2, z);
            for (int i = 0; i < FftSize; i++)
            {
                float w = _win[i] * OlaNorm;
                _olaL[i] += z[i].X * w;
                _olaR[i] += z[i].Y * w;
            }
        }

        // Median of the first n values (n odd), reordering them.
        private static float Select(float[] a, int n)
        {
            int k = n / 2, lo = 0, hi = n - 1;
            while (lo < hi)
            {
                float pivot = a[(lo + hi) >> 1];
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (a[i] < pivot) i++;
                    while (a[j] > pivot) j--;
                    if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
                }
                if (k <= j) hi = j;
                else if (k >= i) lo = i;
                else break;
            }
            return a[k];
        }
    }
}
