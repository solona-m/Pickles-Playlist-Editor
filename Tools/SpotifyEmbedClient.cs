using System.Net;
using Pickles_Playlist_Editor.Utils;

namespace Pickles_Playlist_Editor.Tools;

/// <summary>
/// One anonymous GET of a public Spotify embed page. No key, no sign-in, no cookies; the request URL is
/// always the fixed embed address built from a validated id.
/// </summary>
internal sealed class SpotifyEmbedClient : IDisposable
{
    // Chosen by the user; the only place the app sends a browser User-Agent.
    internal const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly HttpClient _http;

    public SpotifyEmbedClient(HttpMessageHandler? handler = null)
    {
        _http = handler == null
            ? new HttpClient(new HttpClientHandler { UseCookies = false })
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.MaxResponseContentBufferSize = 10 * 1024 * 1024;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
    }

    public void Dispose() => _http.Dispose();

    public async Task<SpotifyFetchResult> FetchAsync(SpotifyLink link, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(link.EmbedUrl, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                return Logged(link, new(SpotifyFetchStatus.NotFound, null), (int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
                return Logged(link, new(SpotifyFetchStatus.Unavailable, null), (int)response.StatusCode);

            string html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return Logged(link, SpotifyEmbedParser.Parse(html), (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            Logger.LogWarn("Spotify {Kind} {Id}: the page could not be fetched: {Error}", link.Kind, link.Id, ex.Message);
            return new(SpotifyFetchStatus.Network, null);
        }
        catch (InvalidOperationException ex) // e.g. a bad charset in the response
        {
            Logger.LogWarn("Spotify {Kind} {Id}: the page could not be read: {Error}", link.Kind, link.Id, ex.Message);
            return new(SpotifyFetchStatus.Unavailable, null);
        }
    }

    // Status only: page bodies are never logged.
    private static SpotifyFetchResult Logged(SpotifyLink link, SpotifyFetchResult result, int httpStatus)
    {
        Logger.LogInfo("Spotify {Kind} {Id}: HTTP {Status}, {Result}, {Count} tracks", link.Kind, link.Id, httpStatus, result.Status, result.List?.Tracks.Count ?? 0);
        return result;
    }

    public static string MessageKey(SpotifyFetchStatus status) => status switch
    {
        SpotifyFetchStatus.NotFound => "Dlg_SpotifyNotFound",
        SpotifyFetchStatus.Network => "Dlg_SpotifyNetwork",
        SpotifyFetchStatus.Empty => "Dlg_TrackListEmpty",
        _ => "Dlg_SpotifyUnavailable",
    };
}
