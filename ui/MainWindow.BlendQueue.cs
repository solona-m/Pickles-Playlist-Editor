using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using NameError = Pickles_Playlist_Editor.Utils.Blend.BlendNameError;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Pickles_Playlist_Editor
{
    // The Blend pane: a queue filled from the tree's "Add to blend", the mix options, and Blend.
    public sealed partial class MainWindow
    {
        private static readonly int[] BarChoices = { 8, 16, 32, 64 };
        private const int DefaultBars = 32;

        private readonly BlendQueue _blendQueue = new();
        private MenuFlyoutItem _addToBlendMenuItem = null!;
        private bool _blendPaneReady;   // pane events fire during InitializeComponent
        private string? _blendAutoName; // the last default put in the name box
        private bool _blendTooLong;     // the last estimate, for the gate
        private int _blendPlayable;     // queued rows whose file is there
        private bool _syncingBlendToggle;
        private BlendQueueItem? _blendRowTarget;
        private FrameworkElement? _blendRowAnchor; // the right-clicked row, for the stems panel
        private List<(Playlist playlist, Option option)>? _blendDragTargets; // what this tree drag would add, resolved on first hover
        private List<(Playlist playlist, Option option)>? _pendingBlendDrop; // set by the pane's Drop, used once the drag completes

        private bool IsTreeDragActive => _dragInProgress && _draggedContents.Count > 0;

        public ObservableCollection<BlendQueueItem> BlendQueueItems => _blendQueue.Items;

        private void InitBlendPane()
        {
            foreach (int bars in BarChoices) BlendBarsBox.Items.Add(new ComboBoxItem { Content = AppStrings.BlendBars(bars), Tag = bars });
            BlendBarsBox.SelectedIndex = Array.IndexOf(BarChoices, DefaultBars);
            AutomationProperties.SetName(BlendQueueList, AppStrings.BlendQueue_ListName);
            AutomationProperties.SetName(BlendPaneCloseButton, AppStrings.BlendPane_Close);
            ToolTipService.SetToolTip(BlendPaneCloseButton, AppStrings.BlendPane_Close);
            ToolTipService.SetToolTip(BlendDrumsFirstCheckBox, AppStrings.BlendDrumsFirst_Tip);
            InitBlendStems();
            InitBlendStemMoves();
            _blendQueue.Changed += RefreshBlendPane;
            // Always queued, even from the UI thread, so a move and its rollback arrive in order.
            SongFileMoves.Moved += (from, to) => _uiDispatcherQueue.TryEnqueue(() => _blendQueue.Remap(from, to));
            BlendPaneDropArea.AddHandler(UIElement.DragOverEvent, new DragEventHandler(BlendPane_DragOver), true);
            BlendPaneDropArea.AddHandler(UIElement.DropEvent, new DragEventHandler(BlendPane_Drop), true);
            _blendPaneReady = true;
            RefreshBlendPane();
        }

        private void SetBlendPaneOpen(bool open)
        {
            bool opening = open && BlendPane.Visibility != Visibility.Visible;
            BlendPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _syncingBlendToggle = true;
            try { BlendButton.IsChecked = open; }
            finally { _syncingBlendToggle = false; }
            if (open) RefreshBlendDefaultName();
            if (opening) RefreshBlendPane(); // a reopen picks up stats computed meanwhile
        }

        private void BlendButton_Checked(object sender, RoutedEventArgs e) { if (!_syncingBlendToggle) SetBlendPaneOpen(true); }

        private void BlendButton_Unchecked(object sender, RoutedEventArgs e) { if (!_syncingBlendToggle) SetBlendPaneOpen(false); }

        private void BlendPaneCloseButton_Click(object sender, RoutedEventArgs e) => SetBlendPaneOpen(false);

        private List<string> BlendsNames() => Playlists.TryGetValue(BlendJob.PlaylistName, out var current)
            ? current.Options.Select(o => o.Name ?? "").ToList() : new List<string>();

        private BlendOptions BlendOptionsFromPane() => new(
            BlendBarsBox.SelectedItem is ComboBoxItem { Tag: int bars } ? bars : DefaultBars,
            BlendBeatMatchCheckBox.IsChecked == true,
            BlendBassSwapCheckBox.IsChecked == true,
            BlendDrumsFirstCheckBox.IsChecked == true);

        // Full pass: row labels and cached stats, missing files, the estimate; then the gate.
        private void RefreshBlendPane()
        {
            if (!_blendPaneReady) return;
            string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            var durations = new List<TimeSpan?>();
            var bpms = new List<int?>();
            int playable = 0;
            foreach (var item in _blendQueue.Items)
            {
                string rel = item.Source.ScdRel;
                string? full = modRoot == null ? null : Path.Combine(modRoot, rel);
                bool exists = BlendRowExists(modRoot, item);
                int? bpm = full == null ? null : BPMDetector.TryGetCachedBpmAt(full);
                string? key = full == null ? null : KeyDetector.TryGetCachedKeyAt(full);
                item.Label = AppStrings.BlendTrackEntry(item.Position, item.Source.DisplayName);
                item.StatsText = modRoot != null && !exists ? AppStrings.BlendQueue_FileMissing
                    : AppStrings.BlendTrackStats(bpm is > 0 ? bpm.Value.ToString() : "?", Camelot.Code(key) ?? "?");
                if (modRoot == null || exists) playable++; // as BlendPlayableNames counts them
                durations.Add(full == null ? null : BPMDetector.TryGetCachedDurationAt(full));
                bpms.Add(bpm);
            }
            _blendPlayable = playable;
            RefreshBlendStemsRows();
            BlendQueueEmptyText.Visibility = _blendQueue.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var estimate = BlendPreview.EstimateLength(durations, bpms, BlendOptionsFromPane(), _blendQueue.PairBars());
            _blendTooLong = BlendPreview.IsTooLong(estimate);
            BlendLengthText.Text = estimate is not { } e || _blendQueue.Items.Count < 2 ? ""
                : _blendTooLong ? AppStrings.BlendTooLong(BlendPreview.Format(e))
                : AppStrings.BlendEstimatedLength(BlendPreview.Format(e));
            RefreshBlendDefaultName();
            RefreshBlendGate();
        }

        // The name box follows the queue until the user types their own name.
        private void RefreshBlendDefaultName(bool force = false)
        {
            if (!_blendPaneReady) return;
            if (!force && !BlendPreview.IsAutoName(BlendNameBox.Text, _blendAutoName)) return;
            _blendAutoName = BlendPreview.DefaultName(BlendPlayableNames(), BlendsNames());
            if (BlendNameBox.Text != _blendAutoName) BlendNameBox.Text = _blendAutoName;
        }

        private static bool BlendRowExists(string? modRoot, BlendQueueItem item) =>
            ModPath.ResolveInside(modRoot, item.Source.ScdRel) is { } p && File.Exists(p);

        // A song whose file is missing won't be in the mix, so it isn't in the name either.
        private List<string> BlendPlayableNames()
        {
            string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            return _blendQueue.Items.Where(i => modRoot == null || BlendRowExists(modRoot, i)).Select(i => i.Source.DisplayName).ToList();
        }

        // Name check and the Blend button; the pane is off while a blend runs.
        private void RefreshBlendGate()
        {
            if (!_blendPaneReady) return;
            var error = BlendPreview.Validate(BlendNameBox.Text, BlendsNames());
            BlendNameError.Text = error switch
            {
                NameError.Empty => AppStrings.Blend_NameEmpty,
                NameError.Invalid => AppStrings.BlendNameInvalid(@"\ / : * ? "" < > |"),
                NameError.TrailingDot => AppStrings.Blend_NameTrailingDot,
                NameError.TooLong => AppStrings.BlendNameTooLong(BlendPreview.MaxNameLength),
                NameError.Taken => AppStrings.BlendNameTaken(BlendNameBox.Text.Trim()),
                _ => "",
            };
            BlendNameError.Visibility = error == NameError.None ? Visibility.Collapsed : Visibility.Visible;
            BlendGoButton.IsEnabled = error == NameError.None && !_blendTooLong && _blendPlayable >= 2 && !_blendRunning;
            BlendPane.IsEnabled = !_blendRunning;
            if (_blendRunning) BlendStemsFlyout.Hide();
        }

        private void BlendNameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_blendPaneReady) return;
            RefreshBlendGate();
        }

        private void BlendOptions_Changed(object sender, RoutedEventArgs e)
        {
            if (!_blendPaneReady) return;
            RefreshBlendPane();
            RefreshBlendStemsPanel(); // Default-length labels follow the pane
        }

        // The right-clicked rows' songs; while the tree is filtered, a playlist row gives only the songs it shows.
        private List<(Playlist playlist, Option option)> BlendTargets() => BlendTargetsFor(_contextMenuNodes, null);

        private List<(Playlist playlist, Option option)> BlendDragTargets() => BlendTargetsFor(_draggedContents, _draggedSongs);

        // draggedSongs: song rows resolved exactly at drag start (safe with duplicate names).
        private List<(Playlist playlist, Option option)> BlendTargetsFor(IEnumerable<PlaylistNodeContent> nodes, IReadOnlyList<(Playlist playlist, Option option)>? draggedSongs)
        {
            try
            {
                var results = new List<(Playlist, Option)>();
                var seen = new HashSet<Option>();
                bool filtered = IsFilterActive;
                string filter = SearchText;
                string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
                if (draggedSongs != null)
                    foreach (var t in draggedSongs)
                        if (!IsPlaceholder(t.option) && !string.IsNullOrEmpty(Playlist.GetScdPath(t.option)) && seen.Add(t.option)) results.Add(t);
                foreach (var node in nodes)
                {
                    if (node.Level == 2)
                    {
                        if (draggedSongs != null) continue; // resolved exactly at drag start
                        foreach (var t in GetSongTargetsForNode(node))
                            if (!IsPlaceholder(t.option) && seen.Add(t.option)) results.Add(t);
                    }
                    else if (node.Level == 1)
                    {
                        foreach (var t in GetSongTargetsForNode(node))
                            if (!IsPlaceholder(t.option) && (!filtered || ShownBySearch(t.playlist, t.option, Playlist.GetScdPath(t.option), modRoot, filter)) && seen.Add(t.option))
                                results.Add(t);
                    }
                }
                return results;
            }
            catch (Exception ex)
            {
                Logger.LogError("Add to blend targets: {Error}", ex);
                return new();
            }
        }

        // Off/Default are never songs, even when a mod gives them audio.
        private static bool IsPlaceholder(Option o) =>
            string.Equals(o.Name, "Off", StringComparison.OrdinalIgnoreCase) || string.Equals(o.Name, "Default", StringComparison.OrdinalIgnoreCase);

        private void AddToBlendMenuItem_Click(object sender, RoutedEventArgs e) => QueueForBlend(BlendTargets());

        // Shared by the menu and a drop: queue, open the pane, filter to the last song added (per Settings).
        private void QueueForBlend(List<(Playlist playlist, Option option)> targets)
        {
            if (targets.Count == 0) return;
            bool reset = _blendQueue.ResetIfModRootChanged(PenumbraMeta.ModRoot);
            if (reset) ShowStatusNotice(AppStrings.Blend_QueueClearedModChanged);
            var added = _blendQueue.Add(targets.Select(t => new BlendSource(
                OptionStatsNaming.BaseName(t.option.Name ?? "").Trim(), t.playlist.Name ?? "", Playlist.GetScdPath(t.option) ?? "")), PenumbraMeta.ModRoot);
            SetBlendPaneOpen(true);
            if (added.Count == 0) { ShowStatusNotice(AppStrings.Blend_AlreadyQueued); return; }
            if (Settings.BlendFilterOnAdd)
            {
                foreach (var t in targets) _autoExpand.Release(t.playlist.Name ?? ""); // the user is working in these playlists, queued before or not
                ApplyCompatibleFilter(added[^1], quiet: reset, expand: Settings.BlendExpandOnAdd);
            }
        }

        private void QueueDroppedForBlend(List<(Playlist playlist, Option option)> targets)
        {
            try { QueueForBlend(targets); }
            catch (Exception ex) { Logger.LogError("Blend drop: {Error}", ex); }
        }

        // Tree drags only: Explorer, other apps and the queue's own reorder pass through untouched.
        private void BlendPane_DragOver(object sender, DragEventArgs e)
        {
            if (!IsTreeDragActive) return;
            _pendingDropTarget = null; // a row crossed on the way must never become a move target
            _blendDragTargets ??= BlendDragTargets();
            if (!BlendDrop.Accepts(true, _blendRunning, _blendDragTargets.Count)) { e.AcceptedOperation = DataPackageOperation.None; return; }
            e.AcceptedOperation = DataPackageOperation.Copy;
            if (e.DragUIOverride != null) e.DragUIOverride.Caption = AppStrings.Menu_AddToBlend;
        }

        // Records only; the songs are queued after the tree's drag cleanup (DragItemsCompleted).
        private void BlendPane_Drop(object sender, DragEventArgs e)
        {
            if (!IsTreeDragActive) return;
            try
            {
                var targets = _blendDragTargets ?? BlendDragTargets();
                if (!BlendDrop.Accepts(true, _blendRunning, targets.Count)) return;
                _pendingBlendDrop = targets;
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.Handled = true;
            }
            catch (Exception ex) { Logger.LogError("Blend drop: {Error}", ex); }
        }

        // The library shows songs that mix with this one (compatible key, a tempo it can beat-match); every other filter stays.
        private void ApplyCompatibleFilter(BlendQueueItem item, bool quiet = false, bool expand = true)
        {
            var (bpm, key) = CachedStats(item);
            if (_searchFilter.FilterCompatible(bpm, key)) OnSearchFilterChanged(expand);
            else if (!quiet) ShowStatusNotice(AppStrings.BlendFilterNoStats(item.Source.DisplayName));
        }

        private static (int? Bpm, string? Key) CachedStats(BlendQueueItem item)
        {
            string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            if (modRoot == null) return (null, null);
            string full = Path.Combine(modRoot, item.Source.ScdRel);
            return (BPMDetector.TryGetCachedBpmAt(full), KeyDetector.TryGetCachedKeyAt(full));
        }

        private void BlendRowMenu_Opening(object sender, object e)
        {
            var menu = (MenuFlyout)sender;
            _blendRowTarget = menu.Target?.DataContext as BlendQueueItem;
            _blendRowAnchor = menu.Target;
            MenuFlyoutItem Item(string tag) => menu.Items.OfType<MenuFlyoutItem>().First(i => i.Tag as string == tag);
            var filter = Item("Filter");
            var up = Item("MoveUp");
            var down = Item("MoveDown");
            var stems = Item("Stems");
            var remove = Item("Remove");
            filter.Text = AppStrings.BlendQueue_FilterCompatible;
            up.Text = AppStrings.BlendQueue_MoveUp;
            down.Text = AppStrings.BlendQueue_MoveDown;
            stems.Text = AppStrings.BlendQueue_Stems;
            remove.Text = AppStrings.BlendQueue_Remove;
            var (bpm, key) = _blendRowTarget is { } t ? CachedStats(t) : (null, null);
            filter.IsEnabled = _blendRowTarget != null && SearchFilterState.CanFilterCompatible(bpm, key);
            ToolTipService.SetToolTip(filter, filter.IsEnabled ? AppStrings.BlendQueueFilterCompatibleHint(SearchFilterState.CompatibleTempoPercent) : AppStrings.BlendQueue_FilterCompatibleBlocked);
            int pos = _blendRowTarget?.Position ?? 0;
            up.IsEnabled = pos > 1;
            down.IsEnabled = pos > 0 && pos < _blendQueue.Items.Count;
            stems.IsEnabled = _blendRowTarget != null && _blendQueue.HasNext(_blendRowTarget) && !_blendRunning;
            remove.IsEnabled = _blendRowTarget != null;
        }

        private void BlendRowMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_blendRowTarget is not { } item) return;
            switch ((sender as MenuFlyoutItem)?.Tag as string)
            {
                case "Filter": ApplyCompatibleFilter(item); break;
                case "MoveUp": _blendQueue.Move(item, -1); break;
                case "MoveDown": _blendQueue.Move(item, +1); break;
                case "Stems": OpenBlendStems(item, _blendRowAnchor ?? BlendQueueList); break;
                case "Remove": _blendQueue.Remove(item); break;
            }
        }

        private void BlendQueueList_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (BlendQueueList.SelectedItem is not BlendQueueItem item) return;
            bool alt = e.KeyStatus.IsMenuKeyDown;
            if (e.Key == VirtualKey.Delete) _blendQueue.Remove(item);
            else if (alt && e.Key is VirtualKey.Up or VirtualKey.Down)
            {
                // keyboard reorder; drag is mouse-only
                if (_blendQueue.Move(item, e.Key == VirtualKey.Up ? -1 : +1)) BlendQueueList.SelectedItem = item;
            }
            else return;
            e.Handled = true;
        }

        private void BlendClearButton_Click(object sender, RoutedEventArgs e) => _blendQueue.Clear();

        private void BlendGoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_blendRunning) return;
            if (_blendQueue.ResetIfModRootChanged(PenumbraMeta.ModRoot)) { ShowStatusNotice(AppStrings.Blend_QueueClearedModChanged); return; }
            if (BlendPreview.Validate(BlendNameBox.Text, BlendsNames()) != NameError.None) { RefreshBlendGate(); return; }
            _ = DoBlendAsync(new BlendRequest(BlendNameBox.Text.Trim(), _blendQueue.Sources(), BlendOptionsFromPane(), BlendAiStemsCheckBox.IsChecked == true) { Handovers = _blendQueue.Handovers() });
        }
    }
}
