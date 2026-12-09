using Pickles_Playlist_Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// Settings for what Add to blend does to the library: filter, expand (WinUI can't be driven here).
public class BlendAddSettingsWiringTests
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

    private static IEnumerable<(string Name, string Text)> UiSources() =>
        Directory.GetFiles(Path.Combine(Root(), "ui"), "*.cs").Select(f => (Path.GetFileName(f), File.ReadAllText(f).Replace("\r\n", "\n")));

    private const string Gate = "if (Settings.BlendFilterOnAdd)";
    private const string Apply = "ApplyCompatibleFilter(added[^1], quiet: reset, expand: Settings.BlendExpandOnAdd);";

    private static string Pane() => Src("ui/MainWindow.BlendQueue.cs");

    [Fact] // [AC-blend-add-settings-1] [AC-blend-add-settings-2] [EDGE-blend-add-settings-3] [EDGE-blend-add-settings-4] [EDGE-blend-add-settings-14]
    public void QueueForBlend_FilterGatedBySetting()
    {
        string add = Method(Pane(), "private void QueueForBlend(");
        int open = At(add, "SetBlendPaneOpen(true);");
        int already = At(add, "if (added.Count == 0) { ShowStatusNotice(AppStrings.Blend_AlreadyQueued); return; }");
        int gate = At(add, Gate);
        Assert.True(open < already && already < gate && gate < At(add, Apply));
        Assert.Contains("QueueForBlend(", Method(Pane(), "private void AddToBlendMenuItem_Click("));
        Assert.Contains("QueueForBlend(", Method(Pane(), "private void QueueDroppedForBlend("));
    }

    [Fact] // [EDGE-blend-add-settings-1] [EDGE-blend-add-settings-2]
    public void ExpandSetting_ReadOnlyInsideFilterGate()
    {
        string pane = Pane();
        Assert.Equal(1, Count(pane, "Settings.BlendFilterOnAdd"));
        Assert.Equal(1, Count(pane, "Settings.BlendExpandOnAdd"));
        Assert.Equal(1, Count(pane, Gate));
        string add = Method(pane, "private void QueueForBlend(");
        string block = Method(add, Gate);
        Assert.Contains(Apply, block);
        Assert.Contains("else if (!quiet) ShowStatusNotice(AppStrings.BlendFilterNoStats(", Method(pane, "private void ApplyCompatibleFilter("));
        foreach (var (name, text) in UiSources().Where(s => s.Name is not ("MainWindow.BlendQueue.cs" or "SettingsDialog.xaml.cs")))
        {
            Assert.DoesNotContain("Settings.BlendFilterOnAdd", text);
            Assert.DoesNotContain("Settings.BlendExpandOnAdd", text);
        }
    }

    [Fact] // [AC-blend-add-settings-3]
    public void ApplyCompatibleFilter_ForwardsExpand()
    {
        string apply = Method(Pane(), "private void ApplyCompatibleFilter(BlendQueueItem item, bool quiet = false, bool expand = true)");
        Assert.Contains("if (_searchFilter.FilterCompatible(bpm, key)) OnSearchFilterChanged(expand);", apply);
    }

    [Fact] // [AC-blend-add-settings-3] [AC-blend-add-settings-4] [EDGE-blend-add-settings-7] [EDGE-blend-add-settings-8] [EDGE-blend-add-settings-13] [EDGE-blend-add-settings-15] [EDGE-blend-add-settings-21]
    public void ExpandFlag_SetOnEveryFilterChange()
    {
        string panel = Src("ui/MainWindow.SearchFilters.cs");
        string main = Src("ui/MainWindow.cs");
        Assert.Contains("ScheduleSearchRefresh(expandMatches);", Method(panel, "private void OnSearchFilterChanged(bool expandMatches = true)"));

        string schedule = Method(main, "private void ScheduleSearchRefresh(bool expandMatches = true)");
        int flag = At(schedule, "_filterExpandsMatches = expandMatches;");
        int memory = At(schedule, "_searchExpansion.OnFilterChanged(IsFilterActive, _playlistExpandedStates, Playlists.Keys);");
        int clear = At(schedule, "if (!IsFilterActive) _autoExpand.Clear();");
        int collapse = At(schedule, "else if (!expandMatches) _autoExpand.CollapseInto(_playlistExpandedStates);");
        int start = At(schedule, "_searchDebounce.Start();");
        Assert.True(flag < memory && memory < clear && clear < collapse && collapse < start);
        Assert.DoesNotContain(UiSources(), s => s.Text.Contains("ApplyPreFilter"));

        Assert.Contains("ScheduleSearchRefresh();", Method(main, "private void SearchTextBox_TextChanged("));
        Assert.Contains("ScheduleSearchRefresh();", Method(main, "private void ClearSearchAndFilters("));
        Assert.Equal(Count(panel, "OnSearchFilterChanged("), Count(panel, "OnSearchFilterChanged();") + 1); // + the declaration
        Assert.Contains("OnSearchFilterChanged();", Method(panel, "private void FilterResetButton_Click("));
        Assert.Contains("OnSearchFilterChanged();", Method(panel, "private void OnFilterChipClick("));
        Assert.Equal(1, UiSources().Sum(s => Count(s.Text, "OnSearchFilterChanged(expand)")));
        Assert.Equal(1, UiSources().Sum(s => Count(s.Text, "ScheduleSearchRefresh(expandMatches)")));
        Assert.Contains("private bool _filterExpandsMatches = true;", main);
    }

    [Fact] // [AC-blend-add-settings-3] [EDGE-blend-add-settings-6] [EDGE-blend-add-settings-9]
    public void LoadPlaylists_ExpandsOnMatchOnlyWhenAllowed()
    {
        string load = Method(Src("ui/MainWindowCore.cs"), "private void LoadPlaylists(string filter, string? forceExpandedPlaylistName)");
        Assert.Contains("if (matchFound && _filterExpandsMatches)", load);
        Assert.True(At(load, "if (forced)") < At(load, "playlistContent.IsExpanded = true;", At(load, "if (forced)")));
        Assert.DoesNotContain("_filterExpandsMatches =", load);
        Assert.DoesNotContain("Settings.Blend", load);
        Assert.DoesNotContain("_searchExpansion", load);
        Assert.Contains("_playlistExpandedStates[playlistContent.Name] = playlistContent.IsExpanded;", load);
    }

    [Fact] // [AC-blend-add-settings-3] [EDGE-blend-add-settings-6] [EDGE-blend-add-settings-9] [EDGE-blend-add-settings-19] [EDGE-blend-add-settings-22]
    public void AutoExpand_TrackingSites()
    {
        int Total(string needle) => UiSources().Sum(s => Count(s.Text, needle));
        Assert.Equal(1, Total("_autoExpand.Opened("));
        Assert.Equal(9, Total("_autoExpand.Release("));
        Assert.Equal(0, Total("_autoExpand.UserCollapsed("));
        Assert.DoesNotContain("UserCollapsed", Src("ui/AutoExpandTracker.cs"));
        Assert.Equal(1, Total("_autoExpand.CollapseInto("));
        Assert.Equal(1, Total("_autoExpand.Clear()"));

        string core = Src("ui/MainWindowCore.cs");
        string load = Method(core, "private void LoadPlaylists(string filter, string? forceExpandedPlaylistName)");
        int forced = At(load, "bool forced =");
        int gate = At(load, "if (matchFound && _filterExpandsMatches)");
        int opened = At(load, "if (!wasExpanded && !forced) _autoExpand.Opened(playlistContent.Name);");
        int expand = At(load, "playlistContent.IsExpanded = true;", opened);
        Assert.True(forced < gate && gate < opened && opened < expand);
        Assert.DoesNotContain("CollapseInto", load);
        Assert.DoesNotContain("_autoExpand.Clear", load);

        string collapsed = Method(core, "private void PlaylistTreeView_Collapsed(");
        Assert.True(At(collapsed, "return;") < At(collapsed, "_autoExpand.Release(node.Name);"));
        Assert.DoesNotContain("_autoExpand", Method(core, "private void PlaylistTreeView_Expanding("));

        string schedule = Method(Src("ui/MainWindow.cs"), "private void ScheduleSearchRefresh(");
        Assert.Contains("_autoExpand.CollapseInto(", schedule);
        Assert.Contains("_autoExpand.Clear()", schedule);
        Assert.Contains("private readonly AutoExpandTracker _autoExpand = new();", core);
    }

    [Fact] // [AC-blend-add-settings-3] [EDGE-blend-add-settings-5] [EDGE-blend-add-settings-17] [EDGE-blend-add-settings-18]
    public void AutoExpandTracker_CollapsesOnlyOpened()
    {
        var states = new Dictionary<string, bool> { ["A"] = true, ["B"] = true, ["C"] = false };
        var t = new AutoExpandTracker();
        t.Opened("A");
        t.CollapseInto(states);
        Assert.False(states["A"]);
        Assert.True(states["B"]); // the user's
        Assert.False(states["C"]);
        Assert.Empty(t.Names);
    }

    [Fact] // [EDGE-blend-add-settings-6] [EDGE-blend-add-settings-19]
    public void AutoExpandTracker_UserCollapseReleases()
    {
        var states = new Dictionary<string, bool> { ["A"] = false };
        var t = new AutoExpandTracker();
        t.Opened("A");
        t.Release("A");
        states["A"] = true; // reopened by the user
        t.CollapseInto(states);
        Assert.True(states["A"]);
        t.CollapseInto(states); // a repeated expand-off add
        Assert.True(states["A"]);
    }

    [Fact] // [EDGE-blend-add-settings-18]
    public void QueueForBlend_ReleasesSourcePlaylists()
    {
        string add = Method(Pane(), "private void QueueForBlend(");
        int already = At(add, "AppStrings.Blend_AlreadyQueued); return; }");
        int gate = At(add, Gate);
        int release = At(add, "foreach (var t in targets) _autoExpand.Release(t.playlist.Name ?? \"\");");
        Assert.True(already < gate && gate < release && release < At(add, "ApplyCompatibleFilter(added[^1],"));
        Assert.DoesNotContain("_autoExpand.Release(item.", add); // targets, so a song already queued still counts
    }

    [Fact] // [EDGE-blend-add-settings-18]
    public void AutoExpandTracker_ReleaseKeepsAddedFromOpen()
    {
        var t = new AutoExpandTracker();
        t.Opened("X");
        t.Opened("Y");
        t.Release("X");
        var states = new Dictionary<string, bool> { ["X"] = true, ["Y"] = true };
        t.CollapseInto(states);
        Assert.True(states["X"]);
        Assert.False(states["Y"]);
        Assert.Empty(t.Names);
    }

    [Fact] // [EDGE-blend-add-settings-20]
    public void AutoExpand_CreateSitesRelease()
    {
        string created = Method(Src("ui/MainWindowCore.cs"), "public void AddCreatedPlaylist(");
        Assert.True(At(created, "if (!existed) _searchExpansion.Forget(playlistName);") < At(created, "_autoExpand.Release(playlistName);")
            && At(created, "_autoExpand.Release(playlistName);") < At(created, "if (IsFilterActive)"));
        string yt = Src("ui/MainWindow.YouTube.cs");
        Assert.Contains("_searchExpansion.Forget(playlistName);\n                    _autoExpand.Release(playlistName);", yt);
        Assert.Contains("_searchExpansion.Forget(targetPlaylist);\n                        _autoExpand.Release(targetPlaylist);", yt);
        Assert.Contains("_searchExpansion.OnRenamed(currentName, newName);\n                _autoExpand.Release(newName);", Src("ui/MainWindow.cs"));
    }

    [Fact] // [EDGE-blend-add-settings-18]
    public void AutoExpand_MoveAndImportTargetsRelease()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        Assert.True(At(menu, "_playlistExpandedStates[target.Name] = true;") < At(menu, "_autoExpand.Release(target.Name);"));
        string drag = Src("ui/MainWindow.DragDrop.cs");
        Assert.True(At(drag, "_playlistExpandedStates[targetPlaylist.Name] = true;") < At(drag, "_autoExpand.Release(targetPlaylist.Name);"));
        Assert.Equal(2, Count(drag, "_autoExpand.Release(targetPlaylist.Name);"));
    }

    [Fact] // [EDGE-blend-add-settings-21]
    public void AutoExpandTracker_ClearForgetsAll()
    {
        var t = new AutoExpandTracker();
        t.Opened("A");
        t.Clear();
        var states = new Dictionary<string, bool> { ["A"] = true };
        t.CollapseInto(states);
        Assert.True(states["A"]);
    }

    [Fact] // [EDGE-blend-add-settings-20]
    public void AutoExpandTracker_StaleNamesTolerated()
    {
        var t = new AutoExpandTracker();
        t.Opened("Gone");
        t.Opened("Gone");
        Assert.Single(t.Names);
        var states = new Dictionary<string, bool> { ["B"] = true };
        t.CollapseInto(states);
        Assert.True(states["B"]);
        t.Opened("a");
        var upper = new Dictionary<string, bool> { ["A"] = true };
        t.CollapseInto(upper);
        Assert.True(upper["A"]);
    }

    [Fact] // [AC-blend-add-settings-5]
    public void ExpansionMemory_RestoresWhenNothingAutoExpanded()
    {
        var states = new Dictionary<string, bool> { ["A"] = false, ["B"] = true };
        var mem = new SearchExpansionMemory();
        mem.OnFilterChanged(true, states, ["A", "B"]);
        states["A"] = true; // the user opens it under the filter
        mem.OnFilterChanged(false, states, ["A", "B"]);
        Assert.False(states["A"]);
        Assert.True(states["B"]);
        Assert.Equal(1, UiSources().Sum(s => Count(s.Text, "_searchExpansion.OnFilterChanged(")));
        Assert.DoesNotContain("ApplyPreFilter", Src("ui/SearchExpansionMemory.cs"));
    }

    [Fact] // [AC-blend-add-settings-6] [EDGE-blend-add-settings-16]
    public void RowFilterCompatible_IgnoresSettings()
    {
        string click = Method(Pane(), "private void BlendRowMenuItem_Click(");
        Assert.Contains("case \"Filter\": ApplyCompatibleFilter(item); break;", click);
        Assert.DoesNotContain("Settings.", click);
    }

    [Fact] // [AC-blend-add-settings-7] [EDGE-blend-add-settings-10]
    public void Settings_BlendFlags_DefaultOn()
    {
        string settings = Src("Settings.cs");
        foreach (var name in new[] { "BlendFilterOnAdd", "BlendExpandOnAdd" })
        {
            string prop = Method(settings, "public static bool " + name);
            Assert.Contains("using var key = Registry.CurrentUser.OpenSubKey(s_subKey);", prop);
            Assert.Contains($"ParseFlag(key?.GetValue(\"{name}\"), true)", prop);
            Assert.Contains("catch { return true; }", prop);
            Assert.Contains($"SetValue(\"{name}\", value ? 1 : 0, RegistryValueKind.DWord)", prop);
        }
        Assert.DoesNotContain("BlendQueue", settings);
        Assert.True(Settings.ParseFlag(null, true));
        Assert.True(Settings.ParseFlag("junk", true));
        Assert.False(Settings.ParseFlag(0, true));
        Assert.True(Settings.ParseFlag(1, true));
    }

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact] // [AC-blend-add-settings-7] [EDGE-blend-add-settings-11] [EDGE-blend-add-settings-12]
    public void SettingsDialog_BlendSection()
    {
        var els = XDocument.Parse(Src("ui/SettingsDialog.xaml")).Descendants().ToList();
        int Idx(string uid) => els.FindIndex(e => (string?)e.Attribute(X + "Uid") == uid);
        int energy = Idx("ShowEnergyInNameCheckBox"), label = Idx("BlendSettingsLabel"), filter = Idx("BlendFilterOnAddCheckBox"),
            expand = Idx("BlendExpandOnAddCheckBox"), ai = Idx("AiScoreLabel");
        Assert.True(energy >= 0 && energy < label && label + 1 == filter && filter + 1 == expand && expand < ai);
        foreach (var i in new[] { filter, expand })
        {
            Assert.Equal((string?)els[i].Attribute(X + "Uid"), (string?)els[i].Attribute(X + "Name"));
            Assert.Equal("True", (string?)els[i].Attribute("IsChecked"));
        }
        Assert.Equal("BlendFilterOnAddCheckBox_Click", (string?)els[filter].Attribute("Click"));
        Assert.StartsWith("28,", (string?)els[expand].Attribute("Margin"));

        string code = Src("ui/SettingsDialog.xaml.cs");
        string ctor = Method(code, "public SettingsDialog()");
        int firstCatchEnd = At(ctor, "}", At(ctor, "catch (Exception e)"));
        int channel = At(ctor, "SelectCurrentUpdateChannel();");
        int loadFilter = At(ctor, "BlendFilterOnAddCheckBox.IsChecked = Settings.BlendFilterOnAdd;");
        int loadExpand = At(ctor, "BlendExpandOnAddCheckBox.IsChecked = Settings.BlendExpandOnAdd;");
        int sync = At(ctor, "SyncBlendExpandEnabled();");
        int loading = At(ctor, "_loading = false;");
        Assert.True(firstCatchEnd < channel && channel < loadFilter && loadFilter < loadExpand && loadExpand < sync && sync < loading);
        Assert.Contains("private void SyncBlendExpandEnabled() => BlendExpandOnAddCheckBox.IsEnabled = BlendFilterOnAddCheckBox.IsChecked == true;", code);
        Assert.Contains("private void BlendFilterOnAddCheckBox_Click(object sender, RoutedEventArgs e) => SyncBlendExpandEnabled();", code);
        string ok = Method(code, "private void OkButton_Click(");
        Assert.Contains("            Settings.BlendFilterOnAdd = BlendFilterOnAddCheckBox.IsChecked == true;\n", ok);
        Assert.Contains("            Settings.BlendExpandOnAdd = BlendExpandOnAddCheckBox.IsChecked == true;\n", ok);
    }

    [Fact] // [AC-blend-add-settings-8]
    public void BlendAddSettingsStrings_AllLanguages()
    {
        string[] keys = ["BlendSettingsLabel.Text", "BlendFilterOnAddCheckBox.Content", "BlendExpandOnAddCheckBox.Content"];
        Dictionary<string, string> Load(string loc) => XDocument.Load(Path.Combine(Root(), "Strings", loc, "Resources.resw")).Root!
            .Elements("data").Where(d => keys.Contains((string?)d.Attribute("name"))).ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
        var en = Load("en-US");
        Assert.Equal("Blend", en[keys[0]]);
        Assert.Equal("Show only compatible songs after adding a song to the blend", en[keys[1]]);
        Assert.Equal("Expand playlists with compatible songs (needs the option above)", en[keys[2]]);
        string[] locales = ["de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans"];
        Assert.Equal(7, Directory.GetDirectories(Path.Combine(Root(), "Strings")).Length);
        foreach (var loc in locales)
        {
            var t = Load(loc);
            foreach (var k in keys)
            {
                Assert.True(t.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v), $"{loc}: {k}");
                Assert.DoesNotContain("{", v);
            }
            Assert.NotEqual(en[keys[1]], t[keys[1]]);
            Assert.NotEqual(en[keys[2]], t[keys[2]]);
        }
    }
}
