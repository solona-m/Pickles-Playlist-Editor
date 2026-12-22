using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// Zero-phase Kaiser-windowed sinc resampling of a whole interleaved buffer at any ratio. Output frame j sits exactly at
    /// input time j·inRate/outRate, so stems resampled there and back line up with the original sample for sample.
    /// Samples beyond the buffer count as silence.
    /// </summary>
    internal static class OfflineResampler
    {
        private const int ZeroCrossings = 24, TableRes = 512;
        private const double Beta = 8.6, Rolloff = 0.92;
        private static readonly float[] s_table = BuildTable();

        // Windowed sinc over x in [0, ZeroCrossings] zero crossings, sampled TableRes times per crossing.
        private static float[] BuildTable()
        {
            var t = new float[ZeroCrossings * TableRes + 2];
            double i0b = I0(Beta);
            for (int i = 0; i < t.Length; i++)
            {
                double x = i / (double)TableRes;
                double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
                double r = x / ZeroCrossings;
                double w = r >= 1 ? 0 : I0(Beta * Math.Sqrt(1 - r * r)) / i0b;
                t[i] = (float)(sinc * w);
            }
            return t;
        }

        private static double I0(double x)
        {
            double sum = 1, term = 1, q = x * x / 4;
            for (int k = 1; k < 50; k++)
            {
                term *= q / (k * k);
                sum += term;
                if (term < 1e-12 * sum) break;
            }
            return sum;
        }

        /// <summary>Frames of output for <paramref name="inFrames"/> input frames.</summary>
        public static int OutFrames(int inFrames, int inRate, int outRate) => (int)((long)inFrames * outRate / inRate);

        public static float[] Resample(ReadOnlySpan<float> input, int channels, int inRate, int outRate)
        {
            int inFrames = input.Length / channels;
            int outFrames = OutFrames(inFrames, inRate, outRate);
            var output = new float[outFrames * channels];
            if (inRate == outRate)
            {
                input.Slice(0, output.Length).CopyTo(output);
                return output;
            }
            double cutoff = Rolloff * Math.Min(inRate, outRate) / 2.0; // Hz
            double scale = 2 * cutoff / inRate;                      // crossings per input sample
            double half = ZeroCrossings / scale;                      // half-width in input samples
            var acc = new double[channels];
            for (int j = 0; j < outFrames; j++)
            {
                double pos = (double)j * inRate / outRate;
                int lo = Math.Max(0, (int)Math.Ceiling(pos - half)), hi = Math.Min(inFrames - 1, (int)Math.Floor(pos + half));
                Array.Clear(acc);
                for (int i = lo; i <= hi; i++)
                {
                    double x = Math.Abs(i - pos) * scale * TableRes;
                    int k = (int)x;
                    if (k >= s_table.Length - 1) continue;
                    double frac = x - k;
                    double h = s_table[k] + (s_table[k + 1] - s_table[k]) * frac;
                    int b = i * channels;
                    for (int c = 0; c < channels; c++) acc[c] += input[b + c] * h;
                }
                for (int c = 0; c < channels; c++) output[j * channels + c] = (float)(acc[c] * scale);
            }
            return output;
        }
    }
}
