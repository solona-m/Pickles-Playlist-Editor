using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Xunit;
using M = Pickles_Playlist_Editor.Tools.YouTubeFallbackMatcher;

namespace ScdAudioTests;

public class TrackListDownloadTests : IDisposable
{
    private static string RepoRoot() => RuntimeTargetTests.RepoRoot();
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));
    private static string SpotifyFixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spotify", name));

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pickles-tracklist-test-" + Guid.NewGuid().ToString("N"));
    public TrackListDownloadTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static string SearchJson(params (string id, string title, string channel, double duration)[] entries) =>
        new JObject
        {
            ["entries"] = new JArray(entries.Select(e => new JObject
            { ["id"] = e.id, ["title"] = e.title, ["channel"] = e.channel, ["duration"] = e.duration }))
        }.ToString();

    private sealed class FakeYtDlp : IFallbackYtDlp
    {
        public List<string> Probes = new(), Searches = new(), Downloads = new();
        public Func<string, string> Search = q => SearchJson(("AAAAAAAAAAA", q, "Artist", 200));
        public Func<string, string, string?>? Download;
        public Func<string, CancellationToken, Task<string>>? SearchAsync;
        public Func<string, string, CancellationToken, Task<string?>>? DownloadAsync;

        Task<string> IFallbackYtDlp.ProbeSoundCloudTrackAsync(string url, CancellationToken ct) { Probes.Add(url); throw new InvalidOperationException("no probe for track lists"); }
        Task<string> IFallbackYtDlp.SearchYouTubeAsync(string query, CancellationToken ct)
        {
            Searches.Add(query);
            return SearchAsync != null ? SearchAsync(query, ct) : Task.FromResult(Search(query));
        }

        Task<string?> IFallbackYtDlp.DownloadYouTubeAudioAsync(string youtubeUrl, string dir, Action<YtDlpProgressInfo>? onProgress, CancellationToken ct)
        {
            Downloads.Add(youtubeUrl);
            if (DownloadAsync != null) return DownloadAsync(youtubeUrl, dir, ct);
            if (Download != null) return Task.FromResult(Download(youtubeUrl, dir));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "yt.ogg");
            File.WriteAllText(file, "ogg");
            return Task.FromResult<string?>(file);
        }
    }

    // Search results that match exactly the track whose title is in the query ("Artist Title").
    private static string MatchingSearch(string q) => SearchJson(("AAAAAAAAAAA", q.Replace("Artist ", "") + " (Official Video)", "Artist", 200));

    private static ImportTrackList List(bool isList, params (string title, string? artist, double? seconds)[] tracks) =>
        new("My List", tracks.Select((t, i) => new ImportTrack(i + 1, t.title, t.artist, t.seconds)).ToList(), isList, null);

    private Task<YtDlpDownloadResult> Run(ImportTrackList list, FakeYtDlp fake, Action<YtDlpProgressInfo>? progress = null, CancellationToken ct = default) =>
        YtDlpService.DownloadTrackListAsync(list, _dir, fake, progress, ct);

    // ---- orchestration ----

    [Fact] // [AC-spotify-import-1] [AC-spotify-import-6] [EDGE-spotify-import-22]
    public async Task DownloadTrackList_SourceOrder()
    {
        var fake = new FakeYtDlp { Search = q => q.Contains("Two") ? SearchJson() : MatchingSearch(q) };
        var r = await Run(List(true, ("One", "Artist", 200), ("Two", "Artist", 200), ("Three", "Artist", 200)), fake);
        Assert.Equal(new[] { "One.ogg", "Three.ogg" }, r.DownloadedFiles.Select(Path.GetFileName));
        Assert.Equal(new[] { FallbackSkipReason.None, FallbackSkipReason.NoConfidentMatch, FallbackSkipReason.None }, r.Fallbacks.Select(f => f.Reason));
        Assert.Equal("Artist - One", r.Fallbacks[0].SoundCloudTitle);
        Assert.Empty(fake.Probes);
        Assert.True(r.IsPlaylist);
        Assert.Equal("My List", r.Title);
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    [Fact] // [EDGE-spotify-import-22]
    public async Task DownloadTrackList_DuplicateTitles()
    {
        var r = await Run(List(true, ("Song", "Artist", 200), ("Song", "Artist", 200)), new FakeYtDlp { Search = MatchingSearch });
        Assert.Equal(new[] { "Song.ogg", "Song (2).ogg" }, r.DownloadedFiles.Select(Path.GetFileName));
    }

    [Fact] // [AC-spotify-import-2] [EDGE-spotify-import-8]
    public async Task DownloadTrackList_SingleUnnumbered()
    {
        var r = await Run(List(false, ("One", "Artist", 200)), new FakeYtDlp { Search = MatchingSearch });
        Assert.Equal("One.ogg", Path.GetFileName(Assert.Single(r.DownloadedFiles)));
        Assert.False(r.IsPlaylist);
    }

    [Fact] // [EDGE-spotify-import-9] [EDGE-spotify-import-16]
    public async Task DownloadTrackList_NoDurationIsNoDetails()
    {
        var fake = new FakeYtDlp { Search = MatchingSearch };
        var r = await Run(List(true, ("One", "Artist", null), ("Two", "Artist", 200)), fake);
        Assert.Equal(FallbackSkipReason.NoDetails, r.Fallbacks[0].Reason);
        Assert.Single(fake.Searches);
    }

    [Fact] // [EDGE-spotify-import-19]
    public async Task DownloadTrackList_CapsAt200()
    {
        Assert.Equal(200, YtDlpService.MaxTrackListTracks);
        var fake = new FakeYtDlp { Search = _ => SearchJson() };
        var totals = new List<int>();
        var tracks = Enumerable.Range(1, 205).Select(i => ($"T{i}", (string?)"Artist", (double?)200)).ToArray();
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(true, tracks), fake, p => totals.Add(p.Total)));
        Assert.Equal(200, fake.Searches.Count);
        Assert.Equal(205, ex.Fallbacks.Count);
        Assert.All(ex.Fallbacks.Skip(200), f => Assert.Equal(FallbackSkipReason.TooMany, f.Reason));
        Assert.All(totals, t => Assert.Equal(200, t));
    }

    [Fact] // [EDGE-spotify-import-20]
    public async Task DownloadTrackList_YouTubeBlockedStopsRest()
    {
        var onSearch = new FakeYtDlp { Search = _ => throw new Exception("Sign in to confirm you're not a bot") };
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(true, ("A", "Artist", 200), ("B", "Artist", 200)), onSearch));
        Assert.Single(onSearch.Searches);
        Assert.All(ex.Fallbacks, f => Assert.Equal(FallbackSkipReason.YouTubeBlocked, f.Reason));

        var onDownload = new FakeYtDlp { Search = MatchingSearch, Download = (_, _) => throw new Exception("Sign in to confirm your age") };
        ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(true, ("A", "Artist", 200), ("B", "Artist", 200)), onDownload));
        Assert.Single(onDownload.Downloads);
        Assert.All(ex.Fallbacks, f => Assert.Equal(FallbackSkipReason.YouTubeBlocked, f.Reason));
    }

    [Fact] // [AC-spotify-import-8] [EDGE-spotify-import-21]
    public async Task DownloadTrackList_NothingMatched_Throws()
    {
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() =>
            Run(List(true, ("A", "Artist", 200), ("B", "Artist", 200)), new FakeYtDlp { Search = _ => SearchJson() }));
        Assert.Equal(2, ex.Fallbacks.Count);
        Assert.Equal("TrackList_NoneFound", YtDlpService.NoneImportedMessageKey(ex.Fallbacks));
    }

    private static FallbackTrackResult R(FallbackSkipReason reason) => new("t", reason, null);

    public static IEnumerable<object[]> DominantCases() => new[]
    {
        new object[] { new[] { FallbackSkipReason.NoDetails, FallbackSkipReason.NoDetails }, "TrackList_NoneNoDetails" },
        new object[] { new[] { FallbackSkipReason.SearchFailed }, "TrackList_NoneSearchFailed" },
        new object[] { new[] { FallbackSkipReason.SearchFailed, FallbackSkipReason.YouTubeBlocked }, "TrackList_YouTubeBlocked" },
        new object[] { new[] { FallbackSkipReason.NoDetails, FallbackSkipReason.NoConfidentMatch }, "TrackList_NoneFound" },
        new object[] { new[] { FallbackSkipReason.NoDetails, FallbackSkipReason.TooMany, FallbackSkipReason.Stopped }, "TrackList_NoneNoDetails" },
        new object[] { new[] { FallbackSkipReason.Stopped }, "TrackList_NoneFound" },
    };

    [Theory] // [AC-spotify-import-8] [EDGE-spotify-import-41] [EDGE-spotify-import-42]
    [MemberData(nameof(DominantCases))]
    public void NoneImportedMessageKey_DominantReason(FallbackSkipReason[] reasons, string expected)
    {
        string key = YtDlpService.NoneImportedMessageKey(reasons.Select(R).ToList());
        Assert.Equal(expected, key);
        Assert.True(Resw("en-US").ContainsKey(key));
    }

    [Fact] // [EDGE-spotify-import-42]
    public async Task CsvWithoutDurations_EndToEnd_NoUsableLengths()
    {
        var list = PlaylistCsvParser.Parse("Track Name,Artist,Duration (ms)\nA,X,\nB,Y,\n", "p").List!;
        var fake = new FakeYtDlp();
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(list, fake));
        Assert.Empty(fake.Searches);
        Assert.Equal("TrackList_NoneNoDetails", YtDlpService.NoneImportedMessageKey(ex.Fallbacks));
    }

    // A stop fired in track 2's start report: SearchAndPlaceAsync's entry check stops it, and the halt covers track 3.
    [Fact] // [AC-spotify-import-11] [EDGE-spotify-import-38] [AC-stop-now-3] [EDGE-stop-now-2]
    public async Task DownloadTrackList_StopAtNextTrackStart()
    {
        using var cts = new CancellationTokenSource();
        var fake = new FakeYtDlp { Search = MatchingSearch };
        var r = await Run(List(true, ("One", "Artist", 200), ("Two", "Artist", 200), ("Three", "Artist", 200)), fake,
            p => { if (p.Current == 2) cts.Cancel(); }, cts.Token);
        Assert.Equal(new[] { FallbackSkipReason.None, FallbackSkipReason.Stopped, FallbackSkipReason.Stopped }, r.Fallbacks.Select(f => f.Reason));
        Assert.Single(r.DownloadedFiles);
        Assert.Single(fake.Searches);
        Assert.Single(fake.Downloads);
    }

    [Fact] // [EDGE-spotify-import-38] [AC-stop-now-3] [EDGE-stop-now-1] [EDGE-stop-now-2]
    public async Task DownloadTrackList_StopBeforeFirst()
    {
        var fake = new FakeYtDlp { Search = MatchingSearch };
        var tracks = Enumerable.Range(1, 202).Select(i => ($"T{i}", (string?)"Artist", (double?)200)).ToArray();
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(true, tracks), fake, ct: new CancellationToken(true)));
        Assert.Empty(fake.Searches);
        Assert.All(ex.Fallbacks.Take(200), f => Assert.Equal(FallbackSkipReason.Stopped, f.Reason));
        Assert.All(ex.Fallbacks.Skip(200), f => Assert.Equal(FallbackSkipReason.TooMany, f.Reason));
    }

    // ---- stop-now ----

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private ImportTrackList ThreeTracks() => List(true, ("One", "Artist", 200), ("Two", "Artist", 200), ("Three", "Artist", 200));

    [Fact] // [AC-stop-now-1] [EDGE-stop-now-3]
    public async Task DownloadTrackList_StopDuringSearch_CancelsAtOnce()
    {
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var fake = new FakeYtDlp
        {
            SearchAsync = async (_, ct) => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return ""; },
        };
        var run = Run(ThreeTracks(), fake, ct: cts.Token);
        await started.Task.WaitAsync(Limit);
        cts.Cancel();
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => run.WaitAsync(Limit));
        Assert.All(ex.Fallbacks, f => Assert.Equal(FallbackSkipReason.Stopped, f.Reason));
        Assert.Single(fake.Searches);
        Assert.Empty(fake.Downloads);
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    [Fact] // [AC-stop-now-1] [AC-stop-now-3] [AC-stop-now-4] [EDGE-stop-now-5]
    public async Task DownloadTrackList_StopDuringDownload_KeepsFinishedDropsPartial()
    {
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var fake = new FakeYtDlp { Search = MatchingSearch };
        fake.DownloadAsync = async (url, dir, ct) =>
        {
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir, "yt.ogg");
            File.WriteAllText(f, "ogg");
            if (fake.Downloads.Count == 1) return f;
            started.TrySetResult(); // track 2: a partial file, then hang until killed
            await Task.Delay(Timeout.Infinite, ct);
            return f;
        };
        var run = Run(ThreeTracks(), fake, ct: cts.Token);
        await started.Task.WaitAsync(Limit);
        cts.Cancel();
        var r = await run.WaitAsync(Limit);
        Assert.Equal(new[] { "One.ogg" }, r.DownloadedFiles.Select(Path.GetFileName));
        Assert.Equal(new[] { FallbackSkipReason.None, FallbackSkipReason.Stopped, FallbackSkipReason.Stopped }, r.Fallbacks.Select(f => f.Reason));
        Assert.Empty(Directory.GetDirectories(_dir));
        Assert.Equal(new[] { "One.ogg" }, Directory.GetFiles(_dir, "*.ogg", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.Equal(2, fake.Downloads.Count);
    }

    [Fact] // [EDGE-stop-now-4]
    public async Task DownloadTrackList_StopAfterSearch_NoDownload()
    {
        using var cts = new CancellationTokenSource();
        var fake = new FakeYtDlp { SearchAsync = (q, _) => { cts.Cancel(); return Task.FromResult(MatchingSearch(q)); } };
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(false, ("One", "Artist", 200)), fake, ct: cts.Token));
        Assert.Equal(FallbackSkipReason.Stopped, Assert.Single(ex.Fallbacks).Reason);
        Assert.Empty(fake.Downloads);
    }

    [Fact] // [AC-stop-now-4] [EDGE-stop-now-6]
    public async Task DownloadTrackList_StopAfterDownloadBeforePlace_Discards()
    {
        using var cts = new CancellationTokenSource();
        var fake = new FakeYtDlp { Search = MatchingSearch };
        fake.DownloadAsync = (_, dir, _) =>
        {
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir, "yt.ogg");
            File.WriteAllText(f, "ogg");
            cts.Cancel();
            return Task.FromResult<string?>(f);
        };
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(false, ("One", "Artist", 200)), fake, ct: cts.Token));
        Assert.Equal(FallbackSkipReason.Stopped, Assert.Single(ex.Fallbacks).Reason);
        Assert.Empty(Directory.GetFiles(_dir, "*.ogg", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    [Fact] // [EDGE-stop-now-7]
    public async Task DownloadTrackList_ErrorAfterCancelIsStopped()
    {
        const string signIn = "yt-dlp failed (1): Sign in to confirm you're not a bot";
        using (var cts = new CancellationTokenSource())
        {
            var fake = new FakeYtDlp { SearchAsync = (_, _) => { cts.Cancel(); throw new InvalidOperationException(signIn); } };
            var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(false, ("One", "Artist", 200)), fake, ct: cts.Token));
            Assert.Equal(FallbackSkipReason.Stopped, Assert.Single(ex.Fallbacks).Reason);
        }
        using (var cts = new CancellationTokenSource())
        {
            var fake = new FakeYtDlp { Search = MatchingSearch, DownloadAsync = (_, _, _) => { cts.Cancel(); throw new InvalidOperationException(signIn); } };
            var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(List(false, ("One", "Artist", 200)), fake, ct: cts.Token));
            Assert.Equal(FallbackSkipReason.Stopped, Assert.Single(ex.Fallbacks).Reason);
        }
    }

    // Only the loop's own ct branch can make a no-duration track Stopped instead of NoDetails.
    [Fact] // [EDGE-stop-now-15] [EDGE-stop-now-2]
    public async Task DownloadTrackList_LoopBranchStopsBeforeDetails()
    {
        var fake = new FakeYtDlp();
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() =>
            Run(List(true, ("A", "Artist", null), ("B", "Artist", 200)), fake, ct: new CancellationToken(true)));
        Assert.Equal(new[] { FallbackSkipReason.Stopped, FallbackSkipReason.Stopped }, ex.Fallbacks.Select(f => f.Reason));
        Assert.Empty(fake.Searches);
    }

    [Fact] // [EDGE-stop-now-17]
    public async Task DownloadTrackList_BlockedCarriesThrough_HaltBeforeCt()
    {
        var fake = new FakeYtDlp { SearchAsync = (_, _) => throw new InvalidOperationException("yt-dlp failed (1): Sign in to confirm you're not a bot") };
        var ex = await Assert.ThrowsAsync<YtDlpDownloadException>(() => Run(ThreeTracks(), fake));
        Assert.All(ex.Fallbacks, f => Assert.Equal(FallbackSkipReason.YouTubeBlocked, f.Reason));
        Assert.Single(fake.Searches);

        string loop = Method(Src("Tools", "YtDlpService.TrackList.cs"), "internal static async Task<YtDlpDownloadResult> DownloadTrackListAsync");
        InOrder(loop, "halt is { } reason", "ct.IsCancellationRequested");
        string caught = Method(Dialog(), "private async Task<bool> RunTrackListAsync");
        InOrder(caught, "catch (YtDlpDownloadException", "if (_stopRequested) return false;", "NoneImportedMessageKey(");
    }

    [Fact] // [AC-stop-now-4] [EDGE-stop-now-14]
    public void CollectDownloadedFiles_IgnoresPartialInSubfolder()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "yt-track-2"));
        File.WriteAllText(Path.Combine(_dir, "yt-track-2", "partial.ogg"), "x");
        File.WriteAllText(Path.Combine(_dir, "00001 - One.ogg"), "x");
        Assert.Equal(new[] { "One.ogg" }, YtDlpService.CollectDownloadedFiles(_dir, true).Select(Path.GetFileName));
    }

    [Fact] // [AC-spotify-import-1]
    public async Task DownloadTrackList_ProgressDisplayName()
    {
        var seen = new List<YtDlpProgressInfo>();
        await Run(List(true, ("One", "Artist", 200), ("Two", null, 200)), new FakeYtDlp { Search = q => SearchJson(("AAAAAAAAAAA", q + " (Official Video)", "Artist", 200)) }, seen.Add);
        Assert.Contains(seen, p => p.FallbackTitle == "Artist - One" && p.Current == 1 && p.Total == 2);
        Assert.Contains(seen, p => p.FallbackTitle == "Two" && p.Current == 2);
    }

    // ---- title normalization (D5) ----

    private static ScTitleParts Parts(ImportTrack t)
    {
        var info = t.ToTrackInfo()!;
        return M.ParseScTitle(info.Title, info.Artist);
    }

    [Fact] // [EDGE-spotify-import-12]
    public void ToTrackInfo_FixtureSuffixes()
    {
        var p100 = SpotifyEmbedParser.Parse(SpotifyFixture("playlist-100.html")).List!.Tracks;
        var album = SpotifyEmbedParser.Parse(SpotifyFixture("album.html")).List!.Tracks;
        var cases = new (ImportTrack track, string raw, string expected, string[] tokens)[]
        {
            (p100[0], "Hungry Like the Wolf - 2009 Remaster", "Hungry Like the Wolf", Array.Empty<string>()),
            (p100[24], "Smooth Operator - Single Version", "Smooth Operator", Array.Empty<string>()),
            (p100[34], "Should I Stay or Should I Go - Remastered", "Should I Stay or Should I Go", Array.Empty<string>()),
            (p100[84], "Flashdance...What a Feeling - Radio Edit", "Flashdance...What a Feeling - Radio Edit", new[] { "radio", "edit" }),
            (p100[12], "Holding Out for a Hero - From \"Footloose\" Soundtrack", "Holding Out for a Hero (From \"Footloose\" Soundtrack)", Array.Empty<string>()),
            (album[17], "International Love (feat. Chris Brown) - Jump Smokers Extended Mix",
                "International Love (feat. Chris Brown) (Jump Smokers Extended Mix)", new[] { "jump", "smokers", "extended", "mix" }),
        };
        foreach (var (track, raw, expected, tokens) in cases)
        {
            Assert.Equal(raw, track.Title);
            var info = track.ToTrackInfo()!;
            Assert.Equal(expected, info.Title);
            var parts = M.ParseScTitle(info.Title, info.Artist);
            Assert.Equal(tokens, parts.VersionTokens);
            Assert.Null(parts.RequiredSequence);
        }
    }

    [Theory] // [EDGE-spotify-import-36]
    [InlineData("Song - Live", "live")]
    [InlineData("Song - Acoustic", "acoustic")]
    [InlineData("Song - Instrumental", "instrumental")]
    [InlineData("Song - Original Mix", "original mix")]
    public void ToTrackInfo_VersionOnlySuffixRequired(string title, string tokens)
    {
        var t = new ImportTrack(1, title, "Artist", 200);
        Assert.Equal(title, t.ToTrackInfo()!.Title);
        Assert.Equal(tokens.Split(' '), Parts(t).VersionTokens);
    }

    [Fact] // [EDGE-spotify-import-36]
    public void ToTrackInfo_LiveRejectsStudio()
    {
        var info = new ImportTrack(1, "Song - Live", "Artist", 200).ToTrackInfo()!;
        Assert.Null(M.SelectCandidate(info, new[] { new YtCandidate("AAAAAAAAAAA", "Artist - Song", "Artist", 200, null, 1) }));
        Assert.NotNull(M.SelectCandidate(info, new[] { new YtCandidate("AAAAAAAAAAA", "Artist - Song (Live)", "Artist", 200, null, 1) }));
    }

    [Theory] // [EDGE-spotify-import-37]
    [InlineData("Song (Artist - Remix)", "Song (Artist - Remix)", "artist remix")]
    [InlineData("Song - Jump Remix [Clean]", "Song (Jump Remix)", "jump remix")]
    [InlineData("Song - Jump Remix [Club Mix]", "Song (Jump Remix Club Mix)", "jump remix club mix")]
    [InlineData("Song - Remastered [Mono]", "Song", "")]
    [InlineData("Song - Acoustic [Single Version]", "Song - Acoustic", "acoustic")]
    [InlineData("Song - 2009 Remaster [Live]", "Song - 2009 Remaster Live", "2009 remaster live")]
    public void ToTrackInfo_BracketHandling(string title, string expected, string tokens)
    {
        var t = new ImportTrack(1, title, "Artist", 200);
        Assert.Equal(expected, t.ToTrackInfo()!.Title);
        var parts = Parts(t);
        Assert.Equal(tokens.Split(' ', StringSplitOptions.RemoveEmptyEntries), parts.VersionTokens);
        Assert.Null(parts.RequiredSequence);
    }

    [Fact] // [EDGE-spotify-import-12]
    public void SuffixMatching_EndToEnd()
    {
        var wolf = new ImportTrack(1, "Hungry Like the Wolf - 2009 Remaster", "Duran Duran", 220.626).ToTrackInfo()!;
        Assert.NotNull(M.SelectCandidate(wolf, new[] { new YtCandidate("AAAAAAAAAAA", "Duran Duran - Hungry Like the Wolf (Official Video)", "Duran Duran", 221, null, 1) }));
        Assert.Null(M.SelectCandidate(wolf, new[] { new YtCandidate("AAAAAAAAAAA", "Duran Duran - Hungry Like the Wolf (Live)", "Duran Duran", 221, null, 1) }));

        var sade = new ImportTrack(1, "Smooth Operator - Single Version", "Sade", 258.693).ToTrackInfo()!;
        Assert.NotNull(M.SelectCandidate(sade, new[] { new YtCandidate("AAAAAAAAAAA", "Sade - Smooth Operator (Official Video)", "Sade", 259, null, 1) }));
        // Short-title limitation of the unchanged matcher: reported as no match, never fixed by editing matcher rules.
        Assert.Null(M.SelectCandidate(sade, new[] { new YtCandidate("AAAAAAAAAAA", "Sade - Smooth Operator - Official - 1984", "Sade", 259, null, 1) }));

        var jump = new ImportTrack(1, "International Love (feat. Chris Brown) - Jump Smokers Extended Mix", "Pitbull", 309.626).ToTrackInfo()!;
        Assert.Null(M.SelectCandidate(jump, new[] { new YtCandidate("AAAAAAAAAAA", "Pitbull - International Love ft. Chris Brown", "Pitbull", 309, null, 1) }));
        Assert.NotNull(M.SelectCandidate(jump, new[] { new YtCandidate("AAAAAAAAAAA", "International Love (Jump Smokers Extended Mix)", "Pitbull", 309, null, 1) }));

        Assert.Equal("Artist - Song", new ImportTrack(1, "Artist - Song", "Artist", 200).ToTrackInfo()!.Title);
    }

    [Fact] // [EDGE-spotify-import-29]
    public void ToTrackInfo_NullArtistUnchanged()
    {
        Assert.Equal("Artist - Song", new ImportTrack(1, "Artist - Song", null, 200).ToTrackInfo()!.Title);
        Assert.Equal("Song - 2009 Remaster", new ImportTrack(1, "Song - 2009 Remaster", " ", 200).ToTrackInfo()!.Title);
        Assert.Null(new ImportTrack(1, "Song", "A", null).ToTrackInfo());
        Assert.Null(new ImportTrack(1, "Song", "A", 0).ToTrackInfo());
    }

    [Fact] // [AC-spotify-import-1] [EDGE-spotify-import-12]
    public void Fixture100_FirstQuery()
    {
        var first = SpotifyEmbedParser.Parse(SpotifyFixture("playlist-100.html")).List!.Tracks[0];
        Assert.Equal("Duran Duran Hungry Like the Wolf", M.BuildSearchQuery(first.ToTrackInfo()!));
    }

    [Theory] // [EDGE-spotify-import-23]
    [InlineData("Song \" --allow-unplayable-formats \\")]
    [InlineData("-x --exec calc")]
    [InlineData("Tab\tand\u0001control")]
    [InlineData("😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀")]
    public async Task HostileTitles_QueryAndFileNameSafe(string title)
    {
        var info = new ImportTrack(1, title, "A\"rtist", 200).ToTrackInfo()!;
        string q = M.BuildSearchQuery(info);
        Assert.DoesNotContain("\"", q);
        Assert.DoesNotContain("\\", q);
        Assert.False(q.Any(char.IsControl));
        Assert.True(q.Length <= 120);
        Assert.False(q.StartsWith("-"));
        string args = YtDlpService.BuildFallbackSearchArgs(q, "");
        Assert.Contains("-- \"ytsearch5:", args);
        string unquoted = Regex.Replace(args, "\"[^\"]*\"", "\"\"");
        foreach (var f in new[] { "--allow-unplayable-formats", "--exec", "--external-downloader" })
            Assert.DoesNotContain(f, unquoted);

        var fake = new FakeYtDlp { Search = q2 => SearchJson(("AAAAAAAAAAA", "whatever", "x", 200)) };
        var list = new ImportTrackList("L", new[] { new ImportTrack(1, title, null, 200) }, true, null);
        try
        {
            var r = await YtDlpService.DownloadTrackListAsync(list, _dir, fake, null, CancellationToken.None);
            foreach (var f in r.DownloadedFiles)
                Assert.DoesNotContain(Path.GetFileName(f), c => Path.GetInvalidFileNameChars().Contains(c));
        }
        catch (YtDlpDownloadException) { }

        // A matchable hostile title: the placed file name must still be safe.
        var hostile = new ImportTrackList("L", new[] { new ImportTrack(1, "Song: A/B?*", "Artist", 200) }, true, null);
        var placed = await YtDlpService.DownloadTrackListAsync(hostile, _dir, new FakeYtDlp { Search = MatchingSearch }, null, CancellationToken.None);
        Assert.NotEmpty(placed.DownloadedFiles);
        foreach (var f in placed.DownloadedFiles)
            Assert.DoesNotContain(Path.GetFileName(f), c => Path.GetInvalidFileNameChars().Contains(c));

        string[] exact = { "--allow-unplayable-formats", "--hls-use-mpegts", "--load-info-json", "--external-downloader", "--downloader " };
        foreach (var file in new[] { "YtDlpService.TrackList.cs", "SpotifyEmbedClient.cs", "PlaylistCsvParser.cs" })
            Assert.All(exact, f => Assert.DoesNotContain(f, Src("Tools", file), StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [AC-spotify-import-9]
    public void TrackList_CookielessLiveCalls()
    {
        string src = Src("Tools", "YtDlpService.TrackList.cs");
        Assert.Contains("new LiveFallbackYtDlp(", src);
        foreach (var bad in new[] { "CookiesArg", "CreateSoundCloudCookieJar", "--cookies" })
            Assert.DoesNotContain(bad, src);
    }

    [Fact] // [EDGE-spotify-import-28]
    public void Refactor_SharedHelper()
    {
        string fallback = Src("Tools", "YtDlpService.Fallback.cs");
        Assert.True(Regex.Matches(fallback, @"SearchAndPlaceAsync\(").Count >= 2);
        Assert.Contains("SearchAndPlaceAsync(", Src("Tools", "YtDlpService.TrackList.cs"));
    }

    [Fact] // [EDGE-spotify-import-28]
    public void FormatOutcomeLog_Label()
    {
        var r = new FallbackTrackResult("Title", FallbackSkipReason.None, "YT");
        Assert.Equal("SoundCloud track 1 'Title': None 'YT'", M.FormatOutcomeLog("1", r));
        Assert.Equal("Playlist track 1 'Title': None 'YT'", M.FormatOutcomeLog("1", r, "Playlist track"));
    }

    [Fact] // [EDGE-spotify-import-28]
    public void Matcher_RulesUntouched()
    {
        Assert.Equal(new[] { "original", "radio", "extended", "club", "mix", "edit", "remix", "vip", "live", "version", "rework", "dub",
            "instrumental", "acoustic", "remaster", "remastered", "flip", "bootleg", "demo", "cut" }.OrderBy(x => x), M.VersionOnlyWords.OrderBy(x => x));
        var field = typeof(M).GetField("VersionGroupWords", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True(field.IsPrivate);
        var group = (HashSet<string>)field.GetValue(null)!;
        Assert.Equal(new[] { "remix", "edit", "vip", "flip", "bootleg", "version", "mix", "rework" }.OrderBy(x => x), group.OrderBy(x => x));
    }

    // ---- report ----

    private static readonly FallbackReportFormats Lists = new(
        "Imported from YouTube:", "• {0} (YouTube: {1})", "Left out:", "• {0} ({1})", "…and {0} more",
        new Dictionary<FallbackSkipReason, string> { [FallbackSkipReason.NoConfidentMatch] = "no match", [FallbackSkipReason.Stopped] = "stopped" });
    private static readonly TrackListReportFormats English = new("Imported {0} of {1} tracks.", "Only the first {0} were imported.", "Added to {0}.", Lists);

    [Fact] // [AC-spotify-import-8] [AC-spotify-import-5] [EDGE-spotify-import-34]
    public void ComposeTrackList()
    {
        var results = new List<FallbackTrackResult>
        {
            new("A - One", FallbackSkipReason.None, "One (Official)"),
            new("A - Two", FallbackSkipReason.None, "Two (Official)"),
            new("A - Three", FallbackSkipReason.NoConfidentMatch, null),
        };
        string text = FallbackReportText.ComposeTrackList(results, null, null, English);
        Assert.StartsWith("Imported 2 of 3 tracks.", text);
        Assert.DoesNotContain("first", text);
        Assert.DoesNotContain("Added to", text);
        Assert.Contains("• A - One (YouTube: One (Official))", text);
        Assert.Contains("• A - Three (no match)", text);

        string truncated = FallbackReportText.ComposeTrackList(results, 100, "Mix", English);
        Assert.Contains("Only the first 100 were imported.", truncated);
        Assert.Contains("Added to Mix.", truncated);

        var many = Enumerable.Range(1, 40).Select(i => new FallbackTrackResult($"T{i}", FallbackSkipReason.None, "Y")).ToList();
        string all = FallbackReportText.ComposeTrackList(many, null, null, English);
        Assert.Equal(40, all.Split('\n').Count(l => l.StartsWith("• ")));
        Assert.DoesNotContain("more", all);
        Assert.Equal(15, FallbackReportText.Compose(many, Lists).Split('\n').Count(l => l.StartsWith("• ")));

        var capped = many.Concat(Enumerable.Range(1, 5000).Select(i => new FallbackTrackResult($"C{i}", FallbackSkipReason.TooMany, null))).ToList();
        string cappedText = FallbackReportText.ComposeTrackList(capped, null, null, English);
        Assert.Equal(41, cappedText.Split('\n').Count(l => l.StartsWith("• ")));
        Assert.Contains("5000", cappedText);
        Assert.DoesNotContain("C1 ", cappedText);
    }

    // ---- strings ----

    internal static readonly string[] NewKeys =
    {
        "Dlg_SpotifyUnavailable", "Dlg_SpotifyNotFound", "Dlg_SpotifyNetwork", "Dlg_SpotifyUnsupportedLink", "Dlg_TrackListEmpty",
        "Prog_ReadingSpotify", "Prog_TrackListSearching", "Prog_Stopping", "Spotify_DefaultPlaylist",
        "ImportCsvButton.Content", "OpenExportifyLink.Content", "TrackListStopButton.Content",
        "Csv_Selected", "Csv_NoTitleColumn", "Csv_NoDurationColumn", "Csv_ReadFailed",
        "Dlg_TrackList_Title", "TrackList_Summary", "TrackList_Truncated", "TrackList_AddedToExisting",
        "TrackList_MatchedHeader", "TrackList_SkippedHeader", "TrackList_Reason_NoDetails", "TrackList_Reason_TooMany",
        "TrackList_Reason_Stopped", "TrackList_NoneFound", "TrackList_NoneNoDetails", "TrackList_NoneSearchFailed", "TrackList_YouTubeBlocked",
    };

    private static Dictionary<string, string> Resw(string locale) =>
        XDocument.Load(Path.Combine(RepoRoot(), "Strings", locale, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    private static string Placeholders(string s) =>
        string.Join(",", Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Distinct().OrderBy(x => x));

    [Fact] // [AC-spotify-import-10] [AC-spotify-import-12]
    public void Resw_TrackListKeysInAllLocales()
    {
        Assert.Equal(29, NewKeys.Distinct().Count());
        var en = Resw("en-US");
        foreach (var locale in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
        {
            var strings = Resw(locale);
            foreach (var key in NewKeys.Append("Dlg_EnterYouTubeUrl"))
            {
                Assert.True(strings.TryGetValue(key, out var value) && value.Trim().Length > 0, $"{locale}: {key}");
                Assert.Equal(Placeholders(en[key]), Placeholders(value!));
            }
            Assert.Contains("Spotify", strings["Dlg_EnterYouTubeUrl"]);
            Assert.True(strings.ContainsKey("StopButton.Label"), "orphan key left alone");
        }
        Assert.Contains("{0}", en["Prog_TrackListSearching"]);
        Assert.Contains("{2}", en["Prog_TrackListSearching"]);
    }

    private static readonly Dictionary<string, string[]> AllowedSuffixes = new()
    {
        ["ContentDialog"] = new[] { "Title", "PrimaryButtonText", "CloseButtonText", "SecondaryButtonText" },
        ["TextBlock"] = new[] { "Text" },
        ["ComboBoxItem"] = new[] { "Content" },
        ["Button"] = new[] { "Content" },
        ["HyperlinkButton"] = new[] { "Content" },
        ["TextBox"] = new[] { "PlaceholderText", "Header" },
        ["ComboBox"] = new[] { "Header", "PlaceholderText" },
    };

    private static bool Allowed(string element, string suffix) =>
        AllowedSuffixes.TryGetValue(element, out var s) && s.Contains(suffix);

    [Fact] // [AC-spotify-import-10] [EDGE-spotify-import-45]
    public void Xaml_UidKeysMatchElementProperties()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Load(Path.Combine(RepoRoot(), "ui", "YouTubeDownloadDialog.xaml"));
        var uids = doc.Descendants().Where(e => e.Attribute(x + "Uid") != null)
            .ToDictionary(e => (string)e.Attribute(x + "Uid")!, e => e.Name.LocalName);
        Assert.DoesNotContain("StopButton", uids.Keys);
        Assert.Equal("Button", uids["TrackListStopButton"]);
        Assert.Equal("HyperlinkButton", uids["OpenExportifyLink"]);

        var en = Resw("en-US");
        foreach (var (uid, element) in uids)
            foreach (var key in en.Keys.Where(k => k.StartsWith(uid + ".", StringComparison.Ordinal)))
                Assert.True(Allowed(element, key[(uid.Length + 1)..]), $"{key} on {element}");

        Assert.False(Allowed("Button", "Label")); // what x:Uid="StopButton" would hit
    }

    // ---- wiring (source and XAML) ----

    private static string Method(string src, string signatureStart)
    {
        int at = src.IndexOf(signatureStart, StringComparison.Ordinal);
        Assert.True(at >= 0, signatureStart);
        int open = src.IndexOf('{', at), depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[at..(i + 1)];
        }
        return src[at..];
    }

    private static void InOrder(string text, params string[] parts)
    {
        int at = -1;
        foreach (var p in parts)
        {
            int next = text.IndexOf(p, at + 1, StringComparison.Ordinal);
            Assert.True(next > at, $"'{p}' not found after position {at}");
            at = next;
        }
    }

    private static string Dialog() => Src("ui", "YouTubeDownloadDialog.xaml.cs");
    private static string DialogXaml() => Src("ui", "YouTubeDownloadDialog.xaml");

    [Fact] // [AC-spotify-import-12] [EDGE-spotify-import-43] [EDGE-spotify-import-44]
    public void Exportify_And_DownloadsFolder()
    {
        string xaml = DialogXaml();
        Assert.Matches("<HyperlinkButton[^>]*x:Uid=\"OpenExportifyLink\"[^>]*Click=\"OpenExportifyLink_Click\"", xaml);
        Assert.DoesNotContain("NavigateUri", xaml);
        string dialog = Dialog();
        Assert.Contains("ExportifyUrl = \"https://exportify.net\"", dialog);
        string handler = Method(dialog, "private void OpenExportifyLink_Click");
        InOrder(handler, "try", "Process.Start(", "UseShellExecute = true", "catch", "LogWarn");
        Assert.Contains("ExportifyUrl", handler);
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(RepoRoot(), "Tools"), "*.cs"), f => File.ReadAllText(f).Contains("exportify.net"));

        Assert.Contains("PickSingleFileFromAsync(DownloadsFolder.Resolve(), \".csv\")", dialog);
        string main = Src("ui", "MainWindow.cs");
        Assert.Contains("InitialDirectory", main);
        Assert.Contains("PickSingleFileAsync(params string[] extensions) => PickSingleFileFromAsync(null, extensions)", main);

        string? downloads = DownloadsFolder.Resolve();
        Assert.True(downloads == null || Directory.Exists(downloads));
        string folderSrc = Src("Utils", "DownloadsFolder.cs");
        foreach (var s in new[] { "SHGetKnownFolderPath", "374DE290-123F-4565-9164-39C4925E467B", "UserProfile", "\"Downloads\"", "Directory.Exists" })
            Assert.Contains(s, folderSrc);
    }

    [Fact] // [AC-spotify-import-1] [AC-spotify-import-6] [AC-spotify-import-8] [EDGE-spotify-import-25] [EDGE-spotify-import-26] [EDGE-spotify-import-32] [EDGE-spotify-import-34]
    public void Wiring_DialogAndMainWindow()
    {
        string d = Dialog();
        foreach (var s in new[] { "MediaService.Spotify", "SpotifyLinkParser.TryParse", "Task.Run(() => PlaylistCsvParser.ParseFile",
            "YtDlpService.DownloadTrackListAsync", "AppStrings.TrackListSearching", "AppStrings.Get(", "IsTrackList = true",
            "IsList = list.IsList", "TruncatedAt = list.TruncatedAt", "_autoModeKey", "ModeComboBox.SelectedIndex = 1" })
            Assert.Contains(s, d);
        Assert.Contains("IsPlaylist = list.IsList && mode == YtDownloadMode.Playlist", d);
        Assert.Contains("IsPlaylist = dlResult.IsPlaylist", d);
        Assert.Contains("UrlTextBox.Text = \"\"", Method(d, "private async void ImportCsvButton_Click"));
        string changed = Method(d, "private void UrlTextBox_TextChanged");
        InOrder(changed, "IsNullOrWhiteSpace(UrlTextBox.Text)", "_csvList = null", "_csvError = null");
        Assert.Contains("x:Uid=\"ImportCsvButton\"", DialogXaml());
        Assert.Contains("link!.Kind != SpotifyLinkKind.Track", changed);
        InOrder(Method(d, "private async Task<bool> RunTrackListAsync"), "TruncatedAt = list.TruncatedAt",
            "_trackListRun = false", "TrackListStopButton.Visibility = Visibility.Collapsed", "await PostProcessAsync()");
        Assert.Contains("if (_autoModeKey == key) return;", Method(d, "private void SwitchToPlaylistOnce"));
        InOrder(Method(d, "private async void ImportCsvButton_Click"), "PlaylistCsvParser.ParseFile", "if (_running) return;", "_csvList = ");
        InOrder(Method(d, "private async void DownloadButton_Click"), "args.GetDeferral()", "DownloadResult = null;", "_running = true");

        string main = Src("ui", "MainWindow.YouTube.cs");
        foreach (var s in new[] { "MediaService.Spotify => AppStrings.Spotify_DefaultPlaylist", "ComposeTrackList(", "result.IsList && existed", "ShowTextReportAsync(", "ScrollViewer" })
            Assert.Contains(s, main);
    }

    [Fact] // [AC-spotify-import-6] [EDGE-spotify-import-25]
    public void Wiring_CsvErrorSurvivesToDownload()
    {
        string d = Dialog();
        string click = Method(d, "private async void DownloadButton_Click");
        InOrder(click, "if (_csvError is { } csvError)", "PlaylistCsvParser.MessageKey(csvError)", "_csvList != null");
        string pick = Method(d, "private async void ImportCsvButton_Click");
        Assert.Contains("_csvError = ", pick);
        Assert.Contains("_csvList = ", pick);
    }

    [Fact] // [AC-spotify-import-4] [EDGE-spotify-import-31] [EDGE-spotify-import-35]
    public void Wiring_UpdateOrder()
    {
        string click = Method(Dialog(), "private async void DownloadButton_Click");
        InOrder(click, "SpotifyLinkParser.IsSpotifyUri(", "MediaUrlInfo.TryValidate(");
        InOrder(click, "SpotifyLinkParser.TryParse(", "RunTrackListAsync(() => FetchSpotifyAsync(");
        Assert.Contains("RunTrackListAsync(() => Task.FromResult<ImportTrackList?>(_csvList)", click);
        string run = Method(Dialog(), "private async Task<bool> RunTrackListAsync");
        InOrder(run, "await loadList()", "if (_stopRequested) return false;", "if (list == null) return true;",
            "YtDlpService.EnsureUpToDateAsync()", "DownloadTrackListAsync(");
    }

    [Fact] // [AC-spotify-import-11] [EDGE-spotify-import-33] [EDGE-spotify-import-38] [EDGE-spotify-import-39] [AC-stop-now-2] [AC-stop-now-1] [EDGE-stop-now-11]
    public void Wiring_RunLock()
    {
        string xaml = DialogXaml();
        Assert.Contains("Closing=\"Dialog_Closing\"", xaml);
        Assert.Matches("<Button[^>]*x:Name=\"TrackListStopButton\"[^>]*x:Uid=\"TrackListStopButton\"[^>]*Visibility=\"Collapsed\"[^>]*Click=\"TrackListStopButton_Click\"", xaml);

        string d = Dialog();
        Assert.Contains("RequestStop()", Method(d, "private void TrackListStopButton_Click"));
        string closing = Method(d, "private void Dialog_Closing");
        InOrder(closing, "_running", "args.Cancel = true", "_trackListRun", "RequestStop()");
        string stop = Method(d, "private void RequestStop");
        InOrder(stop, "if (_stopRequested) return;", "_stopRequested = true", "TrackListStopButton.IsEnabled = false", "Prog_Stopping",
            "Task.Run(", ".Cancel()", "catch (Exception)");

        string run = Method(d, "private async Task<bool> RunTrackListAsync");
        int tryAt = run.IndexOf("try", StringComparison.Ordinal);
        Assert.True(run.IndexOf("_trackListRun = true", StringComparison.Ordinal) is var a && a >= 0 && a < tryAt);
        Assert.True(run.IndexOf("TrackListStopButton.Visibility = Visibility.Visible", StringComparison.Ordinal) is var b && b >= 0 && b < tryAt);
        int fin = run.LastIndexOf("finally", StringComparison.Ordinal);
        Assert.True(fin > tryAt);
        Assert.True(run.IndexOf("_trackListRun = false", fin, StringComparison.Ordinal) > fin);
        Assert.True(run.IndexOf("TrackListStopButton.Visibility = Visibility.Collapsed", fin, StringComparison.Ordinal) > fin);
        Assert.Matches(@"DownloadTrackListAsync\([^;]*, ct\);", run);
        Assert.DoesNotContain("() => _stopRequested", run);

        string click = Method(d, "private async void DownloadButton_Click");
        InOrder(click, "_running = false", "deferral.Complete()");
        InOrder(click, "_running = false", "_stopCts = null");
        Assert.DoesNotContain("_stopCts.Dispose", d);
        Assert.DoesNotContain("_stopCts?.Dispose", d);
        foreach (Match m in Regex.Matches(click, @"if \(await RunTrackListAsync\([^\n]*\)\)\s*\{[^}]*\}"))
        {
            Assert.Contains("args.Cancel = true", m.Value);
            Assert.Contains("IsPrimaryButtonEnabled = true", m.Value);
            Assert.Contains("SetInputsLocked(false)", m.Value);
        }
        Assert.Equal(2, Regex.Matches(click, @"if \(await RunTrackListAsync\(").Count);
        int existingCatch = click.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        Assert.True(click.IndexOf("SetInputsLocked(false)", existingCatch, StringComparison.Ordinal) > existingCatch);

        string locked = Method(d, "private void SetInputsLocked");
        foreach (var s in new[] { "UrlTextBox.IsEnabled", "ImportCsvButton.IsEnabled", "ModeComboBox.IsEnabled", "TargetPlaylistComboBox.IsEnabled = false", "UpdateTargetPlaylistState()" })
            Assert.Contains(s, locked);

        InOrder(click, "var mode = ModeComboBox.SelectedIndex", "await ");
        InOrder(click, "var target = TargetPlaylistComboBox.SelectedItem as string", "await ");
        Assert.Contains("TargetPlaylistName = mode == YtDownloadMode.Single ? target : null", d);
        Assert.Equal(1, Regex.Matches(d, @"TargetPlaylistComboBox\.SelectedItem as string").Count);
    }

    [Fact] // [EDGE-spotify-import-40] [EDGE-spotify-import-41]
    public void Wiring_TrackListCatchAll()
    {
        string run = Method(Dialog(), "private async Task<bool> RunTrackListAsync");
        foreach (var s in new[] { "catch (YtDlpDownloadException", "NoneImportedMessageKey(", "catch (Exception", "AppStrings.YTDownloadFailed(", "return true" })
            Assert.Contains(s, run);
        foreach (var s in new[] { "ClassifyFailure", "YTFallback_NoneFound", "Dlg_SC" })
            Assert.DoesNotContain(s, run);
    }

    [Fact] // [AC-spotify-import-9]
    public void Wording_IsNeutral_NewFiles()
    {
        var en = Resw("en-US");
        var texts = NewKeys.Select(k => en[k]).Concat(new[]
        {
            Src("Tools", "SpotifyEmbedParser.cs"), Src("Tools", "SpotifyEmbedClient.cs"), Src("Tools", "SpotifyLink.cs"),
            Src("Tools", "PlaylistCsvParser.cs"), Src("Tools", "ImportTrackList.cs"), Src("Tools", "YtDlpService.TrackList.cs"),
        });
        foreach (var text in texts)
            foreach (var word in new[] { "bypass", "circumvent", "workaround" })
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class BadProbeYtDlp : IFallbackYtDlp
    {
        public Task<string> ProbeSoundCloudTrackAsync(string url, CancellationToken ct) => Task.FromResult("{\"title\":{\"x\":1},\"duration\":200,\"uploader\":[1]}");
        public Task<string> SearchYouTubeAsync(string query, CancellationToken ct) => Task.FromResult("{\"entries\":[]}");
        public Task<string?> DownloadYouTubeAudioAsync(string youtubeUrl, string dir, Action<YtDlpProgressInfo>? onProgress, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact] // [EDGE-spotify-import-28]
    public async Task SoundCloudFallback_MalformedProbeMarksOneTrack()
    {
        var results = await YtDlpService.ApplyDrmFallbackAsync(MediaService.SoundCloud, SoundCloudLinkKind.Set,
            "ERROR: [soundcloud] 7: This video is DRM protected", new List<ProbeEntry> { new("7", "https://api.soundcloud.com/tracks/7", 1) },
            _dir, true, new BadProbeYtDlp(), null, CancellationToken.None);
        Assert.Single(results);
        Assert.NotEqual(FallbackSkipReason.None, results[0].Reason);
    }
}
