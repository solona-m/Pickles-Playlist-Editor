using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Utils
{
    internal static class OptionStatsNaming
    {
        private static readonly Regex DurationSuffixPattern = new(@" \(\d{2}:\d{2}:\d{2}\)$");
        // A trailing energy tag ("[E7]") is never a key.
        private static readonly Regex KeySuffixPattern = new(@" \[(?![Ee](?:10|[1-9])\])[^\[\]]+\]$");
        internal static readonly Regex EnergyTagAnywhere = new(@"\[[Ee](10|[1-9])\]");
        private static readonly Regex TrailingEnergyTag = new(@" \[[Ee](?:10|[1-9])\]$");
        private static readonly Regex BpmSuffixPattern = new(@" \(\d+ BPM\)$");

        internal static string StripSuffix(string name)
        {
            name = DurationSuffixPattern.Replace(name ?? "", "");
            name = KeySuffixPattern.Replace(name, "");
            name = BpmSuffixPattern.Replace(name, "");
            return name;
        }

        // Only real stats count: a trailing "[Remix]" is part of the name, not a key.
        private static bool EndsWithStat(string s) =>
            DurationSuffixPattern.IsMatch(s) || BpmSuffixPattern.IsMatch(s)
            || (KeySuffixPattern.Match(s) is { Success: true } m && Pickles_Playlist_Editor.Tools.StatsNameParts.IsKeyBracket(m.Value[2..^1]));

        /// <summary>Like BaseName, but a trailing bracket goes only when it reads as a key: "Song [Remix]" stays itself.</summary>
        internal static string StatsBaseName(string name)
        {
            string s = DurationSuffixPattern.Replace(MoveTypedTag(name), "");
            if (KeySuffixPattern.Match(s) is { Success: true } m && Pickles_Playlist_Editor.Tools.StatsNameParts.IsKeyBracket(m.Value[2..^1])) s = s[..m.Index];
            s = BpmSuffixPattern.Replace(s, "");
            return TrailingEnergyTag.Replace(s, "").TrimEnd();
        }

        /// <summary>The name without stats or a trailing energy tag: what file names and de-duplication use.</summary>
        internal static string BaseName(string name) => TrailingEnergyTag.Replace(StripSuffix(MoveTypedTag(name)), "").TrimEnd();

        /// <summary>A tag typed after the stats ("Song (128 BPM) [E7]") moved to its place before them; other names unchanged.</summary>
        internal static string MoveTypedTag(string? name)
        {
            name ??= "";
            var tail = TrailingEnergyTag.Match(name);
            if (!tail.Success || !EndsWithStat(name[..tail.Index])) return name;
            string head = name[..tail.Index], b = StripSuffix(head);
            return b + tail.Value + head[b.Length..];
        }

        /// <summary>An energy tag anywhere in <paramref name="text"/> (hand-placed ones included).</summary>
        internal static bool HasEnergy(string? text) => text != null && EnergyTagAnywhere.IsMatch(text);

        /// <summary>The number in the last energy tag in the name (the trailing one when there is one, which Re-rank rewrites and Cue-cumber reads), or null; agrees with HasEnergy.</summary>
        internal static int? EnergyOf(string? text)
        {
            if (text == null) return null;
            var all = EnergyTagAnywhere.Matches(text);
            return all.Count == 0 ? null : int.Parse(all[^1].Groups[1].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Which parts of the stats a name carries. Each getter on Settings opens the registry, so
        /// passes over the whole library read them once and hand the result down.
        /// </summary>
        internal readonly record struct Parts(bool Bpm, bool Key, bool Camelot, bool Length, bool Energy = true)
        {
            internal static Parts FromSettings() => new(
                Settings.ShowBpmInName, Settings.ShowKeyInName,
                Settings.ShowCamelotInName, Settings.ShowLengthInName, Settings.ShowEnergyInName);
        }

        internal static void UpdateName(Option option, int? bpm, string? key, TimeSpan? duration)
            => UpdateName(option, bpm, key, duration, Parts.FromSettings());

        /// <summary>
        /// Rebuilds the name's stats suffix. Appending in the same order StripSuffix removes means
        /// any subset of the parts still round-trips, so the Camelot code shares the key's brackets
        /// rather than adding a fourth segment.
        /// </summary>
        internal static void UpdateName(Option option, int? bpm, string? key, TimeSpan? duration, Parts parts)
            => UpdateName(option, bpm, key, duration, null, parts);

        /// <summary>As above; an energy tag is added only when the name has none (tags are never rewritten here).</summary>
        internal static void UpdateName(Option option, int? bpm, string? key, TimeSpan? duration, int? energy, Parts parts)
        {
            string b = StripSuffix(MoveTypedTag(option.Name));
            option.Name = b + (HasEnergy(b) ? "" : EnergyPart(energy, parts)) + BpmPart(bpm, parts) + KeyPart(key, parts) + LengthPart(duration, parts);
        }

        /// <summary>Adds a missing energy tag and nothing else; true when the name changed.</summary>
        internal static bool AddEnergyIfMissing(Option option, int? energy, Parts parts)
        {
            string before = option.Name;
            option.Name = Tools.StatsNameParts.AddMissing(Tools.StatsNameParts.Parse(before), null, null, null, energy, parts);
            return option.Name != before;
        }

        // The three suffix parts, each with its leading space, or "" when off or unknown. Shared with the
        // additive rename of the automatic stats run, so both write the same text.
        internal static string EnergyPart(int? energy, Parts parts) =>
            parts.Energy && energy is >= 1 and <= 10 ? $" [E{energy.Value}]" : "";

        internal static string BpmPart(int? bpm, Parts parts) =>
            parts.Bpm && bpm.HasValue && bpm.Value > 0 ? $" ({bpm.Value} BPM)" : "";

        internal static string KeyPart(string? key, Parts parts)
        {
            // Normalized, so a song whose cache entry predates the current spelling reads
            // "[3B C#]" rather than "[3B C# Major]" beside its neighbours.
            string? shortKey = Camelot.Normalize(key);
            var keyParts = new List<string>(2);
            if (parts.Camelot && Camelot.Code(key) is string code) keyParts.Add(code);
            if (parts.Key && !string.IsNullOrEmpty(shortKey)) keyParts.Add(shortKey);
            return keyParts.Count > 0 ? $" [{string.Join(' ', keyParts)}]" : "";
        }

        internal static string LengthPart(TimeSpan? duration, Parts parts) =>
            parts.Length && duration.HasValue && duration.Value > TimeSpan.Zero
                ? $" ({(int)duration.Value.TotalHours:D2}:{duration.Value.Minutes:D2}:{duration.Value.Seconds:D2})"
                : "";
    }
}
