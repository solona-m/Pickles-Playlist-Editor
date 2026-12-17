using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>Songs worth looking up, each with the title to match, and how many of the rest were passed over and why.</summary>
    internal sealed record ArtistLookupSelection(IReadOnlyList<(StatsEntry Entry, string Title)> Candidates,
        int NotTitleOnly, int HasArtist, int Mashup, int NoUsableTitle);

    /// <summary>Look up artists: which songs to ask about, and the renames and ARTIST tags the answers give.</summary>
    internal static class ArtistLookupPlan
    {
        /// <summary>Title-only songs whose file has no real ARTIST tag; mashups and unusable titles are counted, not asked.</summary>
        public static ArtistLookupSelection Select(IReadOnlyList<StatsEntry> entries, Func<string, SongTags?> tagsOfRel)
        {
            var candidates = new List<(StatsEntry, string)>();
            int notTitleOnly = 0, hasArtist = 0, mashup = 0, noTitle = 0;
            foreach (var e in entries)
            {
                if (ArtistMatch.TitleOf(e.Name) is not { } title) { notTitleOnly++; continue; }
                if (tagsOfRel(e.Rel) is { } t && !string.IsNullOrWhiteSpace(t.Artist) && !SongTagNaming.IsPlaceholderCredit(t.Artist)) { hasArtist++; continue; }
                if (!IsUsableTitle(title)) { noTitle++; continue; }
                if (ArtistMatch.IsMashup(title)) { mashup++; continue; }
                candidates.Add((e, title));
            }
            return new ArtistLookupSelection(candidates, notTitleOnly, hasArtist, mashup, noTitle);
        }

        private static bool IsUsableTitle(string title) =>
            !SongTagNaming.IsPlaceholderTitle(title) && !title.Equals("Off", StringComparison.OrdinalIgnoreCase)
            && !title.Equals("Default", StringComparison.OrdinalIgnoreCase) && ArtistMatch.Norm(title).Length > 0;

        /// <summary>
        /// "Title - Artist" for each matched song, keeping its stats parts; a name another song already has is refused. ARTIST
        /// is written once per file, and only when every match in that file agrees.
        /// </summary>
        public static (TagRenamePlan Plan, Dictionary<ArtistSkip, int> Skipped) Build(IReadOnlyList<(StatsEntry Entry, string Title)> candidates,
            Func<string, IReadOnlyList<AcoustIdRecording>?> recsOfRel, Func<string, ArtistSkip?> failureOfRel,
            IReadOnlyDictionary<string, IReadOnlyList<string>> namesByPlaylist, Func<string, string> writeKey)
        {
            var skipped = new Dictionary<ArtistSkip, int>();
            void Skip(ArtistSkip s) => skipped[s] = skipped.GetValueOrDefault(s) + 1;
            var names = new Dictionary<StatsEntry, string>();
            var order = new List<(StatsEntry, string)>();
            var given = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var artistByFile = new Dictionary<string, (string Rel, string Artist, bool Conflict)>(StringComparer.Ordinal);
            var fileOrder = new List<string>();
            int taken = 0;

            foreach (var (e, title) in candidates)
            {
                if (recsOfRel(e.Rel) is not { } recs) { Skip(failureOfRel(e.Rel) ?? ArtistSkip.LookupFailed); continue; }
                var d = ArtistMatch.Decide(title, recs);
                if (d.Skip is { } why) { Skip(why); continue; }
                string part = SongTagNaming.ArtistPart(d.Artist);
                if (part.Length == 0 || SongTagNaming.ForEmbed(new SongTags(d.Artist!, "", "")).Artist.Length == 0) { Skip(ArtistSkip.UnusableArtist); continue; }

                string key = writeKey(e.Rel);
                if (artistByFile.TryGetValue(key, out var seen))
                {
                    if (seen.Artist != d.Artist) artistByFile[key] = seen with { Conflict = true };
                }
                else
                {
                    artistByFile[key] = (e.Rel, d.Artist!, false);
                    fileOrder.Add(key);
                }

                string newName = TagRename.KeepStats(e.Name, title + " - " + part);
                string newBase = OptionStatsNaming.BaseName(newName);
                if (!given.TryGetValue(e.PlaylistName, out var mine)) given[e.PlaylistName] = mine = new(StringComparer.OrdinalIgnoreCase);
                if (mine.Contains(newBase) || TagRename.OthersIn(namesByPlaylist, e).Any(n => OptionStatsNaming.BaseName(n).Equals(newBase, StringComparison.OrdinalIgnoreCase)))
                {
                    taken++;
                    continue;
                }
                mine.Add(newBase);
                names[e] = newName;
                order.Add((e, newName));
            }

            var toWrite = fileOrder.Select(k => artistByFile[k]).Where(f => !f.Conflict)
                .Select(f => (f.Rel, SongTagNaming.ForEmbed(new SongTags(f.Artist, "", "")))).ToList();
            return (new TagRenamePlan(names, order, candidates.Count, 0, 0, taken, toWrite), skipped);
        }
    }
}
