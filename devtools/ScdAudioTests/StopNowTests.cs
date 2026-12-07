using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

/// <summary>Stop takes effect at once: SingleFlight, the stopping strings, and the dialog/runner wiring.</summary>
public class StopNowTests
{
    private static string RepoRoot() => RuntimeTargetTests.RepoRoot();
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));
    private static string Dialog() => Src("ui", "YouTubeDownloadDialog.xaml.cs");
    private static string Service() => Src("Tools", "YtDlpService.cs");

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

    // The block that starts at the first occurrence of `start` (its own braces).
    private static string Block(string src, string start) => Method(src, start);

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

    private static Dictionary<string, string> Resw(string locale) =>
        XDocument.Load(Path.Combine(RepoRoot(), "Strings", locale, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    // ---- SingleFlight ----

    [Fact] // [AC-stop-now-6] [EDGE-stop-now-13]
    public async Task SingleFlight_SharesInFlightTask()
    {
        var flight = new SingleFlight();
        var tcs = new TaskCompletionSource();
        int starts = 0;
        Func<Task> start = () => { starts++; return tcs.Task; };
        var a = flight.RunAsync(start);
        var b = flight.RunAsync(start);
        Assert.Same(a, b);
        Assert.Equal(1, starts);

        // A stopped caller stops waiting; the shared task keeps running.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a.WaitAsync(new CancellationToken(true)));
        Assert.False(a.IsCompleted);
        Assert.Same(a, flight.RunAsync(start));
        Assert.Equal(1, starts);
        tcs.SetResult();
    }

    [Fact] // [AC-stop-now-6] [EDGE-stop-now-13]
    public async Task SingleFlight_RestartsAfterCompletionOrFault()
    {
        var flight = new SingleFlight();
        int starts = 0;
        await flight.RunAsync(() => { starts++; return Task.CompletedTask; });
        await flight.RunAsync(() => { starts++; return Task.CompletedTask; });
        Assert.Equal(2, starts);

        var faulted = flight.RunAsync(() => { starts++; return Task.FromException(new InvalidOperationException("x")); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => faulted);
        await flight.RunAsync(() => { starts++; return Task.CompletedTask; });
        Assert.Equal(4, starts);

        string src = Src("Utils", "SingleFlight.cs");
        Assert.Contains("OnlyOnFaulted", src);
        Assert.Contains("TaskScheduler.Default", src);
    }

    // ---- strings ----

    private static readonly Dictionary<string, (string Stopping, string Reason)> Wording = new()
    {
        ["en-US"] = ("Stopping…", "stopped before it was imported"),
        ["de-DE"] = ("Wird gestoppt…", "gestoppt, bevor er importiert wurde"),
        ["es-ES"] = ("Deteniendo…", "detenida antes de importarse"),
        ["fr-FR"] = ("Arrêt en cours…", "arrêté avant d'être importé"),
        ["nl-NL"] = ("Bezig met stoppen…", "gestopt voordat het werd geïmporteerd"),
        ["sv-SE"] = ("Stoppar…", "stoppades innan den importerades"),
        ["zh-Hans"] = ("正在停止…", "在导入前已停止"),
    };

    [Fact] // [AC-stop-now-7]
    public void Resw_StoppingWordingAllLocales()
    {
        foreach (var (locale, (stopping, reason)) in Wording)
        {
            var r = Resw(locale);
            Assert.Equal(stopping, r["Prog_Stopping"]);
            Assert.Equal(reason, r["TrackList_Reason_Stopped"]);
            Assert.False(r.ContainsKey("Prog_StoppingAfterCurrent"), locale);
        }
        Assert.DoesNotContain("after", Resw("en-US")["Prog_Stopping"], StringComparison.OrdinalIgnoreCase);
        string strings = Src("ui", "AppStrings.cs");
        Assert.Contains("Prog_Stopping", strings);
        Assert.DoesNotContain("Prog_StoppingAfterCurrent", strings);
    }

    // ---- dialog wiring (UI result UNVERIFIED) ----

    [Fact] // [AC-stop-now-5] [EDGE-stop-now-12]
    public void Wiring_SpotifyFetchCancels()
    {
        string d = Dialog();
        Assert.Contains("RunTrackListAsync(() => FetchSpotifyAsync(link, ct)", Method(d, "private async void DownloadButton_Click"));
        string fetch = Method(d, "private async Task<ImportTrackList?> FetchSpotifyAsync");
        Assert.Contains("FetchAsync(link, ct)", fetch);
        InOrder(fetch, "if (_stopRequested) return null;", "SpotifyEmbedClient.MessageKey(");
        string run = Method(d, "private async Task<bool> RunTrackListAsync");
        InOrder(run, "catch (YtDlpDownloadException", "catch (Exception stopped) when (_stopRequested && _trackListRun)", "return false", "catch (Exception ex)");
        Assert.Contains("ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested)", Src("Tools", "SpotifyEmbedClient.cs"));
    }

    [Fact] // [AC-stop-now-6] [EDGE-stop-now-13]
    public void Wiring_UpdateIsWaitedNotCancelled()
    {
        string svc = Service();
        Assert.Contains("UpdateFlight.RunAsync(EnsureUpToDateCoreAsync)", svc);
        string core = Method(svc, "private static async Task EnsureUpToDateCoreAsync");
        Assert.DoesNotMatch(@"\bct\b", core);
        Assert.DoesNotMatch(@"\bCancellationToken\b", core);
        Assert.DoesNotMatch(@"\bKill\(", core);
        foreach (var s in new[] { "--update-to nightly\", UpdateCheckTimeout", "new DenoUpdater(ToolDirectory).EnsureAsync(DenoUpdateFlight)" })
            Assert.Contains(s, core);

        string d = Dialog();
        Assert.Contains("YtDlpService.EnsureUpToDateAsync().WaitAsync(ct)", Method(d, "private async Task<bool> RunTrackListAsync"));
        Assert.Contains("await YtDlpService.EnsureUpToDateAsync().WaitAsync(ct);", Method(d, "private async void DownloadButton_Click"));
    }

    [Fact] // [AC-stop-now-3]
    public void Wiring_StopImportsFinishedOrClosesQuietly()
    {
        string run = Method(Dialog(), "private async Task<bool> RunTrackListAsync");
        InOrder(run, "DownloadedFiles = dlResult.DownloadedFiles", "await PostProcessAsync();", "return false;");
        InOrder(Block(run, "catch (YtDlpDownloadException"), "if (_stopRequested) return false;");
        InOrder(Block(run, "catch (Exception stopped) when (_stopRequested && _trackListRun)"), "return false;");
        Assert.Contains("[Tools.FallbackSkipReason.Stopped] = _r.GetString(\"TrackList_Reason_Stopped\")", Src("ui", "AppStrings.cs"));
    }

    [Fact] // [EDGE-stop-now-22]
    public void Wiring_PostProcessFailureAfterStopNotSwallowed()
    {
        string run = Method(Dialog(), "private async Task<bool> RunTrackListAsync");
        Assert.Single(Regex.Matches(run, @"catch \(Exception \w+\) when \("));
        Assert.Contains("catch (Exception stopped) when (_stopRequested && _trackListRun)", run);
        Assert.DoesNotMatch(@"when \(_stopRequested\)", run);
        InOrder(run, "_trackListRun = false", "await PostProcessAsync()");
        string generic = Block(run, "catch (Exception ex)");
        InOrder(generic, "DownloadResult = null", "AppStrings.YTDownloadFailed(", "return true");
        InOrder(Block(run, "finally"), "DownloadResult == null", "DeleteDirectoryAsync(tempDir)");
    }

    [Fact] // [EDGE-stop-now-16]
    public void Wiring_ProgressKeepsStoppingText()
    {
        string progress = Method(Dialog(), "private Progress<YtDlpProgressInfo> CreateProgress");
        InOrder(progress, "if (!_stopRequested)", "StatusLabel.Text = info.FallbackTitle != null");
    }

    [Fact] // [AC-stop-now-8] [EDGE-stop-now-18]
    public void Wiring_LegacyAndPostProcessUnchanged()
    {
        string d = Dialog();
        string run = Method(d, "private async Task<bool> RunTrackListAsync");
        InOrder(run, "_trackListRun = false", "TrackListStopButton.Visibility = Visibility.Collapsed", "await PostProcessAsync()");
        InOrder(Method(d, "private void Dialog_Closing"), "if (_trackListRun || _urlRun) RequestStop();");
        string click = Method(d, "private async void DownloadButton_Click");
        int from = click.IndexOf("var tempDir = NewTempDir();", StringComparison.Ordinal);
        int to = click.IndexOf("catch (Exception ex)", from, StringComparison.Ordinal);
        Assert.True(from > 0 && to > from);
        string legacy = click[from..to];
        Assert.DoesNotContain("_stopCts", legacy);
        Assert.Matches(@"YtDlpService\.DownloadAudioAsync\(url, tempDir, mode,[^;]*, ct\);", legacy);
    }

    // ---- runner and fallback wiring ----

    [Fact] // [EDGE-stop-now-23] [EDGE-stop-now-20] [EDGE-stop-now-24]
    public void Wiring_RunnerDisposalAndRegistration()
    {
        string svc = Service();
        string plain = Method(svc, "internal static async Task<string> RunProcessAsync");
        string prog = Method(svc, "internal static async Task<YtDlpRunResult> RunProcessWithProgressAsync");
        foreach (var r in new[] { plain, prog })
        {
            InOrder(r, "bool handedOff", "finally", "if (!handedOff)", "process.Dispose()");
        }
        InOrder(plain, "try", "using var linked");
        InOrder(prog, "try", "using var reg = linked.Token.Register(");

        // The read loops swallow only after a cancel or a stall.
        foreach (Match m in Regex.Matches(prog, @"catch \(Exception\)[^\n{]*\{ \}"))
            Assert.Equal("catch (Exception) when (linked.IsCancellationRequested) { }", m.Value);
        Assert.Equal(2, Regex.Matches(prog, @"catch \(Exception\) when \(linked\.IsCancellationRequested\) \{ \}").Count);

        int loopAt = prog.IndexOf("while ((line = await", StringComparison.Ordinal);
        string loop = Block(prog[loopAt..], "while ((line = await");
        Assert.Equal(3, Regex.Matches(loop, @"onProgress\?\.Invoke").Count);
        Assert.Single(Regex.Matches(loop, @"if \(linked\.IsCancellationRequested\)\s*continue;"));
        int guard = loop.IndexOf("if (linked.IsCancellationRequested)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < loop.IndexOf("onProgress?.Invoke", StringComparison.Ordinal));

        InOrder(prog, "stdoutLoop.WaitAsync(linked.Token)", "WaitForExitAsync(linked.Token)", "await stderrLoop");
        InOrder(Block(prog, "catch (Exception) when (!linked.IsCancellationRequested)"), "kill(process)", "handedOff = true", "throw;");
        string handOff = Method(svc, "private static void HandOff");
        Assert.Contains("catch (Exception)", handOff);
        Assert.Contains("TaskScheduler.Default", handOff);
        Assert.Contains("catch (Exception)", Method(svc, "private static void KillTree"));
    }

    [Fact] // [AC-stop-now-1]
    public void LiveFallback_PassesToken()
    {
        string fallback = Src("Tools", "YtDlpService.Fallback.cs");
        Assert.Single(Regex.Matches(fallback, Regex.Escape("BuildFallbackSearchArgs(query, denoArg), FallbackCallTimeout, ct, maxOutputChars: SmallOutputCap)")));
        Assert.Single(Regex.Matches(fallback, Regex.Escape("MediaService.YouTube, ct)")));
        Assert.Contains("$\"SoundCloud track {id}\", ct).ConfigureAwait(false)", Method(fallback, "private static async Task<(FallbackTrackResult, FallbackSkipReason?)> MatchOneAsync"));

        string attempt = Method(Service(), "private static async Task<YtDlpDownloadResult> DownloadAudioAttemptAsync");
        Assert.Matches(@"RunYtDlpAsync\(BuildInfoProbeArgs\([^;]*, ct\)", attempt);
        Assert.Matches(@"RunYtDlpWithProgressAsync\([^;]*, ct\)", attempt);
        // Link downloads pass the token too.
        foreach (Match m in Regex.Matches(Method(Service(), "public static async Task<YtDlpDownloadResult> DownloadAudioAsync"), @"DownloadAudioAttemptAsync\([^;]*;"))
            Assert.Matches(@"\bct\)", m.Value);
    }

    [Fact] // [AC-stop-now-4] [EDGE-stop-now-21]
    public void Wiring_DeleteDirectoryUsedAndLogsNoPath()
    {
        string fallback = Src("Tools", "YtDlpService.Fallback.cs");
        Assert.Contains("await DeleteDirectoryAsync(subdir)", Block(Method(fallback, "private static async Task<(FallbackTrackResult, FallbackSkipReason?)> SearchAndPlaceAsync"), "finally"));
        Assert.Contains("DeleteDirectoryAsync(tempDir)", Method(Dialog(), "private async Task<bool> RunTrackListAsync"));

        string del = Method(Service(), "internal static async Task DeleteDirectoryAsync");
        var warn = Regex.Match(del, @"Logger\.LogWarn\([^;]*;");
        Assert.True(warn.Success);
        Assert.Contains("Path.GetFileName(dir)", warn.Value);
        Assert.Contains("ex.GetType().Name", warn.Value);
        Assert.DoesNotContain("ex.Message", warn.Value);
        Assert.DoesNotMatch(@",\s*dir\s*[,)]", warn.Value);
    }
}
