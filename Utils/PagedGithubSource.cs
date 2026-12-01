using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Velopack.Sources;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>
    /// GithubSource reads only the 10 newest releases, so a stable release behind 10 testing or aiscan
    /// releases is never offered (#18). This reads every page, keeps the releases that carry a Velopack
    /// feed, and hands the newest of those to Velopack's unchanged feed logic.
    /// </summary>
    internal sealed class PagedGithubSource : GithubSource
    {
        internal const int PerPage = 100, MaxPages = 5, MaxFeedReleases = 10;

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
        };

        private readonly Action<int, int, string>? _onPageUnavailable;

        public PagedGithubSource(string repoUrl, string? accessToken, bool prerelease, IFileDownloader? downloader = null,
            Action<int, int, string>? onPageUnavailable = null)
            : base(repoUrl, accessToken, prerelease, downloader)
        {
            _onPageUnavailable = onPageUnavailable;
        }

        protected override async Task<GithubRelease[]> GetReleases(bool includePrereleases)
        {
            var releases = new List<GithubRelease>();
            for (int page = 1; page <= MaxPages; page++)
            {
                JsonElement[] raw;
                var parsed = new List<GithubRelease>();
                try
                {
                    var url = new Uri(GetApiBaseUrl(RepoUri), $"repos{RepoUri.AbsolutePath}/releases?per_page={PerPage}&page={page}");
                    string body = await Downloader.DownloadString(url.ToString(), GetRequestHeaders("application/vnd.github.v3+json"), 30)
                        .ConfigureAwait(false);
                    raw = JsonSerializer.Deserialize<JsonElement[]>(body) ?? throw new JsonException("not a release list");
                    foreach (var e in raw)
                    {
                        if (e.ValueKind != JsonValueKind.Object) continue;
                        // Anonymous calls never see drafts, but a draft must never be offered.
                        if (e.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) continue;
                        var r = e.Deserialize<GithubRelease>(Json);
                        if (r != null) parsed.Add(r);
                    }
                }
                catch (Exception ex) when (page > 1)
                {
                    // Page 1 failing still fails the check (and is logged); later pages only narrow it.
                    _onPageUnavailable?.Invoke(page, releases.Count, ex.Message);
                    break;
                }
                releases.AddRange(parsed); // whole pages only
                if (raw.Length < PerPage) break; // raw length: a page thinned by filtering is not the last
            }

            return releases
                .Where(r => includePrereleases || !r.Prerelease)
                .Select(r => (Release: r, Feed: FeedUrl(r)))
                .Where(x => !string.IsNullOrEmpty(x.Feed)) // no feed (aiscan), or no URL to download it from
                .GroupBy(x => x.Feed, StringComparer.Ordinal).Select(g => g.First()) // a release can shift across a page
                .OrderByDescending(x => x.Release.PublishedAt ?? DateTime.MinValue)
                .Take(MaxFeedReleases)
                .Select(x => x.Release)
                .ToArray();
        }

        private static string? FeedUrl(GithubRelease r) =>
            r.Assets?.FirstOrDefault(a => a?.Name != null
                && a.Name.StartsWith("releases.", StringComparison.OrdinalIgnoreCase)
                && a.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(a.BrowserDownloadUrl))?.BrowserDownloadUrl;
    }
}
