using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>
    /// Tag text cleaned for song names and for the Vorbis comments an import writes. The embedded values share a small
    /// byte budget: big comment headers make songs play silent in game.
    /// </summary>
    internal static class SongTagNaming
    {
        public const int EmbedBudgetBytes = 300, TitleMaxBytes = 160, ArtistMaxBytes = 100, NamePartMaxChars = 120;
        private const string Ellipsis = "…";
        private static readonly Regex LooseDash = new(@"^-(?=\s)|(?<=\s)-$");
        private static readonly Regex PlaceholderTitle = new(@"^(track\s*\d*|unknown( title)?|untitled)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Title, artist and album only: invisible characters removed, NFC, sanitized, artists split on ";".</summary>
        public static SongTags Clean(SongTags t) => new(CleanArtist(t.Artist), CleanText(t.Album), CleanText(t.Title));

        /// <summary>Clean, then cut to the embed budget: title first, then artist, album gets what is left.</summary>
        public static SongTags ForEmbed(SongTags t)
        {
            var c = Clean(t);
            string title = CutBytes(c.Title, TitleMaxBytes);
            int left = EmbedBudgetBytes - Bytes(title);
            string artist = CutBytes(c.Artist, Math.Min(ArtistMaxBytes, left));
            string album = CutBytes(c.Album, left - Bytes(artist));
            return new SongTags(artist, album, title);
        }

        /// <summary>"Title - Artist", "Title", or null when there is no usable title.</summary>
        public static string? NameFrom(SongTags? tags)
        {
            if (tags is not { } t) return null;
            var c = Clean(t);
            if (c.Title.Length == 0 || IsPlaceholderTitle(c.Title)) return null;
            string title = NamePart(c.Title);
            if (title.Equals("Off", StringComparison.OrdinalIgnoreCase) || title.Equals("Default", StringComparison.OrdinalIgnoreCase)) return null;
            string artist = c.Artist.Length == 0 || IsPlaceholderArtist(c.Artist) ? "" : NamePart(c.Artist);
            return artist.Length > 0 ? title + " - " + artist : title;
        }

        public static bool IsPlaceholderTitle(string title) => string.IsNullOrWhiteSpace(title) || PlaceholderTitle.IsMatch(title.Trim());

        public static bool IsPlaceholderArtist(string artist) =>
            artist.Trim().Equals("Unknown", StringComparison.OrdinalIgnoreCase) || artist.Trim().Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase);

        // MusicBrainz's special-purpose artists, which name no one.
        private static readonly HashSet<string> PlaceholderCredits = new(StringComparer.OrdinalIgnoreCase)
            { "[unknown]", "[anonymous]", "[no artist]", "[traditional]", "[dialogue]", "[data]", "Various Artists" };

        /// <summary>Look up artists: a credit that names no one (MusicBrainz's specials, or "Unknown").</summary>
        public static bool IsPlaceholderCredit(string? credit) =>
            credit != null && (PlaceholderCredits.Contains(credit.Trim()) || IsPlaceholderArtist(credit));

        /// <summary>A looked-up artist cleaned for a song name, or "" when nothing usable is left.</summary>
        public static string ArtistPart(string? artist)
        {
            string c = CleanArtist(artist);
            return c.Length == 0 || IsPlaceholderCredit(c) ? "" : NamePart(c);
        }

        /// <summary>At most <paramref name="max"/> UTF-8 bytes, a cut ending in "…" and never splitting a character.</summary>
        public static string CutBytes(string s, int max)
        {
            if (Bytes(s) <= max) return s;
            int room = max - Bytes(Ellipsis);
            if (room <= 0) return "";
            var sb = new StringBuilder();
            int used = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int len = char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1;
                int b = Encoding.UTF8.GetByteCount(s.AsSpan(i, len));
                if (used + b > room) break;
                sb.Append(s, i, len);
                used += b;
                i += len - 1;
            }
            return sb.ToString().TrimEnd() + Ellipsis;
        }

        private static int Bytes(string s) => Encoding.UTF8.GetByteCount(s);

        // " - " inside a part would make Cue-cumber split the name in the wrong place.
        private static string NamePart(string s)
        {
            s = LooseDash.Replace(s.Replace(" - ", " – "), "–"); // also a part starting "- " or ending " -"
            return s.Length <= NamePartMaxChars ? s : SongTags.SafeCut(s, NamePartMaxChars - 1).TrimEnd() + Ellipsis;
        }

        private static string CleanArtist(string? artist)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var kept = new List<string>();
            foreach (var part in (artist ?? "").Split(';'))
            {
                string s = CleanText(part);
                if (s.Length > 0 && seen.Add(s)) kept.Add(s);
            }
            return SongTags.Sanitize(string.Join(", ", kept));
        }

        private static string CleanText(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) { sb.Append(c).Append(value[++i]); }
                    continue;
                }
                if (char.IsLowSurrogate(c) || IsInvisible(c)) continue;
                sb.Append(c);
            }
            return SongTags.Sanitize(sb.ToString().Normalize(NormalizationForm.FormC)).TrimEnd('\\', ' '); // see FfMetadata.Write
        }

        private static bool IsInvisible(char c) =>
            c is '\u200B' or '\u200E' or '\u200F' or '\u061C' or '\uFEFF' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';
    }
}
