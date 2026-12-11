using System.Text.Json;

namespace ScdAudioTests;

/// <summary>The synthetic signal of devtools/aiscan/make_stems_reference.py, rebuilt exactly, and its reference values.</summary>
internal static class StemsSynth
{
    public const int Rate = 44100;

    /// <summary>Interleaved stereo float32, the same formula as the Python script (double, then float).</summary>
    public static float[] Fixture(int frames)
    {
        var x = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)Rate, tb = t % 0.5, to = (t + 0.25) % 0.5;
            double kick = 0.5 * Math.Exp(-30.0 * tb) * Math.Sin(2 * Math.PI * 55.0 * tb);
            double tick = 0.15 * Math.Exp(-200.0 * to) * Math.Sin(2 * Math.PI * 3000.0 * to);
            double bass = 0.2 * Math.Sin(2 * Math.PI * 110.0 * t);
            double pad = 0.08 * (Math.Sin(2 * Math.PI * 261.63 * t) + Math.Sin(2 * Math.PI * 329.63 * t) + Math.Sin(2 * Math.PI * 392.0 * t));
            double voice = 0.15 * Math.Sin(2 * Math.PI * 700.0 * t + 4.0 * Math.Sin(2 * Math.PI * 5.0 * t)) * (0.5 + 0.5 * Math.Sin(2 * Math.PI * 0.25 * t));
            x[i * 2] = (float)(kick + tick + bass + pad + voice);
            x[i * 2 + 1] = (float)(kick + tick + bass + 1.2 * pad + 0.6 * voice);
        }
        return x;
    }

    public static float[] Channel(float[] stereo, int c)
    {
        var o = new float[stereo.Length / 2];
        for (int i = 0; i < o.Length; i++) o[i] = stereo[i * 2 + c];
        return o;
    }

    private static readonly Lazy<JsonElement> s_ref = new(() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(RuntimeTargetTests.RepoRoot(), "devtools", "ScdAudioTests", "Fixtures", "stems", "reference.json"))).RootElement);

    public static JsonElement Reference => s_ref.Value;
}
