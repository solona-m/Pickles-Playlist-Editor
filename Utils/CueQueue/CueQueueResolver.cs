using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum CueMissReason { OtherMod, NotFound, NoAudio, Repeat, CopyFailed }

    internal sealed record CueMiss(CueQueueItem Item, CueMissReason Reason, string Detail);

    internal sealed record CueResolution(IReadOnlyList<(Playlist Playlist, Option Song)> Found, IReadOnlyList<CueMiss> Missed);

    /// <summary>Finds each queued song in this mod's playlists, even after the editor renamed or moved it.</summary>
    internal static class CueQueueResolver
    {
        public static CueResolution Resolve(CueSavedQueue queue, string modName, IReadOnlyList<Playlist> library,
            Func<Option, bool> hasAudio, Func<Playlist, bool> isVfx)
        {
            var found = new List<(Playlist, Option)>();
            var missed = new List<CueMiss>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var playlists = library.Where(p => p != null && !isVfx(p)).ToList();

            foreach (var item in queue.Items)
            {
                if (!string.Equals(item.ModDirectory, modName, StringComparison.OrdinalIgnoreCase))
                {
                    missed.Add(new CueMiss(item, CueMissReason.OtherMod, item.ModDirectory));
                    continue;
                }

                var candidates = Candidates(item, playlists).ToList();
                if (candidates.Count == 0) { missed.Add(new CueMiss(item, CueMissReason.NotFound, "")); continue; }
                var match = candidates.FirstOrDefault(c => hasAudio(c.Song));
                if (match.Song == null) { missed.Add(new CueMiss(item, CueMissReason.NoAudio, "")); continue; }
                if (!seen.Add(OptionStatsNaming.StatsBaseName(match.Song.Name ?? "").Trim())) { missed.Add(new CueMiss(item, CueMissReason.Repeat, match.Song.Name ?? "")); continue; }
                found.Add(match);
            }
            return new CueResolution(found, missed);
        }

        // Tiers, closest first; within each, the queue's own playlist before the rest of the library:
        // exact name, the song with stats added, the song with its stats gone, then the same name without stats.
        // Only real stats are set aside, so "Song" and "Song [Remix]" never match each other.
        private static IEnumerable<(Playlist Playlist, Option Song)> Candidates(CueQueueItem item, List<Playlist> playlists)
        {
            var ordered = playlists
                .OrderBy(p => string.Equals(p.Name, item.GroupName, StringComparison.Ordinal) ? 0
                    : string.Equals(p.Name, item.GroupName, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                .ToList(); // stable: library order otherwise
            string name = item.OptionName.Trim();
            string key = OptionStatsNaming.StatsBaseName(item.OptionName).Trim();
            static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            static string Base(Option o) => OptionStatsNaming.StatsBaseName(o.Name ?? "").Trim();

            var tiers = new List<Func<Option, bool>>
            {
                o => string.Equals(o.Name, item.OptionName, StringComparison.Ordinal),
                o => Same(Base(o), name),
            };
            if (key.Length > 0)
            {
                tiers.Add(o => Same((o.Name ?? "").Trim(), key));
                tiers.Add(o => Same(Base(o), key));
            }
            var given = new HashSet<Option>(ReferenceEqualityComparer.Instance);
            foreach (var tier in tiers)
                foreach (var p in ordered)
                    foreach (var o in p.Options ?? new List<Option>())
                        if (IsSong(o) && tier(o) && given.Add(o)) yield return (p, o);
        }

        private static bool IsSong(Option? o) => o != null
            && !string.Equals(o.Name, "Off", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(o.Name, "Default", StringComparison.OrdinalIgnoreCase);
    }
}
