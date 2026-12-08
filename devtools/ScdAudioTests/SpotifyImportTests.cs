using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public class SpotifyImportTests
{
    private static string RepoRoot() => RuntimeTargetTests.RepoRoot();
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spotify", name));

    private const string Id = "37i9dQZF1DXcBWIGoYBM5M";

    private static Dictionary<string, string> Resw(string locale) =>
        XDocument.Load(Path.Combine(RepoRoot(), "Strings", locale, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    // ---- parser on the saved embed pages ----

    [Fact] // [AC-spotify-import-1] [EDGE-spotify-import-6]
    public void Parse_Playlist50()
    {
        var r = SpotifyEmbedParser.Parse(Fixture("playlist-50.html"));
        Assert.Equal(SpotifyFetchStatus.Ok, r.Status);
        var list = r.List!;
        Assert.Equal("Today’s Top Hits", list.Title);
        Assert.Equal(50, list.Tracks.Count);
        Assert.True(list.IsList);
        Assert.Null(list.TruncatedAt);
        var first = list.Tracks[0];
        Assert.Equal("DtMF", first.Title);
        Assert.Equal("Bad Bunny", first.Artist);
        Assert.Equal(237.117, first.DurationSeconds!.Value, 3);
        Assert.Equal(Enumerable.Range(1, 50), list.Tracks.Select(t => t.Index));
    }

    [Fact] // [AC-spotify-import-5] [EDGE-spotify-import-6]
    public void Parse_Playlist100_PossiblyTruncated()
    {
        var list = SpotifyEmbedParser.Parse(Fixture("playlist-100.html")).List!;
        Assert.Equal("All Out 80s", list.Title);
        Assert.Equal(100, list.Tracks.Count);
        Assert.Equal(100, list.TruncatedAt);
    }

    [Fact] // [AC-spotify-import-2] [EDGE-spotify-import-10] [EDGE-spotify-import-7]
    public void Parse_Album()
    {
        string html = Fixture("album.html");
        Assert.Equal(2, Regex.Matches(html, "\"isPlayable\":false").Count);
        var list = SpotifyEmbedParser.Parse(html).List!;
        Assert.Equal(18, list.Tracks.Count);
        Assert.Equal("Pitbull", list.Tracks[0].Artist);
        Assert.Equal("Pitbull", list.Tracks[17].Artist);
        Assert.Equal("Global Warming (feat. Sensato)", list.Tracks[0].Title);
        Assert.Null(list.TruncatedAt);
        Assert.True(list.IsList);
    }

    [Fact] // [AC-spotify-import-2] [EDGE-spotify-import-8]
    public void Parse_Track()
    {
        var r = SpotifyEmbedParser.Parse(Fixture("track.html"));
        Assert.Equal(SpotifyFetchStatus.Ok, r.Status);
        var t = Assert.Single(r.List!.Tracks);
        Assert.Equal("DtMF", t.Title);
        Assert.Equal("Bad Bunny", t.Artist);
        Assert.Equal(237.117, t.DurationSeconds!.Value, 3);
        Assert.False(r.List.IsList);
        Assert.Null(r.List.TruncatedAt);
    }

    [Fact] // [AC-spotify-import-4] [EDGE-spotify-import-3]
    public void Parse_Missing_NotFound() =>
        Assert.Equal(SpotifyFetchStatus.NotFound, SpotifyEmbedParser.Parse(Fixture("missing.html")).Status);

    public static IEnumerable<object[]> Mutations() => new[]
    {
        new object[] { "script removed" }, new object[] { "json truncated" }, new object[] { "status 500" },
        new object[] { "state deleted" }, new object[] { "entity removed" }, new object[] { "trackList deleted" },
        new object[] { "trackList object" }, new object[] { "podcast type" },
    };

    private static string Mutate(string html, string how)
    {
        var m = Regex.Match(html, "(<script[^>]*id=\"__NEXT_DATA__\"[^>]*>)(.*?)(</script>)", RegexOptions.Singleline);
        Assert.True(m.Success);
        var json = Newtonsoft.Json.Linq.JObject.Parse(m.Groups[2].Value);
        var pp = (Newtonsoft.Json.Linq.JObject)json["props"]!["pageProps"]!;
        string body;
        switch (how)
        {
            case "script removed": return html.Remove(m.Index, m.Length);
            case "json truncated": body = m.Groups[2].Value[..(m.Groups[2].Value.Length / 2)]; break;
            case "status 500": pp.Remove("state"); pp["status"] = 500; body = json.ToString(); break;
            case "state deleted": pp.Remove("state"); body = json.ToString(); break;
            case "entity removed": ((Newtonsoft.Json.Linq.JObject)pp["state"]!["data"]!).Remove("entity"); body = json.ToString(); break;
            case "trackList deleted": ((Newtonsoft.Json.Linq.JObject)pp["state"]!["data"]!["entity"]!).Remove("trackList"); body = json.ToString(); break;
            case "trackList object": pp["state"]!["data"]!["entity"]!["trackList"] = new Newtonsoft.Json.Linq.JObject(); body = json.ToString(); break;
            case "podcast type": pp["state"]!["data"]!["entity"]!["type"] = "podcast"; body = json.ToString(); break;
            default: throw new ArgumentException(how);
        }
        return html[..m.Groups[2].Index] + body + html[(m.Groups[2].Index + m.Groups[2].Length)..];
    }

    [Theory] // [AC-spotify-import-3] [EDGE-spotify-import-4]
    [MemberData(nameof(Mutations))]
    public void Parse_BrokenPages_Unavailable(string how) =>
        Assert.Equal(SpotifyFetchStatus.Unavailable, SpotifyEmbedParser.Parse(Mutate(Fixture("playlist-50.html"), how)).Status);

    [Fact] // [EDGE-spotify-import-4]
    public void Parse_ScriptAttributesReordered()
    {
        string html = Fixture("playlist-50.html").Replace("<script id=\"__NEXT_DATA__\" type=\"application/json\">",
            "<script type=\"application/json\" id=\"__NEXT_DATA__\">");
        Assert.Equal(SpotifyFetchStatus.Ok, SpotifyEmbedParser.Parse(html).Status);
        Assert.Equal(SpotifyFetchStatus.Unavailable, SpotifyEmbedParser.Parse("").Status);
    }

    private static string Synthetic(string type, string itemsJson, string extra = "") =>
        "<html><script id=\"__NEXT_DATA__\" type=\"application/json\">{\"props\":{\"pageProps\":{\"state\":{\"data\":{\"entity\":{\"type\":\""
        + type + "\",\"name\":\"N\",\"trackList\":[" + itemsJson + "]" + extra + "}}}}}}</script></html>";

    private static string Item(string title, string subtitle, object duration, string entityType = "track") =>
        $"{{\"title\":{Newtonsoft.Json.JsonConvert.ToString(title)},\"subtitle\":{Newtonsoft.Json.JsonConvert.ToString(subtitle)},\"duration\":{duration},\"entityType\":\"{entityType}\"}}";

    [Fact] // [EDGE-spotify-import-7]
    public void Parse_ArtistSplit()
    {
        var list = SpotifyEmbedParser.Parse(Synthetic("playlist", string.Join(",",
            Item("A1", "A, B", 1000), Item("A2", "Tyler, The Creator", 1000), Item("A3", "", 1000)))).List!;
        Assert.Equal("A", list.Tracks[0].Artist);
        Assert.Equal("Tyler, The Creator", list.Tracks[1].Artist);
        Assert.Null(list.Tracks[2].Artist);
    }

    [Fact] // [EDGE-spotify-import-9]
    public void Parse_DropsUntitledAndEpisodes_KeepsNoDuration()
    {
        var list = SpotifyEmbedParser.Parse(Synthetic("playlist", string.Join(",",
            Item("One", "X", 1000), Item("", "X", 1000), Item("Ep", "X", 1000, "episode"), Item("Two", "X", 0), Item("Three", "X", 2000)))).List!;
        Assert.Equal(new[] { "One", "Two", "Three" }, list.Tracks.Select(t => t.Title));
        Assert.Equal(new[] { 1, 2, 3 }, list.Tracks.Select(t => t.Index));
        Assert.Null(list.Tracks[1].DurationSeconds);
    }

    [Fact] // [EDGE-spotify-import-11]
    public void Parse_EmptyTrackList_Empty() =>
        Assert.Equal(SpotifyFetchStatus.Empty, SpotifyEmbedParser.Parse(Synthetic("playlist", "")).Status);

    // ---- links ----

    [Theory] // [EDGE-spotify-import-1]
    [InlineData("https://open.spotify.com/playlist/" + Id)]
    [InlineData("https://open.spotify.com/playlist/" + Id + "?si=abc123")]
    [InlineData("https://open.spotify.com/intl-de/playlist/" + Id)]
    [InlineData("https://open.spotify.com/embed/playlist/" + Id)]
    [InlineData("https://open.spotify.com/user/someone/playlist/" + Id)]
    [InlineData("https://open.spotify.com/playlist/" + Id + "/")]
    [InlineData("http://open.spotify.com/playlist/" + Id)]
    [InlineData("https://OPEN.SPOTIFY.COM/playlist/" + Id + "#x")]
    public void TryParse_UrlVariants(string url)
    {
        Assert.True(SpotifyLinkParser.TryParse(url, out var link));
        Assert.Equal(SpotifyLinkKind.Playlist, link!.Kind);
        Assert.Equal(Id, link.Id);
        Assert.Equal("https://open.spotify.com/embed/playlist/" + Id, link.EmbedUrl);
    }

    [Fact] // [AC-spotify-import-2]
    public void TryParse_AlbumAndTrack()
    {
        Assert.True(SpotifyLinkParser.TryParse("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy", out var a));
        Assert.Equal(SpotifyLinkKind.Album, a!.Kind);
        Assert.Equal("https://open.spotify.com/embed/album/4aawyAB9vmqN3uQ7FjRGTy", a.EmbedUrl);
        Assert.True(SpotifyLinkParser.TryParse("https://open.spotify.com/track/3sK8wGT43QFpWrvNQsrQya", out var t));
        Assert.Equal(SpotifyLinkKind.Track, t!.Kind);
    }

    [Theory] // [AC-spotify-import-4] [EDGE-spotify-import-2]
    [InlineData("https://open.spotify.com/artist/" + Id)]
    [InlineData("https://open.spotify.com/show/" + Id)]
    [InlineData("https://open.spotify.com/episode/" + Id)]
    [InlineData("https://spotify.link/abcdef")]
    [InlineData("https://www.spotify.com/playlist/" + Id)]
    [InlineData("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5")]
    [InlineData("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5MM")]
    [InlineData("https://open.spotify.com/playlist/..%2F..%2Fapi")]
    [InlineData("https://open.spotify.com/playlist/37i9dQZF1DX..BWIGoYBM5M")]
    [InlineData("https://evil.example/playlist/" + Id)]
    [InlineData("https://evil.example/open.spotify.com/playlist/" + Id)]
    [InlineData("spotify:playlist:" + Id)]
    [InlineData("")]
    [InlineData(null)]
    public void TryParse_Rejects(string? url) => Assert.False(SpotifyLinkParser.TryParse(url, out _));

    [Fact] // [AC-spotify-import-4] [EDGE-spotify-import-2]
    public void MediaUrlInfo_SpotifyHosts()
    {
        Assert.Equal(MediaService.Spotify, MediaUrlInfo.Classify("https://open.spotify.com/playlist/x"));
        Assert.Equal(MediaService.Spotify, MediaUrlInfo.Classify("https://spotify.link/x"));
        Assert.Equal(MediaService.Spotify, MediaUrlInfo.Classify("https://www.spotify.com/x"));
        Assert.Equal(MediaService.YouTube, MediaUrlInfo.Classify("https://www.youtube.com/watch?v=x"));
        Assert.Equal(MediaService.SoundCloud, MediaUrlInfo.Classify("https://soundcloud.com/a/b"));
        Assert.Equal(MediaService.Other, MediaUrlInfo.Classify("https://notspotify.com/x"));
    }

    [Theory] // [AC-spotify-import-4] [EDGE-spotify-import-35]
    [InlineData("spotify:playlist:" + Id, true)]
    [InlineData("  SPOTIFY:track:x", true)]
    [InlineData("https://open.spotify.com/playlist/" + Id, false)]
    [InlineData(null, false)]
    public void IsSpotifyUri(string? text, bool expected) => Assert.Equal(expected, SpotifyLinkParser.IsSpotifyUri(text));

    // ---- client ----

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    // Hangs until the caller's token is cancelled.
    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static SpotifyLink Link() { SpotifyLinkParser.TryParse("https://open.spotify.com/playlist/" + Id, out var l); return l!; }

    [Fact] // [AC-spotify-import-9] [EDGE-spotify-import-24]
    public async Task Client_SingleAnonymousGetToEmbed()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("playlist-50.html")) });
        using var client = new SpotifyEmbedClient(handler);
        var r = await client.FetchAsync(Link());
        Assert.Equal(SpotifyFetchStatus.Ok, r.Status);
        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal(Link().EmbedUrl, req.RequestUri!.ToString());
        Assert.Equal(SpotifyEmbedClient.BrowserUserAgent, req.Headers.UserAgent.ToString());
        Assert.Contains("Chrome/", SpotifyEmbedClient.BrowserUserAgent);
        Assert.Contains("Windows NT", SpotifyEmbedClient.BrowserUserAgent);
        Assert.False(req.Headers.Contains("Authorization"));
        Assert.False(req.Headers.Contains("Cookie"));
    }

    [Theory] // [AC-spotify-import-3] [AC-spotify-import-4] [EDGE-spotify-import-3] [EDGE-spotify-import-5]
    [InlineData(404, SpotifyFetchStatus.NotFound)]
    [InlineData(400, SpotifyFetchStatus.NotFound)]
    [InlineData(401, SpotifyFetchStatus.Unavailable)]
    [InlineData(403, SpotifyFetchStatus.Unavailable)]
    [InlineData(429, SpotifyFetchStatus.Unavailable)]
    [InlineData(500, SpotifyFetchStatus.Unavailable)]
    [InlineData(503, SpotifyFetchStatus.Unavailable)]
    public async Task Client_StatusMapping(int code, SpotifyFetchStatus expected)
    {
        using var client = new SpotifyEmbedClient(new FakeHandler(_ => new HttpResponseMessage((HttpStatusCode)code)));
        Assert.Equal(expected, (await client.FetchAsync(Link())).Status);
    }

    [Fact] // [AC-stop-now-5] [EDGE-stop-now-12]
    public async Task Client_UserCancelPropagates()
    {
        using var client = new SpotifyEmbedClient(new HangingHandler());
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.FetchAsync(Link(), cts.Token).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact] // [EDGE-spotify-import-5]
    public async Task Client_NetworkErrors()
    {
        using var a = new SpotifyEmbedClient(new FakeHandler(_ => throw new HttpRequestException("offline")));
        Assert.Equal(SpotifyFetchStatus.Network, (await a.FetchAsync(Link())).Status);
        using var b = new SpotifyEmbedClient(new FakeHandler(_ => throw new TaskCanceledException("timeout")));
        Assert.Equal(SpotifyFetchStatus.Network, (await b.FetchAsync(Link())).Status);
        using var c = new SpotifyEmbedClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new ByteArrayContent(new byte[] { 0x3C }) { Headers = { { "Content-Type", "text/html; charset=bogus-charset" } } } }));
        Assert.Equal(SpotifyFetchStatus.Unavailable, (await c.FetchAsync(Link())).Status);
    }

    [Fact] // [AC-spotify-import-3] [AC-spotify-import-4] [AC-spotify-import-10]
    public void MessageKeys_MapAndExist()
    {
        var en = Resw("en-US");
        Assert.Equal("Dlg_SpotifyNotFound", SpotifyEmbedClient.MessageKey(SpotifyFetchStatus.NotFound));
        Assert.Equal("Dlg_SpotifyUnavailable", SpotifyEmbedClient.MessageKey(SpotifyFetchStatus.Unavailable));
        Assert.Equal("Dlg_SpotifyNetwork", SpotifyEmbedClient.MessageKey(SpotifyFetchStatus.Network));
        Assert.Equal("Dlg_TrackListEmpty", SpotifyEmbedClient.MessageKey(SpotifyFetchStatus.Empty));
        foreach (var s in new[] { SpotifyFetchStatus.NotFound, SpotifyFetchStatus.Unavailable, SpotifyFetchStatus.Network, SpotifyFetchStatus.Empty })
            Assert.True(en.ContainsKey(SpotifyEmbedClient.MessageKey(s)));
        Assert.Contains("temporarily unavailable", en["Dlg_SpotifyUnavailable"]);
        Assert.Contains("CSV", en["Dlg_SpotifyUnavailable"]);
        Assert.Contains("private", en["Dlg_SpotifyNotFound"]);
        Assert.Contains("private", en["Dlg_TrackListEmpty"]);
    }

    [Fact] // [EDGE-spotify-import-24]
    public void Hygiene_NoTokenUse_FixturesRedacted_GitAttributes()
    {
        string client = File.ReadAllText(Path.Combine(RepoRoot(), "Tools", "SpotifyEmbedClient.cs"));
        foreach (var s in new[] { "UseCookies = false", "TimeSpan.FromSeconds(30)", "MaxResponseContentBufferSize = 10 * 1024 * 1024" })
            Assert.Contains(s, client);
        foreach (var file in new[] { "SpotifyEmbedParser.cs", "SpotifyEmbedClient.cs", "SpotifyLink.cs" })
        {
            string src = File.ReadAllText(Path.Combine(RepoRoot(), "Tools", file));
            foreach (var bad in new[] { "accessToken", "get_access_token", "api.spotify.com", "Authorization" })
                Assert.DoesNotContain(bad, src, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var f in Directory.GetFiles(Path.Combine(RepoRoot(), "devtools", "ScdAudioTests", "Fixtures", "spotify"), "*.html"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), "\"accessToken\":\"([^\"]*)\""))
                Assert.Equal("REDACTED", m.Groups[1].Value);

        string attrs = File.ReadAllText(Path.Combine(RepoRoot(), ".gitattributes"));
        Assert.Contains("devtools/ScdAudioTests/Fixtures/playlist-csv/*.csv -text", attrs);
        Assert.Contains("devtools/ScdAudioTests/Fixtures/spotify/*.html -text", attrs);

        var withChrome = Directory.GetFiles(Path.Combine(RepoRoot(), "Tools"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(RepoRoot(), "ui"), "*.cs"))
            .Where(f => File.ReadAllText(f).Contains("Chrome/", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        Assert.Equal(new[] { "SpotifyEmbedClient.cs" }, withChrome);
    }

    [SkippableFact] // [AC-spotify-import-5]
    public async Task Live_EmbedParsesAndTruncatesAt100()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("PICKLES_LIVE_SPOTIFY") == "1", "live Spotify check is opt-in");
        using var client = new SpotifyEmbedClient();
        var top = await client.FetchAsync(Link());
        Assert.Equal(SpotifyFetchStatus.Ok, top.Status);
        Assert.NotEmpty(top.List!.Tracks);
        SpotifyLinkParser.TryParse("https://open.spotify.com/playlist/37i9dQZF1DX4UtSsGT1Sbe", out var big);
        var r = await client.FetchAsync(big!);
        Assert.Equal(100, r.List!.Tracks.Count);
        Assert.Equal(100, r.List.TruncatedAt);
    }
}
