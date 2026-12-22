using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    internal readonly record struct BlendSongName(string? Artist, string Title);

    /// <summary>The default mix name from its songs: "Artist x Artist - Title x Title"; parts are read in either order, so it doesn't follow Title - Artist.</summary>
    internal static class BlendAutoName
    {
        internal const string Joiner = " x ", ArtistSeparator = " - ", More = "…";
        private static readonly Regex Spaces = new(@"\s+");
        private static readonly HashSet<char> Invalid = new(Path.GetInvalidFileNameChars());

        /// <summary>Artist and title from a song name, stats parts and tags removed; null when nothing readable is left.</summary>
        public static BlendSongName? Parse(string? songName)
        {
            string s = OptionStatsNaming.BaseName(songName ?? "");
            s = OptionStatsNaming.EnergyTagAnywhere.Replace(s, " ");
            s = StatsNameParts.AnyBpm.Replace(s, " ");
            s = StatsNameParts.AnyLength.Replace(s, " ");
            s = StatsNameParts.AnyBracket.Replace(s, m => StatsNameParts.IsKeyBracket(m.Groups[1].Value) ? " " : m.Value);
            s = Spaces.Replace(s, " ").Trim();

            int dash = s.IndexOf(ArtistSeparator, StringComparison.Ordinal);
            string artist = dash > 0 ? Clean(s[..dash]) : "";
            string title = Clean(dash > 0 ? s[(dash + ArtistSeparator.Length)..] : s);
            if (title.Length == 0) (title, artist) = (artist, "");
            if (title.Length == 0) return null;
            return new BlendSongName(artist.Length > 0 ? artist : null, title);
        }

        // Characters a name can't hold become spaces; no part ends in a dot or space.
        private static string Clean(string part)
        {
            var sb = new StringBuilder(part.Length);
            foreach (char c in part) sb.Append(Invalid.Contains(c) || char.IsControl(c) ? ' ' : c);
            return Spaces.Replace(sb.ToString(), " ").Trim().TrimEnd('.', ' ');
        }

        public static string Compose(IReadOnlyList<BlendSongName> songs)
        {
            var artists = Artists(songs, songs.Count);
            string titles = string.Join(Joiner, songs.Select(s => s.Title));
            return artists.Count > 0 ? string.Join(Joiner, artists) + ArtistSeparator + titles : titles;
        }

        private static List<string> Artists(IReadOnlyList<BlendSongName> songs, int count)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            for (int i = 0; i < count; i++)
                if (songs[i].Artist is string a && seen.Add(a)) list.Add(a);
            return list;
        }

        /// <summary>The full name if it fits; else the artists (or titles) alone, as many as fit + " x …"; else the first cut with "…".</summary>
        public static string Fit(IReadOnlyList<BlendSongName> songs, int maxLength)
        {
            if (songs.Count == 0) return "";
            string full = Compose(songs);
            if (full.Length <= maxLength) return full;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tokens = songs.Select(s => s.Artist ?? s.Title).Where(seen.Add).ToList();
            int len = 0, best = 0;
            for (int k = 1; k <= tokens.Count; k++)
            {
                len += (k > 1 ? Joiner.Length : 0) + tokens[k - 1].Length;
                if (len + (k < tokens.Count ? Joiner.Length + More.Length : 0) > maxLength) break; // lengths only grow with k
                best = k;
            }
            if (best == tokens.Count) return string.Join(Joiner, tokens);
            if (best > 0) return string.Join(Joiner, tokens.Take(best)) + Joiner + More;

            string one = tokens[0];
            int cut = Math.Max(0, maxLength - More.Length);
            if (cut > 0 && cut < one.Length && char.IsHighSurrogate(one[cut - 1])) cut--;
            return one[..Math.Min(cut, one.Length)].TrimEnd(' ', '.', '-') + More;
        }
    }
}
