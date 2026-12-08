using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// Source pins for dragging tree rows onto the Blend pane (WinUI drag-and-drop can't be driven here).
public class BlendDropWiringTests
{
    private static string Root() => RuntimeTargetTests.RepoRoot();
    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        int open = src.IndexOf('{', i), semi = src.IndexOf(';', i);
        if (semi >= 0 && semi < open && src.IndexOf("=>", i, semi - i, StringComparison.Ordinal) >= 0) return src[i..(semi + 1)];
        int depth = 0;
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

    private static string Pane() => Src("ui/MainWindow.BlendQueue.cs");
    private static string Drag() => Src("ui/MainWindow.DragDrop.cs");
    private static string Xaml() => Src("ui/MainWindow.xaml");

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static XElement Named(XContainer c, string name) => c.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    private static readonly string[] DragAttrs = { "DragOver", "Drop", "DragEnter", "DragLeave", "DragItemsCompleted", "DragItemsStarting" };

    [Fact] // [AC-blend-drag-1] [EDGE-blend-drag-17] [EDGE-blend-drag-19]
    public void PaneDropArea_Xaml()
    {
        var doc = XDocument.Parse(Xaml());
        var area = Named(doc, "BlendPaneDropArea");
        Assert.Equal("Border", area.Name.LocalName);
        Assert.Equal("BlendPane", (string?)area.Parent!.Attribute(X + "Name"));
        Assert.Equal("Collapsed", (string?)area.Parent!.Attribute("Visibility"));
        Assert.Equal("True", (string?)area.Attribute("AllowDrop"));
        Assert.Equal("Transparent", (string?)area.Attribute("Background"));
        foreach (var a in DragAttrs) Assert.Null(area.Attribute(a));
    }

    [Fact] // [AC-blend-drag-5] [EDGE-blend-drag-3]
    public void QueueList_ReorderAttributesKept()
    {
        var list = Named(XDocument.Parse(Xaml()), "BlendQueueList");
        foreach (var a in new[] { "CanReorderItems", "CanDragItems", "AllowDrop" }) Assert.Equal("True", (string?)list.Attribute(a));
        foreach (var a in DragAttrs) Assert.Null(list.Attribute(a));
    }

    [Fact] // [AC-blend-drag-1] [EDGE-blend-drag-2] [EDGE-blend-drag-41]
    public void PaneHandlers_RegisteredHandledEventsToo()
    {
        string init = Method(Pane(), "private void InitBlendPane()");
        int over = At(init, "BlendPaneDropArea.AddHandler(UIElement.DragOverEvent, new DragEventHandler(BlendPane_DragOver), true);");
        int drop = At(init, "BlendPaneDropArea.AddHandler(UIElement.DropEvent, new DragEventHandler(BlendPane_Drop), true);");
        int ready = At(init, "_blendPaneReady = true;");
        Assert.True(over < ready && drop < ready);
    }

    [Fact] // [AC-blend-drag-3] [AC-blend-drag-5] [AC-blend-drag-6] [EDGE-blend-drag-1] [EDGE-blend-drag-3] [EDGE-blend-drag-4] [EDGE-blend-drag-18]
    public void DragOver_IgnoresNonTreeDrags_ThenCopy()
    {
        string over = Method(Pane(), "private void BlendPane_DragOver(");
        int guard = At(over, "if (!IsTreeDragActive) return;");
        int clear = At(over, "_pendingDropTarget = null;");
        int first = At(over, "e.AcceptedOperation");
        Assert.True(guard < clear && clear < first);
        Assert.Contains("e.AcceptedOperation = DataPackageOperation.Copy;", over);
        Assert.Contains("if (e.DragUIOverride != null) e.DragUIOverride.Caption = AppStrings.Menu_AddToBlend;", over);
        Assert.DoesNotContain("StorageItems", over + Method(Pane(), "private void BlendPane_Drop("));
        Assert.Contains("private bool IsTreeDragActive => _dragInProgress && _draggedContents.Count > 0;", Pane());
    }

    [Fact] // [AC-blend-drag-7] [EDGE-blend-drag-12] [EDGE-blend-drag-20]
    public void DragOver_LazyTargets_AndRunningGuard()
    {
        string over = Method(Pane(), "private void BlendPane_DragOver(");
        Assert.True(At(over, "_blendDragTargets ??= BlendDragTargets();") < At(over, "BlendDrop.Accepts(true, _blendRunning, _blendDragTargets.Count)"));
        Assert.Contains("e.AcceptedOperation = DataPackageOperation.None; return;", over);
    }

    [Fact] // [AC-blend-drag-1] [EDGE-blend-drag-15] [EDGE-blend-drag-16]
    public void Drop_RecordsOnly()
    {
        string drop = Method(Pane(), "private void BlendPane_Drop(");
        Assert.DoesNotContain("async", drop);
        Assert.DoesNotContain("await", drop);
        int g = At(drop, "if (!IsTreeDragActive) return;");
        int t = At(drop, "try", g);
        int a = At(drop, "BlendDrop.Accepts(", t);
        int p = At(drop, "_pendingBlendDrop = targets;", a);
        int c = At(drop, "e.AcceptedOperation = DataPackageOperation.Copy;", p);
        int k = At(drop, "catch (Exception ex)", c);
        At(drop, "Logger.LogError(\"Blend drop: {Error}\", ex);", k);
        foreach (var bad in new[] { "QueueForBlend(", "OnSearchFilterChanged", "LoadPlaylists" }) Assert.DoesNotContain(bad, drop);
    }

    [Fact] // [AC-blend-drag-3] [EDGE-blend-drag-21] [EDGE-blend-drag-41]
    public void DragStart_AllowsCopy_ResetsBlendState_NoDataFormats()
    {
        string start = Method(Drag(), "private void PlaylistTreeView_DragItemsStarting(");
        Assert.Contains("e.Data.RequestedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;", start);
        Assert.Contains("_blendDragTargets = null;", start);
        Assert.Contains("_pendingBlendDrop = null;", start);
        Assert.DoesNotMatch(@"\.Set(Text|Data|StorageItems)\(", start);
    }

    [Fact] // [AC-blend-drag-3] [AC-blend-drag-4] [EDGE-blend-drag-1] [EDGE-blend-drag-13] [EDGE-blend-drag-14] [EDGE-blend-drag-15] [EDGE-blend-drag-21]
    public void DragCompleted_PaneDropNeverMoves()
    {
        string done = Method(Drag(), "private async void PlaylistTreeView_DragItemsCompleted(");
        Assert.True(At(done, "var blendDrop = _pendingBlendDrop;") < At(done, "_pendingBlendDrop = null;"));
        Assert.Contains("_blendDragTargets = null;", done);
        int gate = At(done, "if (!BlendDrop.IsTreeMove(args.DropResult, blendDrop != null))");
        int reorder = At(done, "HandleInternalReorderAsync(");
        Assert.True(gate < reorder);
        string block = done[gate..reorder];
        int low = At(block, "TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low");
        int flag = At(block, "_dragInProgress = false;", low);
        int repair = At(block, "RepairDraggedNodes(draggedContents);", flag);
        At(block, "if (blendDrop != null) QueueDroppedForBlend(blendDrop);", repair);
        Assert.Contains("return;", block);
        Assert.DoesNotContain("== DataPackageOperation.None", done);
        Assert.Contains("blend={Blend}", done);
        Assert.Contains("dropContent != null", done[(reorder - 200)..reorder]);
    }

    [Fact] // [AC-blend-drag-1] [AC-blend-drag-2] [EDGE-blend-drag-6] [EDGE-blend-drag-7] [EDGE-blend-drag-8] [EDGE-blend-drag-9]
    public void DragTargets_ResolvedSongsAndMenuRules()
    {
        Assert.Contains("BlendDragTargets() => BlendTargetsFor(_draggedContents, _draggedSongs);", Pane());
        string t = Method(Pane(), "private List<(Playlist playlist, Option option)> BlendTargetsFor(");
        int songs = At(t, "!IsPlaceholder(t.option) && !string.IsNullOrEmpty(Playlist.GetScdPath(t.option)) && seen.Add(t.option)");
        int loop = At(t, "foreach (var node in nodes)");
        Assert.True(songs < loop);
        int l2 = At(t, "if (node.Level == 2)");
        Assert.True(At(t, "if (draggedSongs != null) continue;", l2) < At(t, "GetSongTargetsForNode(node)", l2));
        Assert.Contains("(!filtered || ShownBySearch(", t[At(t, "else if (node.Level == 1)")..]);
        Assert.Contains("n.Level == grabbed.Level", Method(Drag(), "private void PlaylistTreeView_DragItemsStarting("));
    }

    [Fact] // [AC-blend-drag-1] [EDGE-blend-drag-5] [EDGE-blend-drag-10] [EDGE-blend-drag-11] [EDGE-blend-drag-16]
    public void QueueForBlend_SharedByMenuAndDrop()
    {
        Assert.Contains("private void AddToBlendMenuItem_Click(object sender, RoutedEventArgs e) => QueueForBlend(BlendTargets());", Pane());
        string dropped = Method(Pane(), "private void QueueDroppedForBlend(");
        Assert.True(At(dropped, "try { QueueForBlend(targets); }") < At(dropped, "Logger.LogError(\"Blend drop: {Error}\", ex)"));
        string q = Method(Pane(), "private void QueueForBlend(");
        Assert.True(At(q, "if (targets.Count == 0) return;") < At(q, "ResetIfModRootChanged("));
    }

    [Fact] // [AC-blend-drag-6]
    public void TreeExternalDrop_Unchanged()
    {
        Assert.Contains("await HandleExternalDropAsync(e);", Method(Drag(), "private async void PlaylistTreeView_Drop("));
        Assert.Contains("if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;", Method(Drag(), "private async Task HandleExternalDropAsync("));
        string over = Method(Drag(), "private void PlaylistTreeView_DragOver(");
        Assert.True(At(over, "e.AcceptedOperation = DataPackageOperation.Move;") < At(over, "_pendingDropTarget = FindContentAtPosition("));
    }

    private static readonly Dictionary<string, string> OldHint = new()
    {
        ["en-US"] = "Right-click songs and choose Add to blend.",
        ["de-DE"] = "Klicke Songs mit der rechten Maustaste an und wähle „Zum Mix hinzufügen“.",
        ["es-ES"] = "Haz clic derecho en canciones y elige Añadir al mix.",
        ["fr-FR"] = "Faites un clic droit sur des morceaux et choisissez Ajouter au mix.",
        ["nl-NL"] = "Klik met rechts op nummers en kies Toevoegen aan mix.",
        ["sv-SE"] = "Högerklicka på låtar och välj Lägg till i mix.",
        ["zh-Hans"] = "右键单击歌曲并选择“加入串烧”。",
    };

    [Fact] // [AC-blend-drag-8]
    public void EmptyHint_MentionsDrag_AllLanguages()
    {
        const string en = "Right-click songs and choose Add to blend, or drag them here.";
        foreach (var (lang, old) in OldHint)
        {
            var v = XDocument.Parse(Src($"Strings/{lang}/Resources.resw")).Root!.Elements("data")
                .Single(d => (string?)d.Attribute("name") == "BlendQueueEmptyText.Text").Element("value")!.Value;
            Assert.False(string.IsNullOrWhiteSpace(v), lang);
            Assert.DoesNotMatch(@"\{\d\}", v);
            Assert.NotEqual(old, v);
            if (lang == "en-US") Assert.Equal(en, v);
        }
        Assert.Equal(en, (string?)Named(XDocument.Parse(Xaml()), "BlendQueueEmptyText").Attribute("Text"));
    }
}
