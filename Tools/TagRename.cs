using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>
    /// Names: each planned rename in plan order. ToWrite: one entry per SCD with any tag to embed.
    /// </summary>
    internal sealed record TagRenamePlan(Dictionary<StatsEntry, string> Names, IReadOnlyList<(StatsEntry Entry, string NewName)> Order,
        int Total, int NoTitle, int Unchanged, int NameTaken, IReadOnlyList<(string Rel, SongTags Embed)> ToWrite);

    /// <summary>Rename from tags: the names a run would give, keeping each song's stats parts.</summary>
    internal static class TagRename
    {
        /// <summary>The tag name plus the energy, BPM, key and length parts the current name carries.</summary>
        public static string KeepStats(string current, string tagName)
        {
            var p = StatsNameParts.Parse(OptionStatsNaming.MoveTypedTag(current));
            string energy = p.EnergyText ?? (OptionStatsNaming.EnergyOf(p.Base) is int e ? $" [E{e}]" : "");
            return tagName + energy + (p.BpmText ?? "") + (p.KeyText ?? "") + (p.LengthText ?? "");
        }

        /// <summary>
        /// A rename is refused when its base name equals (ignoring case) another current song's in the playlist or one
        /// already given this run: no duplicates, swaps included.
        /// </summary>
        public static TagRenamePlan Plan(IReadOnlyList<StatsEntry> entries, Func<string, SongTags?> tagsOfRel,
            IReadOnlyDictionary<string, IReadOnlyList<string>> namesByPlaylist, Func<string, string> writeKey)
        {
            var names = new Dictionary<StatsEntry, string>();
            var order = new List<(StatsEntry, string)>();
            var given = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var toWrite = new List<(string, SongTags)>();
            var written = new HashSet<string>(StringComparer.Ordinal);
            int noTitle = 0, unchanged = 0, taken = 0;
            foreach (var e in entries)
            {
                var tags = tagsOfRel(e.Rel);
                if (tags is { } t)
                {
                    var embed = SongTagNaming.ForEmbed(t);
                    if ((embed.Title.Length > 0 || embed.Artist.Length > 0 || embed.Album.Length > 0) && written.Add(writeKey(e.Rel)))
                        toWrite.Add((e.Rel, embed));
                }
                if (SongTagNaming.NameFrom(tags) is not { } tagName) { noTitle++; continue; }
                string newName = KeepStats(e.Name, tagName);
                if (newName == e.Name) { unchanged++; continue; }

                string newBase = OptionStatsNaming.BaseName(newName);
                if (!given.TryGetValue(e.PlaylistName, out var mine)) given[e.PlaylistName] = mine = new(StringComparer.OrdinalIgnoreCase);
                bool clash = mine.Contains(newBase) || OthersIn(namesByPlaylist, e).Any(n => OptionStatsNaming.BaseName(n).Equals(newBase, StringComparison.OrdinalIgnoreCase));
                if (clash) { taken++; continue; }
                mine.Add(newBase);
                names[e] = newName;
                order.Add((e, newName));
            }
            return new TagRenamePlan(names, order, entries.Count, noTitle, unchanged, taken, toWrite);
        }

        // The playlist's current names without this song's own (one occurrence).
        internal static IEnumerable<string> OthersIn(IReadOnlyDictionary<string, IReadOnlyList<string>> namesByPlaylist, StatsEntry e)
        {
            if (!namesByPlaylist.TryGetValue(e.PlaylistName, out var all)) yield break;
            bool skipped = false;
            foreach (var n in all)
            {
                if (!skipped && n == e.Name) { skipped = true; continue; }
                yield return n;
            }
        }

        /// <summary>Where a song's backup goes: inside the run's folder, or null for a path that would leave it.</summary>
        public static string? BackupPathFor(string runRoot, string rel) => ModPath.ResolveInside(runRoot, rel);
    }
}
