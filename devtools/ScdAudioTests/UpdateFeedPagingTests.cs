using System.Text;
using System.Text.Json;
using Pickles_Playlist_Editor.Utils;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;
using Xunit;

namespace ScdAudioTests;

// #18: the update check pages through releases, so a stable release behind 10+ newer ones is still offered.
// Runs the app's real UpdateManager setup against a fake downloader: no network.
public sealed class UpdateFeedPagingTests : IDisposable
{
    private const string AppId = "PicklesPlaylistEditor";
    private const string Api = "https://api.github.com/repos/solona-m/Pickles-Playlist-Editor/releases?per_page=100&page=";
    private readonly string _packages = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    public UpdateFeedPagingTests() => Directory.CreateDirectory(_packages);

    public void Dispose()
    {
        try { if (Directory.Exists(_packages)) Directory.Delete(_packages, true); } catch { }
    }

    private sealed class FakeDownloader : IFileDownloader
    {
        public readonly Dictionary<string, string> Strings = new();
        public readonly HashSet<string> Throw = new();
        public readonly List<string> Requested = new();

        private string Get(string url)
        {
            lock (Requested) Requested.Add(url);
            if (Throw.Contains(url)) throw new HttpRequestException("fake failure " + url);
            if (Strings.TryGetValue(url, out var s)) return s;
            if (url.StartsWith(Api, StringComparison.Ordinal)) return "[]";
            throw new HttpRequestException("404 " + url);
        }

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30) => Task.FromResult(Get(url));
        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30) => Task.FromResult(Encoding.UTF8.GetBytes(Get(url)));
        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default)
            => throw new NotSupportedException();
    }

    private sealed record Rel(string Tag, string? Version, bool Prerelease = false, DateTime? Published = null, bool Draft = false,
        bool Feed = true, string? FeedUrlOverride = "", bool OmitUrl = false);

    private static readonly DateTime T0 = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    private const string Empty = "<empty>"; // FeedUrlOverride: an empty browser_download_url

    // "" = the release's normal feed URL; null = JSON null; Empty = "".
    private static string? FeedUrlOf(Rel r) => r.FeedUrlOverride == "" ? FeedUrl(r.Tag) : r.FeedUrlOverride == Empty ? "" : r.FeedUrlOverride;

    private static string FeedUrl(string tag) => $"https://github.com/solona-m/Pickles-Playlist-Editor/releases/download/{tag}/releases.win.json";

    private static object ReleaseJson(Rel r)
    {
        var assets = new List<Dictionary<string, object?>>();
        if (r.Feed)
        {
            var a = new Dictionary<string, object?> { ["name"] = "releases.win.json" };
            if (!r.OmitUrl) a["browser_download_url"] = FeedUrlOf(r);
            assets.Add(a);
        }
        else assets.Add(new Dictionary<string, object?> { ["name"] = "model.onnx", ["browser_download_url"] = $"https://github.com/x/{r.Tag}/model.onnx" });
        return new Dictionary<string, object?>
        {
            ["name"] = r.Tag,
            ["tag_name"] = r.Tag,
            ["draft"] = r.Draft,
            ["prerelease"] = r.Prerelease,
            ["published_at"] = r.Published?.ToString("o"),
            ["assets"] = assets,
        };
    }

    private static string FeedJson(string version) => JsonSerializer.Serialize(new
    {
        Assets = new[]
        {
            new { PackageId = AppId, Version = version, Type = "Full", FileName = $"{AppId}-{version}-full.nupkg",
                  SHA1 = "0000000000000000000000000000000000000000", SHA256 = new string('0', 64), Size = 1 },
        },
    });

    private static FakeDownloader Fake(params Rel[][] pages)
    {
        var f = new FakeDownloader();
        for (int i = 0; i < pages.Length; i++)
        {
            f.Strings[Api + (i + 1)] = JsonSerializer.Serialize(pages[i].Select(ReleaseJson));
            foreach (var r in pages[i].Where(r => r.Feed && r.Version != null && !r.OmitUrl && !string.IsNullOrEmpty(FeedUrlOf(r))))
                f.Strings[FeedUrlOf(r)!] = FeedJson(r.Version!);
        }
        return f;
    }

    private Task<UpdateInfo?> Check(FakeDownloader fake, bool testing, string installed, Action<int, int, string>? onPageUnavailable = null)
    {
        var locator = new TestVelopackLocator(AppId, installed, _packages, new NullVelopackLogger());
        return AppUpdater.CreateManager(testing, fake, locator, onPageUnavailable ?? ((_, _, _) => { })).CheckForUpdatesAsync();
    }

    private static string? Offered(UpdateInfo? u) => u?.TargetFullRelease.Version.ToString();

    private static List<string> ListUrls(FakeDownloader f) => f.Requested.Where(u => u.StartsWith(Api, StringComparison.Ordinal)).ToList();
    private static List<string> FeedUrls(FakeDownloader f) => f.Requested.Where(u => u.EndsWith("releases.win.json", StringComparison.Ordinal)).ToList();

    private static Rel Testing(int n, DateTime published) => new($"testing-v3.0.7-testing.{n}", $"3.0.7-testing.{n}", true, published);

    // ── #18 ──

    [Fact] // [AC-gh-18-29-17-known-issues-1] [EDGE-gh-18-29-17-known-issues-2]
    public async Task StableChannel_OffersStableBuriedOnPage2()
    {
        var page1 = Enumerable.Range(1, 97).Select(n => Testing(n, T0.AddDays(10).AddHours(n))).ToList();
        page1.Add(new Rel("aiscan-v1", null, false, T0.AddDays(9), Feed: false));
        page1.Add(new Rel("v2.3.2", null, false, T0.AddDays(9), Feed: false));
        page1.Add(new Rel("v9.9.9", "9.9.9", false, T0.AddDays(11), Draft: true));
        Assert.Equal(100, page1.Count);
        var fake = Fake(page1.ToArray(), new[] { new Rel("v3.0.6", "3.0.6", false, T0) });

        Assert.Equal("3.0.6", Offered(await Check(fake, testing: false, "3.0.4")));
        Assert.Equal(new[] { Api + "1", Api + "2" }, ListUrls(fake));
        Assert.Contains(FeedUrl("v3.0.6"), FeedUrls(fake));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-1] [EDGE-gh-18-29-17-known-issues-6]
    public async Task StableChannel_NonAppReleasesDoNotCrowdOut()
    {
        var page = Enumerable.Range(1, 12).Select(n => new Rel($"aiscan-v{n}", null, false, T0.AddDays(n), Feed: false)).ToList();
        page.Add(new Rel("v3.0.6", "3.0.6", false, T0));
        var fake = Fake(page.ToArray());
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.DoesNotContain(fake.Requested, u => u.Contains("aiscan", StringComparison.Ordinal));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-2]
    public async Task StableChannel_NeverOffersTestingBuild()
    {
        var fake = Fake(new[] { Testing(40, T0.AddDays(2)), new Rel("v3.0.6", "3.0.6", false, T0) });
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.DoesNotContain(FeedUrl("testing-v3.0.7-testing.40"), fake.Requested);
    }

    [Fact] // [AC-gh-18-29-17-known-issues-3]
    public async Task TestingChannel_OffersNewestAcrossBoth()
    {
        var fake = Fake(new[] { Testing(40, T0.AddDays(2)), new Rel("v3.0.6", "3.0.6", false, T0) });
        Assert.Equal("3.0.7-testing.40", Offered(await Check(fake, true, "3.0.6-testing.38")));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-3]
    public async Task TestingChannel_RejoinsStableWhenSameCoreShips()
    {
        var fake = Fake(new[] { new Rel("v3.0.7", "3.0.7", false, T0.AddDays(3)), Testing(40, T0.AddDays(2)) });
        Assert.Equal("3.0.7", Offered(await Check(fake, true, "3.0.7-testing.40")));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-4]
    public async Task NoDowngrade_TestingBuildOnStableChannel()
    {
        var fake = Fake(new[] { Testing(40, T0.AddDays(2)), new Rel("v3.0.6", "3.0.6", false, T0) });
        Assert.Null(await Check(fake, false, "3.0.7-testing.40"));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-4]
    public void CheckForUpdates_UsesFactoryWithoutDowngrade()
    {
        string root = RuntimeTargetTests.RepoRoot();
        string core = File.ReadAllText(Path.Combine(root, "ui", "MainWindowCore.cs"));
        Assert.Contains("bool followPrereleases = Settings.FollowTestingReleases;", core);
        Assert.Contains("var mgr = AppUpdater.CreateManager(followPrereleases);", core);
        Assert.DoesNotContain("GithubSource(", core);
        Assert.DoesNotContain("AllowVersionDowngrade =", core);
        string updater = File.ReadAllText(Path.Combine(root, "Utils", "AppUpdater.cs"));
        Assert.Contains("new UpdateManager(source, null, locator)", updater);
        Assert.DoesNotContain("AllowVersionDowngrade =", updater);
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-1]
    public async Task SmallRepo_OneListRequest()
    {
        var page = Enumerable.Range(1, 11).Select(n => Testing(n, T0.AddDays(1).AddHours(n))).Append(new Rel("v3.0.6", "3.0.6", false, T0)).ToArray();
        var fake = Fake(page);
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.Single(ListUrls(fake));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-3]
    public async Task FullPages_StopAtMaxPages()
    {
        int n = 0;
        var pages = Enumerable.Range(0, 7).Select(_ => Enumerable.Range(0, 100).Select(_ => { n++; return Testing(n, T0.AddMinutes(-n)); }).ToArray()).ToArray();
        var fake = Fake(pages);
        Assert.Null(await Check(fake, false, "3.0.4"));
        Assert.Equal(PagedGithubSource.MaxPages, ListUrls(fake).Count);
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-4]
    public async Task FirstPageFailure_Throws()
    {
        var fake = Fake(new[] { new Rel("v3.0.6", "3.0.6", false, T0) });
        fake.Throw.Add(Api + "1");
        await Assert.ThrowsAnyAsync<Exception>(() => Check(fake, false, "3.0.4"));

        var limited = new FakeDownloader();
        limited.Strings[Api + "1"] = "{\"message\":\"API rate limit exceeded\"}";
        await Assert.ThrowsAnyAsync<Exception>(() => Check(limited, false, "3.0.4"));

        string core = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "MainWindowCore.cs"));
        Assert.Contains("LogWarn(\"Update check failed", core);
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-5]
    public async Task LaterPageFailure_UsesPagesReadAndWarnsOnce()
    {
        var page1 = Enumerable.Range(1, 99).Select(n => Testing(n, T0.AddDays(1).AddHours(n))).Append(new Rel("v3.0.6", "3.0.6", false, T0)).ToArray();
        var fake = Fake(page1);
        fake.Throw.Add(Api + "2");
        var calls = new List<(int Page, int Count, string Why)>();
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4", (p, c, w) => calls.Add((p, c, w)))));
        Assert.Single(calls);
        Assert.Equal((2, 100), (calls[0].Page, calls[0].Count));
        Assert.Contains("fake failure", calls[0].Why);
        string updater = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "AppUpdater.cs"));
        Assert.Contains("Logger.LogWarn(\"Update feed: page {Page} unavailable, using {Count} releases: {Error}\"", updater);
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-5]
    public async Task LaterPageMalformedRelease_UsesPagesReadAndWarnsOnce()
    {
        var page1 = Enumerable.Range(1, 99).Select(n => Testing(n, T0.AddDays(1).AddHours(n))).Append(new Rel("v3.0.6", "3.0.6", false, T0)).ToArray();
        var fake = Fake(page1, new[] { new Rel("v3.0.9", "3.0.9", false, T0.AddDays(5)), new Rel("v3.0.8", "3.0.8", false, T0.AddDays(4)) });
        string good = "\"tag_name\":\"v3.0.8\",\"draft\":false,\"prerelease\":false";
        Assert.Contains(good, fake.Strings[Api + "2"]);
        fake.Strings[Api + "2"] = fake.Strings[Api + "2"].Replace(good, good.Replace("\"prerelease\":false", "\"prerelease\":\"oops\""));
        var calls = new List<int>();
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4", (p, _, _) => calls.Add(p))));
        Assert.Equal(new[] { 2 }, calls);
        Assert.DoesNotContain(FeedUrl("v3.0.9"), fake.Requested); // a half-read page is dropped whole
    }

    [Fact] // [AC-gh-18-29-17-known-issues-1] [EDGE-gh-18-29-17-known-issues-6]
    public async Task FeedNameFilter_OnlyReleasesDotJson_CaseInsensitive_SkipsNonObjects()
    {
        var page = Enumerable.Range(1, 12).Select(n => new Rel($"aiscan-v{n}", null, false, T0.AddDays(n), Feed: false)).ToList();
        page.Add(new Rel("v3.0.6", "3.0.6", false, T0));
        var fake = Fake(page.ToArray());
        string list = fake.Strings[Api + "1"].Replace("model.onnx", "manifest.json"); // a .json that isn't a Velopack feed
        list = list.Replace("\"name\":\"releases.win.json\"", "\"name\":\"RELEASES.WIN.JSON\"");
        fake.Strings[Api + "1"] = "[1,null," + list.TrimStart('[');
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.DoesNotContain(fake.Requested, u => u.Contains("aiscan", StringComparison.Ordinal));
        Assert.Contains(FeedUrl("v3.0.6"), fake.Requested);
    }

    [Fact] // [AC-gh-18-29-17-known-issues-1]
    public async Task OtherChannelFeedOnly_DoesNotFailCheck()
    {
        var fake = Fake(new[] { new Rel("v3.0.9", "3.0.9", false, T0.AddDays(2)), new Rel("v3.0.6", "3.0.6", false, T0) });
        fake.Strings[Api + "1"] = fake.Strings[Api + "1"].Replace("\"name\":\"releases.win.json\",\"browser_download_url\":\"" + FeedUrl("v3.0.9"),
            "\"name\":\"releases.beta.json\",\"browser_download_url\":\"" + FeedUrl("v3.0.9").Replace("releases.win.json", "releases.beta.json"));
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-7]
    public async Task FeedDownloads_CappedAtTen()
    {
        var page = Enumerable.Range(1, 30).Select(n => new Rel($"v3.{n}.0", $"3.{n}.0", false, T0.AddDays(n))).ToArray();
        var fake = Fake(page);
        Assert.Equal("3.30.0", Offered(await Check(fake, false, "3.0.4")));
        var feeds = FeedUrls(fake);
        Assert.Equal(10, feeds.Count);
        Assert.Equal(Enumerable.Range(21, 10).Select(n => FeedUrl($"v3.{n}.0")).OrderBy(x => x), feeds.OrderBy(x => x));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-8]
    public async Task DuplicateAcrossPages_DownloadedOnce()
    {
        var dup = new Rel("v3.0.6", "3.0.6", false, T0);
        var page1 = Enumerable.Range(1, 99).Select(n => Testing(n, T0.AddDays(1).AddHours(n))).Append(dup).ToArray();
        var fake = Fake(page1, new[] { dup });
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.Single(FeedUrls(fake), FeedUrl("v3.0.6"));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-9]
    public async Task NullPublishedAt_SortsLast()
    {
        var page = Enumerable.Range(1, 11).Select(n => new Rel($"v3.{n}.0", $"3.{n}.0", false, T0.AddDays(n)))
            .Append(new Rel("v3.99.0", "3.99.0", false, null)).ToArray();
        var fake = Fake(page);
        Assert.Equal("3.11.0", Offered(await Check(fake, false, "3.0.4")));
        Assert.DoesNotContain(FeedUrl("v3.99.0"), fake.Requested);
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-10]
    public async Task OldStableListedFirst_HighestVersionOffered()
    {
        var fake = Fake(new[] { new Rel("v2.3.2", "2.3.2", false, T0.AddDays(5)), new Rel("v3.0.6", "3.0.6", false, T0) });
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "2.0.0")));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-11]
    public async Task AlreadyNewest_NoUpdate()
    {
        var fake = Fake(new[] { new Rel("v3.0.6", "3.0.6", false, T0) });
        Assert.Null(await Check(fake, false, "3.0.6"));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-12]
    public async Task NoReleases_NoUpdate()
    {
        var fake = Fake(Array.Empty<Rel>());
        Assert.Null(await Check(fake, false, "3.0.4"));
        Assert.Single(ListUrls(fake));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-21]
    public async Task EmptyFeedUrl_Skipped()
    {
        var fake = Fake(new[]
        {
            new Rel("v3.0.9", "3.0.9", false, T0.AddDays(3), FeedUrlOverride: null),
            new Rel("v3.0.8", "3.0.8", false, T0.AddDays(2), FeedUrlOverride: Empty),
            new Rel("v3.0.7", "3.0.7", false, T0.AddDays(1), OmitUrl: true),
            new Rel("v3.0.6", "3.0.6", false, T0),
        });
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.DoesNotContain(fake.Requested, string.IsNullOrEmpty);
        Assert.Equal(new[] { FeedUrl("v3.0.6") }, FeedUrls(fake));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-22]
    public async Task Drafts_Dropped()
    {
        var fake = Fake(new[] { new Rel("v3.0.9", "3.0.9", false, T0.AddDays(3), Draft: true), new Rel("v3.0.6", "3.0.6", false, T0) });
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.DoesNotContain(FeedUrl("v3.0.9"), fake.Requested);
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-23]
    public async Task FullRawPageAllFiltered_KeepsPaging()
    {
        var page1 = Enumerable.Range(1, 100).Select(n => n % 2 == 0
            ? Testing(n, T0.AddDays(1).AddHours(n))
            : new Rel($"v4.{n}.0", $"4.{n}.0", false, T0.AddDays(2), Draft: true)).ToArray();
        var fake = Fake(page1, new[] { new Rel("v3.0.6", "3.0.6", false, T0) });
        Assert.Equal("3.0.6", Offered(await Check(fake, false, "3.0.4")));
        Assert.Equal(new[] { Api + "1", Api + "2" }, ListUrls(fake));
    }
}
