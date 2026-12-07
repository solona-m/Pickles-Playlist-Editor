using System.Diagnostics;
using System.Text.RegularExpressions;
using Pickles_Playlist_Editor.Tools;
using Xunit;
using static ScdAudioTests.YtDlpLimitsTests;

namespace ScdAudioTests;

/// <summary>Stop for YouTube/SoundCloud link imports (UI result UNVERIFIED; wiring checked in source).</summary>
[Collection("processes")]
public class UrlStopTests
{
    private static string Dialog() => Src("ui", "YouTubeDownloadDialog.xaml.cs");
    private static string Service() => Src("Tools", "YtDlpService.cs");

    // The link branch of DownloadButton_Click.
    private static string LinkBlock()
    {
        string click = Method(Dialog(), "private async void DownloadButton_Click");
        int from = click.IndexOf("var tempDir = NewTempDir();", StringComparison.Ordinal);
        Assert.True(from > 0);
        return click[from..];
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-6]
    public void Wiring_UrlRunShowsStopAndPassesToken()
    {
        string link = LinkBlock();
        InOrder(link, "_urlRun = true", "TrackListStopButton.Visibility = Visibility.Visible", "TrackListStopButton.IsEnabled = true",
            "EnsureUpToDateAsync().WaitAsync(ct)", "DownloadAudioAsync(url, tempDir, mode,");
        Assert.Matches(@"DownloadAudioAsync\(url, tempDir, mode,[^;]*, ct\);", link);
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-6]
    public void Wiring_CloseStopsUrlRun()
    {
        Assert.Contains("if (_trackListRun || _urlRun) RequestStop();", Method(Dialog(), "private void Dialog_Closing"));
    }

    private static List<Process> YtDlpsSince(DateTime started) => Process.GetProcessesByName("yt-dlp").Where(p =>
    {
        try { return !p.HasExited && p.StartTime >= started; } catch (Exception) { return false; }
    }).ToList();

    [Fact] // [AC-ytdlp-limits-stop-deno-6] [EDGE-ytdlp-limits-stop-deno-1]
    public async Task DownloadAudioAsync_PreCancelled_ThrowsWithoutProcess()
    {
        var started = DateTime.Now.AddSeconds(-1);
        string dir = Path.Combine(Path.GetTempPath(), "pickles-urlstop-" + Guid.NewGuid().ToString("N"));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            YtDlpService.DownloadAudioAsync("https://www.youtube.com/watch?v=MOWTfwrX48Y", dir, YtDownloadMode.Single, null, new CancellationToken(true)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
        Assert.Empty(YtDlpsSince(started));
        Assert.False(Directory.Exists(dir));
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-6] [EDGE-ytdlp-limits-stop-deno-8] [EDGE-ytdlp-limits-stop-deno-9]
    public void Wiring_UrlStopClosesQuietlyAndCleansTemp()
    {
        string link = LinkBlock();
        InOrder(link, "catch (Exception stopped) when (_stopRequested && _urlRun)", "catch (Exception ex)");
        string stopped = Method(link, "catch (Exception stopped) when (_stopRequested && _urlRun)");
        Assert.DoesNotContain("args.Cancel", stopped);
        Assert.Contains("DownloadResult = null", stopped);
        string fin = Method(link, "finally");
        InOrder(fin, "_urlRun = false", "TrackListStopButton.Visibility = Visibility.Collapsed", "DownloadResult == null", "YtDlpService.DeleteDirectoryAsync(tempDir)");
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-6] [EDGE-ytdlp-limits-stop-deno-3]
    public void Wiring_StopAfterReturnImportsNothing()
    {
        InOrder(LinkBlock(), "DownloadAudioAsync(", "if (_stopRequested) throw new OperationCanceledException();", "DownloadResult = new YouTubeDownloadResult");
    }

    private sealed class NoProbe : IFallbackYtDlp
    {
        public readonly List<string> Probes = new();
        public Task<string> ProbeSoundCloudTrackAsync(string url, CancellationToken ct) { Probes.Add(url); return Task.FromResult("{}"); }
        public Task<string> SearchYouTubeAsync(string query, CancellationToken ct) => Task.FromResult("{\"entries\":[]}");
        public Task<string?> DownloadYouTubeAudioAsync(string youtubeUrl, string dir, Action<YtDlpProgressInfo>? onProgress, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-2]
    public async Task DrmFallback_CancelledToken_AllStoppedNoProbe()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pickles-urlstop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fake = new NoProbe();
            var entries = new List<ProbeEntry> { new("1", "https://api.soundcloud.com/tracks/1", 1), new("2", "https://api.soundcloud.com/tracks/2", 2) };
            var results = await YtDlpService.ApplyDrmFallbackAsync(MediaService.SoundCloud, SoundCloudLinkKind.Set,
                "ERROR: [soundcloud] 1: This video is DRM protected\nERROR: [soundcloud] 2: This video is DRM protected", entries, dir, true, fake, null,
                new CancellationToken(true));
            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.Equal(FallbackSkipReason.Stopped, r.Reason));
            Assert.Empty(fake.Probes);
        }
        finally { Directory.Delete(dir, true); }

        string attempt = Method(Service(), "private static async Task<YtDlpDownloadResult> DownloadAudioAttemptAsync");
        InOrder(attempt, "ApplyDrmFallbackAsync(", "ct.ThrowIfCancellationRequested()", "CollectDownloadedFiles");
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-4]
    public void Wiring_PostProcessNotStoppable()
    {
        InOrder(LinkBlock(), "_urlRun = false", "TrackListStopButton.Visibility = Visibility.Collapsed", "await PostProcessAsync()");
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-6]
    public void Wiring_NoCookieRetryAfterCancel()
    {
        Assert.Contains("when (!ct.IsCancellationRequested && ShouldRetryWithCookies(", Method(Service(), "public static async Task<YtDlpDownloadResult> DownloadAudioAsync"));
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-7]
    public void Wiring_ProgressRespectsStopping()
    {
        string progress = Method(Dialog(), "private Progress<YtDlpProgressInfo> CreateProgress");
        InOrder(progress, "if (info.FallbackTitle != null && !trackList)", "if (!_stopRequested)", "AppStrings.YouTubeFallbackSearching(");
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-34]
    public void Wiring_NewLogsNoPaths()
    {
        // .Message is read only inside SafeDetail.
        string limits = Src("Tools", "YtDlpService.Limits.cs");
        string deno = Src("Tools", "DenoUpdater.cs");
        Assert.Single(Regex.Matches(limits, @"\.Message\b"));
        Assert.Matches(@"internal static string SafeDetail\(Exception ex\) =>[^;]*\{ex\.Message\}", limits);
        Assert.DoesNotMatch(@"\.Message\b", deno);

        // Log calls name files only through Path.GetFileName, never a bare path variable.
        var logs = Regex.Matches(limits + deno + LinkBlock(), @"Logger\.Log\w+\([^;]*;").Select(m => m.Value).ToList();
        Assert.NotEmpty(logs);
        foreach (var log in logs)
        {
            Assert.DoesNotMatch(@",\s*(dir|tempDir|path|file|toolDir|_dir|exe|old|part|fresh)\s*[,)]", log);
            Assert.DoesNotContain("ex.Message", log);
        }

        Assert.Equal("HttpRequestException: m", YtDlpService.SafeDetail(new HttpRequestException("m")));
        Assert.Equal("InvalidDataException: m", YtDlpService.SafeDetail(new InvalidDataException("m")));
        Assert.Equal("DenoUpdateException: m", YtDlpService.SafeDetail(new DenoUpdateException("m")));
        Assert.Equal("IOException", YtDlpService.SafeDetail(new IOException("C:\\x")));
        Assert.Equal("UnauthorizedAccessException", YtDlpService.SafeDetail(new UnauthorizedAccessException("C:\\x")));
    }
}
