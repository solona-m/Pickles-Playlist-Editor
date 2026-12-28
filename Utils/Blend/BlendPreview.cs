using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Pure helpers for the Blend pane: default name, name validation, length estimate.</summary>
    internal static class BlendPreview
    {
        internal const int MaxNameLength = 120; // keeps typical paths (mod folder + playlist folder + name + .scd) under 260
        // Songs imported by older versions end in 5 s of silence; newer ones estimate slightly short.
        internal const double ImportPaddingSec = 5;

        private static HashSet<string> Taken(IEnumerable<string> names) =>
            new(names.Select(n => Base(n ?? "")), StringComparer.OrdinalIgnoreCase);

        // BaseName until it stops changing: "X [JP] (128 BPM)" and "X [JP]" both come to "X".
        private static string Base(string name)
        {
            string s = OptionStatsNaming.BaseName(name).Trim();
            for (string next; (next = OptionStatsNaming.BaseName(s).Trim()) != s; ) s = next;
            return s;
        }

        public static string DefaultName(IEnumerable<string> blendsOptionNames)
        {
            var taken = Taken(blendsOptionNames);
            for (int i = 1; ; i++)
            {
                string name = $"Blend {i}";
                if (!taken.Contains(name)) return name;
            }
        }

        /// <summary>The songs' name ("Artist x Artist - Title x Title"), numbered if taken; "Blend N" if no song is readable.</summary>
        public static string DefaultName(IReadOnlyList<string> songNames, IEnumerable<string> blendsOptionNames)
        {
            var names = blendsOptionNames.ToList();
            var songs = songNames.Select(BlendAutoName.Parse).OfType<BlendSongName>().ToList();
            if (songs.Count == 0) return DefaultName(names);
            for (int i = 1; ; i++)
            {
                string suffix = i == 1 ? "" : $" {i}";
                string name = BlendAutoName.Fit(songs, MaxNameLength - suffix.Length) + suffix;
                var error = Validate(name, names);
                if (error == BlendNameError.None) return name;
                if (error != BlendNameError.Taken) return DefaultName(names);
            }
        }

        /// <summary>The box still holds the default (or nothing), so it may follow the queue.</summary>
        public static bool IsAutoName(string? current, string? lastAuto) =>
            string.IsNullOrWhiteSpace(current) || string.Equals(current, lastAuto, StringComparison.Ordinal);

        public static BlendNameError Validate(string? name, IEnumerable<string> blendsOptionNames)
        {
            if (string.IsNullOrWhiteSpace(name)) return BlendNameError.Empty;
            if (name.Length > MaxNameLength) return BlendNameError.TooLong;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return BlendNameError.Invalid;
            if (name.EndsWith('.') || name.EndsWith(' ')) return BlendNameError.TrailingDot;
            // Compared as the import will name it: stats parts and tags in the typed name don't make it new.
            string baseName = Base(name);
            if (baseName.Length == 0) return BlendNameError.Empty; // only stats parts or tags
            if (baseName.Equals("Off", StringComparison.OrdinalIgnoreCase) || baseName.Equals("Default", StringComparison.OrdinalIgnoreCase)
                || Taken(blendsOptionNames).Contains(baseName)) return BlendNameError.Taken;
            return BlendNameError.None;
        }

        /// <summary>The lengths a handover can pick besides the pane's default.</summary>
        internal static readonly int[] HandoverBars = { 8, 16, 32, 64 };

        /// <summary>Sum of song lengths (less import padding) minus the expected overlaps; null if any length is unknown.</summary>
        public static TimeSpan? EstimateLength(IReadOnlyList<TimeSpan?> durations, IReadOnlyList<int?> bpms, BlendOptions o, IReadOnlyList<int?>? pairBars = null)
        {
            if (durations.Count == 0 || durations.Any(d => d == null)) return null;
            double total = durations.Sum(d => Math.Max(0, d!.Value.TotalSeconds - ImportPaddingSec));
            for (int i = 0; i + 1 < durations.Count; i++)
            {
                double overlap = BlendPlanner.FallbackFadeSec;
                if (o.BeatMatch && bpms[i] is int a && a > 0 && bpms[i + 1] is int b && b > 0)
                    overlap = BlendPlanner.WithinBeatMatch(BlendPlanner.FoldTempo(a, b).Ratio)
                        ? (pairBars is { } pb && i < pb.Count ? pb[i] ?? o.Bars : o.Bars) * 4 * 60.0 / a
                        : BlendPlanner.CutRampSec; // a cut on the beat shares only the de-click ramp
                total -= overlap;
            }
            return TimeSpan.FromSeconds(Math.Max(0, total));
        }

        internal static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

        public static bool IsTooLong(TimeSpan? estimate) => estimate is { } e && e > BlendPlanner.MaxLength;
    }
}
