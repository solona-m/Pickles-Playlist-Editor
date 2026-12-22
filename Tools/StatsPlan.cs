using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>
    /// A song as it was when the run started. Rel is the exact spelling the stats caches key by; RelKey is normalised
    /// and only used to find tree nodes. Backfilled: the name carried in-memory stats added at first load.
    /// </summary>
    internal sealed record StatsEntry(string PlaylistName, string Rel, string RelKey, string Name, bool Backfilled);

    internal sealed record StatsPlan(IReadOnlyList<StatsEntry> Entries, IReadOnlyList<string> ToDetect)
    {
        public static string RelKeyOf(string rel) => Playlist.NormalizeRelativeModPath(rel).ToLowerInvariant();

        /// <summary>Every song with an SCD, skipping the "Off"/"Default" options.</summary>
        public static List<StatsEntry> Snapshot(IEnumerable<(Playlist playlist, Option option)> targets,
            Func<Option, string> relOf, Func<Option, bool> isBackfilled)
        {
            var list = new List<StatsEntry>();
            foreach (var (pl, o) in targets)
            {
                if (o?.Name == null || o.Name.Equals("Off", StringComparison.OrdinalIgnoreCase)
                    || o.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) continue;
                string rel = relOf(o) ?? "";
                if (rel.Length == 0) continue;
                list.Add(new StatsEntry(pl.Name ?? "", rel, RelKeyOf(rel), o.Name, isBackfilled(o)));
            }
            return list;
        }

        /// <summary>Songs to analyse: distinct exact rels, in first-seen order, missing any cached stat.</summary>
        public static StatsPlan Build(IReadOnlyList<StatsEntry> entries, Func<string, bool> hasAllStats)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var detect = new List<string>();
            foreach (var e in entries)
                if (seen.Add(e.Rel) && !hasAllStats(e.Rel)) detect.Add(e.Rel);
            return new StatsPlan(entries, detect);
        }

        /// <summary>Stable: songs still missing a stat before those that only need their waveform.</summary>
        public static List<string> IncompleteFirst(IReadOnlyList<string> rels, Func<string, bool> hasAllStats)
        {
            var incomplete = new List<string>();
            var rest = new List<string>();
            foreach (var r in rels) (hasAllStats(r) ? rest : incomplete).Add(r);
            incomplete.AddRange(rest);
            return incomplete;
        }

        /// <summary>The loop's failures (skipped ones last) narrowed to songs still missing a stat.</summary>
        public static (List<string> Failed, int Skipped) StatsFailures(IReadOnlyList<string> failed, int skipped, Func<string, bool> hasAllStats)
        {
            int tail = Math.Clamp(skipped, 0, failed.Count);
            var kept = new List<string>();
            int keptSkipped = 0;
            for (int i = 0; i < failed.Count; i++)
            {
                if (hasAllStats(failed[i])) continue;
                kept.Add(failed[i]);
                if (i >= failed.Count - tail) keptSkipped++;
            }
            return (kept, keptSkipped);
        }
    }
}
