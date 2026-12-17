using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>One AcoustID recording: its match score, title and full artist credit (names plus join phrases).</summary>
    internal sealed record AcoustIdRecording(double Score, string Title, string Artist);

    /// <summary>Why a song got no artist. Every skip is counted, never guessed.</summary>
    internal enum ArtistSkip
    {
        NoUsableTitle, Mashup, FingerprintFailed, LookupFailed, NotFound, NoAgreeingTitle, SeveralArtists, NamesArtist,
        UnusableArtist, NameTaken,
    }

    /// <summary>The one agreeing artist, or why there is none.</summary>
    internal readonly record struct ArtistDecision(string? Artist, ArtistSkip? Skip)
    {
        public static ArtistDecision Matched(string artist) => new(artist, null);
        public static ArtistDecision Skipped(ArtistSkip skip) => new(null, skip);
    }

    /// <summary>
    /// Look up artists: the rule that picks an artist from AcoustID's recordings. A recording must score at least 0.85,
    /// its title must agree with ours, and exactly one artist may agree. Ported from the script that proved it.
    /// </summary>
    internal static class ArtistMatch
    {
        public const double MinScore = 0.85;

        // Python's str \w; .NET's \w would also take combining marks.
        private const string Word = @"\p{L}\p{N}_";
        private static readonly Regex Brackets = new(@"[\(\[][^\)\]]*[\)\]]", RegexOptions.CultureInvariant);
        private static readonly Regex Noise = new($@"(?<![{Word}])(?:remix|edit|mix|version|extended|radio|original|remaster(?:ed)?|feat\.?|ft\.?)(?![{Word}])",
            RegexOptions.CultureInvariant);
        private static readonly Regex Mashup = new(@"\sx\s|\bvs\b\.?|\bmash-?ups?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

        /// <summary>A title for comparing: lower case, brackets and remix/edit/feat words dropped, punctuation removed.</summary>
        public static string Norm(string s) => Collapse(StripNonWord(Noise.Replace(Brackets.Replace(Lower(s), " "), " ")));

        /// <summary>Like <see cref="Norm"/> but keeps bracketed text and every word.</summary>
        public static string NormWords(string s) => Collapse(StripNonWord(Lower(s)));

        // Whole characters, so letters beyond the BMP (rare CJK) survive as they do in Python.
        private static string StripNonWord(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var r in s.EnumerateRunes())
            {
                if (Rune.IsLetter(r) || Rune.IsNumber(r) || r.Value is '_' or '\'' || Rune.IsWhiteSpace(r)) sb.Append(r.ToString());
                else sb.Append(' ');
            }
            return sb.ToString();
        }

        // NFC first; "İ" lowers as Python does, and its dot is then dropped as punctuation. Final sigma folds to σ on both sides.
        private static string Lower(string s) => s.Normalize(NormalizationForm.FormC).Replace("\u0130", "i\u0307").ToLowerInvariant().Replace('ς', 'σ');

        private static string Collapse(string s) => string.Join(" ", Words(s));

        private static string[] Words(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        public const int MinContainCodePoints = 3, MinRatioCodePoints = 6, LongTitleCodePoints = 10, MinSharedWords = 2;
        public const double MinRatioShort = 0.8, MinRatioLong = 0.75;

        // English only; never counted as shared words, and a title of only these agrees only when equal.
        private static readonly HashSet<string> StopWords = new(["a", "an", "the", "of", "to", "in", "on", "at", "and", "or"], StringComparer.Ordinal);

        /// <summary>
        /// Same; the shorter title as whole words inside the longer; close in spelling (6+ code points); or 2+ shared content
        /// words that are half the smaller set. Short fragments, letters and function words never agree on their own.
        /// </summary>
        public static bool Agree(string ours, string theirs)
        {
            string a = Norm(ours), b = Norm(theirs);
            if (a.Length == 0 || b.Length == 0) return false;
            if (a == b) return true;
            int ca = CodePoints(a), cb = CodePoints(b);
            string s = ca <= cb ? a : b, l = ca <= cb ? b : a;
            int cs = Math.Min(ca, cb);
            string[] sw = Words(s), lw = Words(l);
            if (sw.All(StopWords.Contains) || lw.All(StopWords.Contains)) return false; // function words alone agree only when equal
            if (cs >= MinContainCodePoints && ContainsWordRun(sw, lw)) return true;
            if (cs >= MinRatioCodePoints && SequenceRatio(a, b) >= (cs < LongTitleCodePoints ? MinRatioShort : MinRatioLong)) return true;
            var ta = new HashSet<string>(Words(a).Where(w => !StopWords.Contains(w)), StringComparer.Ordinal);
            var tb = new HashSet<string>(Words(b).Where(w => !StopWords.Contains(w)), StringComparer.Ordinal);
            if (ta.Count == 0 || tb.Count == 0) return false;
            int shared = ta.Count(tb.Contains);
            return shared >= MinSharedWords && (double)shared / Math.Min(ta.Count, tb.Count) >= 0.5;
        }

        // The needle's words as a contiguous run in the hay's words.
        private static bool ContainsWordRun(string[] needle, string[] hay)
        {
            if (needle.Length == 0) return false;
            for (int i = 0; i + needle.Length <= hay.Length; i++)
            {
                int n = 0;
                while (n < needle.Length && hay[i + n] == needle[n]) n++;
                if (n == needle.Length) return true;
            }
            return false;
        }

        private static int CodePoints(string s) => s.EnumerateRunes().Count();

        /// <summary>difflib's SequenceMatcher(None, a, b).ratio() over code points (no junk; titles are short).</summary>
        public static double SequenceRatio(string a, string b)
        {
            int[] x = a.EnumerateRunes().Select(r => r.Value).ToArray(), y = b.EnumerateRunes().Select(r => r.Value).ToArray();
            if (x.Length + y.Length == 0) return 1.0;
            var b2j = new Dictionary<int, List<int>>();
            for (int j = 0; j < y.Length; j++)
            {
                if (!b2j.TryGetValue(y[j], out var list)) b2j[y[j]] = list = new List<int>();
                list.Add(j);
            }
            int matched = 0;
            var queue = new Stack<(int, int, int, int)>();
            queue.Push((0, x.Length, 0, y.Length));
            while (queue.Count > 0)
            {
                var (alo, ahi, blo, bhi) = queue.Pop();
                var (i, j, k) = LongestMatch(x, b2j, alo, ahi, blo, bhi);
                if (k == 0) continue;
                matched += k;
                if (alo < i && blo < j) queue.Push((alo, i, blo, j));
                if (i + k < ahi && j + k < bhi) queue.Push((i + k, ahi, j + k, bhi));
            }
            return 2.0 * matched / (x.Length + y.Length);
        }

        // difflib's find_longest_match: earliest i, then earliest j, among the longest.
        private static (int I, int J, int K) LongestMatch(int[] a, Dictionary<int, List<int>> b2j, int alo, int ahi, int blo, int bhi)
        {
            int besti = alo, bestj = blo, bestk = 0;
            var j2len = new Dictionary<int, int>();
            for (int i = alo; i < ahi; i++)
            {
                var next = new Dictionary<int, int>();
                if (b2j.TryGetValue(a[i], out var js))
                {
                    foreach (int j in js)
                    {
                        if (j < blo) continue;
                        if (j >= bhi) break;
                        int k = next[j] = j2len.GetValueOrDefault(j - 1) + 1;
                        if (k > bestk) (besti, bestj, bestk) = (i - k + 1, j - k + 1, k);
                    }
                }
                j2len = next;
            }
            return (besti, bestj, bestk);
        }

        /// <summary>"A x B", "A vs B" and "mashup" titles: several songs in one, so no single artist.</summary>
        public static bool IsMashup(string title) => Mashup.IsMatch(title);

        /// <summary>
        /// The title part of a song name with no artist part: stats and energy tags removed, spaces collapsed. Null when the
        /// name already has " - Artist".
        /// </summary>
        public static string? TitleOf(string optionName)
        {
            string b = StatsNameParts.Parse(OptionStatsNaming.MoveTypedTag(optionName)).Base;
            b = Spaces.Replace(OptionStatsNaming.EnergyTagAnywhere.Replace(b, " "), " ").Trim();
            if (b.Contains(" - ", StringComparison.Ordinal) || b.StartsWith('-') || b.EndsWith('-') || b.StartsWith('–') || b.EndsWith('–')) return null;
            return b; // a stray dash would give "Song - - Artist"
        }

        /// <summary>True when the artist's words already appear in the title ("Song (Artist remix)"); a self-titled song is not.</summary>
        public static bool NamesArtist(string title, string artist)
        {
            string t = NormWords(title), a = NormWords(artist);
            if (a.Length == 0 || t == a) return false;
            return ContainsWordRun(Words(a), Words(t));
        }

        /// <summary>The artist for our title from these recordings, or the reason there is none.</summary>
        public static ArtistDecision Decide(string ourTitle, IReadOnlyList<AcoustIdRecording> recs)
        {
            var strong = recs.Where(r => r.Score >= MinScore && !SongTagNaming.IsPlaceholderCredit(r.Artist)).ToList();
            if (strong.Count == 0) return ArtistDecision.Skipped(ArtistSkip.NotFound);
            var artists = strong.Where(r => Agree(ourTitle, r.Title)).Select(r => r.Artist).Distinct(StringComparer.Ordinal).ToList();
            if (artists.Count == 0) return ArtistDecision.Skipped(ArtistSkip.NoAgreeingTitle);
            if (artists.Count > 1) return ArtistDecision.Skipped(ArtistSkip.SeveralArtists);
            return NamesArtist(ourTitle, artists[0]) ? ArtistDecision.Skipped(ArtistSkip.NamesArtist) : ArtistDecision.Matched(artists[0]);
        }
    }
}
