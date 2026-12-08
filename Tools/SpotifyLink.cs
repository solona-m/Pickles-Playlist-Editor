using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Tools;

internal enum SpotifyLinkKind { Playlist, Album, Track }

internal sealed record SpotifyLink(SpotifyLinkKind Kind, string Id)
{
    /// <summary>Always built from the validated kind and id, never from the pasted text.</summary>
    public string EmbedUrl => $"https://open.spotify.com/embed/{Kind.ToString().ToLowerInvariant()}/{Id}";
}

internal static class SpotifyLinkParser
{
    private static readonly Regex IdPattern = new(@"\A[A-Za-z0-9]{22}\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Accepts open.spotify.com links to a playlist, album or track:
    /// [intl-xx/] [embed/] [user/name/] kind/id, with any query or fragment ignored.
    /// </summary>
    public static bool TryParse(string? url, out SpotifyLink? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !uri.Host.Equals("open.spotify.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        if (i < segments.Length && segments[i].StartsWith("intl-", StringComparison.OrdinalIgnoreCase)) i++;
        if (i < segments.Length && segments[i].Equals("embed", StringComparison.OrdinalIgnoreCase)) i++;
        if (i < segments.Length && segments[i].Equals("user", StringComparison.OrdinalIgnoreCase)) i += 2;
        if (segments.Length - i != 2) return false;

        SpotifyLinkKind? kind = segments[i].ToLowerInvariant() switch
        {
            "playlist" => SpotifyLinkKind.Playlist,
            "album" => SpotifyLinkKind.Album,
            "track" => SpotifyLinkKind.Track,
            _ => null,
        };
        string id = segments[i + 1];
        if (kind == null || !IdPattern.IsMatch(id)) return false;

        link = new SpotifyLink(kind.Value, id);
        return true;
    }

    /// <summary>The app's "spotify:playlist:..." form, which has no web page to read.</summary>
    public static bool IsSpotifyUri(string? text) =>
        text != null && text.TrimStart().StartsWith("spotify:", StringComparison.OrdinalIgnoreCase);
}
