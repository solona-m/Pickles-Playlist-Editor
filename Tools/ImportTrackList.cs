using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Tools;

/// <summary>One song from a Spotify page or a playlist CSV, before it is looked up on YouTube.</summary>
public sealed record ImportTrack(int Index, string Title, string? Artist, double? DurationSeconds)
{
    private static readonly string[] Dashes = { " - ", " – ", " — " };
    private static readonly Regex BracketGroup = new(@"[\(\[]([^\)\]]*)[\)\]]", RegexOptions.CultureInvariant);
    // Tags that only describe the release, never which recording it is.
    private static readonly HashSet<string> PlainSuffixWords = new()
    {
        "single", "album", "version", "mono", "stereo", "remaster", "remastered", "original", "digital", "edition", "deluxe", "explicit", "clean",
    };

    public string DisplayName => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";

    /// <summary>The matcher's input, or null without a usable length.</summary>
    internal ScTrackInfo? ToTrackInfo() =>
        DurationSeconds is > 0 and var d && !double.IsInfinity(d)
            ? new ScTrackInfo(Index.ToString(System.Globalization.CultureInfo.InvariantCulture), MatchTitle(Title, Artist),
                string.IsNullOrWhiteSpace(Artist) ? null : Artist.Trim(), d)
            : null;

    // Spotify gives the artist separately and puts versions after " - ", which the matcher would read as "Artist - Song".
    internal static string MatchTitle(string title, string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return title;

        int dash = -1, dashLen = 0, depth = 0;
        for (int i = 0; i < title.Length && dash < 0; i++)
        {
            char c = title[i];
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && i > 0)
                foreach (var d in Dashes)
                    if (string.CompareOrdinal(title, i, d, 0, d.Length) == 0) { dash = i; dashLen = d.Length; break; }
        }
        if (dash < 0) return title;

        string x = title[..dash].Trim(), y = title[(dash + dashLen)..].Trim();
        if (x.Length == 0 || y.Length == 0) return title;

        string nx = YouTubeFallbackMatcher.Normalize(x), na = YouTubeFallbackMatcher.Normalize(artist);
        if (ContainsWhole(nx, na) || ContainsWhole(na, nx)) return title;

        string cleaned = Collapse(BracketGroup.Replace(y, m => Tokens(m.Groups[1].Value).All(IsPlain) ? " " : m.Value));
        var tokens = Tokens(cleaned);
        if (tokens.Length == 0 || tokens.All(IsPlain)) return x;
        if (tokens.All(t => YouTubeFallbackMatcher.VersionOnlyWords.Contains(t) || IsDigits(t))) return $"{x} - {Flatten(cleaned)}";
        return $"{x} ({Flatten(cleaned)})";
    }

    private static bool IsPlain(string t) => PlainSuffixWords.Contains(t) || IsDigits(t);
    private static bool IsDigits(string t) => t.Length > 0 && t.All(char.IsDigit);
    private static string[] Tokens(string text) => YouTubeFallbackMatcher.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    private static string Collapse(string s) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    private static string Flatten(string s) => Collapse(s.Replace('(', ' ').Replace(')', ' ').Replace('[', ' ').Replace(']', ' '));
    private static bool ContainsWhole(string haystack, string needle) =>
        needle.Length > 0 && $" {haystack} ".Contains($" {needle} ", StringComparison.Ordinal);
}

/// <summary>Tracks from one source, in source order. TruncatedAt is set when the source may have more than it showed.</summary>
public sealed record ImportTrackList(string Title, IReadOnlyList<ImportTrack> Tracks, bool IsList, int? TruncatedAt);
