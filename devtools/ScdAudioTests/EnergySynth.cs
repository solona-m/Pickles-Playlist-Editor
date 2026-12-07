namespace ScdAudioTests;

/// <summary>Deterministic test signals for the energy analysis (own xorshift RNG, fixed seeds).</summary>
internal sealed class EnergySynth
{
    private uint _state;

    public EnergySynth(uint seed = 0x9E3779B9) => _state = seed == 0 ? 1u : seed;

    private uint Next()
    {
        uint x = _state;
        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
        return _state = x;
    }

    /// <summary>Uniform in [-1, 1).</summary>
    public double Uniform() => Next() / 2147483648.0 - 1.0;

    /// <summary>Approximately Gaussian (sum of 12 uniforms), unit variance.</summary>
    public double Gauss()
    {
        double s = 0;
        for (int i = 0; i < 12; i++) s += (Uniform() + 1) / 2;
        return s - 6;
    }

    public static double Db(double db) => Math.Pow(10, db / 20);

    public static float[] Silence(double seconds, int rate = 44100, int channels = 1) => new float[(int)(seconds * rate) * channels];

    public static float[] Sine(double hz, double seconds, double dbfs, int rate = 44100)
    {
        var a = Db(dbfs);
        var x = new float[(int)(seconds * rate)];
        for (int i = 0; i < x.Length; i++) x[i] = (float)(a * Math.Sin(2 * Math.PI * hz * i / rate));
        return x;
    }

    public float[] Noise(double seconds, double rmsDbfs, int rate = 44100)
    {
        var a = Db(rmsDbfs);
        var x = new float[(int)(seconds * rate)];
        for (int i = 0; i < x.Length; i++) x[i] = (float)Math.Clamp(a * Gauss(), -1, 1);
        return x;
    }

    /// <summary>Noise with a gentle low-pass (one-pole) for a darker, pink-like spectrum.</summary>
    public float[] DarkNoise(double seconds, double rmsDbfs, double pole = 0.97, int rate = 44100)
    {
        var raw = Noise(seconds, 0, rate);
        var y = new float[raw.Length];
        double s = 0, sq = 0;
        for (int i = 0; i < raw.Length; i++) { s = pole * s + (1 - pole) * raw[i]; y[i] = (float)s; sq += s * s; }
        double gain = Db(rmsDbfs) / Math.Sqrt(sq / y.Length);
        for (int i = 0; i < y.Length; i++) y[i] = (float)Math.Clamp(y[i] * gain, -1, 1);
        return y;
    }

    /// <summary>Short noise bursts (clicks) at <paramref name="perSecond"/>, each <paramref name="clickMs"/> long.</summary>
    public float[] Clicks(double perSecond, double seconds, double clickMs = 5, double dbfs = -3, int rate = 44100)
    {
        var x = new float[(int)(seconds * rate)];
        int len = (int)(clickMs / 1000 * rate);
        double period = rate / perSecond, a = Db(dbfs);
        for (double start = period / 2; start + len < x.Length; start += period)
        {
            int s = (int)start;
            for (int i = 0; i < len; i++)
            {
                double env = Math.Exp(-4.0 * i / len);
                x[s + i] = (float)Math.Clamp(a * env * Uniform(), -1, 1);
            }
        }
        return x;
    }

    /// <summary>Constant-amplitude 5 ms clicks, for crest factor (clicks fill 2% of samples at 4/s).</summary>
    public static float[] SquareClicks(double perSecond, double seconds, double clickMs = 5, int rate = 44100)
    {
        var x = new float[(int)(seconds * rate)];
        int len = (int)(clickMs / 1000 * rate);
        double period = rate / perSecond;
        for (double start = 0; start + len < x.Length; start += period)
            for (int i = 0; i < len; i++) x[(int)start + i] = 0.5f;
        return x;
    }

    /// <summary>A low sine switched on for <paramref name="onFraction"/> of each beat.</summary>
    public static float[] Pulses(double hz, double bpm, double seconds, double dbfs = -6, double onFraction = 0.3, int rate = 44100)
    {
        var x = new float[(int)(seconds * rate)];
        double beat = 60.0 / bpm * rate, a = Db(dbfs);
        for (int i = 0; i < x.Length; i++)
        {
            double phase = i % beat / beat;
            if (phase < onFraction) x[i] = (float)(a * Math.Sin(2 * Math.PI * hz * i / rate));
        }
        return x;
    }

    /// <summary>A signal whose gain alternates between two levels every <paramref name="segment"/> seconds.</summary>
    public static float[] Alternate(float[] source, double dbA, double dbB, double segment, int rate = 44100)
    {
        var y = new float[source.Length];
        int seg = (int)(segment * rate);
        for (int i = 0; i < y.Length; i++) y[i] = (float)(source[i] * Db(i / seg % 2 == 0 ? dbA : dbB));
        return y;
    }

    public static float[] Mix(params float[][] parts)
    {
        int n = parts.Max(p => p.Length);
        var y = new float[n];
        foreach (var p in parts) for (int i = 0; i < p.Length; i++) y[i] += p[i];
        return y;
    }

    public static float[] Stereo(float[] left, float[] right)
    {
        var y = new float[left.Length * 2];
        for (int i = 0; i < left.Length; i++) { y[2 * i] = left[i]; y[2 * i + 1] = i < right.Length ? right[i] : 0; }
        return y;
    }

    public static float[] Resample(float[] x, int from, int to)
    {
        var y = new float[(long)x.Length * to / from];
        for (int i = 0; i < y.Length; i++)
        {
            double pos = (double)i * from / to;
            int j = (int)pos;
            double t = pos - j;
            y[i] = (float)(x[Math.Min(j, x.Length - 1)] * (1 - t) + x[Math.Min(j + 1, x.Length - 1)] * t);
        }
        return y;
    }
}
