using Pickles_Playlist_Editor.Utils;

namespace Pickles_Playlist_Editor.Tools;

public static partial class YtDlpService
{
    internal const int MaxTrackListTracks = 200;

    /// <summary>Finds each track of a Spotify page or CSV on YouTube and downloads it, in source order.</summary>
    internal static Task<YtDlpDownloadResult> DownloadTrackListAsync(ImportTrackList list, string outputDirectory,
        Action<YtDlpProgressInfo>? onProgress, CancellationToken ct) =>
        DownloadTrackListAsync(list, outputDirectory, new LiveFallbackYtDlp(DenoArg, FfmpegArg), onProgress, ct);

    internal static async Task<YtDlpDownloadResult> DownloadTrackListAsync(ImportTrackList list, string outputDirectory,
        IFallbackYtDlp ytdlp, Action<YtDlpProgressInfo>? onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(outputDirectory);
        var results = new List<FallbackTrackResult>();
        int total = Math.Min(list.Tracks.Count, MaxTrackListTracks);
        FallbackSkipReason? halt = null; // YouTubeBlocked or Stopped: every later track gets it

        for (int i = 0; i < list.Tracks.Count; i++)
        {
            var track = list.Tracks[i];
            string display = track.DisplayName;
            FallbackTrackResult result;
            ScTrackInfo? info;

            if (i >= MaxTrackListTracks)
                result = new(display, FallbackSkipReason.TooMany, null);
            else if (halt is { } reason)
                result = new(display, reason, null);
            else if (ct.IsCancellationRequested)
            {
                result = new(display, FallbackSkipReason.Stopped, null);
                halt = FallbackSkipReason.Stopped;
            }
            else if ((info = track.ToTrackInfo()) == null)
                result = new(display, FallbackSkipReason.NoDetails, null);
            else
            {
                int n = i + 1;
                void Report(YtDlpProgressInfo? inner) => onProgress?.Invoke(new YtDlpProgressInfo
                {
                    Stage = inner?.Stage ?? "Searching",
                    Current = n,
                    Total = total,
                    Percent = inner?.Percent,
                    FallbackTitle = display,
                });
                Report(null);
                (result, halt) = await SearchAndPlaceAsync(info, track.Title, display, track.Index, list.IsList,
                    Path.Combine(outputDirectory, $"yt-track-{n}"), outputDirectory, ytdlp, Report, $"Playlist track {track.Index}", ct).ConfigureAwait(false);
            }

            results.Add(result);
            Logger.LogInfo("{Outcome}", YouTubeFallbackMatcher.FormatOutcomeLog(track.Index.ToString(), result, "Playlist track"));
        }

        var files = await Task.Run(() => CollectDownloadedFiles(outputDirectory, list.IsList)).ConfigureAwait(false);
        if (files.Count == 0)
            throw NothingDownloaded(0, string.Empty, results);

        return new YtDlpDownloadResult
        {
            IsPlaylist = list.IsList,
            Title = list.Title,
            DownloadedFiles = files,
            Fallbacks = results,
        };
    }

    /// <summary>The resource key that best explains why a track-list run imported nothing.</summary>
    internal static string NoneImportedMessageKey(IReadOnlyList<FallbackTrackResult> results)
    {
        var relevant = results.Where(r => r.Reason is not (FallbackSkipReason.TooMany or FallbackSkipReason.Stopped)).ToList();
        if (relevant.Any(r => r.Reason == FallbackSkipReason.YouTubeBlocked)) return "TrackList_YouTubeBlocked";
        if (relevant.Count > 0 && relevant.All(r => r.Reason == FallbackSkipReason.NoDetails)) return "TrackList_NoneNoDetails";
        if (relevant.Count > 0 && relevant.All(r => r.Reason == FallbackSkipReason.SearchFailed)) return "TrackList_NoneSearchFailed";
        return "TrackList_NoneFound";
    }
}
