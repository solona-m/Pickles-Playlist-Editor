using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ScdAudioTests;

// No UI harness: the panel's wiring is pinned by source/XAML text, like the other *WiringTests.
public class SearchFiltersWiringTests
{
    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel));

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

    private static int Count(string s, string needle) => Regex.Matches(s, Regex.Escape(needle)).Count;

    private static string Panel => Src("ui/MainWindow.SearchFilters.cs");
    private static string Xaml => Src("ui/MainWindow.xaml");

    // Row 1 container: from the search bar comment to the mod-folder notices comment.
    private static string Row1()
    {
        string x = Xaml;
        int start = At(x, "<!-- Search bar -->");
        return x[start..At(x, "<!-- Mod folder notices.", start)];
    }

    [Fact] // [AC-bpm-key-search-filters-1]
    public void Xaml_FunnelAtRightOfSearchBox_PanelInline()
    {
        string row = Row1();
        Assert.Contains("<StackPanel Grid.Row=\"1\"", row);
        int box = At(row, "x:Name=\"SearchTextBox\"");
        int funnel = At(row, "x:Name=\"FilterToggleButton\"");
        int chips = At(row, "x:Name=\"FilterChipsScroller\"");
        int panel = At(row, "x:Name=\"FilterPanel\"");
        Assert.True(box < funnel && funnel < chips && chips < panel);
        Assert.Contains("<ToggleButton Grid.Column=\"2\" x:Name=\"FilterToggleButton\"", row);
        Assert.Contains("Glyph=\"&#xE71C;\"", row);
        Assert.Matches("x:Name=\"FilterActiveDot\"[^>]*Visibility=\"Collapsed\"", row);
        Assert.Matches("x:Name=\"FilterChipsScroller\"[^>]*Visibility=\"Collapsed\"", row);
        Assert.Matches("x:Name=\"FilterPanel\"[^>]*Visibility=\"Collapsed\"", row);
        foreach (var overlay in new[] { "Popup", "Flyout", "Canvas.ZIndex", "TeachingTip" })
            Assert.DoesNotContain(overlay, row);

        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var main = XDocument.Parse(Xaml).Descendants(ns + "Grid").Single(g => (string?)g.Attribute(x + "Name") == "MainContentGrid");
        Assert.Equal(6, main.Element(ns + "Grid.RowDefinitions")!.Elements(ns + "RowDefinition").Count());
        Assert.Contains("<!-- Playlist tree -->\n        <Grid Grid.Row=\"3\"", Xaml.Replace("\r\n", "\n"));
        Assert.Contains("x:Name=\"StatusBarGrid\" Grid.Row=\"4\"", Xaml);
    }

    [Fact] // [AC-bpm-key-search-filters-1] [EDGE-bpm-key-search-filters-20]
    public void Toggle_PanelFromIsChecked_PersistsState_NoReload()
    {
        string body = Method(Panel, "private void FilterToggleButton_Click");
        Assert.True(At(body, "if (!_filtersReady) return;") < At(body, "bool open = FilterToggleButton.IsChecked == true;"));
        Assert.Contains("FilterPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;", body);
        Assert.Contains("Settings.SearchFilterPanelOpen = open;", body);
        Assert.Contains("RenderFilterIndicators();", body);
        Assert.DoesNotContain("LoadPlaylists(", body);
        Assert.DoesNotContain("ScheduleSearchRefresh(", body);
    }

    [Fact] // [AC-bpm-key-search-filters-9] [EDGE-bpm-key-search-filters-16]
    public void PanelState_PersistedOnly_FiltersPerSession()
    {
        string settings = Src("Settings.cs");
        string prop = Method(settings, "public static bool SearchFilterPanelOpen");
        Assert.Contains("ParseFlag(Registry.CurrentUser.OpenSubKey(s_subKey)?.GetValue(\"SearchFilterPanelOpen\"), false)", prop);
        Assert.Contains("catch { return false; }", prop);
        Assert.Contains("RegistryValueKind.DWord); } catch { }", prop);
        foreach (var name in new[] { "FilterBpm", "FilterKey", "HalfDouble", "IncludeUnanalysed" })
            Assert.DoesNotContain(name, settings);

        string init = Method(Panel, "private void InitSearchFilters()");
        Assert.True(At(init, "FilterToggleButton.IsChecked = Settings.SearchFilterPanelOpen;") < At(init, "FilterPanel.Visibility ="));
        string ctor = Method(Src("ui/MainWindow.cs"), "public MainWindow()");
        Assert.True(At(ctor, "this.InitializeComponent();") < At(ctor, "InitSearchFilters();"));
        Assert.Contains("private readonly SearchFilterState _searchFilter = new();", Panel);
        Assert.Equal(Count(Panel, "Settings."), Count(Panel, "Settings.SearchFilterPanelOpen"));
    }

    [Fact] // [EDGE-bpm-key-search-filters-27]
    public void Init_ReadyFlagLast()
    {
        string init = Method(Panel, "private void InitSearchFilters()");
        int ready = At(init, "_filtersReady = true;");
        foreach (var before in new[] { "BpmRangeHost.Child =", "KeyWheelHost.Child =", "SyncFilterUi();", "RenderFilterIndicators();" })
            Assert.True(At(init, before) < ready, before);
        Assert.Equal("_filtersReady = true;", init[..init.LastIndexOf('}')].TrimEnd().Split('\n')[^1].Trim());
    }

    private static readonly string[] GuardedHandlers =
    {
        "private void FilterBpmMinBox_ValueChanged", "private void FilterBpmMaxBox_ValueChanged",
        "private void OnBpmRangeChanging", "private void OnBpmRangeChanged",
        "private void FilterHalfDoubleCheckBox_Click", "private void OnWheelKeyToggled",
        "private void FilterCompatibleComboBox_DropDownClosed", "private void FilterCompatibleComboBox_LostFocus",
        "private void FilterKeyClearButton_Click", "private void FilterIncludeUnanalysedCheckBox_Click",
        "private void FilterResetButton_Click", "private void OnFilterChipClick",
    };

    [Fact] // [EDGE-bpm-key-search-filters-9] [EDGE-bpm-key-search-filters-27]
    public void Handlers_Guarded()
    {
        foreach (var sig in GuardedHandlers)
        {
            string body = Method(Panel, sig);
            string first = body[(body.IndexOf('{') + 1)..].TrimStart();
            Assert.StartsWith("if (!_filtersReady || _syncingFilterUi) return;", first);
            Assert.DoesNotContain("LoadPlaylists(", body);
        }
        string sync = Method(Panel, "private void SyncFilterUi()");
        Assert.True(At(sync, "_syncingFilterUi = true;") < At(sync, "try"));
        Assert.Contains("finally { _syncingFilterUi = false; }", sync);
        Assert.DoesNotMatch("<CheckBox[^>]*Checked=", Row1());
        Assert.Contains("ScheduleSearchRefresh();", Method(Panel, "private void OnSearchFilterChanged()"));
        string setRange = Method(Src("ui/RangeSlider.cs"), "internal void SetRange(");
        Assert.DoesNotContain("RangeChanged", setRange);
        Assert.DoesNotContain("RangeChanging", setRange);
    }

    [Fact] // [AC-bpm-key-search-filters-2] [AC-bpm-key-search-filters-11] [EDGE-bpm-key-search-filters-31]
    public void Slider_CommitsOnReleaseOnly()
    {
        string init = Method(Panel, "private void InitSearchFilters()");
        Assert.Contains("new RangeSlider(SearchFilterState.BpmFloor, SearchFilterState.BpmCeiling)", init);
        Assert.Contains("BpmRangeHost.Child = _bpmRange;", init);

        string changing = Method(Panel, "private void OnBpmRangeChanging");
        Assert.DoesNotContain("_searchFilter.Set", changing);
        Assert.DoesNotContain("OnSearchFilterChanged", changing);
        Assert.DoesNotContain("ScheduleSearchRefresh", changing);
        Assert.Contains("FilterBpmMinBox.Value = lower;", changing);
        Assert.Contains("FilterBpmMaxBox.Value = upper;", changing);

        string changed = Method(Panel, "private void OnBpmRangeChanged");
        Assert.True(At(changed, "_searchFilter.SetBpmMin(") < At(changed, "OnSearchFilterChanged();"));
        Assert.Contains("_searchFilter.SetBpmMax(", changed);

        string slider = Src("ui/RangeSlider.cs");
        string endDrag = Method(slider, "private void EndDrag()");
        string keys = Method(slider, "private void OnThumbKeyDown");
        Assert.Equal(2, Count(slider, "RangeChanged?.Invoke"));
        Assert.Contains("RangeChanged?.Invoke", endDrag);
        Assert.Contains("RangeChanged?.Invoke", keys);
        Assert.Contains("RangeChanging?.Invoke", Method(slider, "private void MoveDragged"));
        Assert.True(At(endDrag, "_dragStartLower") < At(endDrag, "RangeChanged?.Invoke"));
    }

    [Fact] // [EDGE-bpm-key-search-filters-22] [EDGE-bpm-key-search-filters-23] [EDGE-bpm-key-search-filters-24] [EDGE-bpm-key-search-filters-25]
    public void Slider_PointerCaptureMechanics()
    {
        string slider = Src("ui/RangeSlider.cs");
        Assert.Contains("CapturePointer(e.Pointer);", Method(slider, "private void OnPointerPressed"));
        Assert.Contains("e.GetCurrentPoint(this).Position.X", Method(slider, "private void OnPointerMoved"));
        Assert.Contains("EndDrag();", Method(slider, "private void OnPointerReleased"));
        Assert.Contains("PointerCaptureLost += (_, _) => EndDrag();", slider);
        string endDrag = Method(slider, "private void EndDrag()");
        Assert.True(At(endDrag, "if (!_dragging) return;") < At(endDrag, "_dragging = false;"));
        Assert.Contains("Math.Max(0, ActualWidth - ThumbSize)", slider);
        Assert.Contains("RangeSliderMath.PickThumb(", slider);
        Assert.Contains("RangeSliderMath.ResolveByDirection(", slider);
        Assert.Contains("RangeSliderMath.TopThumb(", slider);
        Assert.Contains("Canvas.SetZIndex(", slider);
        Assert.DoesNotContain("Primitives.Thumb", slider);
        Assert.DoesNotContain("DragDelta", slider);
    }

    [Fact] // [AC-bpm-key-search-filters-2]
    public void BpmControls_Wired()
    {
        string row = Row1();
        Assert.Matches("x:Name=\"FilterBpmMinBox\"[^>]*Minimum=\"40\" Maximum=\"170\"", row);
        Assert.Matches("x:Name=\"FilterBpmMaxBox\"[^>]*Minimum=\"40\" Maximum=\"170\"", row);
        Assert.Matches("x:Name=\"FilterHalfDoubleCheckBox\"[^>]*Click=\"FilterHalfDoubleCheckBox_Click\"", row);
        Assert.Contains("_searchFilter.HalfDoubleTime = ", Method(Panel, "private void FilterHalfDoubleCheckBox_Click"));
    }

    [Fact] // [EDGE-bpm-key-search-filters-2]
    public void NumberBox_NaNReverts()
    {
        foreach (var sig in new[] { "private void FilterBpmMinBox_ValueChanged", "private void FilterBpmMaxBox_ValueChanged" })
        {
            string body = Method(Panel, sig);
            Assert.True(At(body, "if (double.IsNaN(sender.Value)) { SyncFilterUi(); return; }") < At(body, "_searchFilter.SetBpm"));
        }
    }

    [Fact] // [EDGE-bpm-key-search-filters-19]
    public void RangeSlider_KeyboardUsesMath()
    {
        string slider = Src("ui/RangeSlider.cs");
        string keys = Method(slider, "private void OnThumbKeyDown");
        Assert.Contains("RangeSliderMath.KeyTarget(e.Key, Lower, _min, Upper)", keys);
        Assert.Contains("RangeSliderMath.KeyTarget(e.Key, Upper, Lower, _max)", keys);
        Assert.True(At(keys, "if (target is not int t) return;") < At(keys, "e.Handled = true;"));
        Assert.Contains("IsTabStop = true", slider);
        Assert.Contains("UseSystemFocusVisuals = true", slider);
        Assert.Contains("new ContentControl", slider);
    }

    [Fact] // [AC-bpm-key-search-filters-10]
    public void ThumbNames_CarryValue()
    {
        foreach (var sig in new[] { "private void SyncFilterUi()", "private void OnBpmRangeChanging" })
        {
            string body = Method(Panel, sig);
            Assert.Contains("SetThumbNames(AppStrings.FilterMinThumb(", body);
            Assert.Contains("AppStrings.FilterMaxThumb(", body);
        }
        Assert.Contains("AutomationProperties.SetName(_lowerThumb, lowerName);", Src("ui/RangeSlider.cs"));
    }

    [Fact] // [AC-bpm-key-search-filters-3] [EDGE-bpm-key-search-filters-13] [EDGE-bpm-key-search-filters-28]
    public void Wheel_Wired()
    {
        Assert.Contains("KeyWheelHost.Child = _keyWheel;", Method(Panel, "private void InitSearchFilters()"));
        string wheel = Src("ui/CamelotWheel.cs");
        Assert.Contains("private const double Size = CamelotWheelGeometry.Size;", wheel);
        Assert.Contains("Width = Size;", wheel);
        Assert.Contains("Height = Size;", wheel);
        Assert.Contains("CamelotWheelGeometry.HitTest(p.X, p.Y, CamelotWheelGeometry.Size)", Method(wheel, "private void Toggle("));
        Assert.Contains("Tapped += (_, e) => Toggle(e.GetPosition(this));", wheel);
        Assert.Contains("DoubleTapped += (_, e) => Toggle(e.GetPosition(this));", wheel);
        Assert.Contains("Camelot.Background(", wheel);
        Assert.Contains("IsHitTestVisible = false", wheel);
        Assert.Contains("CamelotWheelGeometry.SegmentStyle(", Method(wheel, "internal void SetSelection("));
        Assert.Contains("ActualThemeChanged += (_, _) => { LoadBrushes(); SetSelection(_selection); };", wheel);
        Assert.Contains("_searchFilter.ToggleKey(", Method(Panel, "private void OnWheelKeyToggled"));
        string clear = Method(Panel, "private void FilterKeyClearButton_Click");
        Assert.True(At(clear, "_searchFilter.ClearKeys();") < At(clear, "OnSearchFilterChanged();"));
    }

    [Fact] // [AC-bpm-key-search-filters-4] [EDGE-bpm-key-search-filters-12] [EDGE-bpm-key-search-filters-26]
    public void Compatible_CommitOnly()
    {
        var combo = Regex.Match(Row1(), "<ComboBox[^>]*/>").Value;
        Assert.Contains("DropDownClosed=\"FilterCompatibleComboBox_DropDownClosed\"", combo);
        Assert.Contains("LostFocus=\"FilterCompatibleComboBox_LostFocus\"", combo);
        Assert.DoesNotContain("SelectionChanged=", combo);
        Assert.DoesNotContain("KeyDown=", combo);
        Assert.Contains("foreach (var code in Camelot.AllCodes)", Method(Panel, "private void InitSearchFilters()"));

        Assert.Contains("if (FilterCompatibleComboBox.SelectedIndex >= 0) ApplyCompatiblePick();",
            Method(Panel, "private void FilterCompatibleComboBox_DropDownClosed"));
        string lost = Method(Panel, "private void FilterCompatibleComboBox_LostFocus");
        Assert.True(At(lost, "FilterCompatibleComboBox.IsDropDownOpen") < At(lost, "SelectedIndex = -1"));
        Assert.True(At(lost, "!ReferenceEquals(e.OriginalSource, FilterCompatibleComboBox)") < At(lost, "SelectedIndex = -1"));
        Assert.True(At(lost, "_syncingFilterUi = true;") < At(lost, "SelectedIndex = -1"));
        Assert.DoesNotContain("ApplyCompatiblePick", lost);
        Assert.DoesNotContain("FilterCompatibleComboBox_KeyDown", Panel);

        string apply = Method(Panel, "private void ApplyCompatiblePick()");
        Assert.True(At(apply, "_searchFilter.SetKeys(Camelot.Compatible(") < At(apply, "OnSearchFilterChanged();"));
        int enqueue = At(apply, "_uiDispatcherQueue.TryEnqueue(");
        Assert.True(enqueue < At(apply, "SelectedIndex = -1"));
        Assert.Equal(1, Count(apply, "SelectedIndex = -1"));
        Assert.True(enqueue < At(apply, "_syncingFilterUi = true;"));
    }

    [Fact] // [AC-bpm-key-search-filters-5]
    public void IncludeUnanalysed_Wired()
    {
        Assert.Matches("x:Name=\"FilterIncludeUnanalysedCheckBox\"[^>]*\\s+Click=\"FilterIncludeUnanalysedCheckBox_Click\"", Row1());
        string body = Method(Panel, "private void FilterIncludeUnanalysedCheckBox_Click");
        Assert.True(At(body, "_searchFilter.IncludeUnanalysed = ") < At(body, "OnSearchFilterChanged();"));
    }

    [Fact] // [AC-bpm-key-search-filters-6]
    public void Reset_Wired()
    {
        string body = Method(Panel, "private void FilterResetButton_Click");
        Assert.True(At(body, "_searchFilter.Reset();") < At(body, "OnSearchFilterChanged();"));
    }

    [Fact] // [AC-bpm-key-search-filters-7] [EDGE-bpm-key-search-filters-17] [EDGE-bpm-key-search-filters-18]
    public void Indicators_ChipsAndDot()
    {
        string body = Method(Panel, "private void RenderFilterIndicators()");
        Assert.Contains("bool show = _searchFilter.IsActive && FilterToggleButton.IsChecked != true;", body);
        Assert.Contains("FilterChipsScroller.Visibility = show", body);
        Assert.Contains("FilterActiveDot.Visibility = show", body);
        Assert.Contains("_searchFilter.Chips()", body);
        Assert.Contains("Camelot.Background(", body);
        string click = Method(Panel, "private void OnFilterChipClick");
        Assert.True(At(click, "_searchFilter.Remove(") < At(click, "OnSearchFilterChanged();"));
        Assert.Matches("x:Name=\"FilterChipsScroller\" MaxWidth=\"420\"[^>]*HorizontalScrollMode=\"Enabled\"", Row1());
        Assert.Contains("x:Name=\"SearchTextBox\" MinWidth=\"160\"", Row1());
    }

    [Fact] // [AC-bpm-key-search-filters-8] [EDGE-bpm-key-search-filters-15]
    public void IsFilterActive_IncludesPanel()
    {
        Assert.Contains("private bool IsFilterActive => !string.IsNullOrWhiteSpace(SearchTextBox?.Text) || _searchFilter.IsActive;",
            Src("ui/MainWindowCore.cs"));
    }

    [Fact] // [AC-bpm-key-search-filters-8] [AC-bpm-key-search-filters-11] [EDGE-bpm-key-search-filters-8] [EDGE-bpm-key-search-filters-21]
    public void LoadPlaylists_FilterFirst_ExpandOnAnyMatch()
    {
        string body = Method(Src("ui/MainWindowCore.cs"), "private void LoadPlaylists(string filter, string? forceExpandedPlaylistName)");
        Assert.Contains("bool anyFilter = filter.Length > 0 || _searchFilter.IsActive;", body);
        int ifAny = At(body, "if (anyFilter)");
        int pass = At(body, "if (!PassesSearchFilter(song, scd, modRoot)) continue;");
        int match = At(body, "matchFound = true;");
        int node = At(body, "playlistContent.AddChild(CreateSongNode(song, modRoot));");
        Assert.True(ifAny < pass && pass < match && match < node);
        Assert.Equal(1, Count(body, "matchFound = true;"));
        Assert.Contains("anyFilter && playlistContent.Children.Count == 0 && !forced", body);
        Assert.Contains("string? scd = Playlist.GetScdPath(song);", body);
        Assert.Equal(2, Count(body, "Playlist.GetScdPath(song)")); // scd, plus the pinned lazy tag lambda
        Assert.Equal(1, Count(body, "SongTagCache.ModRootOrNull("));
        Assert.Contains("SongSearch.Matches(filter, playlist.Name, song.Name,", body);
        Assert.Contains("() => SongTagCache.Default.TryGetForRel(Playlist.GetScdPath(song) ?? \"\", modRoot)", body);
        Assert.DoesNotContain("_searchExpansion", body);
    }

    [Fact] // [AC-bpm-key-search-filters-8] [EDGE-bpm-key-search-filters-4] [EDGE-bpm-key-search-filters-30]
    public void PassesSearchFilter_CheapCacheOnly()
    {
        string body = Method(Panel, "private bool PassesSearchFilter(Option song, string? scd, string? modRoot)");
        int early = At(body, "if (!_searchFilter.IsActive) return true;");
        Assert.True(early < At(body, "TryGetCachedBpmAt("));
        Assert.Contains("if (modRoot != null && !string.IsNullOrEmpty(scd))", body);
        Assert.Contains("string full = Path.Combine(modRoot, scd);", body);
        Assert.Contains("BPMDetector.TryGetCachedBpmAt(full)", body);
        Assert.Contains("KeyDetector.TryGetCachedKeyAt(full)", body);
        foreach (var banned in new[] { "Settings.", "TryGetCachedBpm(", "TryGetCachedKey(", "GetBPMFromSCD", "GetKeyFromSCD" })
            Assert.DoesNotContain(banned, body);
        Assert.Contains("_searchFilter.Passes(song.Name", body);

        Assert.Contains("return TryGetCachedBpmAt(Path.Combine(Settings.PenumbraLocation, Settings.ModName, scdFile));",
            Method(Src("Utils/BPMDetector.cs"), "internal static int? TryGetCachedBpm(string scdFile)"));
        Assert.Contains("return TryGetCachedKeyAt(Path.Combine(Settings.PenumbraLocation, Settings.ModName, scdFile));",
            Method(Src("Utils/KeyDetector.cs"), "internal static string? TryGetCachedKey(string scdFile)"));
    }

    [Fact] // [AC-bpm-key-search-filters-8] [EDGE-bpm-key-search-filters-14]
    public void RefreshCallers_CarryPanel()
    {
        foreach (var f in new[] { "ui/MainWindow.Stats.cs", "ui/MainWindow.SongTags.cs", "ui/MainWindow.Backfill.cs", "ui/MainWindow.ContextMenu.cs" })
            Assert.Contains("if (IsFilterActive) LoadPlaylists(SearchTextBox.Text.Trim());", Src(f));
    }

    [Fact] // [AC-bpm-key-search-filters-8] [EDGE-bpm-key-search-filters-29]
    public void NewPlaylist_ForcedVisible()
    {
        string body = Method(Src("ui/MainWindowCore.cs"), "private void AddNewPlaylistNode");
        Assert.Contains("if (IsFilterActive) { LoadPlaylists(SearchTextBox.Text?.Trim() ?? string.Empty, playlist.Name); return; }", body);
        Assert.Contains("AddNewPlaylistNode(", Src("ui/MainWindow.YouTube.cs"));
    }

    [Fact] // [AC-bpm-key-search-filters-8]
    public void MoveNotice_CountsPanelHidden()
    {
        string body = Method(Src("ui/MainWindow.ContextMenu.cs"), "private async Task MoveSongsToPlaylistAsync");
        int call = At(body, "SongMove.CountHiddenBySearch(");
        Assert.True(call < At(body, "song => PassesSearchFilter(song, Playlist.GetScdPath(song), modRoot)"));
    }

    [Fact] // [AC-bpm-key-search-filters-11] [EDGE-bpm-key-search-filters-10]
    public void ScheduleSearchRefresh_UsesCombinedActive()
    {
        string body = Method(Src("ui/MainWindow.cs"), "private void ScheduleSearchRefresh()");
        Assert.True(At(body, "_searchExpansion.OnFilterChanged(IsFilterActive, _playlistExpandedStates, Playlists.Keys);")
            < At(body, "_searchDebounce.Start();"));
        string ui = Path.Combine(RuntimeTargetTests.RepoRoot(), "ui");
        Assert.Equal(1, Directory.GetFiles(ui, "*.cs").Sum(f => Count(File.ReadAllText(f), "_searchExpansion.OnFilterChanged(")));
    }

    private static readonly Dictionary<string, string> EnUs = new()
    {
        ["FilterBpmHeader.Text"] = "BPM",
        ["FilterBpmMinBox.Header"] = "Min",
        ["FilterBpmMaxBox.Header"] = "Max",
        ["FilterHalfDoubleCheckBox.Content"] = "Include half/double time",
        ["FilterKeyHeader.Text"] = "Key",
        ["FilterCompatibleComboBox.PlaceholderText"] = "Compatible with…",
        ["FilterKeyClearButton.Content"] = "Clear",
        ["FilterIncludeUnanalysedCheckBox.Content"] = "Show songs with no BPM/key yet",
        ["FilterResetButton.Content"] = "Reset",
        ["Filter_ToggleTooltip"] = "Filter by BPM and key",
        ["Filter_ChipBpm"] = "BPM {0}–{1}",
        ["Filter_ChipBpmHalfDouble"] = "BPM {0}–{1} (½×/2×)",
        ["Filter_ChipRemove"] = "Remove filter {0}",
        ["Filter_MinThumb"] = "Minimum BPM: {0}",
        ["Filter_MaxThumb"] = "Maximum BPM: {0}",
        ["Filter_Wheel"] = "Camelot key wheel",
    };

    private static Dictionary<string, string> Resw(string lang) =>
        XDocument.Parse(Src($"Strings/{lang}/Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    private static string Placeholders(string v) => string.Join(",", Regex.Matches(v, @"\{\d+\}").Select(m => m.Value).OrderBy(s => s));

    [Fact] // [AC-bpm-key-search-filters-10]
    public void Strings_AllLanguages()
    {
        var en = Resw("en-US");
        foreach (var (k, v) in EnUs) Assert.Equal(v, en[k]);
        foreach (var lang in new[] { "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
        {
            var r = Resw(lang);
            foreach (var k in EnUs.Keys)
            {
                Assert.True(r.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v), $"{lang}: {k}");
                Assert.Equal(Placeholders(en[k]), Placeholders(v!));
            }
        }
        foreach (Match m in Regex.Matches(Xaml, "x:Uid=\"(Filter[A-Za-z]+)\""))
            Assert.Contains(en.Keys, k => k.StartsWith(m.Groups[1].Value + ".", StringComparison.Ordinal));
        foreach (Match m in Regex.Matches(Src("ui/AppStrings.cs"), "GetString\\(\"(Filter_[A-Za-z]+)\"\\)|\"(Filter_[A-Za-z]+)\""))
        {
            string key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            Assert.Contains(key, en.Keys);
        }
    }

    [Fact] // [AC-bpm-key-search-filters-1] [EDGE-bpm-key-search-filters-29]
    public void Readme_DescribesSearchFilters()
    {
        string readme = Src("README.md");
        foreach (var phrase in new[] { "Search filters", "BPM range", "half/double time", "Camelot wheel", "Compatible with", "imported while a filter is on" })
            Assert.Contains(phrase, readme);
    }
}
