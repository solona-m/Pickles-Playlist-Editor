using NAudio.Dsp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>
    /// Streams interleaved PCM and measures the six energy features: BS.1770 loudness, spectral-flux onsets per second,
    /// spectral centroid, 40–150 Hz punch, loudness range and crest factor. Constants are documented in the README.
    /// </summary>
    internal sealed class EnergyAnalyzer
    {
        private const double AbsGate = -70.0;
        private const int HistBins = 4096;
        private const double QuietRms = 0.001; // -60 dBFS

        private readonly int _channels, _rate;
        private readonly Biquad[] _shelf, _highPass;
        private readonly double _channelGain;                 // mono counts as dual-mono

        // Loudness: one power value per 100 ms sub-block.
        private readonly int _subLen;
        private int _subFill;
        private double _subSum;
        private readonly List<double> _subPowers = new();

        // Crest.
        private readonly long[] _hist = new long[HistBins];
        private double _sumSq, _peak;

        // STFT.
        private readonly int _n, _hop, _binLo, _binHi, _cLo, _cHi;
        private readonly float[] _ring, _window;
        private int _ringFill;
        private readonly Complex[] _fft;
        private readonly int _m;
        private double[]? _prevY;
        private readonly List<double> _flux = new();
        private double _centroidWeighted, _centroidWeight;

        // Punch.
        private readonly Biquad _bandHp, _bandLp;
        private readonly int _envSub;
        private int _envFill;
        private double _envBand, _envFull, _bandTotal, _fullTotal;
        private readonly Queue<(double Band, double Full)> _envWindow = new();
        private readonly List<double> _env = new();

        public long Frames { get; private set; }

        public EnergyAnalyzer(int channels, int sampleRate)
        {
            if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
            if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
            _channels = channels;
            _rate = sampleRate;
            _channelGain = channels == 1 ? 2.0 : 1.0;
            _shelf = new Biquad[channels];
            _highPass = new Biquad[channels];
            for (int c = 0; c < channels; c++) { _shelf[c] = Biquad.KShelf(sampleRate); _highPass[c] = Biquad.KHighPass(sampleRate); }
            _subLen = (int)Math.Round(sampleRate * 0.1);

            _n = sampleRate > 50000 ? 2048 : 1024;
            _hop = _n / 2;
            _m = (int)Math.Round(Math.Log2(_n));
            _ring = new float[_n];
            _fft = new Complex[_n];
            _window = new float[_n];
            for (int i = 0; i < _n; i++) _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (_n - 1)));
            double binHz = (double)sampleRate / _n;
            double top = Math.Min(16000.0, sampleRate / 2.0);
            _binLo = Math.Max(1, (int)Math.Ceiling(30 / binHz));
            _binHi = Math.Min(_n / 2, (int)Math.Floor(top / binHz));
            _cLo = Math.Max(1, (int)Math.Ceiling(20 / binHz));
            _cHi = _binHi;

            _bandHp = Biquad.HighPass(sampleRate, 40, 0.7071);
            _bandLp = Biquad.LowPass(sampleRate, 150, 0.7071);
            _envSub = Math.Max(1, (int)Math.Round(sampleRate * 0.01));
        }

        public void Add(ReadOnlySpan<float> interleaved)
        {
            int frames = interleaved.Length / _channels;
            for (int f = 0; f < frames; f++)
            {
                double mono = 0, kSum = 0;
                for (int c = 0; c < _channels; c++)
                {
                    double x = interleaved[f * _channels + c];
                    if (!double.IsFinite(x)) x = 0;
                    mono += x;
                    double y = _highPass[c].Process(_shelf[c].Process(x));
                    kSum += y * y;
                }
                mono /= _channels;
                AddLoudness(kSum * _channelGain);
                AddCrest(mono);
                AddPunch(mono);
                AddStft((float)mono);
                Frames++;
            }
        }

        private void AddLoudness(double power)
        {
            _subSum += power;
            if (++_subFill < _subLen) return;
            _subPowers.Add(_subSum / _subLen);
            _subSum = 0;
            _subFill = 0;
        }

        private void AddCrest(double x)
        {
            double a = Math.Abs(x);
            _sumSq += x * x;
            if (a > _peak) _peak = a;
            int bin = (int)(Math.Min(a, 1.0) * (HistBins - 1));
            _hist[bin]++;
        }

        private void AddPunch(double x)
        {
            double b = _bandLp.Process(_bandHp.Process(x));
            _envBand += b * b;
            _envFull += x * x;
            if (++_envFill < _envSub) return;
            _bandTotal += _envBand;
            _fullTotal += _envFull;
            _envWindow.Enqueue((_envBand, _envFull));
            if (_envWindow.Count > 5) _envWindow.Dequeue();
            if (_envWindow.Count == 5)
            {
                double band = 0, full = 0;
                foreach (var (bb, ff) in _envWindow) { band += bb; full += ff; }
                int n = 5 * _envSub;
                if (Math.Sqrt(full / n) >= QuietRms) _env.Add(Math.Sqrt(band / n));
            }
            _envBand = _envFull = 0;
            _envFill = 0;
        }

        private void AddStft(float x)
        {
            _ring[_ringFill++] = x;
            if (_ringFill < _n) return;
            Frame();
            Array.Copy(_ring, _hop, _ring, 0, _n - _hop);
            _ringFill = _n - _hop;
        }

        private void Frame()
        {
            double sq = 0;
            for (int i = 0; i < _n; i++)
            {
                sq += _ring[i] * _ring[i];
                _fft[i].X = _ring[i] * _window[i];
                _fft[i].Y = 0;
            }
            // NAudio's FFT divides by N; magnitudes are scaled back so the onset formula sees raw |X|.
            FastFourierTransform.FFT(true, _m, _fft);
            var y = new double[_binHi - _binLo + 1];
            double num = 0, den = 0;
            for (int k = Math.Min(_binLo, _cLo); k <= _binHi; k++)
            {
                double mag = Math.Sqrt(_fft[k].X * _fft[k].X + _fft[k].Y * _fft[k].Y) * _n;
                if (k >= _binLo) y[k - _binLo] = Math.Log(1 + 100 * mag / (_n / 2.0));
                if (k >= _cLo && k <= _cHi) { num += k * mag; den += mag; }
            }
            double flux = 0;
            if (_prevY != null)
                for (int i = 0; i < y.Length; i++) flux += Math.Max(0, y[i] - _prevY[i]);
            _flux.Add(flux);
            _prevY = y;

            double power = sq / _n;
            if (Math.Sqrt(power) >= QuietRms && den > 0)
            {
                _centroidWeighted += power * (num / den) * _rate / _n;
                _centroidWeight += power;
            }
        }

        /// <summary>The features, or null when no 400 ms block passes the -70 LUFS gate (Silent).</summary>
        public EnergyFeatures? Finish()
        {
            if (Frames == 0) throw new InvalidOperationException("no audio decoded");
            var blocks = Windows(4, 1);
            double? lufs = Gated(blocks, -10.0, out _);
            if (lufs == null) return null;
            double seconds = (double)Frames / _rate;
            var f = new EnergyFeatures(lufs.Value, Onsets() / seconds, Centroid(), Punch(), Lra(), Crest());
            // A corrupt decode can overflow; never cache or rank a NaN.
            if (!new[] { f.Lufs, f.OnsetsPerSec, f.CentroidHz, f.Punch, f.LraLu, f.CrestDb }.All(double.IsFinite))
                throw new InvalidDataException("energy features not finite");
            return f;
        }

        public static EnergyFeatures? Analyze(float[] interleaved, int channels, int sampleRate)
        {
            var a = new EnergyAnalyzer(channels, sampleRate);
            a.Add(interleaved);
            return a.Finish();
        }

        private List<double> Windows(int len, int step)
        {
            var w = new List<double>();
            for (int i = 0; i + len <= _subPowers.Count; i += step)
            {
                double s = 0;
                for (int j = 0; j < len; j++) s += _subPowers[i + j];
                w.Add(s / len);
            }
            return w;
        }

        private static double Loud(double power) => -0.691 + 10 * Math.Log10(power);

        /// <summary>Gated loudness (absolute -70, then <paramref name="relative"/> LU below the abs-gated mean).</summary>
        private static double? Gated(List<double> powers, double relative, out List<double> kept)
        {
            kept = new List<double>();
            var abs = powers.FindAll(p => p > 0 && Loud(p) > AbsGate);
            if (abs.Count == 0) return null;
            double mean = 0;
            foreach (var p in abs) mean += p;
            mean /= abs.Count;
            double gate = Loud(mean) + relative;
            double sum = 0;
            foreach (var p in abs)
                if (Loud(p) > gate) { kept.Add(p); sum += p; }
            return kept.Count == 0 ? null : Loud(sum / kept.Count);
        }

        private double Lra()
        {
            var st = Windows(30, 10);
            if (Gated(st, -20.0, out var kept) == null || kept.Count < 2) return 0;
            var loud = kept.ConvertAll(Loud);
            loud.Sort();
            return Percentile(loud, 0.95) - Percentile(loud, 0.10);
        }

        private int Onsets()
        {
            int n = _flux.Count;
            if (n == 0) return 0;
            double delta = 0.01 * (_binHi - _binLo + 1);
            int minGap = (int)Math.Ceiling(0.05 * _rate / _hop);
            int count = 0, last = int.MinValue / 2;
            for (int t = 0; t < n; t++)
            {
                double v = _flux[t];
                if (v <= 0) continue;
                bool isMax = true;
                for (int j = Math.Max(0, t - 3); j <= Math.Min(n - 1, t + 3) && isMax; j++)
                    if (_flux[j] > v || (_flux[j] == v && j < t)) isMax = false;
                if (!isMax) continue;
                int lo = Math.Max(0, t - 16), hi = Math.Min(n - 1, t + 16);
                double mean = 0;
                for (int j = lo; j <= hi; j++) mean += _flux[j];
                mean /= hi - lo + 1;
                if (v <= 1.5 * mean + delta || t - last < minGap) continue;
                count++;
                last = t;
            }
            return count;
        }

        private double Centroid() => _centroidWeight > 0 ? _centroidWeighted / _centroidWeight : 0;

        private double Punch()
        {
            if (_fullTotal <= 0 || _env.Count == 0) return 0;
            double share = _bandTotal / _fullTotal;
            var e = new List<double>(_env);
            e.Sort();
            double p90 = Percentile(e, 0.90), p10 = Percentile(e, 0.10);
            return p90 <= 0 ? 0 : share * (p90 - p10) / p90;
        }

        private double Crest()
        {
            if (Frames == 0 || _sumSq <= 0) return 0;
            double rms = Math.Sqrt(_sumSq / Frames);
            long target = (long)Math.Ceiling(0.999 * Frames), seen = 0;
            int bin = 0;
            for (; bin < HistBins; bin++) { seen += _hist[bin]; if (seen >= target) break; }
            double p = bin == 0 ? _peak : (bin + 0.5) / (HistBins - 1);
            return p <= 0 ? 0 : 20 * Math.Log10(p / rms);
        }

        private static double Percentile(List<double> sorted, double q)
        {
            if (sorted.Count == 0) return 0;
            double pos = q * (sorted.Count - 1);
            int i = (int)Math.Floor(pos);
            int j = Math.Min(sorted.Count - 1, i + 1);
            return sorted[i] + (sorted[j] - sorted[i]) * (pos - i);
        }

        /// <summary>A direct-form-I biquad in doubles.</summary>
        private sealed class Biquad
        {
            private readonly double _b0, _b1, _b2, _a1, _a2;
            private double _x1, _x2, _y1, _y2;

            private Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
            { _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0; _a1 = a1 / a0; _a2 = a2 / a0; }

            public double Process(double x)
            {
                double y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
                _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
                return y;
            }

            // BS.1770 K-weighting for any rate, as in libebur128.
            public static Biquad KShelf(int rate)
            {
                double f0 = 1681.974450955533, g = 3.999843853973347, q = 0.7071752369554196;
                double k = Math.Tan(Math.PI * f0 / rate), vh = Math.Pow(10, g / 20), vb = Math.Pow(vh, 0.4996667741545416);
                double a0 = 1 + k / q + k * k;
                return new Biquad(vh + vb * k / q + k * k, 2 * (k * k - vh), vh - vb * k / q + k * k, a0, 2 * (k * k - 1), 1 - k / q + k * k);
            }

            public static Biquad KHighPass(int rate)
            {
                double f0 = 38.13547087602444, q = 0.5003270373238773;
                double k = Math.Tan(Math.PI * f0 / rate);
                return new Biquad(1, -2, 1, 1 + k / q + k * k, 2 * (k * k - 1), 1 - k / q + k * k);
            }

            public static Biquad LowPass(int rate, double f0, double q)
            {
                double w = 2 * Math.PI * f0 / rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
                return new Biquad((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
            }

            public static Biquad HighPass(int rate, double f0, double q)
            {
                double w = 2 * Math.PI * f0 / rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
                return new Biquad((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
            }
        }
    }
}
