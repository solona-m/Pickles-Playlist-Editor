using System.Text.RegularExpressions;
using Xunit;

namespace ScdAudioTests;

/// <summary>Source-level pins for the waveform wiring (the UI paths aren't run).</summary>
public sealed class WaveformWiringTests
{
    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        int open = src.IndexOf('{', i), depth = 0;
        for (int j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src[i..(j + 1)];
        }
        return src[i..];
    }

    private static int At(string s, string needle, int from = 0)
    {
        int i = s.IndexOf(needle, from, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static string Stats => Src("ui/MainWindow.Stats.cs");
    private static string Run => Method(Stats, "private async Task RunStatsPassAsync(");

    [Fact] // [AC-song-waveform-1]
    public void DetectOne_WaveformStepAfterEnergy()
    {
        var d = Method(Stats, "private static bool DetectOne(string rel, CancellationToken token)");
        int energy = At(d, "EnergyDetector.GetFromSCD(rel, token);");
        int step = At(d, "new DetectStep(rel, \"Waveform\"", energy);
        int call = At(d, "WaveformStep(rel, token, sw);", step);
        At(d, "return HasAllStats(rel);", call);
        var w = Method(Stats, "private static void WaveformStep(");
        Assert.Contains("WaveformStore.Default.EnsureFor(full, token, b)", w);
        Assert.Contains("catch (OperationCanceledException) { throw; }", w);
        Assert.Contains("catch (Exception ex)", w);
    }

    [Fact] // [AC-song-waveform-2]
    public void PlanPredicate_IncludesWaveformSettled()
    {
        var r = Run;
        Assert.Contains("SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName)", r);
        Assert.Contains("o => EnergyLibrary.RelOf(o, baselineKey)", r); // one baseline read, not one per option
        int build = At(r, "WaveformSong.Build(");
        At(r, "HasAllStats(rel) && WaveformSettled(waveform, rel)", build);
        At(r, "StatsPlan.Build(entries, settled)", build);
        int set = At(r, "s_waveformTargets = waveform;");
        Assert.True(set < At(r, "StatsDetectLoop.RunAsync("));
        int fin = At(r, "finally");
        At(r, "s_waveformTargets = null;", fin);
        int ws = At(Stats, "private static bool WaveformSettled(");
        var settled = Stats[ws..At(Stats, ";\n", ws)];
        Assert.Contains("ModPath.ResolveInside(w.ModRoot, r)", settled);
        Assert.Contains("File.Exists(full)", settled);
        Assert.Contains("WaveformStore.Default.IsSettled(full)", settled);
        Assert.Contains("w.For(rel)", settled);
    }

    [Fact] // [AC-song-waveform-2] [EDGE-song-waveform-22]
    public void Rerank_NoWaveformWork()
    {
        Assert.Contains("rerankEnergy ? null : SongTagCache.ModRootOrNull(", Run);
        Assert.Contains("waveRoot == null ? null", Run);
        Assert.Contains("waveform == null ? HasAllStats :", Run);
        var w = Method(Stats, "private static void WaveformStep(");
        Assert.True(At(w, "if (targets == null) return;") < At(w, "EnsureFor("));
    }

    [Fact] // [AC-song-waveform-2]
    public void NoSettingsOrStrings()
    {
        Assert.DoesNotContain("Waveform", Src("Settings.cs"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Waveform", Src("ui/AppStrings.cs"), StringComparison.OrdinalIgnoreCase);
        foreach (var resw in Directory.GetFiles(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings"), "Resources.resw", SearchOption.AllDirectories))
            Assert.DoesNotContain("Waveform", File.ReadAllText(resw), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // [AC-song-waveform-4] [EDGE-song-waveform-14]
    public void WaveformStep_ResolvesInsideModRoot_AllRels()
    {
        var w = Method(Stats, "private static void WaveformStep(");
        int loop = At(w, "targets.For(rel)");
        int resolve = At(w, "ModPath.ResolveInside(targets.ModRoot, r) is not { } full || !File.Exists(full)) continue;", loop);
        Assert.True(resolve < At(w, "EnsureFor("));
    }

    [Fact] // [AC-song-waveform-5] [EDGE-song-waveform-21]
    public void Import_WritesEnvelopeNextToEnergy()
    {
        var add = Method(Src("Playlist.cs"), "static Option AddFiles(");
        int energyBlock = At(add, "if (energy != null)");
        int energy = At(add, "EnergyDetector.GetFromSCD(targetRelative, CancellationToken.None)", energyBlock);
        int loop = At(add, "WaveformSong.Rels(opt, targetRelative)", energy);
        At(add, "ModPath.ResolveInside(root, r)", loop);
        int call = At(add, "WaveformStore.Default.EnsureFor(f, CancellationToken.None, WaveformStore.ImportBudget)", loop);
        int c = At(add, "catch (Exception ex) { Logger.LogWarn(\"Waveform not written on import for {File}: {Error}\", Path.GetFileName(targetPath), ex.GetType().Name); }", call);
        // Before AddFiles' own catch.
        Assert.True(c < At(add, "Logger.LogError(\"Failed importing"));
    }

    [Fact] // blends import with MeasureEnergy off and still get a waveform
    public void Import_WritesEnvelope_WithoutEnergy()
    {
        var add = Method(Src("Playlist.cs"), "static Option AddFiles(");
        var block = Method(add[At(add, "if (energy != null)")..], "if (energy != null)");
        Assert.DoesNotContain("WaveformStore.Default.EnsureFor(", block);
        Assert.Contains("WaveformStore.Default.EnsureFor(", add);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-5]
    public void Budget_Linked_TimeLeftToTranscode()
    {
        var store = Src("Utils/WaveformStore.cs");
        Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(ct)", store);
        Assert.Contains("limit.CancelAfter(granted)", store);
        Assert.Contains("when (!ct.IsCancellationRequested && LimitRanOut(ex, limit.IsCancellationRequested, sw.Elapsed, granted))", store);
        Assert.Contains("WithExtractedOggFromCopy(copy, ogg => WaveformDecode.FromOgg(ogg, limit.Token), timeLeft, quietFfmpegLog: true)", store);
        var tx = Method(Src("Tools/ScdOggExtractor.cs"), "private static void TranscodeAdpcm(");
        int left = At(tx, "var left = timeLeft();");
        Assert.True(left < At(tx, "FFMpeg.TranscodeToOgg("));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-33]
    public void StepBudget_FromDetectOneStopwatch()
    {
        var d = Method(Stats, "private static bool DetectOne(string rel, CancellationToken token)");
        Assert.True(At(d, "Stopwatch.StartNew()") < At(d, "BPMDetector.GetBPMFromSCD(rel);"));
        var w = Method(Stats, "private static void WaveformStep(");
        int b = At(w, "WaveformStore.StepBudget(sw.Elapsed, StatsDetectLimits.Default.Timeout, WaveformStore.Budget) is not { } b");
        int skip = At(w, "return;", b);
        Assert.True(skip < At(w, "EnsureFor(full, token, b)"));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-34]
    public void StatsPass_IncompleteFirst_AndStatsOnlyFailures()
    {
        var r = Run;
        int run = At(r, "await Task.Run(() =>");
        int inc = At(r, "ToDetect = StatsPlan.IncompleteFirst(p.ToDetect, HasAllStats)", run);
        int loop = At(r, "var detectFailed = await StatsDetectLoop.RunAsync(");
        Assert.True(inc < At(r, "}, ct);", run));
        Assert.DoesNotContain("analysed = plan.ToDetect.Count - failedRels", r);
        Assert.True(At(r, "analysed = plan.ToDetect.Count - detectFailed.Count;", loop) < At(r, "StatsPlan.StatsFailures(", loop));
        int filter = At(r, "StatsPlan.StatsFailures(detectFailed, skipped, HasAllStats)", loop);
        Assert.True(filter < At(r, "failedRels = failed.Count;"));
        Assert.Contains("analysed = plan.ToDetect.Count - detectFailed.Count;", r);
        Assert.Contains("EnergyLibrary.TriedFailures(failed, skipped));", r);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-3]
    public void Logs_FileNameAndTypeOnly()
    {
        var sources = new[]
        {
            Src("Utils/WaveformStore.cs"), Method(Stats, "private static void WaveformStep("), Src("ui/MainWindow.Waveform.cs"),
        };
        foreach (var s in sources)
            foreach (Match m in Regex.Matches(s, @"Logger\.Log\w+\((.*)\);"))
            {
                string args = m.Groups[1].Value;
                Assert.True(args.Contains(", file,") || args.Contains("Path.GetFileName("), args);
                Assert.True(args.Contains(".GetType().Name") || Regex.IsMatch(args, "\"(timeout|too large|too short|no time left)\""), args);
                Assert.DoesNotContain(".Message", args);
                Assert.DoesNotMatch(@"(?<!GetFileName)[(,]\s*(full|path|songPath)\s*[,)]", args);
            }
        Assert.Contains("string file = Path.GetFileName(full);", Src("Utils/WaveformStore.cs"));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-37]
    public void QuietFfmpegLog_OnWaveformPathOnly()
    {
        var ff = Src("Utils/FFMpeg.cs");
        Assert.Contains("bool lowPriority = false, bool quietLog = false)", ff);
        Assert.Contains("if (quietLog) Logger.LogError(\"ffmpeg exited {Code}\", process.ExitCode);", ff);
        Assert.Contains("timeout ?? TranscodeTimeout, quietLog: quietLog);", ff);
        var ex = Src("Tools/ScdOggExtractor.cs");
        Assert.Contains("ExtractEntry(ScdFile.Import(temppath), outOggPath, audioIndex, null, false);", ex);
        var all = Directory.GetFiles(RuntimeTargetTests.RepoRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains("devtools") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains("quietFfmpegLog: true")).Select(Path.GetFileName).ToArray();
        Assert.Equal(new[] { "WaveformStore.cs" }, all);
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-35]
    public void TempCopy_EndsInScd_AfterPresentCheck()
    {
        var s = Src("Utils/WaveformStore.cs");
        int present = At(s, "hash ??= HashFile(full, key, fi, limit.Token);");
        int check = At(s, "if (HasValidEnvelope(hash)) return WaveformOutcome.Present;", present);
        Assert.True(check < At(s, "$\"pickles-wave-{Guid.NewGuid():N}.scd\""));
        var wrap = Method(Src("Tools/ScdOggExtractor.cs"), "internal static T WithExtractedOggFromCopy<T>(");
        foreach (var t in new[] { "EndOfStreamException", "ArgumentException", "IndexOutOfRangeException", "OverflowException",
                     "InvalidCastException", "NullReferenceException", "OutOfMemoryException" })
            Assert.Contains(t, wrap);
        Assert.DoesNotContain("InvalidDataException", Method(Src("Tools/ScdOggExtractor.cs"), "public static void ExtractOgg("));
    }

    [Fact] // [AC-song-waveform-7]
    public void Store_DeletesOnlyOwnTemps()
    {
        var s = Src("Utils/WaveformStore.cs");
        foreach (var bad in new[] { "Directory.Delete", "EnumerateFiles", "GetFiles", "Prune" }) Assert.DoesNotContain(bad, s);
        var deletes = Regex.Matches(s, @"File\.Delete\((\w+)\)").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Equal(new HashSet<string> { "copy", "tmp" }, deletes);
        foreach (var f in new[] { "Tools/WaveformFile.cs", "Tools/WaveformEnvelope.cs", "Tools/WaveformSong.cs", "ui/MainWindow.Waveform.cs" })
            Assert.DoesNotContain("Delete(", Src(f));
        Assert.DoesNotContain("Prune", Stats);
    }

    [Fact] // [EDGE-song-waveform-31]
    public void WriteAtomic_OnlyMoveProducesFinal()
    {
        var w = Method(Src("Utils/WaveformStore.cs"), "internal void WriteAtomic(");
        Assert.Contains("new FileStream(tmp, FileMode.CreateNew", w);
        Assert.Contains("File.Move(tmp, EnvelopePath(hash), overwrite: true);", w);
        Assert.Single(Regex.Matches(w, "new FileStream\\("));
    }

    [Fact] // [EDGE-song-waveform-18]
    public void SharedOpenFlags()
    {
        Assert.Equal(2, Regex.Matches(Src("Utils/WaveformStore.cs"), @"FileAccess\.Read, FileShare\.ReadWrite \| FileShare\.Delete").Count);
        Assert.Contains("FileShare.ReadWrite | FileShare.Delete", Src("Tools/WaveformFile.cs"));
    }

    [Fact] // [AC-song-waveform-8]
    public void Xaml_WaveformReplacesSeekSlider()
    {
        var x = Src("ui/MainWindow.xaml");
        int host = At(x, "<ContentControl x:Name=\"SeekWaveformHost\" Grid.Row=\"0\" Visibility=\"Collapsed\"");
        int end = At(x, "</ContentControl>", host);
        var block = x[host..end];
        foreach (var name in new[] { "SeekWaveform", "WaveformRestPeak", "WaveformRestRms", "WaveformPlayedPeak", "WaveformPlayedRms", "WaveformPlayedClip" })
            Assert.Contains($"x:Name=\"{name}\"", block);
        Assert.True(At(block, "x:Name=\"WaveformPlayedClip\"") < At(block, "x:Name=\"WaveformPlayedRms\""));
        Assert.DoesNotContain("x:Uid", block);
        Assert.DoesNotContain("Text=", block);
        int slider = At(x, "<Slider x:Name=\"SeekSlider\" Grid.Row=\"0\"", end);
        Assert.DoesNotContain("</Grid>", x[end..slider]); // same grid cell
    }

    [Fact] // [AC-song-waveform-8] [AC-song-waveform-10]
    public void Waveform_SwapsWithSlider_AndSeeks()
    {
        var w = Src("ui/MainWindow.Waveform.cs");
        var show = Method(w, "private void ShowWaveform(");
        Assert.Contains("SeekWaveformHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;", show);
        Assert.Contains("SeekSlider.Visibility = on ? Visibility.Collapsed : Visibility.Visible;", show);
        var redraw = Method(w, "private void RedrawWaveform(");
        Assert.True(At(redraw, "ShowWaveform(show);") < At(redraw, "if (!show || env == null) return;"));
        var end = Method(w, "private void EndWaveformDrag(");
        Assert.Contains("if (commit && Player.IsPlaying) Player.Seek(Player.GetDuration() * _waveformDragFraction);", end);
        Assert.Contains("_isSeeking = false;", end);
        var press = Method(w, "private void SeekWaveform_PointerPressed(");
        Assert.True(At(press, "IsLeftButtonPressed) return;") < At(press, "if (!SeekWaveform.CapturePointer(e.Pointer)) return;"));
        Assert.True(At(press, "if (!SeekWaveform.CapturePointer(e.Pointer)) return;") < At(press, "_isSeeking = true;"));
        Assert.Contains("else if (!_waveformShown) _isSeeking = false;", show);
        Assert.Contains("SeekWaveform.PointerCaptureLost += (_, _) => EndWaveformDrag(commit: false);", Method(w, "private void InitializeWaveform("));
        Assert.DoesNotContain("ShowWaveform(", Method(w, "private void StartWaveformFor("));
        Assert.Contains("WaveformDisplayState.ShowStrip(_waveformShown, env != null, _waveformState.Checked)", redraw);
        Assert.Contains("if (gen == _waveformState.Generation) RedrawWaveform();", Method(w, "private void TickWaveform(")); // settles a pending strip
        Assert.Contains("_waveformDragging ||", Method(w, "private void SeekWaveformHost_KeyDown("));
        Assert.Contains("if (!_waveformDragging) ElapsedLabel.Text = FormatTime(position);", Method(Src("ui/MainWindow.Player.cs"), "private void UpdatePlaybackProgress("));
    }

    [Fact] // [AC-song-waveform-8] [AC-song-waveform-10] [EDGE-song-waveform-27]
    public void Player_Hooks()
    {
        var p = Src("ui/MainWindow.Player.cs");
        var play = Method(p, "private void PlayOption(");
        Assert.True(At(play, "Player.Play(songPath") < At(play, "StartWaveformFor(songPath);"));
        Assert.Contains("ClearWaveform();", Method(p, "private void ResetPlaybackUI("));
        var tick = Method(p, "private void UpdatePlaybackProgress(");
        Assert.Contains("TickWaveform();", tick);
        Assert.Contains("if (duration.TotalSeconds != _waveformBarSeconds) RedrawWaveform();", tick);
        Assert.Contains("else UpdateWaveformPlayhead();", tick);
        Assert.Contains("InitializeWaveform();", Method(p, "private void InitializePlaybackTimer("));
        Assert.Contains("SeekWaveform.SizeChanged += (_, _) => RedrawWaveform();", Method(Src("ui/MainWindow.Waveform.cs"), "private void InitializeWaveform("));
    }

    [Fact] // [EDGE-song-waveform-29]
    public void Display_LogsFileNameOnce()
    {
        var t = Method(Src("ui/MainWindow.Waveform.cs"), "private void TickWaveform(");
        Assert.Contains("Interlocked.Exchange(ref _waveformWarnedGeneration, gen) != gen", t);
        Assert.Contains("Path.GetFileName(path), ex.GetType().Name", t);
        Assert.Contains("Task.Run(", t);
    }
}
