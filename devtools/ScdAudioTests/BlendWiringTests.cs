using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

/// <summary>Source-level wiring of the Blend feature (UI code can't run headless here).</summary>
public class BlendWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");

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

    private static int Count(string s, string needle) => (s.Length - s.Replace(needle, "").Length) / needle.Length;

    private static string Blend() => Src("ui/MainWindow.Blend.cs");
    private static string DoBlend() => Method(Blend(), "private async Task DoBlendAsync");

    [Fact] // [AC-dj-blend-1]
    public void BlendWiring_ButtonGatedBySongCount()
    {
        string xaml = Src("ui/MainWindow.xaml");
        int merge = At(xaml, "x:Name=\"MergeButton\"");
        int blend = At(xaml, "<AppBarButton x:Name=\"BlendButton\" x:Uid=\"BlendButton\" Label=\"Blend\" IsEnabled=\"False\" Click=\"BlendButton_Click\">");
        Assert.True(merge < blend);
        Assert.Contains("BlendButton.IsEnabled = SongTargetsFor(SelectedNodes()).Count >= 2;", Method(Src("ui/MainWindow.Selection.cs"), "private void UpdateSelectionCommands"));
        Assert.Contains("_ = DoBlendAsync(SongTargetsFor(SelectedNodes()));", Blend());
        Assert.Contains("if (_blendRunning || targets.Count < 2) return;", DoBlend());
        // set before the dialog opens, so a double-click cannot queue a second blend
        Assert.True(At(DoBlend(), "_blendRunning = true;") < At(DoBlend(), "new BlendDialog("));
    }

    [Fact] // [AC-dj-blend-1] [EDGE-dj-blend-2]
    public void BlendWiring_ContextMenuItemLastAndGated()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        string build = Method(menu, "private MenuFlyout BuildContextMenu()");
        int backfill = At(build, "flyout.Items.Add(backfill);");
        int sep = At(build, "flyout.Items.Add(new MenuFlyoutSeparator());", backfill);
        int item = At(build, "flyout.Items.Add(_blendMenuItem);", sep);
        Assert.True(item < At(build, "return flyout;"));
        Assert.Contains("_blendMenuItem = new MenuFlyoutItem { Text = AppStrings.Menu_Blend };", build);
        Assert.DoesNotContain("_blendMenuItem", Method(menu, "private MenuFlyout BuildRootContextMenu()"));

        string tapped = Method(Src("ui/MainWindow.cs"), "PlaylistTreeView_RightTapped");
        int loop = At(tapped, "item.IsEnabled = valid;");
        int gate = At(tapped, "_blendMenuItem.IsEnabled = valid && GetSongTargets().Count >= 2;");
        Assert.True(loop < gate && gate < At(tapped, "_treeContextMenu.ShowAt(", gate));
        Assert.Contains("_ = DoBlendAsync(GetSongTargets());", Blend());
    }

    [Fact] // [AC-dj-blend-1] [EDGE-dj-blend-1]
    public void BlendWiring_SongTargetsForWrapper()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        Assert.Contains("private List<(Playlist playlist, Option option)> GetSongTargets() => SongTargetsFor(_contextMenuNodes);", menu);
        string targets = Method(menu, "private List<(Playlist playlist, Option option)> SongTargetsFor(IEnumerable<PlaylistNodeContent> nodes)");
        Assert.Contains("var seen = new HashSet<Option>();", targets);
        Assert.Contains("if (seen.Add(target.option))", targets);
        Assert.Contains("foreach (var target in GetSongTargetsForNode(node))", targets);
        // Songs without audio ("Off") never count.
        Assert.Contains("!string.IsNullOrEmpty(Playlist.GetScdPath(opt))", Method(menu, "private List<(Playlist playlist, Option option)> GetSongTargetsForNode"));
    }

    [Fact] // [AC-dj-blend-2]
    public void BlendDialog_Defaults_And_PrimaryGating()
    {
        var x = XDocument.Parse(Src("ui/BlendDialog.xaml"));
        XNamespace xn = "http://schemas.microsoft.com/winfx/2006/xaml";
        var root = x.Root!;
        Assert.Equal("BlendDlg", (string?)root.Attribute(xn + "Uid"));
        Assert.Equal("Primary", (string?)root.Attribute("DefaultButton"));
        XElement Named(string name) => x.Descendants().Single(e => (string?)e.Attribute(xn + "Name") == name);
        Assert.Equal("80", (string?)Named("BlendNameBox").Attribute("MaxLength"));
        Assert.Equal("True", (string?)Named("BlendBeatMatchCheckBox").Attribute("IsChecked"));
        Assert.Equal("True", (string?)Named("BlendBassSwapCheckBox").Attribute("IsChecked"));
        Assert.Equal("300", (string?)Named("BlendTrackList").Parent!.Attribute("MaxHeight"));
        foreach (var n in new[] { "BlendNameError", "BlendBarsBox", "BlendLengthText", "BlendHint" }) Named(n);

        string cs = Src("ui/BlendDialog.xaml.cs");
        Assert.Contains("private static readonly int[] BarChoices = { 8, 16, 32 };", cs);
        Assert.Contains("BlendBarsBox.SelectedIndex = Array.IndexOf(BarChoices, new BlendOptions().Bars);", cs);
        Assert.Equal(16, new BlendOptions().Bars);
        Assert.Contains("BlendNameBox.Text = BlendPreview.DefaultName(blendsOptionNames);", cs);
        Assert.Contains("IsPrimaryButtonEnabled = error == NameError.None && !tooLong && _tracks.Count >= 2;", Method(cs, "private void Refresh()"));
        string click = Method(cs, "private void BlendButton_Click");
        Assert.True(At(click, "args.Cancel = true;") < At(click, "Request = new BlendRequest("));
        Assert.Contains("internal BlendRequest? Request", cs);
    }

    [Fact] // [AC-dj-blend-3]
    public void BlendDialog_ListsTracksInOrderWithCachedStats()
    {
        string cs = Src("ui/BlendDialog.xaml.cs");
        string refresh = Method(cs, "private void Refresh()");
        Assert.True(At(refresh, "BlendTrackList.Children.Clear();") < At(refresh, "AppStrings.BlendTrackEntry(i + 1, t.Source.DisplayName)"));
        Assert.Contains("AppStrings.BlendTrackStats(", refresh);
        Assert.Contains("BlendPreview.EstimateLength(", refresh);
        Assert.Contains("private void Options_Changed(object sender, RoutedEventArgs e) => Refresh();", cs);
        string xaml = Src("ui/BlendDialog.xaml");
        Assert.Contains("SelectionChanged=\"Options_Changed\"", xaml);
        Assert.Contains("Checked=\"Options_Changed\" Unchecked=\"Options_Changed\"", xaml);
        // Cache-only stats, in selection order.
        string go = DoBlend();
        foreach (var call in new[] { "BPMDetector.TryGetCachedBpm(rel)", "KeyDetector.TryGetCachedKey(rel)", "BPMDetector.TryGetCachedDuration(rel)", "targets.Select(" })
            Assert.Contains(call, go);
        Assert.DoesNotMatch(@"GetBPMFromSCD|GetKeyFromSCD", Blend() + cs);
    }

    private static readonly string[] Languages = { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    private static readonly string[] Keys =
    {
        "BlendButton.Label", "Menu_Blend", "BusyCancelButton.Content", "BlendDlg.Title", "BlendDlg.PrimaryButtonText", "BlendDlg.CloseButtonText",
        "BlendNameBox.Header", "BlendBarsBox.Header", "Blend_Bars", "BlendBeatMatchCheckBox.Content", "BlendBassSwapCheckBox.Content", "BlendHint.Text",
        "Blend_TrackEntry", "Blend_TrackStats", "Blend_EstimatedLength", "Blend_TooLong", "Blend_NameEmpty", "Blend_NameInvalid", "Blend_NameTrailingDot",
        "Blend_NameTooLong", "Blend_NameTaken", "Prog_BlendPreparing", "Prog_BlendAnalysing", "Prog_BlendRendering", "Prog_BlendSaving", "Dlg_BlendComplete_Title",
        "Blend_Complete", "Blend_TransitionLine", "Blend_SkippedHeader", "Blend_Cancelled", "Blend_WaitSaving", "Blend_SavedHidden", "Error_Blend",
        "Blend_NotEnoughSongs", "Blend_NoDiskSpace", "Blend_BlendsNotPlaylist", "Blend_Reason_Matched", "Blend_Reason_KeyClash", "Blend_Reason_BarPhase",
        "Blend_Reason_TempoFar", "Blend_Reason_BeatUnclear", "Blend_Reason_BeatMatchOff", "Blend_Reason_TooShort",
        "Blend_SkipOutsideMod", "Blend_SkipSilent", "Blend_TrackTooShort", "Blend_BarPhaseNote",
    };

    private static Dictionary<string, string> Resw(string lang) =>
        XDocument.Parse(Src($"Strings/{lang}/Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    [Fact] // [AC-dj-blend-2]
    public void BlendStrings_AllLanguages()
    {
        var en = Resw("en-US");
        foreach (var lang in Languages)
        {
            var r = Resw(lang);
            foreach (var k in Keys)
            {
                Assert.True(r.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v), $"{lang}: {k}");
                var ph = Regex.Matches(v!, @"\{\d\}").Select(m => m.Value).OrderBy(s => s);
                Assert.Equal(Regex.Matches(en[k], @"\{\d\}").Select(m => m.Value).OrderBy(s => s), ph);
            }
        }
        Assert.Equal("Blend", en["BlendButton.Label"]);
        Assert.Equal("Blend into a mix…", en["Menu_Blend"]);
        Assert.Equal("Saving the mix into Blends — this step can't be cancelled…", en["Prog_BlendSaving"]);
        Assert.Equal("{0} → {1}: {2}", en["Blend_TransitionLine"]);
        // Every x:Uid the feature uses has its resources.
        foreach (var uid in new[] { "BlendButton.Label", "BusyCancelButton.Content", "BlendDlg.Title", "BlendNameBox.Header", "BlendBarsBox.Header", "BlendHint.Text" })
            Assert.Contains(uid, en.Keys);
        string strings = Src("ui/AppStrings.cs");
        foreach (var k in Keys.Where(k => !k.Contains('.')))
            Assert.Contains($"\"{k}\"", strings);
    }

    [Fact] // [AC-dj-blend-4] [EDGE-dj-blend-6] [EDGE-dj-blend-7]
    public void BlendWiring_SaveSequenceInDoBlendAsync()
    {
        string go = DoBlend();
        var steps = new[]
        {
            "PenumbraMeta.AssertModRootUnchanged(modRoot)",
            "existed = Playlist.GetAll().ContainsKey(BlendJob.PlaylistName)",
            "IsVFXGroup()",
            "Playlist.Create(BlendJob.PlaylistName, \"\", null)",
            "Playlist.GetAll()[BlendJob.PlaylistName]",
            ".Add(new[] { render.Wav }, ReportProgress, modRoot, ImportOptions.ForBlend(",
            "RequestAiScanAfterImport()",
        };
        int at = At(go, "using var render = await Task.Run(() => BlendJob.Run(");
        foreach (var step in steps) at = At(go, step, at);
        Assert.Equal("Blends", BlendJob.PlaylistName);
        Assert.Equal(1, Count(go, "RequestAiScanAfterImport()"));
        Assert.Contains("string modRoot = PenumbraMeta.ModRoot;", go);
    }

    [Fact] // [AC-dj-blend-4] [EDGE-dj-blend-32]
    public void BlendWiring_TreeRefresh_FilterNotice()
    {
        string go = DoBlend();
        int add = At(go, "AddCreatedPlaylist(BlendJob.PlaylistName, existed);");
        int found = At(go, "FindSongNode(playlistNode, songName) != null", add);
        int select = At(go, "RestoreSelection(", found);
        int notice = At(go, "ShowStatusNotice(AppStrings.BlendSavedHidden(", select);
        Assert.True(At(go, "else", select) < notice);
        Assert.DoesNotContain("SearchTextBox.Text =", Blend());
        string created = Method(Src("ui/MainWindowCore.cs"), "public void AddCreatedPlaylist");
        Assert.Contains("if (FindPlaylistNode(playlistName) != null) SyncPlaylistNode(pl);", created);
    }

    [Fact] // [EDGE-dj-blend-8]
    public void BlendWiring_RefusesVfxBlends()
    {
        string go = DoBlend();
        int vfx = At(go, "if (existed && Playlist.GetAll()[BlendJob.PlaylistName].IsVFXGroup()) throw new InvalidOperationException(vfxRefusal);");
        Assert.True(vfx < At(go, "Playlist.Create(BlendJob.PlaylistName"));
        Assert.Contains("string vfxRefusal = AppStrings.Blend_BlendsNotPlaylist;", go);
        Assert.Contains("InvalidOperationException e when e.Message == vfxRefusal => vfxRefusal", go);
    }

    [Fact] // [AC-dj-blend-9]
    public void BlendWiring_BusyCancel()
    {
        Assert.Contains("<Button x:Name=\"BusyCancelButton\" x:Uid=\"BusyCancelButton\" Content=\"Cancel\" Visibility=\"Collapsed\" HorizontalAlignment=\"Center\" Click=\"BusyCancelButton_Click\"/>",
            Src("ui/MainWindow.xaml")[At(Src("ui/MainWindow.xaml"), "x:Name=\"BusyOverlay\"")..]);
        string clear = Method(Src("ui/MainWindowCore.cs"), "public void ClearProgressDisplay");
        Assert.Matches(@"HideBusyCancel\(\);\s*SetBusyOverlayVisible\(false\);\s*RenderBackgroundProgress\(\);", clear);
        string go = DoBlend();
        Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token)", go);
        Assert.Contains("ShowBusyCancel(", go);
        string fin = go[At(go, "finally")..];
        Assert.Contains("ClearProgressDisplay();", fin);
        Assert.DoesNotMatch(@"(ProgressLabel\.Text|ProgressBar1\.Value)\s*=", Blend());
    }

    [Fact] // [AC-dj-blend-9]
    public void CanCancelFalseOnlyInSave()
    {
        string go = DoBlend();
        Assert.Equal(1, Regex.Matches(go, @"new BlendProgress\([^)]*,\s*false\)").Count);
        Assert.Contains("new BlendProgress(BlendPhase.Saving, 0, 1, 85, false)", go);
        Assert.True(At(go, "_blendSaving = true;") < At(go, "new BlendProgress(BlendPhase.Saving"));
        Assert.Contains("SetBusyCancelEnabled(p.CanCancel);", go);
        Assert.Contains("p.Waiting ? AppStrings.Prog_WaitingForLibraryScan", go);
        Assert.Contains("if (!gate.IsFree) p.Report(new BlendProgress(BlendPhase.Preparing", Src("Utils/Blend/BlendJob.cs"));
        string job = Src("Utils/Blend/BlendJob.cs");
        Assert.DoesNotMatch(@"new BlendProgress\([^)]*,\s*false\)", job);
    }

    [Fact] // [EDGE-dj-blend-11]
    public void BlendWiring_CloseGuardDuringSave()
    {
        string main = Src("ui/MainWindow.cs");
        int closing = At(main, "this.AppWindow.Closing += (_, args) =>");
        int guard = At(main, "if (_blendSaving) { args.Cancel = true; ShowStatusNotice(AppStrings.Blend_WaitSaving); return; }", closing);
        Assert.True(guard < At(main, "Playlist.FlushPenumbraMod();", closing));
        Assert.Matches(@"FlushPenumbraMod\(\);\s*DisposeAiScore\(\);\s*PrepareForExit\(\);", main);
        string go = DoBlend();
        string fin = go[At(go, "finally")..];
        Assert.Contains("_blendSaving = false;", fin);
        // Cleared as soon as the save ends, so the summary or error dialog never blocks closing.
        int saved = At(go, "_blendSaving = false; // saved");
        Assert.True(saved < At(go, "Dlg_BlendComplete_Title"));
        Assert.Contains("catch { _blendSaving = false; LoadPlaylists(SearchText); throw; }", go);
        // A Cancel or close after the last render check still stops the save.
        Assert.True(At(go, "cts.Token.ThrowIfCancellationRequested();") < At(go, "_blendSaving = true;"));
    }

    [Fact] // [EDGE-dj-blend-11] [EDGE-dj-blend-12]
    public void BlendWiring_StartupPurge()
    {
        string main = Src("ui/MainWindow.cs");
        int purge = At(main, "Player.PurgeStalePlaybackFiles();");
        Assert.True(purge < At(main, "_ = Task.Run(() => Utils.Blend.BlendTemp.PurgeStale(DateTime.UtcNow, Utils.Blend.BlendTemp.StaleAge));", purge));
        Assert.Equal(TimeSpan.FromHours(12), BlendTemp.StaleAge);
    }

    [Fact] // [EDGE-dj-blend-9]
    public void BlendWiring_ModRootPinned()
    {
        string pl = Src("Playlist.cs");
        string add = Method(pl, "public void Add(string[] fileNames");
        Assert.True(At(add, "if (expectedModRoot != null) PenumbraMeta.AssertModRootUnchanged(expectedModRoot);") < At(add, "AddFiles("));
        Assert.Contains("string modAtStart = expectedModRoot ?? PenumbraMeta.ModRoot;", add);
        // Deviation from the plan: ordinary imports (no pinned root) keep resolving the configured mod, exactly as before.
        Assert.Contains("AddFiles(Name, this, file, referenced, options?.MeasureEnergy == false ? null : energy, expectedModRoot, options);", add);
        Assert.True(At(add, "AssertModRootUnchanged(modAtStart)") < At(add, "Save()"));
        string files = Method(pl, "static Option AddFiles(");
        Assert.Contains("ModPath.ResolveInside(modRoot ?? SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName), playlistScdDirectory)", files);
    }

    [Fact] // [AC-dj-blend-9] [EDGE-dj-blend-37]
    public void BlendWiring_UpdateDeferredDuringBlend()
    {
        string update = Method(Src("ui/MainWindowCore.cs"), "public async Task CheckForUpdatesAsync");
        int none = At(update, "if (update == null) return;");
        int first = At(update, "if (_blendRunning) { _updateOfferDeferred = true; return; }", none);
        int dialog = At(update, "ShowDialogAsync(", first);
        int answered = At(update, "if (result != ContentDialogResult.Primary) return;", dialog);
        int second = At(update, "if (_blendRunning) { _updateOfferDeferred = true; return; }", answered);
        Assert.True(second < At(update, "TryCaptureBeforeUpdate(") && second < At(update, "ApplyUpdatesAndRestart("));
        // A blend started while the download ran still blocks the restart.
        int dl = At(update, "await mgr.DownloadUpdatesAsync(update);");
        int third = At(update, "if (_blendRunning) { _updateOfferDeferred = true; return; }", dl);
        Assert.True(third < At(update, "PrepareForExit();", dl) && third < At(update, "ApplyUpdatesAndRestart(", dl));
        string fin = DoBlend()[At(DoBlend(), "finally")..];
        Assert.Contains("EndBlendRun();", fin);
        string end = Src("ui/MainWindow.Blend.cs")[Src("ui/MainWindow.Blend.cs").IndexOf("private void EndBlendRun()")..];
        Assert.True(At(end, "_blendRunning = false;") < At(end, "if (_updateOfferDeferred) { _updateOfferDeferred = false; _ = CheckForUpdatesAsync(); }"));
    }

    [Fact] // [AC-dj-blend-10]
    public void BlendWiring_SummaryListsTransitionsSkippedAndBarPhase()
    {
        string summary = Method(Blend(), "private static string Summary(");
        Assert.Contains("AppStrings.BlendTransitionLine(from, to, AppStrings.BlendReason(t.Reason, t.Bars, t.BarPhaseUncertain))", summary);
        // A key clash takes the reason slot; the bar-phase note is still added.
        string withNote = Method(Src("ui/AppStrings.cs"), "public static string BlendReason(");
        Assert.Contains("barPhaseUncertain && reason != Utils.Blend.TransitionReason.BarPhaseUncertain", withNote);
        Assert.Contains("\"Blend_BarPhaseNote\"", withNote);
        string skipped = Method(Blend(), "private static string SkippedText(");
        Assert.Contains("BlendSkipReason.OutsideMod => AppStrings.Blend_SkipOutsideMod", skipped);
        Assert.Contains("BlendSkipReason.Silent => AppStrings.Blend_SkipSilent", skipped);
        Assert.DoesNotMatch(@"""The song|outside the mod folder", Src("Utils/Blend/BlendJob.cs"));
        Assert.Contains("SkippedText(render.Skipped)", summary);
        Assert.Contains("AppStrings.Blend_SkippedHeader", Method(Blend(), "private static string SkippedText("));
        string reason = Method(Src("ui/AppStrings.cs"), "private static string BlendReasonText(");
        foreach (var (r, key) in new[] { ("BarPhaseUncertain", "Blend_Reason_BarPhase"), ("KeyClashShortened", "Blend_Reason_KeyClash"),
            ("TempoTooFar", "Blend_Reason_TempoFar"), ("BeatUnclear", "Blend_Reason_BeatUnclear"), ("TooShort", "Blend_Reason_TooShort"), ("Matched", "Blend_Reason_Matched") })
            Assert.Matches($@"TransitionReason\.{r} => [^\n]*""{key}""", reason);
        Assert.Contains("await ShowDialogAsync(AppStrings.Dlg_BlendComplete_Title, Summary(songName, render));", DoBlend());
        Assert.Contains("BlendNotEnoughSongsException e => AppStrings.Blend_NotEnoughSongs + SkippedText(e.Skipped)", DoBlend());
    }

    private static IEnumerable<(string File, string Text)> BlendSources() =>
        Directory.GetFiles(Path.Combine(Root(), "Utils", "Blend"), "*.cs").Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    [Fact]
    public void BlendWiring_JobNoSettingsAccess()
    {
        foreach (var (file, text) in BlendSources())
        {
            Assert.DoesNotMatch(@"\bSettings\.", text);
            Assert.DoesNotContain("PenumbraMeta.", text);
            Assert.DoesNotMatch(@"\bPlaylist\.", text);
            Assert.DoesNotMatch(@"GetBPMFromSCD|GetKeyFromSCD", text);
            _ = file;
        }
        string job = Src("Utils/Blend/BlendJob.cs");
        Assert.Contains("ModPath.ResolveInside(modRoot, s.ScdRel)", job);
        Assert.Contains("string cacheKey = Path.Combine(modRoot, src.ScdRel);", job);
        Assert.Contains("BPMDetector.TryGetCachedBpmAt(cacheKey)", job);
        Assert.Contains("KeyDetector.TryGetCachedKeyAt(cacheKey)", job);
    }

    [Fact]
    public void BlendWiring_NoVorbisSeek()
    {
        foreach (var (file, text) in BlendSources())
            Assert.False(Regex.IsMatch(text, @"\.(Position|CurrentTime)\s*=[^=]"), file + " seeks a reader");
    }
}
