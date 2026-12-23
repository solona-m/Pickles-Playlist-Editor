using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Velopack;

namespace Pickles_Playlist_Editor
{
    public sealed partial class MainWindow
    {
        private bool _busyOverlayVisible;
        private bool _didBackfillStatsFromCache;
        private bool _updateCheckInFlight;
        private readonly Dictionary<string, bool> _playlistExpandedStates = new();
        private readonly SearchExpansionMemory _searchExpansion = new();
        private readonly AutoExpandTracker _autoExpand = new();
        private Storyboard? _spinnerStoryboard;

        private void PlaylistTreeView_Expanding(Microsoft.UI.Xaml.Controls.TreeView _, Microsoft.UI.Xaml.Controls.TreeViewExpandingEventArgs e)
        {
            if (!_dragInProgress && e.Item is PlaylistNodeContent node && node.Level == 1)
                _playlistExpandedStates[node.Name] = true;
        }

        private void PlaylistTreeView_Collapsed(Microsoft.UI.Xaml.Controls.TreeView _, Microsoft.UI.Xaml.Controls.TreeViewCollapsedEventArgs e)
        {
            if (_dragInProgress || e.Item is not PlaylistNodeContent node || node.Level != 1) return;
            _playlistExpandedStates[node.Name] = false;
            _autoExpand.Release(node.Name);
            DeselectHiddenChildren(node);
        }

        // Keeps the typed search. The box is only read on the UI thread.
        public void LoadPlaylists()
        {
            if (!_uiDispatcherQueue.HasThreadAccess) { _uiDispatcherQueue.TryEnqueue(() => LoadPlaylists()); return; }
            LoadPlaylists(SearchText);
        }

        // Keeps the search text, so a rename or create doesn't drop half of an active filter.
        public void LoadPlaylistsAndExpand(string playlistName) => LoadPlaylists(SearchText, playlistName);

        private string SearchText => SearchTextBox?.Text?.Trim() ?? string.Empty;

        public void LoadPlaylists(string filter) => LoadPlaylists(filter, null);

        /// <summary>Whether the tree shows this song under the current panel filter and search text (tags read lazily).</summary>
        private bool ShownBySearch(Playlist playlist, Option song, string? scd, string? modRoot, string filter)
        {
            if (!PassesSearchFilter(song, scd, modRoot)) return false;
            return filter.Length == 0 || SongSearch.Matches(filter, playlist.Name, song.Name,
                () => SongTagCache.Default.TryGetForRel(scd ?? "", modRoot));
        }

        private void LoadPlaylists(string filter, string? forceExpandedPlaylistName)
        {
            if (!_uiDispatcherQueue.HasThreadAccess)
            {
                _uiDispatcherQueue.TryEnqueue(() => LoadPlaylists(filter, forceExpandedPlaylistName));
                return;
            }

            try
            {
                Playlists = Playlist.GetAll();
                WarnOnceIfModFolderUnreadable();
                BackfillStatsFromCacheIfNeeded();

                RootPlaylistItems.Clear();
                string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName); // once per load

                var rootContent = new PlaylistNodeContent
                {
                    Name = "Playlists",
                    DisplayText = AppStrings.Tree_PlaylistsRoot,
                    Level = 0,
                    IconGlyph = PlaylistNodeContent.RootGlyph,
                    IsExpanded = true
                };

                RootPlaylistItems.Add(rootContent);
                bool anyFilter = filter.Length > 0 || _searchFilter.IsActive;

                foreach (var playlist in Playlists.Values)
                {
                    if (playlist.IsVFXGroup())
                        continue;

                    bool wasExpanded = _playlistExpandedStates.TryGetValue(playlist.Name ?? "", out bool exp) && exp;

                    var playlistContent = new PlaylistNodeContent
                    {
                        Name = playlist.Name ?? "",
                        DisplayText = playlist.Name ?? "",
                        Level = 1,
                        IconGlyph = PlaylistNodeContent.PlaylistGlyph,
                        IsExpanded = wasExpanded
                    };

                    TimeSpan playlistTime = TimeSpan.Zero;
                    bool matchFound = false;

                    if (playlist.Options == null) continue;

                    foreach (var song in playlist.Options)
                    {
                        if (song == null) continue;
                        try
                        {
                            string? scd = Playlist.GetScdPath(song);
                            if (!string.IsNullOrEmpty(scd))
                            {
                                TimeSpan cachedTime = BPMDetector.TryGetCachedDuration(scd) ?? TimeSpan.Zero;
                                playlistTime = playlistTime.Add(cachedTime);
                            }

                            // Filter before building the node, so hidden songs cost no node.
                            if (anyFilter)
                            {
                                if (!ShownBySearch(playlist, song, scd, modRoot, filter)) continue;
                                matchFound = true;
                            }

                            playlistContent.AddChild(CreateSongNode(song, modRoot));
                        }
                        catch (Exception ex)
                        {
                            _ = ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorLoadingSong(song.Name, playlist.Name, ex.Message));
                        }
                    }

                    bool forced = !string.IsNullOrWhiteSpace(forceExpandedPlaylistName) &&
                        string.Equals(playlist.Name, forceExpandedPlaylistName, StringComparison.OrdinalIgnoreCase);

                    if (anyFilter && playlistContent.Children.Count == 0 && !forced)
                        continue;

                    // Update display text with duration
                    playlistContent.DisplayText = playlist.Name + GetTimeString(playlistTime);

                    if (matchFound && _filterExpandsMatches)
                    {
                        if (!wasExpanded && !forced) _autoExpand.Opened(playlistContent.Name);
                        playlistContent.IsExpanded = true;
                    }

                    if (forced)
                        playlistContent.IsExpanded = true;

                    _playlistExpandedStates[playlistContent.Name] = playlistContent.IsExpanded;

                    rootContent.AddChild(playlistContent);
                }

                PruneSelection();
            }
            catch (Exception ex)
            {
                _ = ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorLoadingPlaylists(ex.Message));
            }

            RefreshBlendPane(); // stats, renames and moves since the last pass
        }

        private void RecomputePlaylistDurations(bool checkUI = true)
        {
            if (RootPlaylistItems.Count == 0) return;

            foreach (var playlist in Playlists.Values)
            {
                var playlistContent = FindPlaylistNode(playlist.Name);
                if (checkUI && playlistContent == null) continue;
                if (playlistContent == null) continue;

                TimeSpan playlistTime = TimeSpan.Zero;
                if (playlist.Options == null) continue;

                foreach (var song in playlist.Options)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(Playlist.GetScdPath(song)))
                            playlistTime = playlistTime.Add(BPMDetector.TryGetCachedDuration(Playlist.GetScdPath(song)) ?? TimeSpan.Zero);
                    }
                    catch (Exception ex)
                    {
                        _ = ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorLoadingSong(song.Name, playlist.Name, ex.Message));
                    }
                }

                SetNodeDisplayText(playlistContent, playlist.Name + GetTimeString(playlistTime));
            }

            if (!checkUI)
                LoadPlaylists();
        }

        // ─── Incremental tree update helpers ─────────────────────────────────────
        // These mutate only the affected node(s) so the whole tree isn't torn down and
        // rebuilt (RootPlaylistItems.Clear()) on every insert/reorder/etc. When a search
        // filter is active the tree is a filtered subset, so incremental paths fall back
        // to a filtered rebuild instead.
        private bool IsFilterActive => !string.IsNullOrWhiteSpace(SearchTextBox?.Text) || _searchFilter.IsActive;

        private static PlaylistNodeContent CreateSongNode(Option song, string? modRoot = null)
        {
            var node = new PlaylistNodeContent
            {
                Name = song.Name,
                DisplayText = song.Name,
                Level = 2,
                IconGlyph = PlaylistNodeContent.SongGlyph,
                ScdRel = Playlist.GetScdPath(song) ?? "",
            };
            ApplyCamelotChip(node, song);
            ApplyAiChip(node, modRoot);
            ApplySongTooltip(node, modRoot);
            return node;
        }

        // Cache-only: this runs for every song on every load, and GetKeyFromSCD would drag an FFT
        // analysis onto the UI thread per uncached song. No cached key simply means no chip.
        private static void ApplyCamelotChip(PlaylistNodeContent node, Option song) => ApplyCamelotChip(node, Playlist.GetScdPath(song));

        private static void ApplyCamelotChip(PlaylistNodeContent node) => ApplyCamelotChip(node, node.ScdRel);

        private static void ApplyCamelotChip(PlaylistNodeContent node, string? scd)
        {
            if (string.IsNullOrEmpty(scd)) return;

            string? key = KeyDetector.TryGetCachedKey(scd);
            if (Camelot.Code(key) is not string code || Camelot.Background(key) is not { } colour) return;

            node.CamelotText = code;
            node.CamelotBrush = new SolidColorBrush(colour);
            node.CamelotVisibility = Visibility.Visible;
        }

        private static TimeSpan SumPlaylistDuration(Playlist playlist)
        {
            TimeSpan total = TimeSpan.Zero;
            if (playlist.Options == null) return total;
            foreach (var song in playlist.Options)
            {
                if (song == null) continue;
                var scd = Playlist.GetScdPath(song);
                if (!string.IsNullOrEmpty(scd))
                    total = total.Add(BPMDetector.TryGetCachedDuration(scd) ?? TimeSpan.Zero);
            }
            return total;
        }

        private PlaylistNodeContent CreatePlaylistNode(Playlist playlist, bool expanded)
        {
            var node = new PlaylistNodeContent
            {
                Name = playlist.Name ?? "",
                DisplayText = (playlist.Name ?? "") + GetTimeString(SumPlaylistDuration(playlist)),
                Level = 1,
                IconGlyph = PlaylistNodeContent.PlaylistGlyph,
                IsExpanded = expanded
            };
            if (playlist.Options != null)
                foreach (var song in playlist.Options)
                    if (song != null)
                        node.AddChild(CreateSongNode(song));
            return node;
        }

        // Repopulate a single playlist's song nodes and refresh its label, in place.
        private void SyncPlaylistNode(Playlist playlist)
        {
            if (IsFilterActive) { LoadPlaylists(SearchText); return; }
            var node = FindPlaylistNode(playlist.Name);
            if (node == null) { LoadPlaylists(); return; }

            var songNodes = new List<PlaylistNodeContent>();
            if (playlist.Options != null)
                foreach (var song in playlist.Options)
                    if (song != null)
                        songNodes.Add(CreateSongNode(song));
            node.ReplaceChildren(songNodes);
            SetNodeDisplayText(node, (playlist.Name ?? "") + GetTimeString(SumPlaylistDuration(playlist)));
            PruneSelection();
        }

        // Reorder the existing Level-1 playlist nodes to match the given name order,
        // re-inserting the dragged node if WinUI removed it from ItemsSource during the drag.
        // Preserves each playlist's song subtree and expansion (no node recreation).
        // Append a newly created playlist's node (new playlists sort last by Priority).
        private void AddNewPlaylistNode(Playlist playlist)
        {
            if (IsFilterActive) { LoadPlaylists(SearchText, playlist.Name); return; } // forced: a new playlist never vanishes
            if (RootPlaylistItems.Count == 0 || playlist.IsVFXGroup()) { LoadPlaylistsAndExpand(playlist.Name); return; }
            var node = CreatePlaylistNode(playlist, expanded: true);
            RootPlaylistItems[0].AddChild(node);
            _playlistExpandedStates[node.Name] = true;
        }

        private void RemovePlaylistNode(string name)
        {
            if (RootPlaylistItems.Count > 0)
            {
                var node = FindPlaylistNode(name);
                if (node != null) { RootPlaylistItems[0].RemoveChild(node); PruneSelection(); }
            }
            _playlistExpandedStates.Remove(name);
        }

        private void RemoveSongNode(Playlist playlist, string songName)
        {
            var playlistNode = FindPlaylistNode(playlist.Name);
            if (playlistNode == null) return;
            var songNode = FindSongNode(playlistNode, songName);
            if (songNode != null) { playlistNode.RemoveChild(songNode); PruneSelection(); }
            SetNodeDisplayText(playlistNode, (playlist.Name ?? "") + GetTimeString(SumPlaylistDuration(playlist)));
        }

        // After a cancelled or no-op drag, restore the dragged node only if WinUI actually removed it
        // from ItemsSource. A no-op when the node is still present, so normal cancels don't flicker.
        private void RepairDraggedNodes(IEnumerable<PlaylistNodeContent> dragged)
        {
            if (RootPlaylistItems.Count == 0) return;
            foreach (var node in dragged)
            {
                if (node.Level == 2 && node.Parent != null)
                {
                    if (!node.Parent.Children.Contains(node) &&
                        Playlists.TryGetValue(node.Parent.Name, out var pl))
                        SyncPlaylistNode(pl);
                }
                else if (node.Level == 1 && !RootPlaylistItems[0].Children.Contains(node))
                {
                    LoadPlaylists();
                    return;
                }
            }
        }

        // Update a renamed song's node in place; returns the node, or null if not found.
        private PlaylistNodeContent? RenameSongNode(Playlist playlist, string oldName, string newName)
        {
            var playlistNode = FindPlaylistNode(playlist.Name);
            var songNode = playlistNode == null ? null : FindSongNode(playlistNode, oldName);
            if (songNode == null) return null;
            songNode.Name = newName;
            SetNodeDisplayText(songNode, newName);
            return songNode;
        }

        // Update a renamed playlist's node in place and re-key the model dict + expansion map to the
        // new name; returns the node, or null if not found.
        private PlaylistNodeContent? RenamePlaylistNode(string oldName, string newName, Playlist playlist)
        {
            if (Playlists.Remove(oldName)) Playlists[newName] = playlist;
            if (_playlistExpandedStates.Remove(oldName, out var wasExpanded))
                _playlistExpandedStates[newName] = wasExpanded;
            var node = FindPlaylistNode(oldName);
            if (node == null) return null;
            node.Name = newName;
            SetNodeDisplayText(node, newName + GetTimeString(SumPlaylistDuration(playlist)));
            return node;
        }

        // Adds a just-created playlist's node without rebuilding the tree. Public so the
        // New Playlist dialog can call it after Playlist.Create.
        public void AddCreatedPlaylist(string playlistName, bool existed)
        {
            if (!existed) _searchExpansion.Forget(playlistName);
            _autoExpand.Release(playlistName);
            if (IsFilterActive) { LoadPlaylistsAndExpand(playlistName); return; }
            // Refresh the model so the new playlist and its imported songs are present.
            Playlists = Playlist.GetAll();
            if (!Playlists.TryGetValue(playlistName, out var pl))
            {
                LoadPlaylistsAndExpand(playlistName);
                return;
            }
            if (FindPlaylistNode(playlistName) != null) SyncPlaylistNode(pl); // already listed: refresh its songs
            else AddNewPlaylistNode(pl);
            var node = FindPlaylistNode(playlistName);
            if (node != null)
            {
                node.IsExpanded = true;
                SelectOnly(node);
                _selectedNode = node;
            }
        }

        // One-time, cache-only backfill: songs whose Name has never had stats baked in
        // (e.g. imported before this feature existed) get whatever's already cached folded
        // into their in-memory Name for display. Never triggers new BPM/key/duration detection.
        //
        // This deliberately does NOT persist to disk. Writing the whole library on load is what let
        // the old GetJsonFiles wildcard bug fan out into mass corruption; the display-only names here
        // get saved naturally the next time the user actually edits that playlist.
        private void BackfillStatsFromCacheIfNeeded()
        {
            if (_didBackfillStatsFromCache) return;
            _didBackfillStatsFromCache = true;

            foreach (var playlist in Playlists.Values)
            {
                if (playlist.Options == null) continue;
                foreach (var option in playlist.Options)
                {
                    if (option == null || string.IsNullOrEmpty(option.Name)) continue;
                    if (OptionStatsNaming.StripSuffix(option.Name) != option.Name) continue;

                    string scdPath = Playlist.GetScdPath(option);
                    if (string.IsNullOrEmpty(scdPath)) continue;

                    int? bpm = BPMDetector.TryGetCachedBpm(scdPath);
                    string? key = KeyDetector.TryGetCachedKey(scdPath);
                    TimeSpan? duration = BPMDetector.TryGetCachedDuration(scdPath);
                    if (!bpm.HasValue && string.IsNullOrEmpty(key) && !duration.HasValue) continue;

                    string before = option.Name;
                    OptionStatsNaming.UpdateName(option, bpm, key, duration);
                    if (option.Name == before) continue;
                    // In memory only; a stats run may save these (MainWindow.Stats.cs).
                    _backfilledPlaylists.Add(playlist);
                    _backfilledOptions.Add(option);
                }
            }
        }

        private static string GetTimeString(TimeSpan time)
        {
            int hours = (int)time.TotalHours;
            return $" ({hours:D2}:{time.Minutes:D2}:{time.Seconds:D2})";
        }

        public void SetProgressBarPercent(int percent)
        {
            if (!_uiDispatcherQueue.HasThreadAccess)
            {
                _uiDispatcherQueue.TryEnqueue(() => SetProgressBarPercent(percent));
                return;
            }
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            ProgressBar1.Value = percent;
            BusyProgressBar.Value = percent;
            UpdateStatusBarVisibility();

            if (percent > 0 || !string.IsNullOrWhiteSpace(ProgressLabel.Text))
                SetBusyOverlayVisible(true);

            if (percent == 100)
            {
                ClearProgressDisplay();
            }
        }

        private static bool _modFolderWarningShown;

        // An empty playlist tree is indistinguishable from a broken app, so say which one it is, once
        // per session, instead of leaving the user staring at nothing.
        //
        // This fires only when the folder isn't a recognizable Penumbra mod at all. A v3 folder is NOT
        // a problem — both layouts are supported and read/written in place — and an empty v4 mod is
        // just a mod with no playlists yet; warning about either would be crying wolf.
        private void WarnOnceIfModFolderUnreadable()
        {
            if (_modFolderWarningShown || Playlists.Count > 0)
                return;
            if (PenumbraMeta.DetectFormat() != ModFormat.Unknown)
                return;

            _modFolderWarningShown = true;

            // Must not run inline: LoadPlaylists is called during window initialization, and pumping
            // a blocking Win32 modal from inside that call stack re-enters the XAML dispatcher and
            // kills the process (0xc000027b in Microsoft.UI.Xaml.dll). Post it instead, so it shows
            // once the window is up and the current layout pass has finished.
            _uiDispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
                    ModFolderMessageBox(hwnd,
                        AppStrings.ModFolderUnreadableMessage(Settings.ModName ?? string.Empty),
                        AppStrings.Dlg_ModFolderUnreadable_Title,
                        0x00000030); // MB_ICONWARNING
                }
                catch (Exception ex)
                {
                    // The warning is a courtesy; never let it take the app down. The same message is
                    // already in the log.
                    Logger.LogWarn("Could not show the mod-folder warning: {Error}", ex.Message);
                }
            });
        }

        [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
        private static extern int ModFolderMessageBox(IntPtr hWnd, string text, string caption, uint type);

        public void SetProgressBarText(string text)
        {
            if (!_uiDispatcherQueue.HasThreadAccess)
            {
                _uiDispatcherQueue.TryEnqueue(() => SetProgressBarText(text));
                return;
            }
            ProgressLabel.Text = text;
            BusyProgressLabel.Text = text;
            UpdateStatusBarVisibility();

            if (string.IsNullOrWhiteSpace(text))
                SetBusyOverlayVisible(false);
            else
                SetBusyOverlayVisible(true);
        }

        // The status bar shows only while there is progress text or a value.
        private void UpdateStatusBarVisibility()
        {
            bool idle = string.IsNullOrEmpty(ProgressLabel.Text) && ProgressBar1.Value == 0;
            StatusBarGrid.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        }

        public void ClearProgressDisplay()
        {
            if (!_uiDispatcherQueue.HasThreadAccess)
            {
                _uiDispatcherQueue.TryEnqueue(ClearProgressDisplay);
                return;
            }

            ProgressBar1.Value = 0;
            BusyProgressBar.Value = 0;
            ProgressLabel.Text = "";
            BusyProgressLabel.Text = "";
            UpdateStatusBarVisibility();
            HideBusyCancel();
            SetBusyOverlayVisible(false);
            RenderBackgroundProgress(); // a background stats or AI pass shows again
        }

        private Action? _busyCancel;

        // A Cancel button on the busy overlay, for jobs that can stop (Blend).
        private void ShowBusyCancel(Action onCancel)
        {
            _busyCancel = onCancel;
            BusyCancelButton.IsEnabled = true;
            BusyCancelButton.Visibility = Visibility.Visible;
        }

        private void SetBusyCancelEnabled(bool enabled) => BusyCancelButton.IsEnabled = enabled && _busyCancel != null;

        private void HideBusyCancel()
        {
            _busyCancel = null;
            BusyCancelButton.Visibility = Visibility.Collapsed;
        }

        private void BusyCancelButton_Click(object sender, RoutedEventArgs e)
        {
            BusyCancelButton.IsEnabled = false;
            _busyCancel?.Invoke();
        }

        private Storyboard GetSpinnerStoryboard()
        {
            if (_spinnerStoryboard != null) return _spinnerStoryboard;
            var anim = new DoubleAnimation
            {
                From = 0, To = 360,
                Duration = new Duration(TimeSpan.FromSeconds(1.1)),
                RepeatBehavior = RepeatBehavior.Forever,
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(anim, BusySpinnerRotate);
            Storyboard.SetTargetProperty(anim, "Angle");
            _spinnerStoryboard = new Storyboard();
            _spinnerStoryboard.Children.Add(anim);
            return _spinnerStoryboard;
        }

        private void SetBusyOverlayVisible(bool visible)
        {
            if (_busyOverlayVisible == visible) return;

            _busyOverlayVisible = visible;
            BusyOverlay.Visibility = visible ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
            MainContentGrid.IsHitTestVisible = !visible;
            MainCommandBar.IsEnabled = !visible; // hit-testing stops the mouse, not keyboard focus left on a button

            if (visible)
            {
                BusySpinnerRotate.Angle = 0;
                GetSpinnerStoryboard().Begin();
            }
            else
            {
                GetSpinnerStoryboard().Stop();
                BusySpinnerRotate.Angle = 0;
            }
        }

        private async Task<bool> DoDeleteAsync()
        {
            try
            {
                var result = await ShowDialogAsync(
                    AppStrings.Dlg_ConfirmDelete_Title,
                    AppStrings.Dlg_ConfirmDelete_Content,
                    AppStrings.Btn_Yes, null, AppStrings.Btn_No);

                if (result != ContentDialogResult.Primary) return false;

                var selectedItems = SelectedNodes();
                foreach (var item in selectedItems)
                {
                    if (item.Level == 1 && Playlists.TryGetValue(item.Name, out var pl))
                    {
                        pl.Delete();
                        Playlists.Remove(item.Name);
                        if (!IsFilterActive) RemovePlaylistNode(item.Name);
                    }
                    else if (item.Level == 2 && item.Parent != null)
                    {
                        if (Playlists.TryGetValue(item.Parent.Name, out var parentPl))
                        {
                            var song = parentPl.Options.Find(x => x.Name == item.Name);
                            if (song != null && !song.Name.Equals("Off", StringComparison.InvariantCultureIgnoreCase))
                            {
                                Utils.Logger.LogInfo("Deleting song '{Song}' from playlist '{Playlist}'", song.Name, parentPl.Name);

                                // Commit the JSON removal BEFORE touching the audio. If the save can't
                                // land, this throws and the .scd is still on disk, so the song survives
                                // intact. Deleting the file first meant a failed save left the audio
                                // destroyed but the song still listed — unrecoverable.
                                string rel = Playlist.GetScdPath(song);
                                parentPl.Options.Remove(song);
                                parentPl.Save();

                                // Now the removal is durable, drop the audio file this song referenced.
                                // Songs are stored as single .scd files inside the playlist's SCD folder —
                                // there is no per-song "<mod>/<PlaylistName>/<SongName>" directory, so the
                                // old directory delete never matched and left the .scd orphaned on disk.
                                if (!string.IsNullOrEmpty(rel))
                                {
                                    try
                                    {
                                        // Null when the path is outside the mod: the file is left alone.
                                        string? scdFull = Playlist.DeleteSongAudio(
                                            Utils.SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName), rel);
                                        if (scdFull != null)
                                        {
                                            Utils.AiScoreCache.Default.Forget(scdFull);
                                            Utils.SongTagCache.Default.Forget(scdFull);
                                            Utils.EnergyDetector.Forget(scdFull);
                                        }
                                    }
                                    catch { /* best-effort; a leftover file is harmless and Cleanup reclaims it */ }
                                }

                                if (!IsFilterActive) RemoveSongNode(parentPl, item.Name);
                            }
                        }
                    }
                }

                ClearSelection();
                UpdateSelectionCommands();
                if (IsFilterActive) LoadPlaylists(SearchText);
            }
            catch (Exception ex)
            {
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorDeletion(ex.Message));
                return false;
            }
            return true;
        }

        private string ResolveTargetPlaylistForSingle()
        {
            if (_selectedNode != null)
            {
                if (_selectedNode.Level == 1) return _selectedNode.Name;
                if (_selectedNode.Level == 2 && _selectedNode.Parent != null) return _selectedNode.Parent.Name;
            }
            return null;
        }

        private static string FormatExceptionMessage(Exception ex)
        {
            var messages = new List<string>();
            for (Exception? current = ex; current != null; current = current.InnerException)
            {
                string message = string.IsNullOrWhiteSpace(current.Message)
                    ? current.GetType().Name
                    : $"{current.GetType().Name}: {current.Message}";

                if (!messages.Contains(message))
                    messages.Add(message);
            }

            return messages.Count > 0 ? string.Join(Environment.NewLine, messages) : ex.ToString();
        }

        public async Task CheckForUpdatesAsync()
        {
            // Two checks can now be live at once: PlaylistTreeView_Loaded starts one at launch and
            // immediately opens Settings when Penumbra is unconfigured, so a channel change there
            // would start a second while the first is still on the network. Two in flight means two
            // prompts racing WinUI's one-ContentDialog-at-a-time limit, and — if the user says yes
            // twice — two ApplyUpdatesAndRestart calls against the same install folder. Both callers
            // run on the UI thread, so a plain bool is enough; no interlock needed.
            if (_updateCheckInFlight) return;
            _updateCheckInFlight = true;

            try
            {
                // The channel is the user's choice (Settings), defaulting to whichever feed the
                // running build came from. Prereleases are visible only on the testing channel;
                // a stable user must never be prompted to install a test build.
                //
                // Picking testing is not a one-way door even without touching the setting again:
                // with prerelease search on, Velopack still considers stable releases and takes
                // whichever is newest — and SemVer puts 2.5.1 above 2.5.1-testing.N — so a tester
                // rejoins stable automatically as soon as that version ships.
                bool followPrereleases = Settings.FollowTestingReleases;

                // AllowVersionDowngrade is deliberately left off. Switching a testing build back
                // to main means waiting for the next main release rather than rolling back to the
                // older one: a test build can already have written playlist and SCD data in a
                // shape the older build does not understand, and installing over it would corrupt
                // the mod. Waiting is slower; rolling back is destructive.
                var mgr = AppUpdater.CreateManager(followPrereleases);

                var update = await mgr.CheckForUpdatesAsync();
                if (update == null) return;
                if (_blendRunning) { _updateOfferDeferred = true; return; } // offered again when the blend ends

                string targetVersion = update.TargetFullRelease.Version.ToString();
                Utils.Logger.LogInfo("Update available: {Current} -> {Target} (channel {Channel})",
                    Utils.AppVersion.Display, targetVersion, Settings.UpdateChannel);

                var result = await ShowDialogAsync(
                    AppStrings.Dlg_UpdateAvailable_Title,
                    AppStrings.UpdateAvailableContent(targetVersion),
                    AppStrings.Btn_Install, null, AppStrings.Btn_Later);

                if (result != ContentDialogResult.Primary) return;
                if (_blendRunning) { _updateOfferDeferred = true; return; } // restarting would kill the blend

                // Last reliable place to run anything: ApplyUpdatesAndRestart below never returns,
                // and it bypasses AppWindow.Closing, so no shutdown handler fires on this path.
                // Before the download rather than after, so a hung or failed download cannot strand
                // the user with the new build staged and no backup of the schema this one wrote.
                Utils.VersionBackup.TryCaptureBeforeUpdate(targetVersion);

                await mgr.DownloadUpdatesAsync(update);
                if (_blendRunning) { _updateOfferDeferred = true; return; } // a blend started during the download
                Playlist.FlushPenumbraMod();
                PrepareForExit(); // this exit skips AppWindow.Closing
                try { mgr.ApplyUpdatesAndRestart(update); }
                catch { ResumeAfterAbortedExit(); throw; }
            }
            catch (Exception ex)
            {
                // An update failure (no network, GitHub down, rate limit) must never interrupt
                // the app — but a silent swallow made "updates stopped arriving" unexplainable,
                // so it goes to the log and nowhere else.
                Utils.Logger.LogWarn("Update check failed: {Error}", ex.Message);
            }
            finally
            {
                _updateCheckInFlight = false;
            }
        }
    }
}
