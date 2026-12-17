using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Pickles_Playlist_Editor
{
    /// <summary>The Look up artists confirm, no-matches and summary text, and the saved renames list.</summary>
    internal static class ArtistLookupText
    {
        private static readonly ArtistSkip[] SkipOrder =
        [
            ArtistSkip.Mashup, ArtistSkip.NamesArtist, ArtistSkip.UnusableArtist, ArtistSkip.SeveralArtists, ArtistSkip.NoAgreeingTitle,
            ArtistSkip.NotFound, ArtistSkip.FingerprintFailed, ArtistSkip.LookupFailed, ArtistSkip.NoUsableTitle,
        ];

        private static void AddSkips(List<string> lines, IReadOnlyDictionary<ArtistSkip, int> skipped, Func<string, string> get)
        {
            foreach (var s in SkipOrder)
                if (skipped.GetValueOrDefault(s) is int n and > 0) lines.Add(string.Format(get("ArtistLookup_Skip_" + s), n));
        }

        public static string Confirm(TagRenamePlan plan, IReadOnlyDictionary<ArtistSkip, int> skipped, int candidates, string backupRoot,
            Func<string, string> get)
        {
            var lines = new List<string> { string.Format(get("ArtistLookup_Confirm"), plan.Order.Count, candidates) };
            foreach (var (e, name) in plan.Order.Take(TagRenameText.MaxExamples)) lines.Add(string.Format(get("ArtistLookup_Example"), e.Name, name));
            lines.Add("");
            AddSkips(lines, skipped, get);
            if (plan.NameTaken > 0) lines.Add(string.Format(get("RenameFromTags_NameTaken"), plan.NameTaken));
            lines.Add("");
            lines.Add(get("RenameFromTags_QueuesWarning"));
            lines.Add(string.Format(get("ArtistLookup_FilesWarning"), backupRoot));
            return string.Join("\n", lines);
        }

        /// <summary>No song needs looking up, with the mashups and unusable titles counted.</summary>
        public static string NothingToLookUp(IReadOnlyDictionary<ArtistSkip, int> skipped, Func<string, string> get)
        {
            var lines = new List<string> { get("ArtistLookup_NothingToLookUp") };
            AddSkips(lines, skipped, get);
            return string.Join("\n", lines);
        }

        /// <summary>Nothing to rename or write: why each song was passed over.</summary>
        public static string Skips(IReadOnlyDictionary<ArtistSkip, int> skipped, Func<string, string> get)
        {
            var lines = new List<string> { get("ArtistLookup_NoMatches") };
            AddSkips(lines, skipped, get);
            return string.Join("\n", lines);
        }

        public static string Summary(IReadOnlyDictionary<ArtistSkip, int> skipped, TagRenameResult r, string? renamesFile, Func<string, string> get)
        {
            var lines = new List<string> { string.Format(get("ArtistLookup_Renamed"), r.Renamed, r.Planned) };
            AddSkips(lines, skipped, get);
            if (r.NameTaken > 0) lines.Add(string.Format(get("RenameFromTags_NameTaken"), r.NameTaken));
            if (r.ChangedMeanwhile > 0) lines.Add(string.Format(get("RenameFromTags_ChangedMeanwhile"), r.ChangedMeanwhile));
            TagRenameText.AppendTail(lines, r, get);
            if (renamesFile != null) lines.Add(string.Format(get("ArtistLookup_RenameList"), renamesFile));
            return string.Join("\n", lines);
        }

        /// <summary>One "playlist: old → new" line per rename that was saved.</summary>
        public static string RenameList(IReadOnlyList<StatsRenameChange> saved)
        {
            var sb = new StringBuilder();
            foreach (var c in saved) sb.Append(c.Playlist.Name).Append(": ").Append(c.OldName).Append(" → ").Append(c.NewName).Append('\n');
            return sb.ToString();
        }
    }
}
