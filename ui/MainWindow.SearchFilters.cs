using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Pickles_Playlist_Editor.Utils;
using System;
using System.IO;
using Windows.System;

namespace Pickles_Playlist_Editor
{
    // The search box's BPM/energy/key filter panel. Session only; nothing is saved.
    public sealed partial class MainWindow
    {
        private readonly SearchFilterState _searchFilter = new();
        private RangeSlider? _bpmRange;
        private RangeSlider? _energyRange;
        private CamelotWheel? _keyWheel;
        private bool _filtersReady;
        private bool _syncingFilterUi;
        // By id: a missed mouse release clears on the next click; a keyboard focus move closes regardless.
        private readonly System.Collections.Generic.HashSet<uint> _pointersDown = new();
        private bool _closeFilterPanelPending;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _collapseTimer;

        private static readonly Func<DependencyObject, DependencyObject?> s_parent =
            SearchFocus.WithLogicalFallback<DependencyObject>(VisualTreeHelper.GetParent, d => (d as FrameworkElement)?.Parent);

        private void InitSearchFilters()
        {
            _bpmRange = new RangeSlider(SearchFilterState.BpmFloor, SearchFilterState.BpmCeiling);
            _bpmRange.RangeChanging += OnBpmRangeChanging;
            _bpmRange.RangeChanged += OnBpmRangeChanged;
            BpmRangeHost.Child = _bpmRange;

            _energyRange = new RangeSlider(SearchFilterState.EnergyFloor, SearchFilterState.EnergyCeiling);
            _energyRange.RangeChanging += OnEnergyRangeChanging;
            _energyRange.RangeChanged += OnEnergyRangeChanged;
            EnergyRangeHost.Child = _energyRange;

            _keyWheel = new CamelotWheel();
            _keyWheel.KeyClicked += OnWheelKeyClicked;
            KeyWheelHost.Child = _keyWheel;

            // Two Min/Max pairs: give each box its own screen-reader name.
            AutomationProperties.SetName(FilterBpmMinBox, AppStrings.Filter_BpmMinName);
            AutomationProperties.SetName(FilterBpmMaxBox, AppStrings.Filter_BpmMaxName);
            AutomationProperties.SetName(FilterEnergyMinBox, AppStrings.Filter_EnergyMinName);
            AutomationProperties.SetName(FilterEnergyMaxBox, AppStrings.Filter_EnergyMaxName);

            // A click in a box that already has focus raises no GotFocus (e.g. reopening after Esc).
            SearchTextBox.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SearchTextBox_PointerPressedAlways), true);
            SearchArea.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(SearchArea_KeyDown), true); // NumberBox may handle Esc
            SearchArea.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SearchArea_PointerReleasedAlways), true);
            // A pending close runs 500 ms after the last release, so both clicks of a double-click land first.
            _collapseTimer = _uiDispatcherQueue.CreateTimer();
            _collapseTimer.Interval = TimeSpan.FromMilliseconds(500);
            _collapseTimer.IsRepeating = false;
            _collapseTimer.Tick += (_, _) => { _closeFilterPanelPending = false; CloseFilterPanelIfFocusLeft(); };
            if (Content is UIElement root)
            {
                // Closing mid-click would shift the tree under the cursor, so a close waits for the release.
                root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => { _pointersDown.Add(e.Pointer.PointerId); _collapseTimer.Stop(); }), true);
                root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => OnRootPointerUp(e.Pointer.PointerId)), true);
                root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, e) => OnRootPointerUp(e.Pointer.PointerId)), true);
            }

            SyncFilterUi();
            RenderFilterIndicators();
            _filtersReady = true;
        }

        private void OnSearchFilterChanged(bool expandMatches = true)
        {
            SyncFilterUi();
            RenderFilterIndicators();
            ScheduleSearchRefresh(expandMatches);
        }

        private void SyncFilterUi()
        {
            _syncingFilterUi = true;
            try
            {
                _bpmRange?.SetRange(_searchFilter.BpmMin, _searchFilter.BpmMax);
                _bpmRange?.SetThumbNames(AppStrings.FilterMinThumb(_searchFilter.BpmMin), AppStrings.FilterMaxThumb(_searchFilter.BpmMax));
                FilterBpmMinBox.Value = _searchFilter.BpmMin;
                FilterBpmMaxBox.Value = _searchFilter.BpmMax;
                FilterHalfDoubleCheckBox.IsChecked = _searchFilter.HalfDoubleTime;
                FilterIncludeUnanalysedCheckBox.IsChecked = _searchFilter.IncludeUnanalysed;
                _energyRange?.SetRange(_searchFilter.EnergyMin, _searchFilter.EnergyMax);
                _energyRange?.SetThumbNames(AppStrings.FilterEnergyMinThumb(_searchFilter.EnergyMin), AppStrings.FilterEnergyMaxThumb(_searchFilter.EnergyMax));
                FilterEnergyMinBox.Value = _searchFilter.EnergyMin;
                FilterEnergyMaxBox.Value = _searchFilter.EnergyMax;
                FilterIncludeNoEnergyCheckBox.IsChecked = _searchFilter.IncludeNoEnergy;
                _keyWheel?.SetSelection(_searchFilter.Keys, _searchFilter.PickedKey);
            }
            finally { _syncingFilterUi = false; }
        }

        // Opening or closing never rebuilds the tree.
        private void SetFilterPanelOpen(bool open)
        {
            var visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (FilterPanel.Visibility == visibility) return;
            FilterPanel.Visibility = visibility;
            RenderFilterIndicators();
        }

        // Programmatic focus (dialog/flyout restore, Esc) doesn't open it; a click or Tab does.
        private void SearchTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady) return;
            if (SearchTextBox.FocusState is FocusState.Pointer or FocusState.Keyboard) SetFilterPanelOpen(true);
        }

        private void SearchTextBox_PointerPressedAlways(object sender, PointerRoutedEventArgs e)
        {
            if (!_filtersReady) return;
            SetFilterPanelOpen(true);
        }

        // Checked after the focus move lands. No focused element (a click on the wheel or track) keeps it open.
        private void SearchArea_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady) return;
            _uiDispatcherQueue.TryEnqueue(CloseFilterPanelIfFocusLeft);
        }

        private void OnRootPointerUp(uint pointerId)
        {
            _pointersDown.Remove(pointerId);
            if (_pointersDown.Count == 0 && _closeFilterPanelPending) { _collapseTimer?.Stop(); _collapseTimer?.Start(); }
        }

        // A click on a non-focusable part (wheel, panel background) can hand focus to the window's root
        // container; pull it back to the search box so Esc and Tab keep working.
        private void SearchArea_PointerReleasedAlways(object sender, PointerRoutedEventArgs e)
        {
            if (!_filtersReady) return;
            _uiDispatcherQueue.TryEnqueue(() =>
            {
                if (FilterPanel.Visibility != Visibility.Visible || SearchArea.XamlRoot == null) return;
                var focused = FocusManager.GetFocusedElement(SearchArea.XamlRoot) as DependencyObject;
                if (!SearchFocus.IsWithin(focused, (DependencyObject)SearchArea, s_parent) && !(focused != null && InOpenNonDialogPopup(focused)))
                    SearchTextBox.Focus(FocusState.Programmatic);
            });
        }

        private void CloseFilterPanelIfFocusLeft()
        {
            _closeFilterPanelPending = false;
            if (SearchArea.XamlRoot == null || FilterPanel.Visibility != Visibility.Visible) return;
            var focused = FocusManager.GetFocusedElement(SearchArea.XamlRoot) as DependencyObject;
            var area = (DependencyObject)SearchArea;
            // A container around the search area (the window root after a wheel click) counts as inside.
            bool insideArea = focused != null && (SearchFocus.IsWithin(focused, area, s_parent) || SearchFocus.IsWithin(area, focused, s_parent));
            bool insidePopup = focused != null && InOpenNonDialogPopup(focused);
            bool keyboardFocus = (focused as Control)?.FocusState == FocusState.Keyboard;
            switch (SearchFocus.Decide(focused != null, insideArea, insidePopup, _pointersDown.Count > 0, keyboardFocus))
            {
                case PanelCloseDecision.Defer: _closeFilterPanelPending = true; break;
                case PanelCloseDecision.Close: _closeFilterPanelPending = false; SetFilterPanelOpen(false); break;
                default: _closeFilterPanelPending = false; break;
            }
        }

        // E.g. the text box's right-click menu: focus is there only for a moment.
        private bool InOpenNonDialogPopup(DependencyObject focused)
        {
            foreach (var popup in OpenPopups())
                if (popup.Child is { } child and not ContentDialog && SearchFocus.IsWithin(focused, (DependencyObject)child, s_parent)) return true;
            return false;
        }

        private void SearchArea_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (!_filtersReady || e.Key != VirtualKey.Escape || FilterPanel.Visibility != Visibility.Visible) return;
            var focused = SearchArea.XamlRoot == null ? null : FocusManager.GetFocusedElement(SearchArea.XamlRoot) as DependencyObject;
            // Focus the box before collapsing, so WinUI doesn't move focus out of the collapsing panel itself.
            if (SearchFocus.IsWithin(focused, (DependencyObject)FilterPanel, s_parent)) SearchTextBox.Focus(FocusState.Programmatic);
            SetFilterPanelOpen(false);
            e.Handled = true;
        }

        // Live during a drag: only the boxes and thumb names follow; the filter commits on release.
        private void OnBpmRangeChanging(int lower, int upper)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _syncingFilterUi = true;
            try
            {
                FilterBpmMinBox.Value = lower;
                FilterBpmMaxBox.Value = upper;
                _bpmRange?.SetThumbNames(AppStrings.FilterMinThumb(lower), AppStrings.FilterMaxThumb(upper));
            }
            finally { _syncingFilterUi = false; }
        }

        private void OnBpmRangeChanged(int lower, int upper)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.SetBpmMin(lower);
            _searchFilter.SetBpmMax(upper);
            OnSearchFilterChanged();
        }

        private void OnEnergyRangeChanging(int lower, int upper)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _syncingFilterUi = true;
            try
            {
                FilterEnergyMinBox.Value = lower;
                FilterEnergyMaxBox.Value = upper;
                _energyRange?.SetThumbNames(AppStrings.FilterEnergyMinThumb(lower), AppStrings.FilterEnergyMaxThumb(upper));
            }
            finally { _syncingFilterUi = false; }
        }

        private void OnEnergyRangeChanged(int lower, int upper)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.SetEnergyMin(lower);
            _searchFilter.SetEnergyMax(upper);
            OnSearchFilterChanged();
        }

        private void FilterBpmMinBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            if (double.IsNaN(sender.Value)) { SyncFilterUi(); return; }
            _searchFilter.SetBpmMin((int)Math.Round(sender.Value));
            OnSearchFilterChanged();
        }

        private void FilterBpmMaxBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            if (double.IsNaN(sender.Value)) { SyncFilterUi(); return; }
            _searchFilter.SetBpmMax((int)Math.Round(sender.Value));
            OnSearchFilterChanged();
        }

        private void FilterHalfDoubleCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.HalfDoubleTime = FilterHalfDoubleCheckBox.IsChecked == true;
            OnSearchFilterChanged();
        }

        private void FilterIncludeUnanalysedCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.IncludeUnanalysed = FilterIncludeUnanalysedCheckBox.IsChecked == true;
            OnSearchFilterChanged();
        }

        private void FilterEnergyMinBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            if (double.IsNaN(sender.Value)) { SyncFilterUi(); return; }
            _searchFilter.SetEnergyMin((int)Math.Round(sender.Value));
            OnSearchFilterChanged();
        }

        private void FilterEnergyMaxBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            if (double.IsNaN(sender.Value)) { SyncFilterUi(); return; }
            _searchFilter.SetEnergyMax((int)Math.Round(sender.Value));
            OnSearchFilterChanged();
        }

        private void FilterIncludeNoEnergyCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.IncludeNoEnergy = FilterIncludeNoEnergyCheckBox.IsChecked == true;
            OnSearchFilterChanged();
        }

        // A click picks the key and its compatible keys; the picked key again clears.
        private void OnWheelKeyClicked(string code)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.PickKey(code);
            OnSearchFilterChanged();
        }

        private void FilterKeyClearButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.ClearKeys();
            OnSearchFilterChanged();
        }

        private void FilterResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.Reset();
            OnSearchFilterChanged();
        }

        // Chips show only while the panel is closed.
        private void RenderFilterIndicators()
        {
            bool show = _searchFilter.IsActive && FilterPanel.Visibility != Visibility.Visible;
            FilterChipsScroller.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            FilterChipsPanel.Children.Clear();
            if (!show) return;

            foreach (var chip in _searchFilter.Chips())
            {
                string text = chip.Kind switch
                {
                    FilterChipKind.Bpm => AppStrings.FilterChipBpm(_searchFilter.BpmMin, _searchFilter.BpmMax, _searchFilter.HalfDoubleTime),
                    FilterChipKind.Energy => AppStrings.FilterChipEnergy(_searchFilter.EnergyMin, _searchFilter.EnergyMax),
                    _ => AppStrings.FilterChipKey(chip.Code!),
                };
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
                content.Children.Add(new FontIcon { Glyph = "\uE711", FontSize = 10, VerticalAlignment = VerticalAlignment.Center });
                // No focus on click, so removing a chip doesn't pull focus or reopen the panel.
                var button = new Button { Content = content, Tag = chip, Padding = new Thickness(8, 2, 8, 2), AllowFocusOnInteraction = false };
                if (chip.Kind == FilterChipKind.Key && Camelot.TryParseCode(chip.Code, out int n, out bool minor)
                    && Camelot.Background(n, minor) is { } colour)
                {
                    button.Background = new SolidColorBrush(colour);
                    button.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black);
                }
                string remove = AppStrings.FilterChipRemove(text);
                ToolTipService.SetToolTip(button, remove);
                AutomationProperties.SetName(button, remove);
                button.Click += OnFilterChipClick;
                FilterChipsPanel.Children.Add(button);
            }
        }

        private void OnFilterChipClick(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            if (sender is not Button { Tag: FilterChip chip } button) return;
            int index = FilterChipsPanel.Children.IndexOf(button);
            bool hadFocus = button.FocusState != FocusState.Unfocused;
            _searchFilter.Remove(chip);
            OnSearchFilterChanged();
            if (!hadFocus) return;
            // Keyboard removal: focus the next chip, else the tree (the search box would reopen the panel).
            if (FilterChipsPanel.Children.Count > 0 && FilterChipsPanel.Children[Math.Min(index, FilterChipsPanel.Children.Count - 1)] is Control next)
                next.Focus(FocusState.Programmatic);
            else
                PlaylistTreeView.Focus(FocusState.Programmatic);
        }

        /// <summary>Cache-only and cheap: no lookups at all while no panel filter is on.</summary>
        private bool PassesSearchFilter(Option song, string? scd, string? modRoot)
        {
            if (!_searchFilter.IsActive) return true;
            int? bpm = null;
            string? key = null;
            if (modRoot != null && !string.IsNullOrEmpty(scd))
            {
                string full = Path.Combine(modRoot, scd);
                bpm = BPMDetector.TryGetCachedBpmAt(full);
                key = KeyDetector.TryGetCachedKeyAt(full);
            }
            return _searchFilter.Passes(song.Name, bpm, key);
        }
    }
}
