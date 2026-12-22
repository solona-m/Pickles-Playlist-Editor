using Pickles_Playlist_Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// Source pins for the Blend pane (WinUI can't be driven here).
public class BlendQueueWiringTests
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

    private static string Pane() => Src("ui/MainWindow.BlendQueue.cs");
    private static string Blend() => Src("ui/MainWindow.Blend.cs");
    private static string Xaml() => Src("ui/MainWindow.xaml");

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XElement Named(XContainer c, string name) => c.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    [Fact] // [AC-blend-queue-1] [EDGE-blend-queue-17]
    public void Pane_ToolbarToggleOpensPane()
    {
        string xaml = Xaml();
        int merge = At(xaml, "x:Name=\"MergeButton\"");
        int toggle = At(xaml, "<AppBarToggleButton x:Name=\"BlendButton\" x:Uid=\"BlendButton\" Label=\"Blend\" Checked=\"BlendButton_Checked\" Unchecked=\"BlendButton_Unchecked\">");
        Assert.True(merge < toggle);
        Assert.DoesNotContain("BlendButton", Method(Src("ui/MainWindow.Selection.cs"), "private void UpdateSelectionCommands"));
        string open = Method(Pane(), "private void SetBlendPaneOpen(bool open)");
        Assert.Contains("BlendPane.Visibility =", open);
        Assert.Contains("BlendButton.IsChecked = open;", open);
        Assert.True(At(open, "bool opening = open && BlendPane.Visibility != Visibility.Visible;") < At(open, "BlendPane.Visibility ="));
        Assert.Contains("if (opening) RefreshBlendPane();", open); // [EDGE-blend-queue-18] a reopen picks up new stats
        Assert.Contains("SetBlendPaneOpen(true);", Method(Pane(), "private void QueueForBlend("));

        var doc = XDocument.Parse(xaml);
        var pane = Named(doc, "BlendPane");
        Assert.Equal("ContentControl", pane.Name.LocalName);
        Assert.Equal("False", (string?)pane.Attribute("IsTabStop"));
        Assert.Equal("1", (string?)pane.Attribute("Grid.Column"));
        Assert.Equal("3", (string?)pane.Parent!.Attribute("Grid.Row"));
        Assert.Contains(Named(doc, "MainContentGrid"), pane.Ancestors());
    }

    [Fact] // [AC-blend-queue-1] [AC-blend-default-name-9] [EDGE-blend-default-name-36]
    public void Pane_HasAllControls()
    {
        var pane = Named(XDocument.Parse(Xaml()), "BlendPane");
        Assert.Equal(Pickles_Playlist_Editor.Utils.Blend.BlendPreview.MaxNameLength.ToString(), (string?)Named(pane, "BlendNameBox").Attribute("MaxLength"));
        Assert.Equal("True", (string?)Named(pane, "BlendBeatMatchCheckBox").Attribute("IsChecked"));
        Assert.Equal("True", (string?)Named(pane, "BlendBassSwapCheckBox").Attribute("IsChecked"));
        foreach (var n in new[] { "BlendNameError", "BlendBarsBox", "BlendQueueList", "BlendQueueEmptyText", "BlendLengthText", "BlendHint",
                     "BlendClearButton", "BlendGoButton", "BlendPaneCloseButton" })
            Named(pane, n);
        Assert.Contains("private static readonly int[] BarChoices = { 8, 16, 32, 64 };", Pane()); // [AC-blend-stem-moves-12] 64 added
        Assert.Contains("private const int DefaultBars = 32;", Pane()); // the pane opens on 32 bars
        Assert.Contains("BlendBarsBox.SelectedIndex = Array.IndexOf(BarChoices, DefaultBars);", Method(Pane(), "private void InitBlendPane()"));
    }

    [Fact] // [AC-blend-queue-1] [EDGE-blend-queue-22] [AC-blend-default-name-3]
    public void Pane_ReadyGuard()
    {
        string init = Method(Pane(), "private void InitBlendPane()");
        Assert.True(At(init, "_blendQueue.Changed += RefreshBlendPane;") < At(init, "_blendPaneReady = true;"));
        foreach (var sig in new[] { "private void RefreshBlendPane()", "private void RefreshBlendGate()",
                     "private void BlendNameBox_TextChanged", "private void BlendOptions_Changed", "private void RefreshBlendDefaultName" })
        {
            string body = Method(Pane(), sig);
            Assert.True(At(body, "if (!_blendPaneReady) return;") < body.IndexOf("\n", body.IndexOf('{') + 2) + 60, sig);
        }
        string ctor = Src("ui/MainWindow.cs");
        Assert.True(At(ctor, "InitSearchFilters();") < At(ctor, "InitBlendPane();"));
        Assert.Contains("private readonly BlendQueue _blendQueue = new();", Pane());
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-15]
    public void ItemTemplate_OneWayBindings()
    {
        var list = Named(XDocument.Parse(Xaml()), "BlendQueueList");
        string template = list.ToString();
        Assert.Contains("{x:Bind Label, Mode=OneWay}", template);
        Assert.Contains("{x:Bind StatsText, Mode=OneWay}", template);
        string ctor = Method(Src("ui/BlendQueue.cs"), "public BlendQueue()");
        Assert.Contains("Items.CollectionChanged += OnItemsChanged;", ctor);
    }

    [Fact] // [AC-blend-queue-2] [EDGE-blend-queue-2]
    public void Menu_AddToBlendReplacesBlendItem()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        string build = Method(menu, "private MenuFlyout BuildContextMenu()");
        int backfill = At(build, "flyout.Items.Add(updateMetadata);");
        int sep = At(build, "flyout.Items.Add(new MenuFlyoutSeparator());", backfill);
        int item = At(build, "flyout.Items.Add(_addToBlendMenuItem);", sep);
        Assert.True(item < At(build, "return flyout;"));
        Assert.Contains("_addToBlendMenuItem = new MenuFlyoutItem { Text = AppStrings.Menu_AddToBlend };", build);
        Assert.DoesNotContain("_addToBlendMenuItem", Method(menu, "private MenuFlyout BuildRootContextMenu()"));
        string tapped = Method(Src("ui/MainWindow.cs"), "PlaylistTreeView_RightTapped");
        int gate = At(tapped, "_addToBlendMenuItem.IsEnabled = valid && BlendTargets().Count >= 1;");
        Assert.True(gate < At(tapped, "_treeContextMenu.ShowAt(", gate));
        foreach (var f in Directory.GetFiles(Path.Combine(Root(), "ui"), "*.cs"))
        {
            string t = File.ReadAllText(f);
            Assert.DoesNotContain("Menu_Blend ", t);
            Assert.DoesNotContain("_blendMenuItem", t);
        }
    }

    [Fact] // [AC-blend-queue-2] [EDGE-blend-queue-20] [EDGE-blend-queue-28]
    public void BlendTargets_ShownOnlyWhileFiltered_AndSafe()
    {
        string t = Method(Pane(), "private List<(Playlist playlist, Option option)> BlendTargetsFor(");
        int level2 = At(t, "if (node.Level == 2)");
        int level1 = At(t, "else if (node.Level == 1)");
        Assert.DoesNotContain("ShownBySearch(", t[level2..level1]);
        // [EDGE-blend-queue-2] both branches go through the no-audio filter; a drag's songs are resolved at drag start
        Assert.True(At(t, "if (draggedSongs != null) continue;", level2) < At(t, "GetSongTargetsForNode(node)", level2));
        Assert.Contains("GetSongTargetsForNode(node)", t[level2..level1]);
        Assert.Contains("BlendTargets() => BlendTargetsFor(_contextMenuNodes, null);", Pane());
        Assert.Contains("GetSongTargetsForNode(node)", t[level1..]);
        Assert.Contains("(!filtered || ShownBySearch(", t[level1..]);
        Assert.Contains("bool filtered = IsFilterActive;", t);
        Assert.Contains("var seen = new HashSet<Option>();", t);
        Assert.True(At(t, "try") < At(t, "catch (Exception ex)"));
        Assert.Contains("Logger.LogError(\"Add to blend targets: {Error}\", ex);", t);
        Assert.Contains("return new();", t[At(t, "catch (Exception ex)")..]);
        string shown = Method(Src("ui/MainWindowCore.cs"), "private bool ShownBySearch(");
        Assert.Contains("PassesSearchFilter(song, scd, modRoot)", shown);
        Assert.Contains("SongSearch.Matches(filter, playlist.Name, song.Name,", shown);
    }

    [Fact] // [AC-blend-queue-2] [AC-blend-queue-3]
    public void AddToBlend_Sequence()
    {
        string add = Method(Pane(), "private void QueueForBlend(");
        int targets = At(add, "if (targets.Count == 0) return;");
        int reset = At(add, "ResetIfModRootChanged(", targets);
        int queue = At(add, "_blendQueue.Add(", reset);
        int open = At(add, "SetBlendPaneOpen(true)", queue);
        At(add, "ApplyCompatibleFilter(added[^1], quiet: reset, expand: Settings.BlendExpandOnAdd);", open);
        Assert.Contains("OptionStatsNaming.BaseName(", add);
        Assert.Contains("Playlist.GetScdPath(", add);
        Assert.Contains("private void AddToBlendMenuItem_Click(object sender, RoutedEventArgs e) => QueueForBlend(BlendTargets());", Pane());
    }

    [Fact] // [AC-blend-queue-3] [AC-blend-queue-4] [EDGE-blend-queue-3] [EDGE-blend-queue-25]
    public void ApplyCompatibleFilter_UsesSearchFilterState()
    {
        string apply = Method(Pane(), "private void ApplyCompatibleFilter(");
        Assert.Contains("if (_searchFilter.FilterCompatible(bpm, key)) OnSearchFilterChanged(expand);", apply);
        Assert.Contains("else if (!quiet) ShowStatusNotice(AppStrings.BlendFilterNoStats(", apply);
        string stats = Method(Pane(), "private static (int? Bpm, string? Key) CachedStats(");
        Assert.Contains("BPMDetector.TryGetCachedBpmAt(", stats);
        Assert.Contains("KeyDetector.TryGetCachedKeyAt(", stats);
        Assert.DoesNotContain("SearchTextBox.Text =", Pane());
    }

    [Fact] // [AC-blend-queue-4] [EDGE-blend-queue-1]
    public void AddToBlend_NothingAdded_Notice()
    {
        string add = Method(Pane(), "private void QueueForBlend(");
        Assert.True(At(add, "if (added.Count == 0) { ShowStatusNotice(AppStrings.Blend_AlreadyQueued); return; }") < At(add, "ApplyCompatibleFilter("));
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-15]
    public void Queue_ListReorderRemoveClear()
    {
        var list = Named(XDocument.Parse(Xaml()), "BlendQueueList");
        Assert.Equal("True", (string?)list.Attribute("CanReorderItems"));
        Assert.Equal("True", (string?)list.Attribute("CanDragItems"));
        Assert.Equal("True", (string?)list.Attribute("AllowDrop"));
        Assert.Equal("{x:Bind BlendQueueItems}", (string?)list.Attribute("ItemsSource"));
        Assert.Contains("VirtualKey.Delete", Method(Pane(), "private void BlendQueueList_KeyDown"));
        Assert.Contains("_blendQueue.Clear()", Method(Pane(), "private void BlendClearButton_Click"));
        string drop = Method(Src("ui/MainWindow.DragDrop.cs"), "private async Task HandleExternalDropAsync(DragEventArgs e)");
        Assert.Contains("if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;", drop);
    }

    [Fact] // [AC-blend-queue-5] [AC-blend-queue-6] [EDGE-blend-queue-14] [EDGE-blend-queue-27]
    public void RowMenu_TargetFromFlyout()
    {
        var list = Named(XDocument.Parse(Xaml()), "BlendQueueList");
        var flyout = list.Descendants(Ns + "MenuFlyout").Single();
        Assert.Equal("BlendRowMenu_Opening", (string?)flyout.Attribute("Opening"));
        var items = flyout.Elements(Ns + "MenuFlyoutItem").ToList();
        Assert.Equal(new[] { "Filter", "MoveUp", "MoveDown", "Stems", "Remove" }, items.Select(i => (string?)i.Attribute("Tag")));
        Assert.All(items, i => Assert.Equal("BlendRowMenuItem_Click", (string?)i.Attribute("Click")));
        Assert.All(items, i => Assert.Null(i.Attribute(X + "Name")));

        string opening = Method(Pane(), "private void BlendRowMenu_Opening");
        Assert.Contains("(MenuFlyout)sender", opening);
        Assert.Contains("_blendRowTarget = menu.Target?.DataContext as BlendQueueItem;", opening);
        Assert.Contains("menu.Items.OfType<MenuFlyoutItem>()", opening);
        Assert.Contains("SearchFilterState.CanFilterCompatible(", opening);
        Assert.Contains("AppStrings.BlendQueueFilterCompatibleHint(SearchFilterState.CompatibleTempoPercent)", opening);
        Assert.Contains("AppStrings.BlendQueue_FilterCompatibleBlocked", opening);
        Assert.Contains("up.IsEnabled = pos > 1;", opening);
        Assert.Contains("down.IsEnabled = pos > 0 && pos < _blendQueue.Items.Count;", opening);

        string click = Method(Pane(), "private void BlendRowMenuItem_Click");
        Assert.Contains("if (_blendRowTarget is not { } item) return;", click);
        Assert.Contains("case \"Filter\": ApplyCompatibleFilter(item); break;", click);
        Assert.DoesNotContain(".DataContext", click);
        Assert.DoesNotMatch(@"BlendRow\w*Item\b(?!_Click)", Pane().Replace("BlendRowMenuItem_Click", ""));
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-9] [EDGE-blend-queue-18] [EDGE-blend-queue-24]
    public void RefreshBlendPane_CacheOnlyStats()
    {
        string r = Method(Pane(), "private void RefreshBlendPane()");
        Assert.Equal(1, Count(r, "SongTagCache.ModRootOrNull("));
        int loop = At(r, "foreach (var item in _blendQueue.Items)");
        Assert.True(At(r, "SongTagCache.ModRootOrNull(") < loop);
        foreach (var call in new[] { "BPMDetector.TryGetCachedBpmAt(", "KeyDetector.TryGetCachedKeyAt(", "BPMDetector.TryGetCachedDurationAt(",
                     "BlendRowExists(modRoot, item)", "AppStrings.BlendQueue_FileMissing", "AppStrings.BlendTrackEntry(", "AppStrings.BlendTrackStats(" })
            Assert.True(At(r, call) > loop, call);
        Assert.Contains("private static bool BlendRowExists(string? modRoot, BlendQueueItem item) =>\n            ModPath.ResolveInside(modRoot, item.Source.ScdRel) is { } p && File.Exists(p);", Pane());
        Assert.Contains("BlendPreview.EstimateLength(", r);
        Assert.EndsWith("RefreshBlendGate();\n        }", r);
        string both = Pane() + Src("ui/BlendQueue.cs");
        Assert.DoesNotMatch(@"TryGetCached(Bpm|Key|Duration)\(|GetBPMFromSCD|GetKeyFromSCD", both);
        Assert.Contains("_blendQueue.Changed += RefreshBlendPane;", Pane());
        Assert.DoesNotContain("Items.CollectionChanged", Pane());
    }

    [Fact] // [AC-blend-queue-5] [EDGE-blend-queue-18]
    public void DurationAt_CacheOnly_SourcePinned()
    {
        string bpm = Src("Utils/BPMDetector.cs");
        string at = Method(bpm, "internal static TimeSpan? TryGetCachedDurationAt(string fullPath)");
        Assert.Contains("try", at);
        Assert.Contains("catch", at);
        Assert.DoesNotContain("Settings.", at);
        Assert.Contains("TryGetCachedDurationAt(Path.Combine(Settings.PenumbraLocation, Settings.ModName, scdFile))",
            Method(bpm, "internal static TimeSpan? TryGetCachedDuration(string scdFile)"));
    }

    [Fact] // [AC-blend-queue-7] [EDGE-blend-queue-29]
    public void NameBox_RefreshesGateOnly()
    {
        string name = Method(Pane(), "private void BlendNameBox_TextChanged");
        Assert.Contains("RefreshBlendGate();", name);
        Assert.DoesNotContain("RefreshBlendPane(", name);
        string gate = Method(Pane(), "private void RefreshBlendGate()");
        Assert.Contains("BlendPreview.Validate(BlendNameBox.Text, BlendsNames())", gate);
        Assert.DoesNotContain("File.Exists(", gate);
        Assert.DoesNotContain("TryGetCached", gate);
        Assert.Contains("RefreshBlendPane();", Method(Pane(), "private void BlendOptions_Changed"));
    }

    [Fact] // [AC-blend-queue-7] [EDGE-blend-queue-11] [EDGE-blend-queue-12]
    public void BlendGo_GatingAndRequest()
    {
        Assert.Contains("BlendGoButton.IsEnabled = error == NameError.None && !_blendTooLong && _blendPlayable >= 2 && !_blendRunning;",
            Method(Pane(), "private void RefreshBlendGate()"));
        Assert.Contains("_blendTooLong = BlendPreview.IsTooLong(", Method(Pane(), "private void RefreshBlendPane()"));
        string go = Method(Pane(), "private void BlendGoButton_Click");
        int running = At(go, "if (_blendRunning) return;");
        int reset = At(go, "ResetIfModRootChanged(", running);
        int validate = At(go, "BlendPreview.Validate(", reset);
        At(go, "new BlendRequest(BlendNameBox.Text.Trim(), _blendQueue.Sources(),", validate);

        string run = Method(Blend(), "private async Task DoBlendAsync(BlendRequest request)");
        int guard = At(run, "if (_blendRunning || request.Sources.Count < 2) return;");
        int set = At(run, "_blendRunning = true;", guard);
        int refresh = At(run, "RefreshBlendGate();", set);
        Assert.True(refresh < At(run, "await "));
        Assert.False(File.Exists(Path.Combine(Root(), "ui/BlendDialog.xaml")));
        Assert.False(File.Exists(Path.Combine(Root(), "ui/BlendDialog.xaml.cs")));
        Assert.DoesNotContain("new BlendDialog(", Blend() + Pane());
    }

    [Fact] // [AC-blend-queue-7] [EDGE-blend-queue-13]
    public void BlendPane_DisabledWhileRunning()
    {
        Assert.Contains("BlendPane.IsEnabled = !_blendRunning;", Method(Pane(), "private void RefreshBlendGate()"));
        var doc = XDocument.Parse(Xaml());
        Assert.Equal("ContentControl", Named(doc, "BlendPane").Name.LocalName);
        var root = Named(doc, "RootGrid");
        var kids = root.Elements().ToList();
        Assert.True(kids.IndexOf(Named(doc, "MainContentGrid")) < kids.IndexOf(Named(doc, "BusyOverlay")));
        string end = Method(Blend(), "private void EndBlendRun()");
        Assert.True(At(end, "_blendRunning = false;") < At(end, "RefreshBlendGate();"));
    }

    [Fact] // [AC-blend-queue-8] [EDGE-blend-queue-19] [AC-blend-default-name-8] [EDGE-blend-default-name-25]
    public void AfterSave_QueueKept_NameReset()
    {
        string run = Method(Blend(), "private async Task DoBlendAsync(BlendRequest request)");
        int saved = At(run, "saved = true;");
        int refreshed = At(run, "AddCreatedPlaylist(", saved);
        At(run, "RefreshBlendDefaultName(force: true);", refreshed);
        Assert.DoesNotContain("BlendNameBox.Text = BlendPreview.DefaultName(", run);
        Assert.DoesNotContain("_blendQueue.Clear()", run);
    }

    [Fact] // [AC-blend-default-name-9] [EDGE-blend-default-name-35]
    public void Wiring_TooLongMessageUsesCap()
    {
        Assert.Contains("AppStrings.BlendNameTooLong(BlendPreview.MaxNameLength)", Method(Pane(), "private void RefreshBlendGate()"));
        var resw = Directory.GetFiles(Path.Combine(Root(), "Strings"), "Resources.resw", SearchOption.AllDirectories);
        Assert.Equal(7, resw.Length);
        foreach (var file in resw)
        {
            string value = XDocument.Load(file).Root!.Elements("data").Single(d => (string?)d.Attribute("name") == "Blend_NameTooLong").Element("value")!.Value;
            Assert.Contains("{0}", value);
            Assert.DoesNotContain("80", value);
            Assert.DoesNotContain("120", value);
        }
    }

    private static string DefaultNameMethod() => Method(Pane(), "private void RefreshBlendDefaultName(bool force = false)");

    [Fact] // [AC-blend-default-name-3] [EDGE-blend-default-name-26] [EDGE-blend-default-name-23] [EDGE-blend-default-name-24]
    public void Wiring_DefaultFollowsQueueAndReloads()
    {
        Assert.Contains("_blendQueue.Changed += RefreshBlendPane;", Method(Pane(), "private void InitBlendPane()"));
        string refresh = Method(Pane(), "private void RefreshBlendPane()");
        Assert.True(At(refresh, "RefreshBlendDefaultName();") < At(refresh, "RefreshBlendGate();"));
        string load = Method(Src("ui/MainWindowCore.cs"), "private void LoadPlaylists(string filter, string? forceExpandedPlaylistName)");
        Assert.Contains("RefreshBlendPane();", load);
        string body = DefaultNameMethod();
        Assert.Contains("_blendAutoName = BlendPreview.DefaultName(BlendPlayableNames(), BlendsNames());", body);
    }

    [Fact] // QA: a song whose file is missing isn't named
    public void Wiring_DefaultNamesOnlyPlayableSongs()
    {
        string names = Method(Pane(), "private List<string> BlendPlayableNames()");
        Assert.Contains("_blendQueue.Items.Where(i => modRoot == null || BlendRowExists(modRoot, i))", names);
        string refresh = Method(Pane(), "private void RefreshBlendPane()");
        Assert.Contains("bool exists = BlendRowExists(modRoot, item);", refresh);
        Assert.Contains("if (modRoot == null || exists) playable++;", refresh);
    }

    [Fact] // [EDGE-blend-default-name-29]
    public void Wiring_DefaultAssignedOnlyWhenChanged()
    {
        string body = DefaultNameMethod();
        int set = At(body, "if (BlendNameBox.Text != _blendAutoName) BlendNameBox.Text = _blendAutoName;");
        Assert.True(At(body, "_blendAutoName = BlendPreview.DefaultName(") < set);
        Assert.Equal(1, Count(body, "BlendNameBox.Text ="));
    }

    [Fact] // [AC-blend-default-name-4] [EDGE-blend-default-name-21] [EDGE-blend-default-name-22]
    public void Wiring_TypedNameNeverOverwritten()
    {
        string body = DefaultNameMethod();
        Assert.True(At(body, "if (!force && !BlendPreview.IsAutoName(BlendNameBox.Text, _blendAutoName)) return;") < At(body, "BlendNameBox.Text ="));
        Assert.DoesNotContain("_blendAutoName", Method(Pane(), "private void BlendNameBox_TextChanged"));
        string open = Method(Pane(), "private void SetBlendPaneOpen(bool open)");
        Assert.Contains("if (open) RefreshBlendDefaultName();", open);
        Assert.DoesNotContain("BlendNameBox.Text =", open);
        // The default method is the only writer of the box.
        Assert.Equal(1, Count(Pane(), "BlendNameBox.Text ="));
        Assert.Equal(0, Count(Blend(), "BlendNameBox.Text ="));
    }

    [Fact] // [AC-blend-queue-9] [EDGE-blend-queue-8] [EDGE-blend-queue-25]
    public void ModRootGuard_OnAddAndBlend()
    {
        foreach (var sig in new[] { "private void QueueForBlend(", "private void BlendGoButton_Click" })
        {
            string body = Method(Pane(), sig);
            Assert.True(At(body, "_blendQueue.ResetIfModRootChanged(PenumbraMeta.ModRoot)") < At(body, "AppStrings.Blend_QueueClearedModChanged"), sig);
        }
        Assert.Contains("quiet: reset", Method(Pane(), "private void QueueForBlend("));
        string q = Src("ui/BlendQueue.cs");
        Assert.Contains("TrimEnd('\\\\', '/')", q);
        Assert.Contains("StringComparison.OrdinalIgnoreCase", q);
        Assert.DoesNotContain("BlendQueue", Src("Settings.cs"));
    }

    [Fact] // [EDGE-blend-queue-9] QA: a missing file doesn't count toward the 2 songs
    public void Gate_CountsOnlyPresentFiles()
    {
        string r = Method(Pane(), "private void RefreshBlendPane()");
        Assert.True(At(r, "if (modRoot == null || exists) playable++;") < At(r, "_blendPlayable = playable;"));
        Assert.True(At(r, "_blendPlayable = playable;") < At(r, "RefreshBlendGate();"));
    }

    [Fact] // [EDGE-blend-queue-18] QA: stats, renames and moves show without touching the queue
    public void TreeReload_RefreshesPane()
    {
        string load = Method(Src("ui/MainWindowCore.cs"), "private void LoadPlaylists(string filter, string? forceExpandedPlaylistName)");
        Assert.EndsWith("RefreshBlendPane(); // stats, renames and moves since the last pass\n        }", load);
    }

    [Fact] // [EDGE-blend-queue-2] QA: Off/Default are skipped even when they carry audio
    public void BlendTargets_SkipPlaceholders()
    {
        string t = Method(Pane(), "private List<(Playlist playlist, Option option)> BlendTargetsFor(");
        Assert.Equal(3, Count(t, "!IsPlaceholder(t.option) &&")); // menu songs, playlists, dragged songs
        string ph = Pane()[At(Pane(), "private static bool IsPlaceholder(Option o)")..];
        Assert.Contains("\"Off\", StringComparison.OrdinalIgnoreCase", ph[..300]);
        Assert.Contains("\"Default\", StringComparison.OrdinalIgnoreCase", ph[..300]);
    }

    [Fact] // [AC-blend-queue-5] QA: keyboard reorder and a readable row name
    public void Queue_KeyboardReorder_AndRowName()
    {
        string key = Method(Pane(), "private void BlendQueueList_KeyDown");
        Assert.Contains("if (e.Key == VirtualKey.Delete) _blendQueue.Remove(item);", key);
        Assert.Contains("_blendQueue.Move(item, e.Key == VirtualKey.Up ? -1 : +1)", key);
        // Preview: runs before ListView moves the selection on the arrow keys
        Assert.Equal("BlendQueueList_KeyDown", (string?)Named(XDocument.Parse(Xaml()), "BlendQueueList").Attribute("PreviewKeyDown"));
        Assert.DoesNotContain("AddHandler(UIElement.KeyDownEvent", Pane());
        Assert.Contains("public override string ToString() => Label;", Src("ui/BlendQueue.cs"));
    }

    [Fact] // [EDGE-blend-queue-9]
    public void MissingSongs_StillReportedBySummary()
    {
        Assert.Contains("BlendNotEnoughSongsException e => AppStrings.Blend_NotEnoughSongs + SkippedText(e.Skipped)", Blend());
        Assert.Contains("queued", Resw("en-US")["Blend_NotEnoughSongs"]);
    }

    [Fact] // [EDGE-blend-queue-10] [EDGE-blend-queue-21]
    public void QueueUsesPathKeyNotName()
    {
        string q = Src("ui/BlendQueue.cs");
        Assert.Contains("ModPath.Key(", q);
        Assert.Contains("StringComparer.OrdinalIgnoreCase", q);
        Assert.Contains("internal BlendQueueItem(BlendSource source) => Source = source;", q);
    }

    [Fact] // [AC-blend-drag-11]
    public void FilterHint_PercentFromPlanner()
    {
        Assert.Contains("BlendQueueFilterCompatibleHint(int percent) => string.Format(_r.GetString(\"BlendQueue_FilterCompatibleHint\"), percent);", Src("ui/AppStrings.cs"));
        foreach (var lang in Languages)
        {
            string v = Resw(lang)["BlendQueue_FilterCompatibleHint"];
            Assert.Contains("{0}", v);
            Assert.DoesNotContain("15", v);
        }
        Assert.Contains("close enough in tempo to beat-match (within {0}%)", Resw("en-US")["BlendQueue_FilterCompatibleHint"]);
        Assert.Equal("15", SearchFilterState.CompatibleTempoPercent.ToString());
    }

    private static readonly string[] Languages = { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" };

    private static readonly string[] NewKeys =
    {
        "Menu_AddToBlend", "BlendPaneTitle.Text", "BlendPane_Close", "BlendQueueEmptyText.Text", "BlendClearButton.Content", "BlendGoButton.Content",
        "BlendQueue_FilterCompatible", "BlendQueue_FilterCompatibleHint", "BlendQueue_FilterCompatibleBlocked", "BlendQueue_MoveUp",
        "BlendQueue_MoveDown", "BlendQueue_Remove", "BlendQueue_ListName", "BlendQueue_FileMissing", "Blend_AlreadyQueued",
        "Blend_FilterNoStats", "Blend_QueueClearedModChanged", "Blend_TooLong", "Blend_NotEnoughSongs",
    };

    private static Dictionary<string, string> Resw(string lang) =>
        XDocument.Parse(Src($"Strings/{lang}/Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    [Fact] // [AC-blend-queue-10]
    public void BlendQueueStrings_AllLanguages()
    {
        var en = Resw("en-US");
        foreach (var lang in Languages)
        {
            var r = Resw(lang);
            foreach (var k in NewKeys)
            {
                Assert.True(r.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v), $"{lang}: {k}");
                Assert.Equal(Regex.Matches(en[k], @"\{\d\}").Select(m => m.Value).OrderBy(s => s),
                    Regex.Matches(v!, @"\{\d\}").Select(m => m.Value).OrderBy(s => s));
            }
            foreach (var gone in new[] { "Menu_Blend", "BlendDlg.Title", "BlendDlg.PrimaryButtonText", "BlendDlg.CloseButtonText" })
                Assert.False(r.ContainsKey(gone), $"{lang}: {gone}");
        }
        Assert.Equal("Add to blend", en["Menu_AddToBlend"]);
        Assert.Contains("queue", en["Blend_TooLong"]);
        string strings = Src("ui/AppStrings.cs");
        foreach (var k in NewKeys.Where(k => !k.Contains('.')))
            Assert.Contains($"\"{k}\"", strings);
        foreach (var uid in new[] { "BlendButton.Label", "BlendPaneTitle.Text", "BlendNameBox.Header", "BlendBarsBox.Header",
                     "BlendQueueEmptyText.Text", "BlendClearButton.Content", "BlendGoButton.Content", "BlendHint.Text" })
            Assert.Contains(uid, en.Keys);
    }

    [Fact] // [AC-blend-drums-first-1]
    public void Pane_DrumsFirstCheckBox()
    {
        var pane = Named(XDocument.Parse(Xaml()), "BlendPane");
        var box = Named(pane, "BlendDrumsFirstCheckBox");
        Assert.Equal("BlendDrumsFirstCheckBox", (string?)box.Attribute(X + "Uid"));
        Assert.Equal("True", (string?)box.Attribute("IsChecked"));
        var column = box.Parent!;
        Assert.Equal("StackPanel", column.Name.LocalName);
        Assert.Equal("3", (string?)column.Attribute("Grid.Row"));
        Assert.Null(column.Attribute("Orientation")); // vertical
        var row = column.Elements().First();
        Assert.Equal("Horizontal", (string?)row.Attribute("Orientation"));
        Assert.Same(row, Named(pane, "BlendBeatMatchCheckBox").Parent);
        Assert.Same(row, Named(pane, "BlendBassSwapCheckBox").Parent);
        Assert.True(column.Elements().ToList().IndexOf(box) > 0, "below the other two");
    }

    [Fact] // [AC-blend-drums-first-1]
    public void DrumsFirst_FromPane_AndTooltip()
    {
        string pane = Pane();
        string options = pane[At(pane, "private BlendOptions BlendOptionsFromPane() => new(")..];
        Assert.Contains("BlendDrumsFirstCheckBox.IsChecked == true);", options[..(options.IndexOf(");\n", StringComparison.Ordinal) + 3)]);
        string init = Method(Pane(), "private void InitBlendPane()");
        Assert.True(At(init, "ToolTipService.SetToolTip(BlendDrumsFirstCheckBox, AppStrings.BlendDrumsFirst_Tip);") < At(init, "_blendPaneReady = true;"));
        Assert.False(new Pickles_Playlist_Editor.Utils.Blend.BlendOptions().DrumsFirst);
        string models = Src("Utils/Blend/BlendModels.cs");
        int rec = At(models, "internal sealed record BlendOptions(");
        Assert.Contains("the pane's checkbox defaults on", models[models.LastIndexOf("/// <summary>", rec)..rec]);
    }
}
