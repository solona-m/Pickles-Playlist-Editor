using System;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>The app's update setup in one place, so tests run the same source and options.</summary>
    internal static class AppUpdater
    {
        internal const string RepoUrl = "https://github.com/solona-m/Pickles-Playlist-Editor";

        internal static UpdateManager CreateManager(bool followPrereleases, IFileDownloader? downloader = null,
            IVelopackLocator? locator = null, Action<int, int, string>? onPageUnavailable = null)
        {
            var source = new PagedGithubSource(RepoUrl, null, followPrereleases, downloader,
                onPageUnavailable ?? ((page, count, why) => Logger.LogWarn("Update feed: page {Page} unavailable, using {Count} releases: {Error}", page, count, why)));
            return new UpdateManager(source, null, locator); // no UpdateOptions: AllowVersionDowngrade stays off
        }
    }
}
