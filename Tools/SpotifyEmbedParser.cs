using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pickles_Playlist_Editor.Tools;

public enum SpotifyFetchStatus { Ok, NotFound, Unavailable, Network, Empty }

internal sealed record SpotifyFetchResult(SpotifyFetchStatus Status, ImportTrackList? List);

/// <summary>
/// Reads the track list from a Spotify embed page (the JSON in its __NEXT_DATA__ script). Pure: no network.
/// Anything it doesn't recognize is Unavailable, never an exception.
/// </summary>
internal static class SpotifyEmbedParser
{
    /// <summary>The embed shows at most this many tracks and gives no total, so a full page may be cut off.</summary>
    public const int EmbedTrackLimit = 100;

    private static readonly Regex NextData = new(@"<script[^>]*\bid=""__NEXT_DATA__""[^>]*>(.*?)</script>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
    private const string ArtistSeparator = ", ";

    public static SpotifyFetchResult Parse(string html)
    {
        try
        {
            var m = NextData.Match(html ?? string.Empty);
            if (!m.Success) return Fail(SpotifyFetchStatus.Unavailable);

            JObject root;
            using (var reader = new JsonTextReader(new StringReader(m.Groups[1].Value)) { DateParseHandling = DateParseHandling.None })
                root = JObject.Load(reader);

            if (root["props"]?["pageProps"] is not JObject page) return Fail(SpotifyFetchStatus.Unavailable);
            if (page["status"] is JValue { Type: JTokenType.Integer } status && (long)status != 200)
                return Fail((long)status == 404 ? SpotifyFetchStatus.NotFound : SpotifyFetchStatus.Unavailable);
            if (page["state"]?["data"]?["entity"] is not JObject entity) return Fail(SpotifyFetchStatus.Unavailable);

            string title = (entity.Value<string>("name") ?? entity.Value<string>("title") ?? string.Empty).Trim();
            return entity.Value<string>("type") switch
            {
                "track" => ParseTrack(entity, title),
                "playlist" or "album" => ParseList(entity, title),
                _ => Fail(SpotifyFetchStatus.Unavailable),
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or InvalidOperationException or FormatException or OverflowException or RegexMatchTimeoutException or ArgumentException)
        {
            return Fail(SpotifyFetchStatus.Unavailable);
        }
    }

    private static SpotifyFetchResult ParseTrack(JObject entity, string title)
    {
        string? name = entity.Value<string>("title")?.Trim();
        if (string.IsNullOrEmpty(name)) return Fail(SpotifyFetchStatus.Empty);
        string? artist = entity["artists"] is JArray { Count: > 0 } artists ? artists[0]?["name"]?.Value<string>() : null;
        var track = new ImportTrack(1, name, Blank(artist), Seconds(entity["duration"]));
        return new(SpotifyFetchStatus.Ok, new ImportTrackList(string.IsNullOrEmpty(title) ? name : title, new[] { track }, false, null));
    }

    private static SpotifyFetchResult ParseList(JObject entity, string title)
    {
        if (entity["trackList"] is not JArray items) return Fail(SpotifyFetchStatus.Unavailable);

        var tracks = new List<ImportTrack>();
        foreach (var item in items.OfType<JObject>())
        {
            string? entityType = item.Value<string>("entityType");
            if (entityType != null && entityType != "track") continue; // podcast episodes
            string? name = item.Value<string>("title")?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            string? subtitle = item.Value<string>("subtitle");
            string? artist = subtitle?.Split(ArtistSeparator, StringSplitOptions.None)[0];
            tracks.Add(new ImportTrack(tracks.Count + 1, name, Blank(artist), Seconds(item["duration"])));
        }

        if (tracks.Count == 0) return Fail(SpotifyFetchStatus.Empty);
        int? truncated = items.Count >= EmbedTrackLimit ? EmbedTrackLimit : null;
        return new(SpotifyFetchStatus.Ok, new ImportTrackList(title, tracks, true, truncated));
    }

    // Spotify durations are milliseconds.
    private static double? Seconds(JToken? token) =>
        token is JValue { Type: JTokenType.Integer or JTokenType.Float } v && v.Value<double>() is > 0 and var ms ? ms / 1000.0 : null;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static SpotifyFetchResult Fail(SpotifyFetchStatus status) => new(status, null);
}
