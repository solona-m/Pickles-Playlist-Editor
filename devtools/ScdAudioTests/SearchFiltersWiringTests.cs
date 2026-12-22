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
        int start = At(x, "<StackPanel x:Name=\"SearchArea\"");
        return x[start..At(x, "<!-- Mod folder notices.", start)];
    }

    [Fact] // [AC-bpm-key-search-filters-1]
    public void Xaml_SearchAreaAndInlinePanel()
    {
        string row = Row1();
        Assert.Matches("<StackPanel x:Name=\"SearchArea\" Grid.Row=\"1\"[^>]*LostFocus=\"SearchArea_LostFocus\"", row);
        Assert.Matches("x:Name=\"SearchTextBox\"[^>]*GotFocus=\"SearchTextBox_GotFocus\"", row);
        int box = At(row, "x:Name=\"SearchTextBox\"");
        int chips = At(row, "x:Name=\"FilterChipsScroller\"");
        int panel = At(row, "x:Name=\"FilterPanel\"");
        Assert.True(box < chips && chips < panel);
        Assert.Matches("x:Name=\"FilterChipsScroller\"[^>]*Visibility=\"Collapsed\"", row);
        Assert.Matches("x:Name=\"FilterPanel\"[^>]*Visibility=\"Collapsed\"", row);
        foreach (var gone in new[] { "FilterToggleButton", "FilterActiveDot", "FilterCompatibleComboBox" })
            Assert.DoesNotContain(gone, Xaml);
        foreach (var overlay in new[] { "Popup", "Flyout", "Canvas.ZIndex", "TeachingTip" })
            Assert.DoesNotContain(overlay, row);
        Assert.True(At(row, "x:Name=\"KeyWheelHost\"") < At(row, "x:Name=\"FilterKeyClearButton\""));

        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var main = XDocument.Parse(Xaml).Descendants(ns + "Grid").Single(g => (string?)g.Attribute(x + "Name") == "MainContentGrid");
        Assert.Equal(6, main.Element(ns + "Grid.RowDefinitions")!.Elements(ns + "RowDefinition").Count());
        Assert.Contains("<!-- Playlist tree -->\n        <Grid Grid.Row=\"3\"", Xaml.Replace("\r\n", "\n"));
        Assert.Contains("x:Name=\"StatusBarGrid\" Grid.Row=\"4\"", Xaml);
    }

    [Fact] // [AC-bpm-key-search-filters-1] [EDGE-bpm-key-search-filters-32] [EDGE-bpm-key-search-filters-33] [EDGE-bpm-key-search-filters-35] [EDGE-bpm-key-search-filters-36] [EDGE-bpm-key-search-filters-41] [EDGE-bpm-key-search-filters-42]
    public void Focus_OpensAndClosesPanel()
    {
        string got = Method(Panel, "private void SearchTextBox_GotFocus");
        Assert.True(At(got, "if (!_filtersReady) return;") < At(got, "SetFilterPanelOpen(true)"));
        Assert.Contains("SearchTextBox.FocusState is FocusState.Pointer or FocusState.Keyboard", got); // not Programmatic restores
        string init = Method(Panel, "private void InitSearchFilters()");
        Assert.Contains("SearchTextBox.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SearchTextBox_PointerPressedAlways), true);", init);
        Assert.Contains("SetFilterPanelOpen(true);", Method(Panel, "private void SearchTextBox_PointerPressedAlways"));

        string lost = Method(Panel, "private void SearchArea_LostFocus");
        Assert.Contains("_uiDispatcherQueue.TryEnqueue(CloseFilterPanelIfFocusLeft);", lost);
        Assert.DoesNotContain("SetFilterPanelOpen", lost);

        string close = Method(Panel, "private void CloseFilterPanelIfFocusLeft()");
        int read = At(close, "FocusManager.GetFocusedElement(SearchArea.XamlRoot)");
        int inside = At(close, "SearchFocus.IsWithin(focused, area, s_parent)");
        int decide = At(close, "SearchFocus.Decide(focused != null, insideArea, insidePopup, _pointersDown.Count > 0, keyboardFocus)");
        Assert.True(read < inside && inside < decide);
        Assert.Contains("bool keyboardFocus = (focused as Control)?.FocusState == FocusState.Keyboard;", close);
        Assert.Contains("case PanelCloseDecision.Defer: _closeFilterPanelPending = true; break;", close);
        Assert.Contains("case PanelCloseDecision.Close: _closeFilterPanelPending = false; SetFilterPanelOpen(false); break;", close);
        Assert.Equal(1, Count(close, "SetFilterPanelOpen(false)"));
        Assert.Contains("SearchFocus.WithLogicalFallback<DependencyObject>(VisualTreeHelper.GetParent, d => (d as FrameworkElement)?.Parent)", Panel);
        string popup = Method(Panel, "private bool InOpenNonDialogPopup");
        Assert.Contains("OpenPopups()", popup);
        Assert.Contains("popup.Child is { } child and not ContentDialog && SearchFocus.IsWithin(focused, (DependencyObject)child, s_parent)", popup);
        Assert.DoesNotContain("_suppressSearchFocusOpen", Panel);
        Assert.DoesNotContain("SearchTextBox_LostFocus", Panel);
    }

    [Fact] // [EDGE-bpm-key-search-filters-35]
    public void WheelClick_KeepsPanelOpen()
    {
        string close = Method(Panel, "private void CloseFilterPanelIfFocusLeft()");
        Assert.True(At(close, "SearchFocus.IsWithin(area, focused, s_parent)") < At(close, "SearchFocus.Decide("));
        Assert.Contains("SearchArea.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SearchArea_PointerReleasedAlways), true);",
            Method(Panel, "private void InitSearchFilters()"));
        string up = Method(Panel, "private void SearchArea_PointerReleasedAlways");
        Assert.True(At(up, "_uiDispatcherQueue.TryEnqueue(") < At(up, "SearchTextBox.Focus(FocusState.Programmatic)"));
        Assert.Contains("if (!SearchFocus.IsWithin(focused, (DependencyObject)SearchArea, s_parent) && !(focused != null && InOpenNonDialogPopup(focused)))", up);
    }

    [Fact] // [EDGE-bpm-key-search-filters-33] [EDGE-bpm-key-search-filters-40] [EDGE-bpm-key-search-filters-43]
    public void Close_WaitsForPointerRelease()
    {
        string init = Method(Panel, "private void InitSearchFilters()");
        Assert.Contains("root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => { _pointersDown.Add(e.Pointer.PointerId); _collapseTimer.Stop(); }), true);", init);
        Assert.Contains("_collapseTimer.Interval = TimeSpan.FromMilliseconds(500);", init);
        Assert.Contains("_collapseTimer.IsRepeating = false;", init);
        Assert.Contains("_collapseTimer.Tick += (_, _) => { _closeFilterPanelPending = false; CloseFilterPanelIfFocusLeft(); };", init);
        Assert.Contains("root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => OnRootPointerUp(e.Pointer.PointerId)), true);", init);
        Assert.DoesNotContain("PointerCaptureLostEvent", init); // a tree drag start loses capture with the button still down
        string up = Method(Panel, "private void OnRootPointerUp(uint pointerId)");
        Assert.True(At(up, "_pointersDown.Remove(pointerId);") < At(up, "if (_pointersDown.Count == 0 && _closeFilterPanelPending) { _collapseTimer?.Stop(); _collapseTimer?.Start(); }"));
        Assert.DoesNotContain("CloseFilterPanelIfFocusLeft", up); // the timer runs it, after a double-click's second click
    }

    [Fact] // [AC-bpm-key-search-filters-1] [EDGE-bpm-key-search-filters-34] [EDGE-bpm-key-search-filters-39]
    public void Escape_ClosesPanel()
    {
        Assert.Contains("SearchArea.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(SearchArea_KeyDown), true);",
            Method(Panel, "private void InitSearchFilters()"));
        Assert.DoesNotContain("KeyDown=", Row1());
        string esc = Method(Panel, "private void SearchArea_KeyDown");
        Assert.Contains("if (!_filtersReady || e.Key != VirtualKey.Escape || FilterPanel.Visibility != Visibility.Visible) return;", esc);
        int focus = At(esc, "SearchTextBox.Focus(FocusState.Programmatic)");
        Assert.True(At(esc, "SearchFocus.IsWithin(focused, (DependencyObject)FilterPanel, s_parent)") < focus);
        Assert.True(focus < At(esc, "SetFilterPanelOpen(false);")); // focus first, then collapse
        Assert.Contains("e.Handled = true;", esc);
    }

    [Fact] // [AC-bpm-key-search-filters-8]
    public void Refreshes_UseTrimmedSearchText()
    {
        string core = Src("ui/MainWindowCore.cs");
        Assert.Contains("private string SearchText => SearchTextBox?.Text?.Trim() ?? string.Empty;", core);
        Assert.Contains("public void LoadPlaylistsAndExpand(string playlistName) => LoadPlaylists(SearchText, playlistName);", core);
        foreach (var src in new[] { core, Src("ui/MainWindow.cs") })
            Assert.DoesNotContain("LoadPlaylists(SearchTextBox.Text)", src); // a lone space would filter as text
    }

    [Fact] // [EDGE-bpm-key-search-filters-20]
    public void PanelOpenClose_NoRebuild()
    {
        string set = Method(Panel, "private void SetFilterPanelOpen(bool open)");
        Assert.True(At(set, "if (FilterPanel.Visibility == visibility) return;") < At(set, "FilterPanel.Visibility = visibility;"));
        Assert.Contains("RenderFilterIndicators();", set);
        foreach (var sig in new[] { "private void SetFilterPanelOpen(bool open)", "private void CloseFilterPanelIfFocusLeft()",
                     "private void SearchTextBox_GotFocus", "private void SearchArea_KeyDown",
                     "private void OnRootPointerUp(uint pointerId)", "private void SearchArea_PointerReleasedAlways" })
        {
            Assert.DoesNotContain("LoadPlaylists(", Method(Panel, sig));
            Assert.DoesNotContain("ScheduleSearchRefresh(", Method(Panel, sig));
        }
    }

    [Fact] // [AC-bpm-key-search-filters-9] [EDGE-bpm-key-search-filters-16]
    public void PanelState_NotPersisted_FiltersPerSession()
    {
        string settings = Src("Settings.cs");
        foreach (var name in new[] { "SearchFilterPanelOpen", "FilterBpm", "FilterKey", "HalfDouble", "IncludeUnanalysed" })
            Assert.DoesNotContain(name, settings);
        Assert.DoesNotContain("Settings.", Panel);
        string ctor = Method(Src("ui/MainWindow.cs"), "public MainWindow()");
        Assert.True(At(ctor, "this.InitializeComponent();") < At(ctor, "InitSearchFilters();"));
        Assert.Contains("private readonly SearchFilterState _searchFilter = new();", Panel);
        Assert.Matches("x:Name=\"FilterPanel\"[^>]*Visibility=\"Collapsed\"", Row1());
    }

    [Fact] // [EDGE-bpm-key-search-filters-27] [AC-energy-filter-11]
    public void Init_ReadyFlagLast()
    {
        string init = Method(Panel, "private void InitSearchFilters()");
        int ready = At(init, "_filtersReady = true;");
        foreach (var before in new[] { "BpmRangeHost.Child =", "EnergyRangeHost.Child =", "KeyWheelHost.Child =", "SearchTextBox.AddHandler(", "SyncFilterUi();", "RenderFilterIndicators();" })
            Assert.True(At(init, before) < ready, before);
        Assert.Equal("_filtersReady = true;", init[..init.LastIndexOf('}')].TrimEnd().Split('\n')[^1].Trim());
    }

    private static readonly string[] GuardedHandlers =
    {
        "private void FilterBpmMinBox_ValueChanged", "private void FilterBpmMaxBox_ValueChanged",
        "private void OnBpmRangeChanging", "private void OnBpmRangeChanged",
        "private void FilterHalfDoubleCheckBox_Click", "private void OnWheelKeyClicked",
        "private void FilterKeyClearButton_Click", "private void FilterIncludeUnanalysedCheckBox_Click",
        "private void FilterResetButton_Click", "private void OnFilterChipClick",
        "private void FilterEnergyMinBox_ValueChanged", "private void FilterEnergyMaxBox_ValueChanged",
        "private void FilterIncludeNoEnergyCheckBox_Click", "private void OnEnergyRangeChanging", "private void OnEnergyRangeChanged",
    };

    [Fact] // [EDGE-bpm-key-search-filters-9] [EDGE-bpm-key-search-filters-27] [EDGE-energy-filter-21] [EDGE-energy-filter-24]
    public void Handlers_Guarded()
    {
        foreach (var sig in GuardedHandlers)
        {
            string body = Method(Panel, sig);
            string first = body[(body.IndexOf('{') + 1)..].TrimStart();
            Assert.StartsWith("if (!_filtersReady || _syncingFilterUi) return;", first);
            Assert.DoesNotContain("LoadPlaylists(", body);
        }
        foreach (var sig in new[] { "private void SearchTextBox_GotFocus", "private void SearchTextBox_PointerPressedAlways",
                     "private void SearchArea_LostFocus", "private void SearchArea_KeyDown", "private void SearchArea_PointerReleasedAlways" })
        {
            string body = Method(Panel, sig);
            Assert.StartsWith("if (!_filtersReady", body[(body.IndexOf('{') + 1)..].TrimStart());
        }
        string sync = Method(Panel, "private void SyncFilterUi()");
        Assert.True(At(sync, "_syncingFilterUi = true;") < At(sync, "try"));
        Assert.Contains("finally { _syncingFilterUi = false; }", sync);
        Assert.DoesNotMatch("<CheckBox[^>]*Checked=", Row1());
        Assert.Contains("ScheduleSearchRefresh(expandMatches);", Method(Panel, "private void OnSearchFilterChanged("));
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

    [Fact] // [AC-bpm-key-search-filters-3] [EDGE-bpm-key-search-filters-13] [EDGE-bpm-key-search-filters-26] [EDGE-bpm-key-search-filters-28]
    public void Wheel_Wired()
    {
        Assert.Contains("KeyWheelHost.Child = _keyWheel;", Method(Panel, "private void InitSearchFilters()"));
        string wheel = Src("ui/CamelotWheel.cs");
        Assert.Contains("private const double Size = CamelotWheelGeometry.Size;", wheel);
        Assert.Contains("Width = Size;", wheel);
        Assert.Contains("Height = Size;", wheel);
        Assert.Contains("internal sealed partial class CamelotWheel : Grid", wheel);
        Assert.DoesNotContain("IsTabStop = true", wheel);
        string click = Method(wheel, "private void Click(");
        Assert.Contains("CamelotWheelGeometry.HitTest(p.X, p.Y, CamelotWheelGeometry.Size)", click);
        Assert.Contains("KeyClicked?.Invoke(code);", click);
        Assert.Contains("Tapped += (_, e) => Click(e.GetPosition(this));", wheel);
        Assert.Contains("DoubleTapped += (_, e) => Click(e.GetPosition(this));", wheel);
        Assert.Contains("segment.StrokeThickness = !stroke ? 0 : code == picked ? 3 : 2;", wheel);
        Assert.Contains("ToolTipService.SetToolTip(this, AppStrings.Filter_WheelTooltip);", wheel);
        Assert.Contains("Camelot.Background(", wheel);
        Assert.Contains("IsHitTestVisible = false", wheel);
        Assert.Contains("CamelotWheelGeometry.SegmentStyle(", Method(wheel, "internal void SetSelection("));
        Assert.Contains("ActualThemeChanged += (_, _) => { LoadBrushes(); SetSelection(_selection, _picked); };", wheel);
        string clear = Method(Panel, "private void FilterKeyClearButton_Click");
        Assert.True(At(clear, "_searchFilter.ClearKeys();") < At(clear, "OnSearchFilterChanged();"));
    }

    [Fact] // [AC-bpm-key-search-filters-3] [AC-bpm-key-search-filters-4] [EDGE-bpm-key-search-filters-12] [EDGE-bpm-key-search-filters-38]
    public void Wheel_PickReplacesOrClears()
    {
        string click = Method(Panel, "private void OnWheelKeyClicked");
        Assert.True(At(click, "_searchFilter.PickKey(code);") < At(click, "OnSearchFilterChanged();"));
        Assert.Contains("_keyWheel.KeyClicked += OnWheelKeyClicked;", Panel);
        foreach (var src in new[] { Panel, Src("ui/SearchFilterState.cs") })
        {
            Assert.DoesNotContain("ToggleKey", src);
            Assert.DoesNotContain("SetKeys(", src);
        }
        Assert.Contains("_keyWheel?.SetSelection(_searchFilter.Keys, _searchFilter.PickedKey);", Method(Panel, "private void SyncFilterUi()"));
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

    [Fact] // [AC-bpm-key-search-filters-7] [EDGE-bpm-key-search-filters-17] [EDGE-bpm-key-search-filters-18] [EDGE-bpm-key-search-filters-37]
    public void Indicators_Chips()
    {
        string body = Method(Panel, "private void RenderFilterIndicators()");
        Assert.Contains("bool show = _searchFilter.IsActive && FilterPanel.Visibility != Visibility.Visible;", body);
        Assert.Contains("FilterChipsScroller.Visibility = show", body);
        Assert.Contains("_searchFilter.Chips()", body);
        Assert.Contains("AppStrings.FilterChipKey(chip.Code!)", body);
        Assert.Contains("Camelot.Background(", body);
        Assert.Contains("AllowFocusOnInteraction = false", body);
        string click = Method(Panel, "private void OnFilterChipClick");
        Assert.True(At(click, "_searchFilter.Remove(") < At(click, "OnSearchFilterChanged();"));
        Assert.True(At(click, "button.FocusState != FocusState.Unfocused") < At(click, "_searchFilter.Remove("));
        Assert.Contains("PlaylistTreeView.Focus(FocusState.Programmatic)", click);
        Assert.DoesNotContain("SetFilterPanelOpen", click);
        Assert.DoesNotContain("SearchTextBox.Focus", click);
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
        int pass = At(body, "if (!ShownBySearch(playlist, song, scd, modRoot, filter)) continue;");
        int match = At(body, "matchFound = true;");
        int node = At(body, "playlistContent.AddChild(CreateSongNode(song, modRoot));");
        Assert.True(ifAny < pass && pass < match && match < node);
        Assert.Equal(1, Count(body, "matchFound = true;"));
        Assert.Contains("anyFilter && playlistContent.Children.Count == 0 && !forced", body);
        Assert.Contains("string? scd = Playlist.GetScdPath(song);", body);
        Assert.Equal(1, Count(body, "Playlist.GetScdPath(song)")); // the lazy tag lambda reuses scd
        Assert.Equal(1, Count(body, "SongTagCache.ModRootOrNull("));
        // [EDGE-blend-queue-20] the predicate is shared with Add to blend
        string shown = Method(Src("ui/MainWindowCore.cs"), "private bool ShownBySearch(");
        Assert.True(At(shown, "PassesSearchFilter(song, scd, modRoot)") < At(shown, "SongSearch.Matches(filter, playlist.Name, song.Name,"));
        Assert.Contains("() => SongTagCache.Default.TryGetForRel(scd ?? \"\", modRoot)", shown);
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
        Assert.Contains("if (IsFilterActive) { LoadPlaylists(SearchText, playlist.Name); return; }", body);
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
        string body = Method(Src("ui/MainWindow.cs"), "private void ScheduleSearchRefresh(");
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
        ["FilterKeyClearButton.Content"] = "Clear",
        ["FilterIncludeUnanalysedCheckBox.Content"] = "Show songs with no BPM/key yet",
        ["FilterResetButton.Content"] = "Reset",
        ["Filter_ChipBpm"] = "BPM {0}–{1}",
        ["Filter_ChipBpmHalfDouble"] = "BPM {0}–{1} (½×/2×)",
        ["Filter_ChipKey"] = "{0} ±",
        ["Filter_ChipRemove"] = "Remove filter {0}",
        ["Filter_MinThumb"] = "Minimum BPM: {0}",
        ["Filter_MaxThumb"] = "Maximum BPM: {0}",
        ["Filter_Wheel"] = "Camelot key wheel",
        ["Filter_WheelTooltip"] = "Click a key to show it and its compatible keys. Click it again to clear.",
        ["FilterEnergyHeader.Text"] = "Energy",
        ["FilterEnergyMinBox.Header"] = "Min",
        ["FilterEnergyMaxBox.Header"] = "Max",
        ["FilterIncludeNoEnergyCheckBox.Content"] = "Show songs with no energy yet",
        ["Filter_ChipEnergy"] = "Energy {0}–{1}",
        ["Filter_BpmMinName"] = "Min BPM",
        ["Filter_BpmMaxName"] = "Max BPM",
        ["Filter_EnergyMinName"] = "Min energy",
        ["Filter_EnergyMaxName"] = "Max energy",
        ["Filter_EnergyMinThumb"] = "Minimum energy: {0}",
        ["Filter_EnergyMaxThumb"] = "Maximum energy: {0}",
    };

    private static Dictionary<string, string> Resw(string lang) =>
        XDocument.Parse(Src($"Strings/{lang}/Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    private static string Placeholders(string v) => string.Join(",", Regex.Matches(v, @"\{\d+\}").Select(m => m.Value).OrderBy(s => s));

    [Fact] // [AC-bpm-key-search-filters-10] [AC-energy-filter-7] [AC-energy-filter-10] [AC-energy-filter-12]
    public void Strings_AllLanguages()
    {
        var en = Resw("en-US");
        foreach (var (k, v) in EnUs) Assert.Equal(v, en[k]);
        foreach (var gone in new[] { "FilterCompatibleComboBox.PlaceholderText", "Filter_ToggleTooltip" })
            foreach (var lang in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
                Assert.DoesNotContain(gone, Resw(lang).Keys);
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

    [Fact] // [AC-bpm-key-search-filters-1] [EDGE-bpm-key-search-filters-29] [AC-energy-filter-9]
    public void Readme_DescribesSearchFilters()
    {
        string readme = Src("README.md");
        foreach (var phrase in new[] { "Search filters", "Click in the search box", "Esc", "BPM range", "half/double time", "Camelot wheel", "click the same key again", "imported while a filter is on", "Show songs with no energy yet" })
            Assert.Contains(phrase, readme);
    }

    // ---- Energy range ----

    private static string N(string s) => s.Replace("\r\n", "\n");
    private static string State => N(Src("ui/SearchFilterState.cs"));

    [Fact] // [AC-energy-filter-1] [AC-energy-filter-2] [AC-energy-filter-13]
    public void EnergyControls_Wired()
    {
        string row = Row1();
        Assert.Matches("x:Name=\"FilterEnergyMinBox\"[^>]*Minimum=\"1\" Maximum=\"10\"[^>]*ValueChanged=\"FilterEnergyMinBox_ValueChanged\"", row);
        Assert.Matches("x:Name=\"FilterEnergyMaxBox\"[^>]*Minimum=\"1\" Maximum=\"10\"[^>]*ValueChanged=\"FilterEnergyMaxBox_ValueChanged\"", row);
        Assert.Matches("x:Name=\"FilterIncludeNoEnergyCheckBox\"[^>]*Click=\"FilterIncludeNoEnergyCheckBox_Click\"", row);
        Assert.True(At(row, "x:Name=\"FilterKeyClearButton\"") < At(row, "x:Uid=\"FilterEnergyHeader\""));
        Assert.True(At(row, "x:Name=\"FilterIncludeNoEnergyCheckBox\"") < At(row, "x:Uid=\"FilterBpmHeader\""));
        foreach (var (sig, set) in new[] { ("private void FilterEnergyMinBox_ValueChanged", "_searchFilter.SetEnergyMin("),
                     ("private void FilterEnergyMaxBox_ValueChanged", "_searchFilter.SetEnergyMax("),
                     ("private void FilterIncludeNoEnergyCheckBox_Click", "_searchFilter.IncludeNoEnergy = ") })
        {
            string body = Method(Panel, sig);
            Assert.True(At(body, set) < At(body, "OnSearchFilterChanged();"), sig);
        }
    }

    [Fact] // [AC-energy-filter-1] [EDGE-energy-filter-16] [EDGE-energy-filter-17]
    public void Energy_FromNameOnly()
    {
        string state = State;
        string passes = Method(state, "internal bool Passes(");
        Assert.Contains("Matches(bpm, key, EnergyActive ? OptionStatsNaming.EnergyOf(songName) : null)", passes);
        Assert.Equal(1, Count(state, "Matches(bpm, key"));
        Assert.Contains("internal bool Matches(int? bpm, string? key, int? energy)\n", state);
        string ui = Path.Combine(RuntimeTargetTests.RepoRoot(), "ui");
        foreach (var f in Directory.GetFiles(ui, "*.cs"))
            Assert.DoesNotContain("_searchFilter.Matches(", File.ReadAllText(f));
        foreach (var src in new[] { state, Panel })
            foreach (var banned in new[] { "EnergyDetector", "EnergyLibrary", "EnergyRanking", "EnergyCache" })
                Assert.DoesNotContain(banned, src);
        Assert.Contains("_searchFilter.Passes(song.Name", Method(Panel, "private bool PassesSearchFilter("));
    }

    [Fact] // [AC-energy-filter-4] [EDGE-energy-filter-5]
    public void EnergyChip_Rendered()
    {
        string render = Method(Panel, "private void RenderFilterIndicators()");
        Assert.Contains("FilterChipKind.Energy => AppStrings.FilterChipEnergy(_searchFilter.EnergyMin, _searchFilter.EnergyMax)", render);
        Assert.Contains("AppStrings.FilterChipBpm(_searchFilter.BpmMin, _searchFilter.BpmMax, _searchFilter.HalfDoubleTime)", render);
        Assert.Contains("AppStrings.FilterChipKey(chip.Code!)", render);
        Assert.Contains("chip.Kind == FilterChipKind.Key && Camelot.TryParseCode(", render);
        Assert.Contains("FilterChipEnergy(int min, int max) => string.Format(_r.GetString(\"Filter_ChipEnergy\"), min, max)", Src("ui/AppStrings.cs"));
        Assert.Equal("Energy 7–7", string.Format(Resw("en-US")["Filter_ChipEnergy"], 7, 7));
    }

    [Fact] // [AC-energy-filter-5]
    public void Reset_ClearsEnergy_Wired()
    {
        string reset = Method(State, "internal void Reset()");
        Assert.Contains("ResetEnergy();", reset);
        Assert.Contains("IncludeNoEnergy = false;", reset);
    }

    [Fact] // [AC-energy-filter-6]
    public void Energy_NotPersisted()
    {
        string settings = Src("Settings.cs");
        foreach (var name in new[] { "FilterEnergy", "EnergyMin", "EnergyMax", "IncludeNoEnergy" })
            Assert.DoesNotContain(name, settings);
        Assert.DoesNotContain("Settings.", Panel);
        string sync = Method(Panel, "private void SyncFilterUi()");
        Assert.Contains("FilterEnergyMinBox.Value = _searchFilter.EnergyMin", sync);
        Assert.Contains("FilterEnergyMaxBox.Value = _searchFilter.EnergyMax", sync);
        Assert.Contains("FilterIncludeNoEnergyCheckBox.IsChecked = _searchFilter.IncludeNoEnergy", sync);
    }

    private static readonly string[] EnergyKeys =
    {
        "FilterEnergyHeader.Text", "FilterEnergyMinBox.Header", "FilterEnergyMaxBox.Header", "FilterIncludeNoEnergyCheckBox.Content",
        "Filter_ChipEnergy", "Filter_BpmMinName", "Filter_BpmMaxName", "Filter_EnergyMinName", "Filter_EnergyMaxName",
        "Filter_EnergyMinThumb", "Filter_EnergyMaxThumb",
    };

    private static readonly Dictionary<string, string[]> EnergyStrings = new()
    {
        ["en-US"] = new[] { "Energy", "Min", "Max", "Show songs with no energy yet", "Energy {0}–{1}", "Min BPM", "Max BPM", "Min energy", "Max energy", "Minimum energy: {0}", "Maximum energy: {0}" },
        ["de-DE"] = new[] { "Energie", "Min", "Max", "Songs ohne Energie anzeigen", "Energie {0}–{1}", "Min BPM", "Max BPM", "Min Energie", "Max Energie", "Minimale Energie: {0}", "Maximale Energie: {0}" },
        ["es-ES"] = new[] { "Energía", "Mín", "Máx", "Mostrar canciones sin energía aún", "Energía {0}–{1}", "BPM mínimo", "BPM máximo", "Energía mínima", "Energía máxima", "Energía mínima: {0}", "Energía máxima: {0}" },
        ["fr-FR"] = new[] { "Énergie", "Min", "Max", "Afficher les morceaux sans énergie", "Énergie {0}–{1}", "BPM minimum", "BPM maximum", "Énergie minimale", "Énergie maximale", "Énergie minimale : {0}", "Énergie maximale : {0}" },
        ["nl-NL"] = new[] { "Energie", "Min", "Max", "Nummers zonder energie tonen", "Energie {0}–{1}", "Min BPM", "Max BPM", "Min energie", "Max energie", "Minimale energie: {0}", "Maximale energie: {0}" },
        ["sv-SE"] = new[] { "Energi", "Min", "Max", "Visa låtar utan energi än", "Energi {0}–{1}", "Min BPM", "Max BPM", "Min energi", "Max energi", "Lägsta energi: {0}", "Högsta energi: {0}" },
        ["zh-Hans"] = new[] { "能量", "最小", "最大", "显示尚无能量的歌曲", "能量 {0}–{1}", "最小 BPM", "最大 BPM", "最小能量", "最大能量", "最小能量：{0}", "最大能量：{0}" },
    };

    [Fact] // [AC-energy-filter-7] [AC-energy-filter-10] [AC-energy-filter-12]
    public void EnergyStrings_Translations()
    {
        Assert.Equal(7, EnergyStrings.Count);
        Assert.Equal(11, EnergyKeys.Length);
        Assert.All(EnergyStrings.Values, v => Assert.Equal(11, v.Length));
        foreach (var (lang, values) in EnergyStrings)
        {
            var r = Resw(lang);
            for (int i = 0; i < EnergyKeys.Length; i++)
                Assert.Equal(values[i], r[EnergyKeys[i]]);
            Assert.Equal(r["FilterBpmMinBox.Header"], r["FilterEnergyMinBox.Header"]);
            Assert.Equal(r["FilterBpmMaxBox.Header"], r["FilterEnergyMaxBox.Header"]);
        }
        for (int i = 0; i < EnergyKeys.Length; i++)
            Assert.Equal(EnergyStrings["en-US"][i], EnUs[EnergyKeys[i]]);
    }

    [Fact] // [AC-energy-filter-10] [EDGE-energy-filter-22]
    public void MinMaxBoxes_DistinctAccessibleNames()
    {
        string init = Method(Panel, "private void InitSearchFilters()");
        int ready = At(init, "_filtersReady = true;");
        foreach (var (box, name) in new[] { ("FilterBpmMinBox", "Filter_BpmMinName"), ("FilterBpmMaxBox", "Filter_BpmMaxName"),
                     ("FilterEnergyMinBox", "Filter_EnergyMinName"), ("FilterEnergyMaxBox", "Filter_EnergyMaxName") })
        {
            Assert.True(At(init, $"AutomationProperties.SetName({box}, AppStrings.{name});") < ready, box);
            Assert.Contains($"public static string {name} => _r.GetString(\"{name}\");", Src("ui/AppStrings.cs"));
        }
        foreach (var sig in new[] { "private void SyncFilterUi()", "private void FilterBpmMinBox_ValueChanged", "private void FilterBpmMaxBox_ValueChanged",
                     "private void FilterEnergyMinBox_ValueChanged", "private void FilterEnergyMaxBox_ValueChanged" })
            Assert.DoesNotContain("AutomationProperties.SetName(", Method(Panel, sig));
        foreach (var lang in EnergyStrings.Keys)
        {
            var r = Resw(lang);
            var names = new[] { r["Filter_BpmMinName"], r["Filter_BpmMaxName"], r["Filter_EnergyMinName"], r["Filter_EnergyMaxName"] };
            Assert.Equal(4, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var (name, box, section) in new[] {
                         (names[0], r["FilterBpmMinBox.Header"], r["FilterBpmHeader.Text"]), (names[1], r["FilterBpmMaxBox.Header"], r["FilterBpmHeader.Text"]),
                         (names[2], r["FilterEnergyMinBox.Header"], r["FilterEnergyHeader.Text"]), (names[3], r["FilterEnergyMaxBox.Header"], r["FilterEnergyHeader.Text"]) })
            {
                Assert.True(name.Contains(box, StringComparison.OrdinalIgnoreCase), $"{lang}: {name} / {box}");
                Assert.True(name.Contains(section, StringComparison.OrdinalIgnoreCase), $"{lang}: {name} / {section}");
            }
        }
        var en = Resw("en-US");
        Assert.Equal(new[] { "Min BPM", "Max BPM", "Min energy", "Max energy" },
            new[] { en["Filter_BpmMinName"], en["Filter_BpmMaxName"], en["Filter_EnergyMinName"], en["Filter_EnergyMaxName"] });
        string row = Row1();
        Assert.Matches("x:Name=\"FilterBpmMinBox\"[^>]*Header=\"Min\"", row);
        Assert.Matches("x:Name=\"FilterBpmMaxBox\"[^>]*Header=\"Max\"", row);
        Assert.Matches("x:Name=\"FilterEnergyMinBox\"[^>]*Header=\"Min\"", row);
        Assert.Matches("x:Name=\"FilterEnergyMaxBox\"[^>]*Header=\"Max\"", row);
    }

    [Fact] // [AC-energy-filter-8] [EDGE-energy-filter-19]
    public void EnergyTagChanges_ReloadTree()
    {
        Assert.Contains("if (IsFilterActive) LoadPlaylists(SearchTextBox.Text.Trim());", Src("ui/MainWindow.Stats.cs"));
        Assert.Contains("IsFilterActive ? null : RenameSongNode(", Src("ui/MainWindow.cs"));
        string core = Src("ui/MainWindowCore.cs");
        Assert.Contains("_searchFilter.IsActive", core[At(core, "private bool IsFilterActive")..][..200]);
        Assert.Contains("EnergyActive", State[At(State, "internal bool IsActive")..][..120]);
    }

    [Fact] // [AC-energy-filter-9] [EDGE-energy-filter-10]
    public void Readme_DescribesEnergyFilter()
    {
        string readme = N(Src("README.md"));
        int section = At(readme, "\nSearch filters"), next = At(readme, "\nTable Pictures");
        int phrase = At(readme, "The energy filter reads the [E#] tag in a song's name");
        Assert.True(section < phrase && phrase < next);
        Assert.Contains("are hidden while a BPM or key filter is on, unless you tick \"Show songs with no BPM/key yet\"", readme);
        Assert.DoesNotContain("hidden while a filter is on", readme);
        int layout = At(readme, "The panel shows Key, Energy and BPM side by side");
        Assert.True(section < layout && layout < At(readme, "Drag the BPM range slider (or type Min and Max)"));
        int slider = At(readme, "Drag the Energy range slider (or type Min and Max, 1 to 10)");
        Assert.True(section < slider && slider < next);
        Assert.DoesNotContain("Set the Energy Min and Max", readme);
    }

    [Fact] // [EDGE-energy-filter-7] [EDGE-energy-filter-8]
    public void EnergyNumberBox_NaNRevertsAndRounds()
    {
        foreach (var (sig, set) in new[] { ("private void FilterEnergyMinBox_ValueChanged", "_searchFilter.SetEnergyMin("),
                     ("private void FilterEnergyMaxBox_ValueChanged", "_searchFilter.SetEnergyMax(") })
        {
            string body = Method(Panel, sig);
            Assert.True(At(body, "if (double.IsNaN(sender.Value)) { SyncFilterUi(); return; }") < At(body, set), sig);
            Assert.Contains("(int)Math.Round(sender.Value)", body);
        }
    }

    [Fact] // [EDGE-energy-filter-15] [EDGE-energy-filter-20]
    public void EnergyRidesExistingActiveConsumers()
    {
        string core = Src("ui/MainWindowCore.cs");
        Assert.Contains("bool anyFilter = filter.Length > 0 || _searchFilter.IsActive;", Method(core, "private void LoadPlaylists(string filter, string? forceExpandedPlaylistName)"));
        Assert.Contains("IsFilterActive", Method(core, "AddNewPlaylistNode("));
        Assert.DoesNotContain("EnergyActive", core);
        string move = Src("ui/MainWindow.ContextMenu.cs");
        Assert.True(At(move, "SongMove.CountHiddenBySearch(") < At(move, "song => PassesSearchFilter(song, Playlist.GetScdPath(song), modRoot)"));
    }

    // ---- Energy slider and Key | Energy | BPM layout ----

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static XElement Named(XDocument d, string name) => d.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
    private static string? Id(XElement e) => (string?)e.Attribute(X + "Name") ?? (string?)e.Attribute(X + "Uid");

    [Fact] // [AC-energy-filter-11] [EDGE-energy-filter-23]
    public void EnergySlider_CommitsOnRelease()
    {
        string init = Method(Panel, "private void InitSearchFilters()");
        int at = At(init, "BpmRangeHost.Child = _bpmRange;");
        foreach (var line in new[] { "_energyRange = new RangeSlider(SearchFilterState.EnergyFloor, SearchFilterState.EnergyCeiling);",
                     "_energyRange.RangeChanging += OnEnergyRangeChanging;", "_energyRange.RangeChanged += OnEnergyRangeChanged;", "EnergyRangeHost.Child = _energyRange;" })
            at = At(init, line, at + 1);
        Assert.Equal(2, Count(Panel, "new RangeSlider("));
        string changing = Method(Panel, "private void OnEnergyRangeChanging");
        Assert.True(At(changing, "_syncingFilterUi = true;") < At(changing, "FilterEnergyMinBox.Value = lower;"));
        Assert.Contains("FilterEnergyMaxBox.Value = upper;", changing);
        Assert.Contains("finally { _syncingFilterUi = false; }", changing);
        foreach (var banned in new[] { "_searchFilter.Set", "OnSearchFilterChanged", "ScheduleSearchRefresh", "FilterBpm", "_bpmRange" })
            Assert.DoesNotContain(banned, changing);
        string changed = Method(Panel, "private void OnEnergyRangeChanged");
        Assert.True(At(changed, "_searchFilter.SetEnergyMin(lower);") < At(changed, "_searchFilter.SetEnergyMax(upper);"));
        Assert.True(At(changed, "_searchFilter.SetEnergyMax(upper);") < At(changed, "OnSearchFilterChanged();"));
        Assert.DoesNotContain("SetBpm", changed);
        Assert.DoesNotContain("Energy", Method(Panel, "private void OnBpmRangeChanging"));
        Assert.DoesNotContain("Energy", Method(Panel, "private void OnBpmRangeChanged"));
    }

    [Fact] // [AC-energy-filter-11] [EDGE-energy-filter-24] [EDGE-energy-filter-26]
    public void EnergySlider_FollowsState()
    {
        string sync = Method(Panel, "private void SyncFilterUi()");
        int set = At(sync, "_energyRange?.SetRange(_searchFilter.EnergyMin, _searchFilter.EnergyMax);");
        Assert.True(At(sync, "_syncingFilterUi = true;") < set && set < At(sync, "finally { _syncingFilterUi = false; }"));
        Assert.Contains("SyncFilterUi();", Method(Panel, "private void OnSearchFilterChanged("));
        foreach (var sig in new[] { "private void FilterEnergyMinBox_ValueChanged", "private void FilterEnergyMaxBox_ValueChanged",
                     "private void FilterResetButton_Click", "private void OnFilterChipClick" })
            Assert.Contains("OnSearchFilterChanged();", Method(Panel, sig));
        Assert.Contains("Upper = Math.Clamp(upper, Lower, _max);", Src("ui/RangeSlider.cs"));
    }

    [Fact] // [AC-energy-filter-12]
    public void EnergyThumbNames_CarryValue()
    {
        Assert.Contains("_energyRange?.SetThumbNames(AppStrings.FilterEnergyMinThumb(_searchFilter.EnergyMin), AppStrings.FilterEnergyMaxThumb(_searchFilter.EnergyMax));",
            Method(Panel, "private void SyncFilterUi()"));
        string changing = Method(Panel, "private void OnEnergyRangeChanging");
        Assert.Contains("_energyRange?.SetThumbNames(AppStrings.FilterEnergyMinThumb(lower), AppStrings.FilterEnergyMaxThumb(upper));", changing);
        string app = Src("ui/AppStrings.cs");
        Assert.Contains("public static string FilterEnergyMinThumb(int value) => string.Format(_r.GetString(\"Filter_EnergyMinThumb\"), value);", app);
        Assert.Contains("public static string FilterEnergyMaxThumb(int value) => string.Format(_r.GetString(\"Filter_EnergyMaxThumb\"), value);", app);
        var en = Resw("en-US");
        Assert.Equal("Minimum energy: 3", string.Format(en["Filter_EnergyMinThumb"], 3));
        Assert.Equal("Maximum energy: 8", string.Format(en["Filter_EnergyMaxThumb"], 8));
        foreach (var lang in EnergyStrings.Keys)
        {
            var r = Resw(lang);
            foreach (var k in new[] { "Filter_EnergyMinThumb", "Filter_EnergyMaxThumb" })
            {
                Assert.True(r[k].Contains(r["FilterEnergyHeader.Text"], StringComparison.OrdinalIgnoreCase), $"{lang}: {k}");
                Assert.Equal("{0}", Placeholders(r[k]));
            }
            Assert.Equal(4, new[] { r["Filter_EnergyMinThumb"], r["Filter_EnergyMaxThumb"], r["Filter_MinThumb"], r["Filter_MaxThumb"] }.Distinct().Count());
        }
        Assert.DoesNotContain("FilterMinThumb(", changing);
        Assert.DoesNotContain("FilterEnergyMinThumb(", Method(Panel, "private void OnBpmRangeChanging"));
    }

    [Fact] // [AC-energy-filter-13] [EDGE-energy-filter-27]
    public void FilterPanel_KeyEnergyBpmLayout()
    {
        var d = XDocument.Parse(Xaml);
        var panel = Named(d, "FilterPanel");
        var scroller = Assert.Single(panel.Elements());
        Assert.Equal(Ns + "ScrollViewer", scroller.Name);
        Assert.Equal("FilterPanelScroller", (string?)scroller.Attribute(X + "Name"));
        var grid = Assert.Single(scroller.Elements());
        Assert.Equal(Ns + "Grid", grid.Name);
        Assert.Equal("24", (string?)grid.Attribute("ColumnSpacing"));
        Assert.Null(grid.Element(Ns + "Grid.RowDefinitions"));
        var cols = grid.Element(Ns + "Grid.ColumnDefinitions")!.Elements(Ns + "ColumnDefinition").ToList();
        Assert.Equal(3, cols.Count);
        Assert.Equal(new[] { "Auto", "Auto", "*" }, cols.Select(c => (string?)c.Attribute("Width")));
        Assert.Equal(new string?[] { null, null, "420" }, cols.Select(c => (string?)c.Attribute("MaxWidth")));
        var sections = grid.Elements().Where(e => e.Name != Ns + "Grid.ColumnDefinitions").ToList();
        Assert.Equal(3, sections.Count);
        Assert.All(sections, e => Assert.Equal(Ns + "StackPanel", e.Name));
        Assert.Equal(new[] { "0", "1", "2" }, sections.Select(e => (string?)e.Attribute("Grid.Column")));
        Assert.All(sections, e => Assert.Equal("6", (string?)e.Attribute("Spacing")));
        string[][] expected =
        {
            new[] { "FilterKeyHeader", "KeyWheelHost", "FilterKeyClearButton" },
            new[] { "FilterEnergyHeader", "EnergyRangeHost", "FilterEnergyMinBox", "FilterEnergyMaxBox", "FilterIncludeNoEnergyCheckBox" },
            new[] { "FilterBpmHeader", "BpmRangeHost", "FilterBpmMinBox", "FilterBpmMaxBox", "FilterHalfDoubleCheckBox", "FilterIncludeUnanalysedCheckBox", "FilterResetButton" },
        };
        for (int i = 0; i < 3; i++)
            Assert.Equal(expected[i], sections[i].Descendants().Select(Id).Where(n => n != null));
        Assert.Equal("FilterResetButton", (string?)sections[2].Elements().Last().Attribute(X + "Name"));
        var host = Named(d, "EnergyRangeHost");
        Assert.Equal(Ns + "Border", host.Name);
        Assert.Single(host.Attributes());
    }

    [Fact] // [AC-energy-filter-13] [EDGE-energy-filter-29]
    public void FilterPanel_TabOrderFollowsLayout()
    {
        string row = Row1();
        int last = -1;
        foreach (var name in new[] { "FilterKeyClearButton", "EnergyRangeHost", "FilterEnergyMinBox", "FilterEnergyMaxBox", "FilterIncludeNoEnergyCheckBox",
                     "BpmRangeHost", "FilterBpmMinBox", "FilterBpmMaxBox", "FilterHalfDoubleCheckBox", "FilterIncludeUnanalysedCheckBox", "FilterResetButton" })
        {
            int at = At(row, $"x:Name=\"{name}\"");
            Assert.True(at > last, name);
            last = at;
        }
        Assert.DoesNotContain("TabIndex", row);
        Assert.DoesNotContain("IsTabStop", row);
        var d = XDocument.Parse(Xaml);
        Assert.Contains(Named(d, "FilterPanelScroller").Ancestors(), a => (string?)a.Attribute(X + "Name") == "FilterPanel");
        Assert.Contains(Named(d, "FilterPanel").Ancestors(), a => (string?)a.Attribute(X + "Name") == "SearchArea");
    }

    [Fact] // [AC-energy-filter-14] [EDGE-energy-filter-27]
    public void FilterPanel_ScrollsSidewaysWhenNarrow()
    {
        string row = Row1();
        Assert.Matches("<ScrollViewer x:Name=\"FilterPanelScroller\" HorizontalScrollMode=\"Enabled\" HorizontalScrollBarVisibility=\"Auto\"\\s+VerticalScrollMode=\"Disabled\" VerticalScrollBarVisibility=\"Disabled\">", row);
        Assert.Equal(2, Count(row, "<ScrollViewer"));
        var d = XDocument.Parse(Xaml);
        var scroller = Named(d, "FilterPanelScroller");
        var grid = scroller.Element(Ns + "Grid")!;
        var sized = new List<XElement> { Named(d, "FilterPanel"), scroller };
        sized.AddRange(grid.Elements(Ns + "StackPanel"));
        foreach (var e in sized)
            foreach (var a in new[] { "Width", "MinWidth", "MaxWidth" })
                Assert.Null(e.Attribute(a));
        foreach (var a in new[] { "Width", "MinWidth", "MaxWidth", "HorizontalAlignment" })
            Assert.Null(grid.Attribute(a));   // the BPM * column needs the Grid to stretch
        Assert.Matches("x:Name=\"FilterEnergyMinBox\"[^>]*Width=\"110\"", row);
        Assert.Matches("x:Name=\"FilterEnergyMaxBox\"[^>]*Width=\"110\"", row);
    }

    [Fact] // [EDGE-energy-filter-28]
    public void RangeSlider_TouchDragNotPanned()
    {
        string src = Src("ui/RangeSlider.cs");
        Assert.Contains("ManipulationMode = ManipulationModes.TranslateX;", Method(src, "internal RangeSlider(int minimum, int maximum)"));
        Assert.DoesNotContain("ManipulationModes.System", src);
    }
}
