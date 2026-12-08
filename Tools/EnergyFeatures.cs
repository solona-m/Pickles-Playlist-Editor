using System;
using System.Globalization;

namespace Pickles_Playlist_Editor.Tools
{
    internal enum EnergyCacheState { NotCached, Silent, Features }

    /// <summary>A cache lookup: not analysed yet, analysed and silent, or measured.</summary>
    internal readonly record struct EnergyCached(EnergyCacheState State, EnergyFeatures Features)
    {
        public bool IsDone => State != EnergyCacheState.NotCached;
        public static EnergyCached NotCached => default;
        public static EnergyCached Silent => new(EnergyCacheState.Silent, default);
        public static EnergyCached Of(EnergyFeatures? f) => f is { } v ? new(EnergyCacheState.Features, v) : Silent;
    }

    /// <summary>The six raw energy features of a song's body (definitions in EnergyAnalyzer and the README).</summary>
    internal readonly record struct EnergyFeatures(double Lufs, double OnsetsPerSec, double CentroidHz, double Punch, double LraLu, double CrestDb)
    {
        /// <summary>Bumped when a definition or constant changes; older cache entries then read as not cached.</summary>
        public const int Version = 1;

        private static string Prefix => "e" + Version.ToString(CultureInfo.InvariantCulture);

        public static string SilentText => Prefix + "|silent";

        public string Format() => string.Join("|", Prefix, F(Lufs), F(OnsetsPerSec), F(CentroidHz), F(Punch), F(LraLu), F(CrestDb));

        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        public static EnergyCached Parse(string? s)
        {
            if (string.IsNullOrEmpty(s)) return EnergyCached.NotCached;
            if (s == SilentText) return EnergyCached.Silent;
            var parts = s.Split('|');
            if (parts.Length != 7 || parts[0] != Prefix) return EnergyCached.NotCached;
            var v = new double[6];
            for (int i = 0; i < 6; i++)
                if (!double.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i]))
                    return EnergyCached.NotCached;
            return new EnergyCached(EnergyCacheState.Features, new EnergyFeatures(v[0], v[1], v[2], v[3], v[4], v[5]));
        }
    }

    /// <summary>The stretch of a song that is measured: the body, skipping intro and outro.</summary>
    internal static class EnergyBody
    {
        /// <summary>Under 30 s: the whole song. Otherwise 15%–85% of it, capped to the centred 120 s.</summary>
        public static (TimeSpan Start, TimeSpan End) Window(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero) return (TimeSpan.Zero, TimeSpan.Zero);
            if (duration < TimeSpan.FromSeconds(30)) return (TimeSpan.Zero, duration);
            var half = duration / 2;
            var start = Max(duration * 0.15, half - TimeSpan.FromSeconds(60));
            var end = Min(duration * 0.85, half + TimeSpan.FromSeconds(60));
            return (start, end);
        }

        private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
        private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    }
}
