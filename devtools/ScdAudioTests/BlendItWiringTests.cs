using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// Source pins for Blend it (WinUI can't be driven here).
public class BlendItWiringTests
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

    private static void InOrder(string s, params string[] needles)
    {
        int at = 0;
        foreach (var n in needles) at = At(s, n, at) + 1;
    }

    private static string Ui() => Src("ui/MainWindow.BlendIt.cs");
    private static string Click() => Method(Ui(), "private async void BlendItMenuItem_Click");
    private static string Run() => Method(Ui(), "private async Task DoBlendItAsync");

    [Fact] // [AC-cue-queue-blend-it-6] [EDGE-cue-queue-blend-it-19]
    public void Menu_BlendItAfterAddToBlend_Gated()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        string build = Method(menu, "private MenuFlyout BuildContextMenu()");
        InOrder(build, "flyout.Items.Add(_addToBlendMenuItem);", "_blendItMenuItem = new MenuFlyoutItem { Text = AppStrings.Menu_BlendIt };",
            "_blendItMenuItem.Click += BlendItMenuItem_Click;", "flyout.Items.Add(_blendItMenuItem);");
        Assert.DoesNotContain("_blendItMenuItem", Method(menu, "private MenuFlyout BuildRootContextMenu()"));

        string tapped = Method(Src("ui/MainWindow.cs"), "private void PlaylistTreeView_RightTapped");
        InOrder(tapped, "item.IsEnabled = valid;", "bool onePlaylist = _contextMenuNodes.Count == 1 && _contextMenuNodes[0].Level == 1;",
            "_blendItMenuItem.Visibility = onePlaylist ? Visibility.Visible : Visibility.Collapsed;",
            "_blendItMenuItem.IsEnabled = onePlaylist && BlendItSongCount(_contextMenuNodes[0]) >= 2 && !_blendRunning;", "_treeContextMenu.ShowAt(");
    }

    [Fact] // [AC-cue-queue-blend-it-6]
    public void Click_ConfirmsWithCountsAndTarget()
    {
        InOrder(Click(), "int size = Settings.BlendItGroupSize;", "BlendIt.Groups(songs, size)", "BlendIt.TargetName(playlist.Name, Playlists.Keys)",
            "ShowDialogAsync(AppStrings.Dlg_BlendIt_Title,", "AppStrings.BlendItConfirm(songs.Count, playlist.Name, size, groups.Count, target)",
            "if (answer != ContentDialogResult.Primary) return;", "DoBlendItAsync(playlist.Name, groups)");
    }

    [Fact] // [AC-cue-queue-blend-it-7]
    public void Run_OptionsCapturedOnceAndForBlend()
    {
        string run = Run();
        InOrder(run, "var options = BlendOptionsFromPane();", "bool stems = BlendAiStemsCheckBox.IsChecked == true;", "async Task<string> BlendAndSave(");
        Assert.Equal(1, run.Split("BlendOptionsFromPane()").Length - 1);
        Assert.Equal(1, run.Split("BlendAiStemsCheckBox").Length - 1);
        Assert.Contains("new BlendRequest(mixName, group, options, stems)", run);
        Assert.Contains("ImportOptions.ForBlend(mixName)", run);
        Assert.DoesNotContain("Playlists[source]", run);
        Assert.DoesNotContain(".Save()", run);
    }

    [Fact] // [AC-cue-queue-blend-it-7] [EDGE-cue-queue-blend-it-29]
    public void MixName_PerGroupBeforeRender()
    {
        string run = Run();
        InOrder(run, "string mixName = BlendIt.NextMixName(group.Select(s => s.DisplayName).ToList(), savedNames);", "BlendJob.Run(",
            "savedNames.Add(songName);");
    }

    [Fact] // [AC-cue-queue-blend-it-8]
    public void Settings_LabelAndNumberBoxInBlendSection()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Parse(Src("ui/SettingsDialog.xaml"));
        var box = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "BlendItGroupSizeBox");
        Assert.Equal("2", (string?)box.Attribute("Minimum"));
        Assert.Equal("10", (string?)box.Attribute("Maximum"));
        Assert.Null(box.Attribute("Header"));
        var panel = box.Parent!;
        Assert.Contains(panel.Elements(), e => (string?)e.Attribute(x + "Uid") == "BlendSettingsLabel");
        Assert.Contains(panel.Elements(), e => (string?)e.Attribute(x + "Uid") == "BlendItGroupSizeLabel");
        string cs = Src("ui/SettingsDialog.xaml.cs");
        Assert.Contains("BlendItGroupSizeBox.Value = Settings.BlendItGroupSize;", cs);
        Assert.Contains("if (!double.IsNaN(BlendItGroupSizeBox.Value)) Settings.BlendItGroupSize = (int)Math.Clamp(Math.Round(BlendItGroupSizeBox.Value), 2, 10);", cs);
    }

    [Fact] // [AC-cue-queue-blend-it-9] [EDGE-cue-queue-blend-it-26] [EDGE-cue-queue-blend-it-27]
    public void Run_GateProgressCancelSummary()
    {
        string run = Run();
        InOrder(run, "_blendRunning = true;", "RefreshBlendGate();", "CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token)", "ShowBusyCancel(");
        Assert.True(run.IndexOf("_blendRunning = true;", StringComparison.Ordinal) < run.IndexOf("await", StringComparison.Ordinal));
        Assert.Equal(1, run.Split("ShowBusyCancel(").Length - 1);
        Assert.Contains("SetProgressBarPercent(Math.Min(slice + p.Percent * span / 100, 99));", run);
        Assert.Contains("SetProgressBarPercent(Math.Min(slice + (85 + Math.Clamp(percent, 0, 100) * 14 / 100) * span / 100, 99))", run);
        string group = Method(run, "async Task<string> BlendAndSave(");
        Assert.DoesNotContain("ClearProgressDisplay()", group);
        Assert.DoesNotContain("SetProgressBarText(\"\")", group);
        Assert.DoesNotContain("SetProgressBarPercent(100)", group);
        InOrder(group, "_blendSaving = true;", "finally { _blendSaving = false; }");
        InOrder(run, "BlendItRunner.RunAsync(groups, BlendAndSave, cts.Token, TooLong)", "AddCreatedPlaylist(target, false);", "RequestAiScanAfterImport();",
            "ClearProgressDisplay();", "ShowStatusNotice(AppStrings.BlendItCancelled(", "ShowDialogAsync(AppStrings.Dlg_BlendIt_Title, BlendItSummary(");
        Assert.DoesNotContain("if (result.Cancelled && result.Groups.All(", run); // a cancel still shows the summary
        int fin = run.LastIndexOf("finally", StringComparison.Ordinal);
        Assert.Contains("ClearProgressDisplay();", run[fin..]);
        Assert.Contains("EndBlendRun();", run[fin..]);
        Assert.DoesNotContain("_autoExpand.Release(", Ui());
        string summary = Method(Ui(), "private static string BlendItSummary");
        Assert.Contains("AppStrings.BlendItDone(", summary);
        Assert.Contains("AppStrings.BlendIt_FailedHeader", summary);
    }

    [Fact] // [AC-cue-queue-blend-it-10] [EDGE-cue-queue-blend-it-30] [EDGE-cue-queue-blend-it-36] [EDGE-cue-queue-blend-it-41]
    public void Target_CreatedWheneverMissing()
    {
        string group = Method(Run(), "async Task<string> BlendAndSave(");
        InOrder(group, "BlendJob.Run(", "if (target == null || !Playlist.GetAll().ContainsKey(target))", "target = BlendIt.TargetName(source, Playlist.GetAll().Keys);",
            "if (Playlist.GetAll().ContainsKey(target)) throw new InvalidOperationException(", "Playlist.Create(target, \"\", null);", "createdThisRun = true;",
            "savedInTarget = 0;", "blends.Add(new[] { render.Wav }, ReportProgress, modRoot, ImportOptions.ForBlend(mixName));");
        InOrder(group, "catch\n", "if (createdThisRun && savedInTarget == 0 && target != null)", "RemoveEmptyBlendItTarget(modRoot, empty)",
            "createdThisRun = false;", "LoadPlaylists(SearchText);", "throw;");
        Assert.Contains("RemoveCreatedPlaylist(modRoot, pl)", Method(Ui(), "private static void RemoveEmptyBlendItTarget"));
        InOrder(Run(), "if (result.Saved > 0 && target != null)", "AddCreatedPlaylist(");
        Assert.Contains("AppStrings.BlendIt_NoneSaved", Method(Ui(), "private static string BlendItSummary"));
    }

    [Fact] // [AC-cue-queue-blend-it-9]
    public void Progress_MadeOnUiThread()
    {
        // A Progress built inside Task.Run posts to the thread pool, and Show then touches XAML off the UI thread (crash).
        string run = Run();
        InOrder(run, "var progress = new Progress<BlendProgress>(Show);", "await Task.Run(() => BlendJob.Run(", "progress, ct,");
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(run, @"new Progress<").Count);
    }

    [Fact] // [EDGE-cue-queue-blend-it-39]
    public void PreCheck_UsesEstimateLength()
    {
        string run = Run();
        InOrder(run, "Exception? TooLong(", "BlendPreview.EstimateLength(", "BlendPreview.IsTooLong(estimate) ? new BlendTooLongException(");
    }

    [Fact] // [EDGE-cue-queue-blend-it-22] [EDGE-cue-queue-blend-it-34]
    public void Songs_FilterPlaceholdersNoScdMissingFiles()
    {
        InOrder(Click(), "GetSongTargetsForNode(node)", "!IsPlaceholder(t.option) && !string.IsNullOrEmpty(Playlist.GetScdPath(t.option))",
            "File.Exists(f)", "BlendIt.Groups(");
        Assert.Contains("!IsPlaceholder(o) && !string.IsNullOrEmpty(Playlist.GetScdPath(o))", Method(Ui(), "private int BlendItSongCount"));
    }

    [Fact] // [EDGE-cue-queue-blend-it-32]
    public void Songs_WholePlaylistIgnoresFilter()
    {
        Assert.Contains("GetSongTargetsForNode(node)", Click());
        Assert.DoesNotContain("BlendTargets(", Ui());
        Assert.DoesNotContain("ShownBySearch", Ui());
    }

    [Fact] // [EDGE-cue-queue-blend-it-33]
    public void Stems_ResolverPerGroupFromCapturedFlag()
    {
        string group = Method(Run(), "async Task<string> BlendAndSave(");
        InOrder(group, "var resolver = stems ? CreateStemsResolver() : null;", "resolveStems: resolver == null ? null : resolver.Resolve");
    }

    [Fact] // [AC-cue-queue-blend-it-7]
    public void StemsAskedOncePerRun()
    {
        InOrder(Run(), "int declines = _stemsDeclines;", "async Task<string> BlendAndSave(", "if (_stemsDeclines != declines) stems = false;",
            "var resolver = stems ? CreateStemsResolver() : null;");
        InOrder(Src("ui/MainWindow.BlendStems.cs"), "private StemsRequest ApplyStemsOutcome", "if (untick)", "_stemsDeclines++;", "if (suppress)");
    }

    [Fact] // [AC-cue-queue-blend-it-9]
    public void Runner_KeepsUiContext()
    {
        // Each group's Progress is made after an await in the runner; ConfigureAwait(false) there would bring the crash back.
        Assert.DoesNotContain("ConfigureAwait(false)", Src("Utils/Blend/BlendIt.cs"));
    }
}
