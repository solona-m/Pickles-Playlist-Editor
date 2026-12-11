using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>Which song files get an envelope: the editor's own pick and the waveform contract's file.</summary>
    internal static class WaveformSong
    {
        private const string BpmLoop = "sound/bpmloop.scd";

        /// <summary>Contract rule: the source of sound/bpmloop.scd, else of the ordinally first .scd game path (lower-cased); empty values don't count.</summary>
        public static string? ContractRel(Option? o)
        {
            if (o?.Files == null || o.Files.Count == 0) return null;
            var keys = o.Files.Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => kv.Key).ToList();
            string? key = keys.Where(k => k.ToLowerInvariant() == BpmLoop).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault()
                ?? keys
                    .Where(k => k.ToLowerInvariant().EndsWith(".scd", StringComparison.Ordinal))
                    .OrderBy(k => k.ToLowerInvariant(), StringComparer.Ordinal)
                    .ThenBy(k => k, StringComparer.Ordinal)
                    .FirstOrDefault();
            if (key == null) return null;
            string value = o.Files[key];
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        /// <summary>The stats rel first, then the contract file when it is a different file.</summary>
        public static IReadOnlyList<string> Rels(Option o, string? statsRel)
        {
            var list = new List<string>(2);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(statsRel) && seen.Add(StatsPlan.RelKeyOf(statsRel))) list.Add(statsRel);
            if (ContractRel(o) is { } c && seen.Add(StatsPlan.RelKeyOf(c))) list.Add(c);
            return list;
        }

        /// <summary>Every option's waveform rels, keyed by its stats rel; skips what StatsPlan.Snapshot skips.</summary>
        public static WaveformTargets Build(string modRoot, IEnumerable<Option?> options, Func<Option, string?> statsRelOf)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var o in options)
            {
                if (o?.Name == null || o.Name.Equals("Off", StringComparison.OrdinalIgnoreCase)
                    || o.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) continue;
                string rel = statsRelOf(o) ?? "";
                if (rel.Length == 0) continue;
                if (!map.TryGetValue(rel, out var list)) map[rel] = list = new List<string>();
                foreach (var r in Rels(o, rel))
                    if (!list.Any(x => StatsPlan.RelKeyOf(x) == StatsPlan.RelKeyOf(r))) list.Add(r);
            }
            return new WaveformTargets(modRoot, map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.Ordinal));
        }
    }

    internal sealed record WaveformTargets(string ModRoot, IReadOnlyDictionary<string, IReadOnlyList<string>> RelsByStatsRel)
    {
        public IReadOnlyList<string> For(string statsRel) =>
            RelsByStatsRel.TryGetValue(statsRel, out var rels) ? rels : new[] { statsRel };
    }
}
