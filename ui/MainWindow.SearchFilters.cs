using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Pickles_Playlist_Editor.Utils;
using System;
using System.IO;

namespace Pickles_Playlist_Editor
{
    // The search box's BPM/key filter panel. State is per session; only the panel's open state is saved.
    public sealed partial class MainWindow
    {
        private readonly SearchFilterState _searchFilter = new();
        private RangeSlider? _bpmRange;
        private CamelotWheel? _keyWheel;
        private bool _filtersReady;
        private bool _syncingFilterUi;

        private void InitSearchFilters()
        {
            _bpmRange = new RangeSlider(SearchFilterState.BpmFloor, SearchFilterState.BpmCeiling);
            _bpmRange.RangeChanging += OnBpmRangeChanging;
            _bpmRange.RangeChanged += OnBpmRangeChanged;
            BpmRangeHost.Child = _bpmRange;

            _keyWheel = new CamelotWheel();
            _keyWheel.KeyToggled += OnWheelKeyToggled;
            KeyWheelHost.Child = _keyWheel;

            foreach (var code in Camelot.AllCodes)
                FilterCompatibleComboBox.Items.Add($"{code} ({Camelot.KeyName(code)})");

            ToolTipService.SetToolTip(FilterToggleButton, AppStrings.Filter_ToggleTooltip);
            AutomationProperties.SetName(FilterToggleButton, AppStrings.Filter_ToggleTooltip);

            FilterToggleButton.IsChecked = Settings.SearchFilterPanelOpen;
            FilterPanel.Visibility = FilterToggleButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            SyncFilterUi();
            RenderFilterIndicators();
            _filtersReady = true;
        }

        private void OnSearchFilterChanged()
        {
            SyncFilterUi();
            RenderFilterIndicators();
            ScheduleSearchRefresh();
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
                _keyWheel?.SetSelection(_searchFilter.Keys);
            }
            finally { _syncingFilterUi = false; }
        }

        private void FilterToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady) return;
            bool open = FilterToggleButton.IsChecked == true;
            FilterPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Settings.SearchFilterPanelOpen = open;
            RenderFilterIndicators();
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

        private void OnWheelKeyToggled(string code)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            _searchFilter.ToggleKey(code);
            OnSearchFilterChanged();
        }

        // Applies on commit only: arrow keys on the closed combo just change the shown item.
        private void FilterCompatibleComboBox_DropDownClosed(object sender, object e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            if (FilterCompatibleComboBox.SelectedIndex >= 0) ApplyCompatiblePick();
        }

        private void FilterCompatibleComboBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!_filtersReady || _syncingFilterUi) return;
            if (FilterCompatibleComboBox.IsDropDownOpen || !ReferenceEquals(e.OriginalSource, FilterCompatibleComboBox)) return;
            _syncingFilterUi = true;
            try { FilterCompatibleComboBox.SelectedIndex = -1; }
            finally { _syncingFilterUi = false; }
        }

        private void ApplyCompatiblePick()
        {
            int i = FilterCompatibleComboBox.SelectedIndex;
            if (i < 0 || i >= Camelot.AllCodes.Count) return;
            _searchFilter.SetKeys(Camelot.Compatible(Camelot.AllCodes[i]));
            OnSearchFilterChanged();
            _uiDispatcherQueue.TryEnqueue(() =>
            {
                _syncingFilterUi = true;
                try { FilterCompatibleComboBox.SelectedIndex = -1; }
                finally { _syncingFilterUi = false; }
            });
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

        // Chips and the dot show only while the panel is closed.
        private void RenderFilterIndicators()
        {
            bool show = _searchFilter.IsActive && FilterToggleButton.IsChecked != true;
            FilterChipsScroller.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            FilterActiveDot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            FilterChipsPanel.Children.Clear();
            if (!show) return;

            foreach (var chip in _searchFilter.Chips())
            {
                string text = chip.Kind == FilterChipKind.Bpm
                    ? AppStrings.FilterChipBpm(_searchFilter.BpmMin, _searchFilter.BpmMax, _searchFilter.HalfDoubleTime)
                    : chip.Code!;
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
                content.Children.Add(new FontIcon { Glyph = "\uE711", FontSize = 10, VerticalAlignment = VerticalAlignment.Center });
                var button = new Button { Content = content, Tag = chip, Padding = new Thickness(8, 2, 8, 2) };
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
            if (sender is Button { Tag: FilterChip chip }) _searchFilter.Remove(chip);
            OnSearchFilterChanged();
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
