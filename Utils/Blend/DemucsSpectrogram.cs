using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// HTDemucs' spectrogram as demucs 4.1.0 computes it (htdemucs.py _spec/_ispec, spec.py spectro/ispectro): torch.stft
    /// with n_fft 4096, hop 1024, periodic Hann, centre reflect padding and normalized=True, the Nyquist bin dropped and
    /// two frames cropped on each side. Complex values are kept as separate real and imaginary planes.
    /// </summary>
    internal static class DemucsSpectrogram
    {
        internal const int NFft = 4096, Hop = 1024, Bins = NFft / 2;
        private const int Log2 = 12;
        private static readonly double[] s_window = new double[NFft];
        private static readonly double[] s_cos = new double[NFft / 2], s_sin = new double[NFft / 2];
        private static readonly int[] s_rev = new int[NFft];
        private static readonly double s_norm = 1.0 / Math.Sqrt(NFft);

        static DemucsSpectrogram()
        {
            for (int i = 0; i < NFft; i++) s_window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / NFft);
            for (int i = 0; i < NFft / 2; i++)
            {
                s_cos[i] = Math.Cos(2 * Math.PI * i / NFft);
                s_sin[i] = Math.Sin(2 * Math.PI * i / NFft);
            }
            for (int i = 0; i < NFft; i++)
            {
                int r = 0;
                for (int b = 0; b < Log2; b++) r |= ((i >> b) & 1) << (Log2 - 1 - b);
                s_rev[i] = r;
            }
        }

        /// <summary>Frames of <see cref="Spec"/> for a signal of <paramref name="length"/> samples.</summary>
        public static int Frames(int length) => (length + Hop - 1) / Hop;

        /// <summary>
        /// demucs _spec of one channel: re/im planes [bin * frames + frame], bins 0..2047.
        /// </summary>
        public static void Spec(ReadOnlySpan<float> x, float[] re, float[] im)
        {
            int length = x.Length, le = Frames(length);
            const int pad = Hop / 2 * 3;
            // demucs pad1d(reflect) by (pad, pad + le·hop − L), then torch.stft's own centre reflect pad of n_fft/2.
            int inner = length + pad + pad + le * Hop - length;
            var padded = new double[inner + NFft];
            for (int i = 0; i < inner; i++) padded[NFft / 2 + i] = x[Reflect(i - pad, length)];
            for (int i = 0; i < NFft / 2; i++)
            {
                padded[NFft / 2 - 1 - i] = padded[NFft / 2 + 1 + i];
                padded[NFft / 2 + inner + i] = padded[NFft / 2 + inner - 2 - i];
            }
            var bre = new double[NFft];
            var bim = new double[NFft];
            for (int f = 0; f < le; f++)
            {
                int start = (f + 2) * Hop; // frames 2..2+le of the stft
                for (int n = 0; n < NFft; n++)
                {
                    int r = s_rev[n];
                    bre[r] = padded[start + n] * s_window[n];
                    bim[r] = 0;
                }
                Fft(bre, bim, inverse: false);
                for (int k = 0; k < Bins; k++)
                {
                    re[k * le + f] = (float)(bre[k] * s_norm);
                    im[k * le + f] = (float)(bim[k] * s_norm);
                }
            }
        }

        /// <summary>
        /// demucs _ispec of one channel back to <paramref name="output"/>.Length samples (the Nyquist bin is zero,
        /// two zero frames are added on each side, then torch.istft with the same window and normalisation).
        /// </summary>
        public static void Ispec(ReadOnlySpan<float> re, ReadOnlySpan<float> im, int le, Span<float> output)
        {
            int length = output.Length;
            const int pad = Hop / 2 * 3;
            int frames = le + 4;
            int full = NFft + Hop * (frames - 1);
            var acc = new double[full];
            var env = new double[full];
            var bre = new double[NFft];
            var bim = new double[NFft];
            for (int f = 0; f < frames; f++)
            {
                int src = f - 2;
                Array.Clear(bre);
                Array.Clear(bim);
                if (src >= 0 && src < le)
                {
                    // Hermitian spectrum; bin 0's imaginary part is ignored as irfft does.
                    for (int k = 0; k < Bins; k++)
                    {
                        double a = re[k * le + src], b = im[k * le + src];
                        if (k == 0) b = 0;
                        bre[s_rev[k]] = a;
                        bim[s_rev[k]] = b;
                        if (k > 0)
                        {
                            bre[s_rev[NFft - k]] = a;
                            bim[s_rev[NFft - k]] = -b;
                        }
                    }
                    Fft(bre, bim, inverse: true);
                }
                int off = f * Hop;
                for (int n = 0; n < NFft; n++)
                {
                    double w = s_window[n];
                    acc[off + n] += bre[n] / NFft * Math.Sqrt(NFft) * w; // irfft, then undo normalized=True
                    env[off + n] += w * w;
                }
            }
            // torch.istft(center=True, length=le_full) keeps [n_fft/2, n_fft/2 + le_full); demucs then keeps [pad, pad + length).
            int start = NFft / 2 + pad;
            for (int i = 0; i < length; i++)
            {
                int j = start + i;
                output[i] = j < full && env[j] > 1e-11 ? (float)(acc[j] / env[j]) : 0f;
            }
        }

        private static int Reflect(int i, int n)
        {
            if (n == 1) return 0;
            int period = 2 * (n - 1);
            i %= period;
            if (i < 0) i += period;
            return i < n ? i : period - i;
        }

        // In-place radix-2 FFT of bit-reversed input; no scaling.
        private static void Fft(double[] re, double[] im, bool inverse)
        {
            for (int size = 2; size <= NFft; size <<= 1)
            {
                int half = size >> 1, step = NFft / size;
                for (int s = 0; s < NFft; s += size)
                {
                    for (int j = 0; j < half; j++)
                    {
                        double c = s_cos[j * step], sn = inverse ? s_sin[j * step] : -s_sin[j * step];
                        int a = s + j, b = a + half;
                        double tr = re[b] * c - im[b] * sn, ti = re[b] * sn + im[b] * c;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                    }
                }
            }
        }
    }
}
