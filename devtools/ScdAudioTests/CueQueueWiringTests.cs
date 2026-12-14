using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// Source pins for Load Queue (WinUI can't be driven here).
public class CueQueueWiringTests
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

    private static string Ui() => Src("ui/MainWindow.CueQueue.cs");
    private static string Load() => Method(Ui(), "private async Task LoadCueQueueAsync");
    private static string Into() => Method(Ui(), "private async Task LoadCueQueueIntoAsync");

    [Fact] // [AC-cue-queue-blend-it-1] [EDGE-cue-queue-blend-it-1]
    public void Toolbar_LoadQueueButtonAfterNew_AndDefaultPathThenPicker()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Parse(Src("ui/MainWindow.xaml"));
        var buttons = doc.Descendants().Where(e => e.Attribute(x + "Name") != null).ToList();
        var newButton = buttons.Single(e => (string?)e.Attribute(x + "Name") == "NewButton");
        var next = newButton.ElementsAfterSelf().First();
        Assert.Equal("LoadQueueButton", (string?)next.Attribute(x + "Name"));
        Assert.Equal("LoadQueueButton_Click", (string?)next.Attribute("Click"));

        Assert.Contains("private void LoadQueueButton_Click(object sender, RoutedEventArgs e) => _ = LoadCueQueueAsync();", Ui());
        Assert.Contains("Path.Combine(PenumbraInstall.DalamudRoot, \"pluginConfigs\", \"PicklesPlayback.json\")", Src("Utils/CueQueue/CueQueueFile.cs"));
        string load = Load();
        InOrder(load, "CueQueueFile.DefaultPath", "if (!File.Exists(path))", "PickSingleFileFromAsync(Directory.Exists(dir) ? dir : null, \".json\")", "if (picked == null) return;");
        Assert.DoesNotContain("FileOpenPicker", Ui());
    }

    [Fact] // [AC-cue-queue-blend-it-2] [EDGE-cue-queue-blend-it-14] [EDGE-cue-queue-blend-it-35]
    public void Load_RecheckTryCreateFlagImportSelect()
    {
        string into = Into();
        InOrder(into, "PenumbraMeta.AssertModRootUnchanged(modRoot);", "Playlist.GetAll().Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase))",
            "throw new InvalidOperationException(takenError);", "try\n", "Playlist.Create(name, \"\", null);", "createdByUs = true;", "Playlist.GetAll()[name]",
            "CueQueueImport.Run(", "catch\n", "if (createdByUs && target == null) Playlist.GetAll().TryGetValue(name, out target);",
            "if (createdByUs && target != null)", "try { RemoveCreatedPlaylist(modRoot, target); }", "catch (Exception ex) { Logger.LogWarn(", "throw;");
        InOrder(into, "AddCreatedPlaylist(name, false);", "RequestAiScanAfterImport();");
        Assert.Contains("await ShowGatedAsync(dialog)", Load());
        Assert.DoesNotContain("Playlist.Delete()", Ui());
        Assert.DoesNotContain(".Delete();", Ui());
    }

    [Fact] // [EDGE-cue-queue-blend-it-14]
    public void Load_RollbackReclaimEmptyOnly()
    {
        string remove = Method(Ui(), "private static void RemoveCreatedPlaylist");
        InOrder(remove, "if (!string.Equals(PenumbraMeta.ModRoot, modRoot, StringComparison.OrdinalIgnoreCase))", "return;", "created.DeleteGroupOnly();",
            "Playlist.ReclaimUnusedAudioDirectories(modRoot, new[] { created.GetScdDirectoryForNewFiles() }, referenced, onlyIfEmpty: true);");
        InOrder(Into(), "catch (Exception ex) { failure = ex; }", "ClearProgressDisplay();", "LoadPlaylists(SearchText);", "ShowDialogAsync(AppStrings.Dlg_Error");
    }

    [Fact] // [AC-cue-queue-blend-it-3]
    public void Summary_ListsSkipped()
    {
        string s = Method(Ui(), "private static string CueQueueSummary");
        foreach (var n in new[] { "AppStrings.CueQueueCreated(", "AppStrings.CueQueueNoneCopied(", "AppStrings.CueQueue_SkippedHeader", "CueMissReason.OtherMod", "CueMissReason.NotFound",
                     "CueMissReason.NoAudio", "CueMissReason.Repeat", "AppStrings.CueQueueSkipCopyFailed(", "Take(10)", "AppStrings.AndMore(" })
            Assert.Contains(n, s);
    }

    [Fact] // [AC-cue-queue-blend-it-4] [EDGE-cue-queue-blend-it-12]
    public void Dialog_GatesCreateOnNameAndFound()
    {
        string d = Src("ui/CueQueueDialog.xaml.cs");
        Assert.Contains("IsPrimaryButtonEnabled = q != null && error == CueNameError.None && r is { Found.Count: > 0 };", d);
        Assert.Contains("CueQueueNameError.Visibility = error == CueNameError.None ? Visibility.Collapsed : Visibility.Visible;", d);
        Assert.Contains("AppStrings.CueQueueFound(r.Found.Count, q.Items.Count)", d);
        Assert.Contains("CueQueueImport.DefaultName(q.Name, _taken)", d);
        string load = Load();
        InOrder(load, "if (resolution.Found.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_CueQueue_Title, AppStrings.CueQueueNoneFound(queue.Name)); return; }",
            "LoadCueQueueIntoAsync(");
    }

    [Fact] // [EDGE-cue-queue-blend-it-2] [EDGE-cue-queue-blend-it-3]
    public void Read_SharingAndErrorDialog()
    {
        string load = Load();
        InOrder(load, "Task.Run(() => CueQueueFile.Read(path))", "catch (CueQueueFileException ex)", "AppStrings.CueQueueReadFailed(path, ex.Message)", "return;");
        Assert.Contains("if (queues.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_CueQueue_Title, AppStrings.CueQueueNoQueues(path)); return; }", load);
    }

    [Fact] // [EDGE-cue-queue-blend-it-40]
    public void NoFileContentLogged()
    {
        string reader = Src("Utils/CueQueue/CueQueueFile.cs");
        Assert.DoesNotContain("Logger.", reader);
        foreach (Match m in Regex.Matches(Ui(), @"Logger\.\w+\([^;]*;"))
            Assert.DoesNotMatch(@",\s*(json|queues?|resolution)\b", m.Value); // arguments only
    }

    [Fact] // [EDGE-cue-queue-blend-it-15]
    public void Copy_UsesNonCollidingPathInsideMod()
    {
        string rel = Method(Ui(), "private static string NewCopyRel");
        Assert.Contains("Playlist.GetNonCollidingPath(", rel);
        Assert.Contains("ModPath.ResolveInside(modRoot, dir)", rel);
        string copy = Method(Ui(), "private static void CopySongFile");
        Assert.Contains("ModPath.ResolveInside(modRoot, fromRel)", copy);
        Assert.Contains("ModPath.ResolveInside(modRoot, toRel)", copy);
        Assert.Contains("File.Copy(from, to, overwrite: false);", copy);
    }

    [Fact] // [EDGE-cue-queue-blend-it-16]
    public void Copy_CopiesAllFiveCaches()
    {
        string c = Method(Ui(), "private static void CopyCaches");
        foreach (var n in new[] { "BPMDetector.CopyCacheForSCD(from, to)", "KeyDetector.CopyCacheForSCD(from, to)", "EnergyDetector.CopyCacheForSCD(from, to)",
                     "AiScoreCache.Default.CopyCacheForSCD(full)", "SongTagCache.Default.CopyCacheForSCD(full)" })
            Assert.Contains(n, c);
    }

    [Fact] // [EDGE-cue-queue-blend-it-16]
    public void CopyCache_KeepsSourceClearsDestWhenNone()
    {
        foreach (var file in new[] { "Utils/BPMDetector.cs", "Utils/KeyDetector.cs", "Utils/EnergyDetector.cs", "Utils/AiScoreCache.cs", "Utils/SongTagCache.cs" })
        {
            string body = Method(Src(file), "CopyCacheForSCD(");
            Assert.DoesNotMatch(@"Remove\((from|fromFullPath|oldFullPath)\)", body);
            Assert.Matches(@"Remove\((to|toFullPath)\)|Copy\(from, to\)", body);
        }
        string tagCopy = Method(Src("Utils/SongTagCache.cs"), "public void Copy(string from, string to)");
        Assert.Contains("else Remove(to);", tagCopy);
        Assert.Contains("Flush();", Method(Src("Utils/SongTagCache.cs"), "public void CopyCacheForSCD("));
    }

    [Fact] // [EDGE-cue-queue-blend-it-16]
    public void Load_CacheCopyAfterSaveLogOnly()
    {
        string into = Into();
        InOrder(into, "CueQueueImport.Run(", "dest.Save();", "throw;", "try { CopyCaches(modRoot, imported.Copied); }",
            "catch (Exception ex) { Logger.LogWarn(", "LibraryReadGate.Shared.Exit();");
        int cacheAt = At(into, "try { CopyCaches(");
        string catchLine = into[cacheAt..At(into, "return imported;", cacheAt)];
        Assert.DoesNotContain("throw", catchLine);
        Assert.DoesNotContain("ShowDialogAsync", catchLine);
        Assert.DoesNotContain("DeleteGroupOnly", catchLine);
    }

    [Fact] // [EDGE-cue-queue-blend-it-18] [EDGE-cue-queue-blend-it-37]
    public void Load_GateOnceBeforeCreate()
    {
        string into = Into();
        InOrder(into, "CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token)", "ShowBusyCancel(",
            "if (!LibraryReadGate.Shared.IsFree) SetProgressBarText(AppStrings.Prog_WaitingForLibraryScan);",
            "await LibraryReadGate.Shared.EnterAsync(cts.Token, \"copy\")", "SetBusyCancelEnabled(false);", "_queueSaving = true;", "Playlist.Create(");
        InOrder(into, "finally\n", "_queueSaving = false;", "LibraryReadGate.Shared.Exit();", "ClearProgressDisplay();", "RequestAiScanAfterImport();",
            "ShowDialogAsync(AppStrings.Dlg_CueQueue_Title");
        Assert.DoesNotContain("LibraryReadGate.Shared.Enter(", Ui());
    }

    [Fact] // [EDGE-cue-queue-blend-it-38]
    public void Load_HoldsCloseAndUpdateGuards()
    {
        string into = Into();
        InOrder(into, "_blendRunning = true;", "RefreshBlendGate();", "EnterAsync(", "_queueSaving = true;", "Playlist.Create(");
        int lastFinally = into.LastIndexOf("finally", StringComparison.Ordinal);
        Assert.Contains("EndBlendRun();", into[lastFinally..]);
        string closing = Src("ui/MainWindow.cs");
        InOrder(closing, "if (_blendSaving) { args.Cancel = true; ShowStatusNotice(AppStrings.Blend_WaitSaving); return; }",
            "if (_queueSaving) { args.Cancel = true; ShowStatusNotice(AppStrings.CueQueue_WaitSaving); return; }", "Playlist.FlushPenumbraMod();");
    }

    [Fact] // [AC-cue-queue-blend-it-1] [AC-cue-queue-blend-it-6] [AC-cue-queue-blend-it-8]
    public void Strings_AllLocalesHaveNewKeys()
    {
        var keys = new[]
        {
            "LoadQueueButton.Label", "CueQueueDlg.Title", "CueQueueDlg.PrimaryButtonText", "CueQueueDlg.CloseButtonText", "CueQueueListLabel.Text",
            "CueQueueNameLabel.Text", "CueQueue_Entry", "CueQueue_Found", "CueQueue_NameEmpty", "CueQueue_NameInvalid", "CueQueue_NameTaken",
            "Dlg_CueQueue_Title", "CueQueue_NoQueues", "CueQueue_ReadFailed", "CueQueue_NoneFound", "CueQueue_Created", "CueQueue_SkippedHeader",
            "CueQueue_SkipOtherMod", "CueQueue_SkipNotFound", "CueQueue_SkipNoAudio", "CueQueue_SkipRepeat", "CueQueue_SkipCopyFailed",
            "Prog_CueQueueCopying", "CueQueue_WaitSaving", "Error_CueQueue", "Menu_BlendIt", "Dlg_BlendIt_Title", "BlendIt_Confirm", "Prog_BlendIt",
            "BlendIt_Done", "BlendIt_FailedHeader", "BlendIt_GroupLine", "BlendIt_Cancelled", "BlendIt_NoneSaved", "BlendIt_TargetTaken",
            "BlendIt_TooFew", "BlendIt_Busy", "BlendItGroupSizeLabel.Text", "CueQueue_NoneCopied",
        };
        string Value(XDocument d, string k) => d.Root!.Elements("data").Single(e => (string?)e.Attribute("name") == k).Element("value")!.Value;
        var en = XDocument.Parse(Src("Strings/en-US/Resources.resw"));
        string appStrings = Src("ui/AppStrings.cs");
        foreach (var dir in Directory.GetDirectories(Path.Combine(Root(), "Strings")))
        {
            var doc = XDocument.Parse(File.ReadAllText(Path.Combine(dir, "Resources.resw")));
            foreach (var k in keys)
            {
                string v = Value(doc, k);
                Assert.False(string.IsNullOrWhiteSpace(v), $"{dir}: {k}");
                var holes = Regex.Matches(Value(en, k), @"\{\d\}").Select(m => m.Value).OrderBy(s => s);
                Assert.Equal(holes, Regex.Matches(v, @"\{\d\}").Select(m => m.Value).Distinct().OrderBy(s => s));
                Assert.DoesNotMatch(@"\bAI\b", v);
                if (!k.Contains('.')) Assert.Contains($"\"{k}\"", appStrings);
            }
        }
    }

    [Fact] // [AC-cue-queue-blend-it-2] [EDGE-cue-queue-blend-it-13]
    public void Load_OneDialogAtATime_EmptyResultRemoved()
    {
        string ui = Src("ui/MainWindow.CueQueue.cs");
        InOrder(Method(ui, "private async Task LoadCueQueueAsync"), "if (_queueDialogOpen) return;", "_queueDialogOpen = true;", "try", "finally { _queueDialogOpen = false; }");
        InOrder(Method(ui, "private async Task LoadCueQueueIntoAsync"), "CueQueueImport.Run(", "if (imported.Added == 0)", "RemoveCreatedPlaylist(modRoot, target!)", "return imported;",
            "// Saved: a cache error", "if (result.Added == 0)", "LoadPlaylists(SearchText);", "return;", "AddCreatedPlaylist(name, false);");
    }
}
