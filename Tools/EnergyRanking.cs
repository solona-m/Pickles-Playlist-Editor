using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    internal enum EnergyComponent { Loudness, BeatDensity, Brightness, LowEndPunch, LoudnessRange, Crest, Bpm }

    internal sealed record EnergySample(string Id, EnergyFeatures Features, int? Bpm);

    /// <summary>
    /// Ranks measured songs against each other: a tolerant percentile per component, a fixed weighted sum, then deciles
    /// of that sum (E1 = lowest tenth, E10 = top tenth).
    /// </summary>
    internal sealed class EnergyRanking
    {
        public const int MinLibrary = 10;
        public const double MinCoverage = 0.9;

        /// <summary>Weights in the stated order; Relative means the tolerance is a fraction of the value.</summary>
        public static IReadOnlyList<(EnergyComponent Component, double Weight, double Tolerance, bool Relative)> Components { get; } = new[]
        {
            (EnergyComponent.Loudness, 0.30, 0.5, false),
            (EnergyComponent.BeatDensity, 0.25, 0.1, false),
            (EnergyComponent.Brightness, 0.17, 0.02, true),
            (EnergyComponent.LowEndPunch, 0.13, 0.01, false),
            (EnergyComponent.LoudnessRange, 0.05, 0.5, false),
            (EnergyComponent.Crest, 0.05, 0.5, false),
            (EnergyComponent.Bpm, 0.05, 1.0, false),
        };

        /// <summary>A flatter song (smaller range, lower crest) counts as more energetic.</summary>
        public static bool Inverted(EnergyComponent c) => c is EnergyComponent.LoudnessRange or EnergyComponent.Crest;

        private readonly Dictionary<string, double> _composite;
        private readonly Dictionary<string, int> _score;

        public int Count => _composite.Count;

        private EnergyRanking(Dictionary<string, double> composite, Dictionary<string, int> score)
        {
            _composite = composite;
            _score = score;
        }

        public static EnergyRanking Build(IEnumerable<EnergySample> library)
        {
            var songs = new List<EnergySample>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in library)
                if (s != null && seen.Add(s.Id)) songs.Add(s);

            var composite = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var s in songs) composite[s.Id] = 0;
            foreach (var (component, weight, tolerance, relative) in Components)
            {
                var values = songs.Select(s => Value(component, s)).ToList();
                var known = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
                for (int i = 0; i < songs.Count; i++)
                {
                    double p = values[i] is { } v ? Percentile(known, v, relative ? Math.Abs(v) * tolerance : tolerance) : 0.5;
                    if (Inverted(component)) p = 1 - p;
                    composite[songs[i].Id] += weight * p;
                }
            }

            var score = new Dictionary<string, int>(StringComparer.Ordinal);
            var all = composite.Values.ToArray();
            foreach (var (id, c) in composite)
            {
                double q = Percentile(all, c, 1e-9);
                score[id] = Math.Clamp((int)Math.Floor(q * 10) + 1, 1, 10);
            }
            return new EnergyRanking(composite, score);
        }

        /// <summary>The weighted sum for a ranked song at any library size; null for an unknown id.</summary>
        public double? CompositeOf(string id) => _composite.TryGetValue(id, out var c) ? c : null;

        /// <summary>1–10, or null below <see cref="MinLibrary"/> songs or for an unknown id.</summary>
        public int? ScoreOf(string id) => Count >= MinLibrary && _score.TryGetValue(id, out var s) ? s : null;

        private static double? Value(EnergyComponent c, EnergySample s) => c switch
        {
            EnergyComponent.Loudness => s.Features.Lufs,
            EnergyComponent.BeatDensity => s.Features.OnsetsPerSec,
            EnergyComponent.Brightness => s.Features.CentroidHz,
            EnergyComponent.LowEndPunch => s.Features.Punch,
            EnergyComponent.LoudnessRange => s.Features.LraLu,
            EnergyComponent.Crest => s.Features.CrestDb,
            EnergyComponent.Bpm => s.Bpm is > 0 ? s.Bpm : null,
            _ => null,
        };

        /// <summary>(below x − τ + half of those within τ) / N; values within τ tie.</summary>
        internal static double Percentile(double[] values, double x, double tolerance)
        {
            if (values.Length == 0) return 0.5;
            int below = 0, near = 0;
            foreach (var v in values)
            {
                if (v < x - tolerance) below++;
                else if (Math.Abs(v - x) <= tolerance) near++;
            }
            return (below + 0.5 * near) / values.Length;
        }
    }
}
