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
        public static CueResolution Resolve(CueSavedQueue queue, string? modName, IReadOnlyList<Playlist> library,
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
                if (!seen.Add(Playlist.MergeKey(match.Song))) { missed.Add(new CueMiss(item, CueMissReason.Repeat, match.Song.Name ?? "")); continue; }
                found.Add(match);
            }
            return new CueResolution(found, missed);
        }

        // Exact name before base name; within each, the queue's own playlist before the rest of the library.
        private static IEnumerable<(Playlist Playlist, Option Song)> Candidates(CueQueueItem item, List<Playlist> playlists)
        {
            var ordered = playlists
                .OrderBy(p => string.Equals(p.Name, item.GroupName, StringComparison.Ordinal) ? 0
                    : string.Equals(p.Name, item.GroupName, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                .ToList(); // stable: library order otherwise
            string key = OptionStatsNaming.BaseName(item.OptionName).Trim();

            foreach (var p in ordered)
                foreach (var o in p.Options ?? new List<Option>())
                    if (IsSong(o) && string.Equals(o.Name, item.OptionName, StringComparison.Ordinal)) yield return (p, o);
            if (key.Length == 0) yield break;
            foreach (var p in ordered)
                foreach (var o in p.Options ?? new List<Option>())
                    if (IsSong(o) && !string.Equals(o.Name, item.OptionName, StringComparison.Ordinal)
                        && string.Equals(Playlist.MergeKey(o), key, StringComparison.OrdinalIgnoreCase)) yield return (p, o);
        }

        private static bool IsSong(Option? o) => o != null
            && !string.Equals(o.Name, "Off", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(o.Name, "Default", StringComparison.OrdinalIgnoreCase);
    }
}
