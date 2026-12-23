using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Xunit;
using RunResult = Pickles_Playlist_Editor.Tools.YtDlpService.YtDlpRunResult;

namespace ScdAudioTests;

[CollectionDefinition("processes", DisableParallelization = true)]
public class ProcessTestsCollection { }

/// <summary>Time limits, output caps and stall-resume for yt-dlp calls.</summary>
[Collection("processes")]
public class YtDlpLimitsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pickles-limits-test-" + Guid.NewGuid().ToString("N"));
    public YtDlpLimitsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    internal static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RuntimeTargetTests.RepoRoot() }.Concat(parts).ToArray()));
    private static string Service() => Src("Tools", "YtDlpService.cs");

    internal static string Method(string src, string signatureStart)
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

    internal static void InOrder(string text, params string[] parts)
    {
        int at = -1;
        foreach (var p in parts)
        {
            int next = text.IndexOf(p, at + 1, StringComparison.Ordinal);
            Assert.True(next > at, $"'{p}' not found after position {at}");
            at = next;
        }
    }

    private static List<Process> PingsSince(DateTime started) => Process.GetProcessesByName("PING").Where(p =>
    {
        try { return !p.HasExited && p.StartTime >= started; } catch (Exception) { return false; }
    }).ToList();

    private static void KillPings(DateTime started)
    {
        foreach (var p in PingsSince(started)) try { p.Kill(); } catch (Exception) { }
    }

    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    private void Touch(string name, DateTime? writeUtc = null)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, "ogg");
        if (writeUtc is { } t) File.SetLastWriteTimeUtc(path, t);
    }

    // A scripted runOnce: each call returns the next result and records its arguments.
    private sealed class Script(params RunResult[] results)
    {
        public readonly List<(string Items, int Start)> Calls = new();
        public Task<RunResult> Run(string items, int start)
        {
            Calls.Add((items, start));
            return Task.FromResult(results[Math.Min(Calls.Count - 1, results.Length - 1)]);
        }
    }

    private static RunResult Stall(int? item, bool converting = false, string err = "") => new(-1, err, Stalled: true, LastItem: item, ConvertingAtStall: converting);
    private static RunResult Done(int exit = 0, string err = "") => new(exit, err);

    // ---- probe and dialog ----

    [Fact] // [AC-ytdlp-limits-stop-deno-1]
    public void Wiring_ProbeHasTimeoutAndCap()
    {
        string attempt = Method(Service(), "private static async Task<YtDlpDownloadResult> DownloadAudioAttemptAsync");
        Assert.Matches(@"RunYtDlpAsync\(BuildInfoProbeArgs\([^;]*InfoProbeTimeout, ProbeOutputCap, ct\)", attempt);
        Assert.Contains("private static Task<string> RunYtDlpAsync(string arguments, TimeSpan timeout, int maxOutputChars,", Service());
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-1] [EDGE-ytdlp-limits-stop-deno-15]
    public async Task StallResume_NothingFinished()
    {
        Touch("Song.ogg");
        var script = new Script(Stall(null));
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", numbered: false, totalItems: 1, _dir, CancellationToken.None);
        Assert.Single(script.Calls);
        Assert.True(outcome.AnyStalled);
        Assert.Equal(new[] { 1 }, outcome.TimedOutItems);
        Assert.False(outcome.StoppedEarly);
        Assert.False(File.Exists(Path.Combine(_dir, "Song.ogg")));

        string attempt = Method(Service(), "private static async Task<YtDlpDownloadResult> DownloadAudioAttemptAsync");
        InOrder(attempt, "CollectDownloadedFiles(outputDirectory, numbered, outcome.Excluded)", "files.Count == 0",
            "outcome.AnyStalled && fallbacks.Count == 0", "TimeoutException");
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-1]
    public void Dialog_TimeoutShowsLocalizedMessage()
    {
        string click = Method(Src("ui", "YouTubeDownloadDialog.xaml.cs"), "private async void DownloadButton_Click");
        int at = click.IndexOf("var tempDir = NewTempDir();", StringComparison.Ordinal);
        string generic = Method(click[at..], "catch (Exception ex)");
        InOrder(generic, "ex is TimeoutException or OperationCanceledException ? AppStrings.Dlg_YTTimedOut", "IsPrimaryButtonEnabled = true", "SetInputsLocked(false)", "args.Cancel = true");
    }

    // ---- strings ----

    private static readonly string[] TimedOutKeys = { "Dlg_YTTimedOut", "Dlg_YTTimedOut_Title", "YTTimedOut_SkippedHeader", "YTTimedOut_StoppedEarly", "YTTimedOut_TrackNumber" };

    private static Dictionary<string, string> Resw(string locale) =>
        System.Xml.Linq.XDocument.Load(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings", locale, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    [Fact] // [AC-ytdlp-limits-stop-deno-10]
    public void Resw_TimedOutKeysAllLocales()
    {
        var en = Resw("en-US");
        foreach (var locale in new[] { "de-DE", "en-US", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
        {
            var r = Resw(locale);
            foreach (var key in TimedOutKeys)
            {
                Assert.False(string.IsNullOrWhiteSpace(r.GetValueOrDefault(key)), $"{locale} {key}");
                Assert.Equal(Regex.Matches(en[key], @"\{\d\}").Select(m => m.Value).OrderBy(x => x),
                    Regex.Matches(r[key], @"\{\d\}").Select(m => m.Value).OrderBy(x => x));
            }
        }
        Assert.Contains("{0}", en["YTTimedOut_TrackNumber"]);
        string strings = Src("ui", "AppStrings.cs");
        foreach (var key in TimedOutKeys)
            Assert.Contains($"\"{key}\"", strings);
        foreach (var key in TimedOutKeys)
            foreach (var word in new[] { "bypass", "circumvent", "workaround" })
                Assert.DoesNotContain(word, en[key], StringComparison.OrdinalIgnoreCase);
    }

    // ---- runner stall ----

    [Fact] // [AC-ytdlp-limits-stop-deno-2]
    public async Task Runner_StallKillsTreeAndReturnsStalled()
    {
        var started = DateTime.Now.AddSeconds(-1);
        try
        {
            var sw = Stopwatch.StartNew();
            var run = await YtDlpService.RunProcessWithProgressAsync("cmd.exe", "/c \"echo [download] Downloading item 2 of 5& ping -n 30 127.0.0.1 >nul\"", 5,
                null, CancellationToken.None, stallTimeout: OneSecond, convertStallTimeout: OneSecond);
            Assert.True(run.Stalled);
            Assert.Equal(2, run.LastItem);
            Assert.True(sw.Elapsed < OneSecond + YtDlpService.KillGrace + TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
            await Task.Delay(500);
            Assert.Empty(PingsSince(started));
        }
        finally { KillPings(started); }
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-2] [EDGE-ytdlp-limits-stop-deno-16]
    public async Task StallResume_SkipsStuckAndContinues()
    {
        var script = new Script(Stall(3), Stall(2), Done());
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", numbered: true, totalItems: 10, _dir, CancellationToken.None);
        Assert.Equal(new[] { ("", 1), ("--playlist-items 4:", 4), ("--playlist-items 6:", 6) }, script.Calls);
        Assert.Equal(new[] { 3, 5 }, outcome.TimedOutItems);
        Assert.False(outcome.StoppedEarly);

        var p = YtDlpService.OffsetProgress(new YtDlpProgressInfo { Stage = "Downloading", Current = 2, Total = 7, Percent = 40 }, 4, 10);
        Assert.Equal(5, p.Current);
        Assert.Equal(10, p.Total);
        Assert.Equal(40, p.Percent);
        string attempt = Method(Service(), "private static async Task<YtDlpDownloadResult> DownloadAudioAttemptAsync");
        Assert.Contains("totalItems - start + 1", attempt);
        Assert.Contains("OffsetProgress(p, start, totalItems)", attempt);
    }

    private static readonly TimedOutReportFormats En = new("These tracks stopped responding and were skipped:",
        "The download stopped responding before the rest of the set was fetched.", "Track {0}", "…and {0} more");

    [Fact] // [AC-ytdlp-limits-stop-deno-2]
    public void Report_ComposeTimedOut()
    {
        Assert.Equal("", FallbackReportText.ComposeTimedOut(new List<TimedOutTrack>(), false, En));
        string one = FallbackReportText.ComposeTimedOut(new List<TimedOutTrack> { new(3, "Song A"), new(7, null) }, true, En);
        Assert.Contains("• Song A", one);
        Assert.Contains("• Track 7", one);
        InOrder(one, En.Header, "Song A", "Track 7", En.StoppedEarly);
        Assert.Equal(En.StoppedEarly, FallbackReportText.ComposeTimedOut(new List<TimedOutTrack>(), true, En));

        var many = Enumerable.Range(1, 20).Select(i => new TimedOutTrack(i, $"T{i}")).ToList();
        string text = FallbackReportText.ComposeTimedOut(many, false, En);
        Assert.Contains("…and 5 more", text);
        Assert.DoesNotContain("T16", text);
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-2]
    public void Wiring_MainWindowTimedOutReportScrollable()
    {
        string mw = Src("ui", "MainWindow.YouTube.cs");
        Assert.Contains("FallbackReportText.ComposeTimedOut(", mw);
        Assert.Contains("ShowTextReportAsync(AppStrings.Dlg_YouTubeFallback_Title, fallbackText + \"\\n\\n\" + timedOutText)", mw);
        Assert.Contains("ShowTextReportAsync(AppStrings.Dlg_YTTimedOut_Title, timedOutText)", mw);
        Assert.DoesNotMatch(@"ShowDialogAsync\([^;]*timedOutText", mw);
        string d = Src("ui", "YouTubeDownloadDialog.xaml.cs");
        Assert.Contains("TimedOut = dlResult.TimedOut", d);
        Assert.Contains("StoppedEarly = dlResult.StoppedEarly", d);
    }

    // ---- update ----

    [Fact] // [AC-ytdlp-limits-stop-deno-3] [EDGE-ytdlp-limits-stop-deno-22]
    public void Wiring_UpdateLimitedAndRefetch()
    {
        string core = Method(Service(), "private static async Task EnsureUpToDateCoreAsync");
        InOrder(core, "--update-to nightly\", UpdateCheckTimeout", "catch", "if (!File.Exists(LocalYtDlpPath))", "DownloadToFileAtomicAsync");
        Assert.DoesNotContain("WriteAllBytesAsync", core);
    }

    private sealed class BodyHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond());
    }

    private sealed class FailingStream : Stream
    {
        private int _reads;
        public override int Read(byte[] buffer, int offset, int count) => ++_reads == 1 ? Fill(buffer, offset, count) : throw new IOException("network dropped");
        private static int Fill(byte[] b, int o, int c) { int n = Math.Min(c, 100); Array.Fill(b, (byte)1, o, n); return n; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-3] [EDGE-ytdlp-limits-stop-deno-22]
    public async Task DownloadToFileAtomic_SuccessAndFailure()
    {
        string target = Path.Combine(_dir, "yt-dlp.exe");
        using (var ok = new HttpClient(new BodyHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) })))
            await YtDlpService.DownloadToFileAtomicAsync(ok, "https://example.invalid/a", target);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));

        File.Delete(target);
        using (var bad = new HttpClient(new BodyHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new FailingStream()) })))
            await Assert.ThrowsAnyAsync<Exception>(() => YtDlpService.DownloadToFileAtomicAsync(bad, "https://example.invalid/a", target));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));

        // A body that stops sending hits the read-stall limit instead of hanging the update.
        var sw = Stopwatch.StartNew();
        using (var stalled = new HttpClient(new BodyHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) })))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                YtDlpService.DownloadToFileAtomicAsync(stalled, "https://example.invalid/a", target, readStall: TimeSpan.FromMilliseconds(200)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
        // A slow trickle trips the total limit; a server that never answers trips the header wait.
        sw.Restart();
        using (var trickle = new HttpClient(new BodyHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new TrickleBody()) })))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                YtDlpService.DownloadToFileAtomicAsync(trickle, "https://example.invalid/a", target, readStall: TimeSpan.FromSeconds(1), total: TimeSpan.FromMilliseconds(300)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"total took {sw.Elapsed}");
        sw.Restart();
        using (var silent = new HttpClient(new SilentHandler()) { Timeout = Timeout.InfiniteTimeSpan })
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                YtDlpService.DownloadToFileAtomicAsync(silent, "https://example.invalid/a", target, readStall: TimeSpan.FromMilliseconds(200)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"headers took {sw.Elapsed}");
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));

        Assert.Equal(TimeSpan.FromSeconds(30), YtDlpService.ToolReadStall);
        Assert.Equal(TimeSpan.FromMinutes(10), YtDlpService.ToolDownloadTotal);
    }

    private sealed class SilentHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        }
    }

    private sealed class TrickleBody : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(50, ct);
            buffer.Span[0] = 1;
            return 1;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StallingStream : Stream
    {
        private bool _sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent) { _sent = true; buffer.Span[0] = 1; return 1; }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---- caps ----

    // About 1 MB of stdout: 8000 lines of ~130 chars.
    private const string Flood = "/c \"for /l %i in (1,1,8000) do @echo 0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890\"";

    [Fact] // [AC-ytdlp-limits-stop-deno-4] [EDGE-ytdlp-limits-stop-deno-20]
    public async Task RunProcessAsync_StdoutOverCap_KillsAndThrows()
    {
        var started = DateTime.Now.AddSeconds(-1);
        try
        {
            var sw = Stopwatch.StartNew();
            var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
                YtDlpService.RunProcessAsync("cmd.exe", "/c \"(for /l %i in (1,1,8000) do @echo 01234567890123456789012345678901234567890123456789)& ping -n 30 127.0.0.1 >nul\"",
                    TimeSpan.FromSeconds(60), maxOutputChars: 4096));
            Assert.IsType<InvalidDataException>(ex);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
            await Task.Delay(500);
            Assert.Empty(PingsSince(started));
        }
        finally { KillPings(started); }
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-4] [EDGE-ytdlp-limits-stop-deno-21]
    public async Task RunProcessAsync_UnderCapReturnsAll()
    {
        string all = await YtDlpService.RunProcessAsync("cmd.exe", Flood, TimeSpan.FromSeconds(60), maxOutputChars: YtDlpService.ProbeOutputCap);
        Assert.True(all.Length > YtDlpService.SmallOutputCap, $"{all.Length}");
        Assert.Equal(8000, all.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            YtDlpService.RunProcessAsync("cmd.exe", Flood, TimeSpan.FromSeconds(60), maxOutputChars: YtDlpService.SmallOutputCap));
    }

    private const string ErrFlood = "for /l %i in (1,1,8000) do @echo 0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789 1>&2";

    [Fact] // [AC-ytdlp-limits-stop-deno-4] [EDGE-ytdlp-limits-stop-deno-19]
    public async Task StderrFloodCappedNotFatal()
    {
        Assert.Equal("out", (await YtDlpService.RunProcessAsync("cmd.exe", $"/c \"({ErrFlood})& echo out\"", TimeSpan.FromSeconds(60))).Trim());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            YtDlpService.RunProcessAsync("cmd.exe", $"/c \"({ErrFlood})& exit 3\"", TimeSpan.FromSeconds(60)));
        Assert.True(ex.Message.Length <= YtDlpService.ErrorOutputCap + 100, $"{ex.Message.Length}");

        var run = await YtDlpService.RunProcessWithProgressAsync("cmd.exe", $"/c \"{ErrFlood}\"", 1, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(run.Error.Length <= YtDlpService.ErrorOutputCap, $"{run.Error.Length}");
        Assert.True(run.Error.Length > 100_000);
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-4]
    public async Task ReadCapped_Boundary()
    {
        static StreamReader Reader(int n) => new(new MemoryStream(new byte[n].Select(_ => (byte)'a').ToArray()));
        int overflows = 0;
        Assert.Equal(5000, (await YtDlpService.ReadCappedAsync(Reader(5000), 5000, () => overflows++)).Length);
        Assert.Equal(0, overflows);
        Assert.Equal(5000, (await YtDlpService.ReadCappedAsync(Reader(5001), 5000, () => overflows++)).Length);
        Assert.Equal(1, overflows);
        Assert.Equal(5000, (await YtDlpService.ReadCappedAsync(Reader(50_000), 5000, () => overflows++)).Length);
        Assert.Equal(2, overflows); // once per call, however far over
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-4]
    public void Constants_Values()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), YtDlpService.InfoProbeTimeout);
        Assert.Equal(TimeSpan.FromMinutes(10), YtDlpService.UpdateCheckTimeout);
        Assert.Equal(TimeSpan.FromSeconds(180), YtDlpService.DownloadStallTimeout);
        Assert.Equal(TimeSpan.FromMinutes(10), YtDlpService.ConvertStallTimeout);
        Assert.Equal(3, YtDlpService.MaxStallResumes);
        Assert.Equal(512 * 1024, YtDlpService.SmallOutputCap);
        Assert.Equal(16 * 1024 * 1024, YtDlpService.ProbeOutputCap);
        Assert.Equal(512 * 1024, YtDlpService.ErrorOutputCap);
        Assert.Contains("stallTimeout: DownloadStallTimeout, convertStallTimeout: ConvertStallTimeout", Service());
        string fallback = Src("Tools", "YtDlpService.Fallback.cs");
        Assert.Equal(2, Regex.Matches(fallback, "maxOutputChars: SmallOutputCap").Count);
    }

    // ---- track lists ----

    private sealed class LimitYtDlp : IFallbackYtDlp
    {
        public readonly List<string> Searches = new();
        public Func<string, Exception?> SearchFails = _ => null;
        public Func<string, Exception?> DownloadFails = _ => null;

        public Task<string> ProbeSoundCloudTrackAsync(string url, CancellationToken ct) => throw new InvalidOperationException("no probe");
        public Task<string> SearchYouTubeAsync(string query, CancellationToken ct)
        {
            Searches.Add(query);
            if (SearchFails(query) is { } e) return Task.FromException<string>(e);
            return Task.FromResult(new Newtonsoft.Json.Linq.JObject
            {
                ["entries"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject
                { ["id"] = "AAAAAAAAAAA", ["title"] = query, ["channel"] = "Artist", ["duration"] = 200 })
            }.ToString());
        }
        public Task<string?> DownloadYouTubeAudioAsync(string youtubeUrl, string dir, Action<YtDlpProgressInfo>? onProgress, CancellationToken ct)
        {
            Directory.CreateDirectory(dir);
            int n = Searches.Count;
            if (DownloadFails(Searches[^1]) is { } e) return Task.FromException<string?>(e);
            string f = Path.Combine(dir, $"yt{n}.ogg");
            File.WriteAllText(f, "ogg");
            return Task.FromResult<string?>(f);
        }
    }

    private static ImportTrackList List(params string[] titles) =>
        new("List", titles.Select((t, i) => new ImportTrack(i + 1, t, "Artist", 200)).ToList(), true, null);

    [Fact] // [AC-ytdlp-limits-stop-deno-5] [EDGE-ytdlp-limits-stop-deno-23]
    public async Task TrackList_LimitFailsOneTrackContinues()
    {
        var fake = new LimitYtDlp { DownloadFails = q => q.Contains("Alpha") ? new TimeoutException("yt-dlp stopped responding.") : null };
        var result = await YtDlpService.DownloadTrackListAsync(List("Alpha", "Bravo"), _dir, fake, null, CancellationToken.None);
        Assert.Equal(FallbackSkipReason.DownloadFailed, result.Fallbacks[0].Reason);
        Assert.Equal(FallbackSkipReason.None, result.Fallbacks[1].Reason);
        Assert.Equal(2, fake.Searches.Count);
        Assert.Single(result.DownloadedFiles);

        var dir2 = Path.Combine(_dir, "two");
        var fake2 = new LimitYtDlp { SearchFails = q => q.Contains("Alpha") ? new InvalidDataException("yt-dlp.exe sent more than 524288 characters of output.") : null };
        var result2 = await YtDlpService.DownloadTrackListAsync(List("Alpha", "Bravo"), dir2, fake2, null, CancellationToken.None);
        Assert.Equal(FallbackSkipReason.SearchFailed, result2.Fallbacks[0].Reason);
        Assert.Equal(FallbackSkipReason.None, result2.Fallbacks[1].Reason);
    }

    // ---- stalled files ----

    [Fact] // [EDGE-ytdlp-limits-stop-deno-10]
    public void DeleteStalled_NumberedPrefix_NonAscii()
    {
        Touch("00002 - a.ogg");
        Touch("00003 - Café 東京 ♪.ogg");
        Touch("00003 - Café 東京 ♪ (2).ogg");
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        YtDlpService.DeleteStalledFiles(_dir, true, 3, false, DateTime.UtcNow, excluded);
        Assert.Equal(new[] { "00002 - a.ogg" }, Directory.GetFiles(_dir, "*.ogg").Select(Path.GetFileName));
        Assert.Empty(excluded);

        Touch("x.ogg");
        YtDlpService.DeleteStalledFiles(_dir, false, 1, false, DateTime.UtcNow, excluded);
        Assert.Empty(Directory.GetFiles(_dir, "*.ogg"));
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-11]
    public void DeleteStalled_LockedSurvivorExcluded()
    {
        Touch("00001 - keep.ogg");
        Touch("00003 - x.ogg");
        string locked = Path.Combine(_dir, "00003 - x.ogg");
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            YtDlpService.DeleteStalledFiles(_dir, true, 3, false, DateTime.UtcNow, excluded);
        Assert.Contains(locked, excluded);

        // The filter doesn't depend on the comparer of the set it's handed.
        var ordinal = new HashSet<string>(StringComparer.Ordinal) { locked.ToUpperInvariant() };
        var files = YtDlpService.CollectDownloadedFiles(_dir, true, ordinal);
        Assert.Equal(new[] { "keep.ogg" }, files.Select(Path.GetFileName));

        string src = Method(Src("Tools", "YtDlpService.Limits.cs"), "internal static void DeleteStalledFiles");
        Assert.Matches(@"Logger\.LogWarn\([^;]*Path\.GetFileName\(file\)[^;]*SafeDetail\(ex\)", src);
        Assert.Contains("StringComparer.OrdinalIgnoreCase", Method(Service(), "internal static List<string> CollectDownloadedFiles"));
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-12]
    public async Task StallResume_UnknownIndex_NoResume()
    {
        var script = new Script(Stall(null));
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", true, 5, _dir, CancellationToken.None);
        Assert.Single(script.Calls);
        Assert.Empty(outcome.TimedOutItems);
        Assert.True(outcome.StoppedEarly);
        Assert.True(outcome.AnyStalled);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-13]
    public async Task StallResume_LastItem_NoResume()
    {
        var script = new Script(Stall(5));
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", true, 5, _dir, CancellationToken.None);
        Assert.Single(script.Calls);
        Assert.Equal(new[] { 5 }, outcome.TimedOutItems);
        Assert.False(outcome.StoppedEarly);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-14] [EDGE-ple-issue-batch-12]
    public async Task StallResume_CapReached()
    {
        var script = new Script(Stall(1));
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", true, 20, _dir, CancellationToken.None);
        Assert.Equal(YtDlpService.MaxStallResumes + 1, script.Calls.Count);
        Assert.True(outcome.StoppedEarly);
        Assert.Equal(new[] { 1, 2, 3, 4 }, outcome.TimedOutItems);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-17]
    public async Task Runner_ActivityKeepsAlive_ConvertLimitLonger()
    {
        var started = DateTime.Now.AddSeconds(-1);
        try
        {
            var busy = await YtDlpService.RunProcessWithProgressAsync("cmd.exe", "/c ping -n 5 127.0.0.1", 1, null, CancellationToken.None,
                stallTimeout: TimeSpan.FromSeconds(2.5));
            Assert.False(busy.Stalled);

            var converting = await YtDlpService.RunProcessWithProgressAsync("cmd.exe", "/c \"echo [ExtractAudio] Destination: x& ping -n 4 127.0.0.1 >nul\"", 1, null,
                CancellationToken.None, stallTimeout: OneSecond, convertStallTimeout: TimeSpan.FromSeconds(10));
            Assert.False(converting.Stalled);

            var quiet = await YtDlpService.RunProcessWithProgressAsync("cmd.exe", "/c \"echo [download] x& ping -n 4 127.0.0.1 >nul\"", 1, null,
                CancellationToken.None, stallTimeout: OneSecond, convertStallTimeout: TimeSpan.FromSeconds(10));
            Assert.True(quiet.Stalled);
        }
        finally { KillPings(started); }
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-38]
    public async Task Runner_DeletingOriginalClearsConverting()
    {
        var started = DateTime.Now.AddSeconds(-1);
        try
        {
            var sw = Stopwatch.StartNew();
            var run = await YtDlpService.RunProcessWithProgressAsync("cmd.exe",
                "/c \"echo [ExtractAudio] Destination: x& echo [ExtractAudio] Deleting original file y (pass -k to keep)& ping -n 30 127.0.0.1 >nul\"", 1, null,
                CancellationToken.None, stallTimeout: OneSecond, convertStallTimeout: TimeSpan.FromSeconds(30));
            Assert.True(run.Stalled);
            Assert.False(run.ConvertingAtStall);
            Assert.True(sw.Elapsed < OneSecond + YtDlpService.KillGrace + TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");

            var mid = await YtDlpService.RunProcessWithProgressAsync("cmd.exe", "/c \"echo [ExtractAudio] Destination: x& ping -n 30 127.0.0.1 >nul\"", 1, null,
                CancellationToken.None, stallTimeout: TimeSpan.FromSeconds(3), convertStallTimeout: TimeSpan.FromSeconds(3));
            Assert.True(mid.Stalled);
            Assert.True(mid.ConvertingAtStall);
        }
        finally { KillPings(started); }
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-35]
    public async Task ItemLine_CountMismatchOrNA_Unknown()
    {
        Assert.False(YtDlpService.TryParseItemLine("[download] Downloading item 2 of 7", 5, out _));
        Assert.False(YtDlpService.TryParseItemLine("[download] Downloading item 2 of NA", 5, out _));
        Assert.True(YtDlpService.TryParseItemLine("[download] Downloading video 2 of 5", 5, out int item));
        Assert.Equal(2, item);

        var started = DateTime.Now.AddSeconds(-1);
        try
        {
            var run = await YtDlpService.RunProcessWithProgressAsync("cmd.exe", "/c \"echo [download] Downloading item 2 of 7& ping -n 30 127.0.0.1 >nul\"", 5, null,
                CancellationToken.None, stallTimeout: OneSecond);
            Assert.True(run.Stalled);
            Assert.Null(run.LastItem);
        }
        finally { KillPings(started); }

        var script = new Script(Stall(null));
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", true, 5, _dir, CancellationToken.None);
        Assert.Single(script.Calls);
        Assert.True(outcome.StoppedEarly);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-36]
    public void DeleteStalled_UnknownIndexConverting_NewestOnly()
    {
        var runStart = DateTime.UtcNow;
        Touch("00001 - a.ogg", runStart.AddMinutes(-5));
        Touch("00004 - b.ogg", runStart.AddSeconds(5));
        var excluded = new HashSet<string>();
        YtDlpService.DeleteStalledFiles(_dir, true, null, false, runStart, excluded);
        Assert.Equal(2, Directory.GetFiles(_dir, "*.ogg").Length);
        YtDlpService.DeleteStalledFiles(_dir, true, null, true, runStart, excluded);
        Assert.Equal(new[] { "00001 - a.ogg" }, Directory.GetFiles(_dir, "*.ogg").Select(Path.GetFileName));
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-18]
    public async Task StallResume_CombinesErrorsAndExit()
    {
        var script = new Script(Stall(1, err: "A"), Done(1, "B"));
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", true, 3, _dir, CancellationToken.None);
        Assert.Contains("A", outcome.Error);
        Assert.Contains("B", outcome.Error);
        Assert.NotEqual(0, outcome.ExitCode);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-5]
    public async Task Runner_StopBeatsStall()
    {
        var started = DateTime.Now.AddSeconds(-1);
        try
        {
            using var cts = new CancellationTokenSource(300);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                YtDlpService.RunProcessWithProgressAsync("cmd.exe", "/c ping -n 30 127.0.0.1 >nul", 1, null, cts.Token, stallTimeout: OneSecond));

            var script = new Script(Stall(1), Done());
            using var stopped = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => YtDlpService.RunWithStallResumeAsync(
                (i, s) => { stopped.Cancel(); return script.Run(i, s); }, "", true, 5, _dir, stopped.Token));
            Assert.Single(script.Calls);
        }
        finally { KillPings(started); }
    }

    [Theory] // [AC-ple-issue-batch-9] [EDGE-ple-issue-batch-13]
    [InlineData(true, """{"entries":[{"_type":"url","ie_key":null,"url":"https://soundcloud.com/someone/sets/one"}]}""")]
    [InlineData(true, """{"entries":[{"_type":"url","ie_key":"YoutubeTab","url":"https://www.youtube.com/playlist?list=PLx"}]}""")]
    [InlineData(true, """{"entries":[{"_type":"playlist","entries":[]}]}""")]
    [InlineData(false, """{"entries":[{"_type":"url","ie_key":"Youtube","url":"https://www.youtube.com/watch?v=x&list=PLx"}]}""")]
    [InlineData(false, """{"entries":[{"_type":"url","ie_key":"Soundcloud","url":"https://soundcloud.com/someone/track"}, null]}""")]
    [InlineData(false, """{"_type":"video","title":"x"}""")]
    public void HasNestedEntries_Cases(bool nested, string json) =>
        Assert.Equal(nested, YtDlpService.HasNestedEntries(Newtonsoft.Json.Linq.JObject.Parse(json)));

    [Fact] // [AC-ple-issue-batch-9]
    public async Task NestedStall_NoResume_NoDeleteByNumber()
    {
        Touch("00002 - done in an earlier set.ogg");
        var script = new Script(Stall(2));
        var outcome = await YtDlpService.RunWithStallResumeAsync(script.Run, "", true, 5, _dir, CancellationToken.None, nested: true);
        Assert.Single(script.Calls);
        Assert.True(File.Exists(Path.Combine(_dir, "00002 - done in an earlier set.ogg")));
        Assert.True(outcome.StoppedEarly);
        Assert.Empty(outcome.TimedOutItems);
    }

    [Fact] // [EDGE-ple-issue-batch-14]
    public async Task NestedStall_Converting_DeletesOnlyTheUnfinishedFile()
    {
        Touch("00001 - finished.ogg", DateTime.UtcNow.AddMinutes(1));
        Touch("00002 - half.ogg", DateTime.UtcNow.AddMinutes(2));
        await YtDlpService.RunWithStallResumeAsync(new Script(Stall(1, converting: true)).Run, "", true, 5, _dir, CancellationToken.None, nested: true);
        Assert.Equal(new[] { "00001 - finished.ogg" }, Directory.GetFiles(_dir).Select(Path.GetFileName));

        File.Delete(Path.Combine(_dir, "00001 - finished.ogg"));
        var none = await YtDlpService.RunWithStallResumeAsync(new Script(Stall(1)).Run, "", true, 5, _dir, CancellationToken.None, nested: true);
        Assert.True(none.AnyStalled);
        InOrder(Service(), "if (files.Count == 0)", "if (outcome.AnyStalled && fallbacks.Count == 0)", "throw new TimeoutException(");
    }

    [Fact] // [AC-ple-issue-batch-9]
    public void Wiring_DownloadPassesNested() => Assert.Contains("HasNestedEntries(parsed))", Service());
}
