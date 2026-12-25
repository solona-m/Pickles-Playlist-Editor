using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;

namespace Pickles_Playlist_Editor
{
    public sealed partial class MainWindow
    {
        // What the current drag is carrying: the whole selection when the grabbed row was part of
        // it, otherwise just that row. In tree order, so a multi-song drop lands the songs in the
        // order the user sees them rather than the order they were clicked.
        private List<PlaylistNodeContent> _draggedContents = new();
        // Songs resolved at drag start, before WinUI pulls the grabbed node out of ItemsSource.
        // Resolving later would have to fall back to matching on name, which picks the wrong song
        // when a playlist holds two with the same one.
        private List<(Playlist source, Option song)> _draggedSongs = new();
        private PlaylistNodeContent? _pendingDropTarget;
        private bool _dragInProgress;
        // Set by the reorder handlers to the targeted, incremental tree update to run after WinUI
        // finishes its own post-drag cleanup (applied in the deferred DragItemsCompleted callback),
        // instead of tearing down and rebuilding the whole tree via LoadPlaylists().
        private Action? _pendingTreeUpdate;

        private void PlaylistTreeView_DragItemsStarting(TreeView sender, TreeViewDragItemsStartingEventArgs e)
        {
            if (e.Items.Count != 1 || e.Items[0] is not PlaylistNodeContent grabbed) return;

            // Dragging a row that isn't selected is a drag of that row alone, and it takes the
            // selection with it — otherwise the highlight would point somewhere else the whole time.
            if (!_selection.Contains(grabbed)) SelectOnly(grabbed);

            // Only rows of the grabbed row's kind travel: a playlist and a song move by completely
            // different rules, and there is no drop that means both.
            _draggedContents = SelectedNodes().Where(n => n.Level == grabbed.Level).ToList();
            if (_draggedContents.Count == 0) _draggedContents.Add(grabbed);

            _draggedSongs = ResolveDraggedSongs(_draggedContents);

            _dragInProgress = true;
            _pendingDropTarget = null;
            _blendDragTargets = null;
            _pendingBlendDrop = null;
            // Copy is the Blend pane's drop: it queues songs and never moves a file.
            e.Data.RequestedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
        }

        // Pairs each dragged song node with its Option. Position identifies the song exactly —
        // song nodes are built straight from Options — which is what distinguishes two songs
        // sharing a name. Under a filter it matches on name + scd, then name, skipping songs already taken.
        private static List<(Playlist source, Option song)> ResolveDraggedSongs(
            IEnumerable<PlaylistNodeContent> nodes)
        {
            var resolved = new List<(Playlist, Option)>();
            var seen = new HashSet<Option>();
            foreach (var node in nodes)
            {
                if (node.Level != 2 || node.Parent == null) continue;
                if (!Playlists.TryGetValue(node.Parent.Name, out var source) || source?.Options == null) continue;

                var siblings = node.Parent.Children;
                var song = SongMove.PickOption(source.Options, siblings.Count, siblings.IndexOf(node), node.Name, node.ScdRel, seen);

                if (song != null && seen.Add(song)) resolved.Add((source, song));
            }
            return resolved;
        }

        private void PlaylistTreeView_DragOver(object sender, DragEventArgs e)
        {
            e.AcceptedOperation = DataPackageOperation.Move;
            // Track hover target so DragItemsCompleted knows where to insert.
            // GetPosition(null) returns root/host coordinates, which is what
            // FindElementsInHostCoordinates requires.
            _pendingDropTarget = FindContentAtPosition(e.GetPosition(null));
        }

        // External file drops from Explorer
        private async void PlaylistTreeView_Drop(object sender, DragEventArgs e)
        {
            await HandleExternalDropAsync(e);
        }

        // Internal reorders — Drop doesn't fire for intra-TreeView drags with ItemsSource;
        // DragItemsCompleted always fires when a drag started here finishes.
        private async void PlaylistTreeView_DragItemsCompleted(TreeView sender, TreeViewDragItemsCompletedEventArgs args)
        {
            var draggedContents = _draggedContents;
            var draggedSongs = _draggedSongs;
            var dropContent = _pendingDropTarget;
            var blendDrop = _pendingBlendDrop;
            _pendingBlendDrop = null;
            _blendDragTargets = null;
            _draggedContents = new List<PlaylistNodeContent>();
            _draggedSongs = new List<(Playlist, Option)>();
            _pendingDropTarget = null;
            _pendingTreeUpdate = null;

            Utils.Logger.LogInfo("DragCompleted: result={Result} blend={Blend} dragged={Count} first='{Dragged}'(L{DL}) drop='{Drop}'(L{TL})",
                args.DropResult, blendDrop != null, draggedContents.Count,
                draggedContents.FirstOrDefault()?.Name ?? "(null)", draggedContents.FirstOrDefault()?.Level ?? -1,
                dropContent?.Name ?? "(null)", dropContent?.Level ?? -1);

            if (!BlendDrop.IsTreeMove(args.DropResult, blendDrop != null))
            {
                // Cancelled, dropped elsewhere, or added to the blend: nothing in the library moves.
                // WinUI reverts its own visual reorder; repair only if a dragged node went missing.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    _dragInProgress = false;
                    RepairDraggedNodes(draggedContents);
                    if (blendDrop != null) QueueDroppedForBlend(blendDrop);
                });
                return;
            }

            if (draggedContents.Count > 0 && dropContent != null && !draggedContents.Contains(dropContent))
                await HandleInternalReorderAsync(draggedContents, draggedSongs, dropContent);

            // Apply the targeted tree update after WinUI finishes its own post-drag cleanup (which
            // is why this is deferred to Low priority). Only touches the affected node(s); no rebuild.
            var pending = _pendingTreeUpdate;
            _pendingTreeUpdate = null;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _dragInProgress = false;
                if (pending != null) pending();
                else RepairDraggedNodes(draggedContents);
            });
        }

        private async Task HandleExternalDropAsync(DragEventArgs e)
        {
            try
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var items = await e.DataView.GetStorageItemsAsync();
                var files = items
                    .OfType<Windows.Storage.StorageFile>()
                    .Select(f => f.Path)
                    .ToArray();
                if (files.Length == 0) return;

                PlaylistNodeContent? targetContent = FindContentAtPosition(e.GetPosition(null));
                GetPlaylistFromTargetNode(targetContent, out Playlist? targetPlaylist);
                if (targetPlaylist != null)
                    await AddOrInsertFilesToPlaylistAsync(targetContent, targetPlaylist, files);
            }
            catch (Exception ex)
            {
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorFileDrop(FormatExceptionMessage(ex)));
            }
        }

        private async Task HandleInternalReorderAsync(
            IReadOnlyList<PlaylistNodeContent> draggedContents,
            IReadOnlyList<(Playlist source, Option song)> draggedSongs,
            PlaylistNodeContent dropContent)
        {
            try
            {
                // Playlist reordering (Level 1 → Level 0, 1 or 2)
                if (draggedContents[0].Level == 1)
                {
                    await HandlePlaylistReorderAsync(draggedContents, dropContent);
                    return;
                }

                if (draggedSongs.Count == 0) return;

                // Where the songs land, and what they land after. The anchor is held as an Option
                // and not an index, because putting the run in order below removes songs from the
                // list and any index taken now would shift under it.
                Playlist? targetPlaylist;
                Option? anchor = null;
                if (dropContent.Level == 1)
                {
                    if (!Playlists.TryGetValue(dropContent.Name, out targetPlaylist) || targetPlaylist == null) return;
                }
                else if (dropContent.Level == 2 && dropContent.Parent != null)
                {
                    if (!Playlists.TryGetValue(dropContent.Parent.Name, out targetPlaylist) || targetPlaylist == null) return;
                    var resolved = ResolveDraggedSongs(new[] { dropContent });
                    if (resolved.Count == 0) return;
                    anchor = resolved[0].song;
                }
                else return;

                // Dropping a song onto itself is a no-op, not a move onto its own old position.
                var moves = draggedSongs.Where(m => !ReferenceEquals(m.song, anchor)).ToList();
                if (moves.Count == 0) return;

                // Every source is repopulated afterwards whether or not its move succeeded: WinUI
                // pulled the grabbed node out of ItemsSource, so a failed song still needs its row back.
                var touched = new HashSet<Playlist> { targetPlaylist };
                foreach (var (source, _) in moves) touched.Add(source);

                // Counted once for the whole drop: moving an option doesn't change how many point at a file.
                var referenceCounts = Playlist.ScdReferenceCounts(touched);

                // Cross-playlist moves each commit on their own; then the run is laid down after the anchor and saved once.
                var batch = SongMove.Run(targetPlaylist, moves, anchor, InTargetPolicy.Reorder,
                    (s, t, song, i) => MoveSongAcrossPlaylists(s, t, song, i, referenceCounts), p => p.Save());
                var landed = batch.Landed;
                var errors = batch.Errors.Select(e => SongMove.Describe(e, FormatExceptionMessage)).ToList();

                _playlistExpandedStates[targetPlaylist.Name] = true;
                _autoExpand.Release(targetPlaylist.Name); // songs moved in by the user

                // Repopulate every affected playlist after WinUI's post-drag cleanup, reveal the
                // target, and put the selection back on the songs that moved — they are what the
                // user is most likely to act on next.
                var affected = touched.ToList();
                var destination = targetPlaylist;
                var keys = landed.Select(song => SelectionKey(2, destination.Name, song.Name)).ToList();
                _pendingTreeUpdate = () =>
                {
                    foreach (var playlist in affected) SyncPlaylistNode(playlist);
                    var targetNode = FindPlaylistNode(destination.Name);
                    if (targetNode != null) targetNode.IsExpanded = true;
                    RestoreSelection(keys);
                };

                if (errors.Count > 0)
                    await ShowDialogAsync(AppStrings.Dlg_Error,
                        AppStrings.ErrorDragDrop(string.Join("\n", errors.Take(10))));
            }
            catch (Exception ex)
            {
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorDragDrop(FormatExceptionMessage(ex)));
            }
        }

        /// <summary>
        /// Moves one song into another playlist, file and all.
        ///
        /// This is ordered so that no single failure can make a song disappear. Previously it removed
        /// the song from the source and saved that FIRST, then saved the target — and because Save()
        /// silently no-opped when the target's group couldn't be resolved, songs were erased from the
        /// source, never written to the target, and their .scd moved anyway. 25 songs were lost that
        /// way.
        ///
        /// Now: pre-flight both playlists, do the ADDITIVE half first, and only then the DESTRUCTIVE
        /// half. Worst case on a mid-way failure is a duplicate, never a loss. Throws with everything
        /// rolled back, so a batch can skip the song and keep going.
        /// </summary>
        private static void MoveSongAcrossPlaylists(Playlist source, Playlist target, Option song, int insertIndex,
            IReadOnlyDictionary<string, int> referenceCounts)
        {
            if (!target.ExistsInManifest())
                throw new PlaylistSaveException(target.Name);
            if (!source.ExistsInManifest())
                throw new PlaylistSaveException(source.Name);

            string? modRoot = Utils.SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            string oldRel = Utils.ModPath.Key(Playlist.GetScdPath(song));
            // Null when the song's path is outside the mod: the entry moves, the file never does.
            string? oldFullPath = Utils.ModPath.ResolveInside(modRoot, oldRel);
            string oldSongFile = Path.GetFileName(oldRel);
            string targetScdDirectory = target.GetScdDirectoryForNewFiles();

            // The file stays put when other options also point at it (moving it would orphan them),
            // or when it is already in the target's folder (a move would only rename it to name_1).
            bool shared = referenceCounts.TryGetValue(oldRel, out int refs) && refs > 1;
            bool alreadyHere = string.Equals(Path.GetDirectoryName(oldRel) ?? "", targetScdDirectory,
                StringComparison.OrdinalIgnoreCase);
            bool moveFile = oldFullPath != null && oldRel.Length > 0 && !shared && !alreadyHere;
            if (oldFullPath == null && oldRel.Length > 0)
                Utils.Logger.LogWarn("Move of '{Song}': '{Path}' is outside the mod folder, so only the entry moves.",
                    song.Name, oldRel);

            string oldFull = oldFullPath ?? string.Empty; // only used when moveFile, which requires oldFullPath
            string newPath = oldFull;
            var keys = new List<(string key, string oldValue)>();
            if (moveFile)
            {
                string newDir = Utils.ModPath.ResolveInside(modRoot, targetScdDirectory)
                    ?? throw new InvalidOperationException("Playlist folder is outside the mod folder.");
                Directory.CreateDirectory(newDir);
                newPath = Playlist.GetNonCollidingPath(Path.Combine(newDir, oldSongFile));

                // Every game path mapped to this file follows it, not just the .scd key.
                keys = song.Files
                    .Where(kv => string.Equals(Utils.ModPath.Key(kv.Value), oldRel,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(kv => (kv.Key, kv.Value))
                    .ToList();

                // Physical move first: if it throws, nothing has been mutated yet.
                File.Move(oldFull, newPath);
                // BPM/key/duration caches are keyed by full file path, so the move orphans this
                // song's entries. Migrate them (as Cleanup()/Rename() do) or the moved song reads
                // as 0:00 and the target playlist's displayed duration comes up short.
                Utils.BPMDetector.UpdateCacheForSCD(oldFull, newPath);
                Utils.KeyDetector.UpdateCacheForSCD(oldFull, newPath);
                Utils.AiScoreCache.Default.UpdateCacheForSCD(oldFull, newPath);
                Utils.SongTagCache.Default.UpdateCacheForSCD(oldFull, newPath);
                Utils.EnergyDetector.UpdateCacheForSCD(oldFull, newPath);
                Utils.SongFileMoves.Report(oldFull, newPath);
                string newRel = Path.Combine(targetScdDirectory, Path.GetFileName(newPath));
                foreach (var (key, _) in keys)
                    song.Files[key] = newRel;
            }

            int targetIndex = Math.Clamp(insertIndex, 0, target.Options.Count);
            target.Options.Insert(targetIndex, song);
            try
            {
                target.Save();
            }
            catch
            {
                // Target write failed. Undo everything — the song is still in the source
                // playlist because we haven't touched it yet, so this leaves the user exactly
                // where they started rather than one song poorer.
                target.Options.RemoveAt(targetIndex);
                if (moveFile)
                {
                    try
                    {
                        File.Move(newPath, oldFull);
                        Utils.BPMDetector.UpdateCacheForSCD(newPath, oldFull);
                        Utils.KeyDetector.UpdateCacheForSCD(newPath, oldFull);
                        Utils.AiScoreCache.Default.UpdateCacheForSCD(newPath, oldFull);
                        Utils.SongTagCache.Default.UpdateCacheForSCD(newPath, oldFull);
                        Utils.EnergyDetector.UpdateCacheForSCD(newPath, oldFull);
                        Utils.SongFileMoves.Report(newPath, oldFull);
                    }
                    catch (Exception moveBack)
                    {
                        Utils.Logger.LogError("Move rollback: could not restore '{File}' to '{Dest}': {Error}",
                            newPath, oldFull, moveBack);
                    }
                }
                foreach (var (key, oldValue) in keys)
                    song.Files[key] = oldValue;
                throw;
            }

            // Destructive half last. The song is already committed to the target, so if this
            // throws the song exists in both playlists — recoverable, unlike losing it.
            source.Options.Remove(song);
            source.Save();
        }

        private async Task HandlePlaylistReorderAsync(
            IReadOnlyList<PlaylistNodeContent> draggedContents, PlaylistNodeContent dropContent)
        {
            try
            {
                var draggedNames = draggedContents.Where(c => c.Level == 1).Select(c => c.Name).ToList();
                if (draggedNames.Count == 0) return;
                var draggedSet = new HashSet<string>(draggedNames, StringComparer.Ordinal);

                // WinUI removes the grabbed item from ItemsSource during the drag, so Children no
                // longer contains it — and never contained the rest of a multi-selection's removal.
                // Building the list without all of them covers both.
                var root = RootPlaylistItems[0];
                var names = root.Children
                    .Where(c => c.Level == 1 && !draggedSet.Contains(c.Name))
                    .Select(c => c.Name)
                    .ToList();

                int insertIndex;
                if (dropContent.Level == 0)
                {
                    insertIndex = 0;
                }
                else if (dropContent.Level == 1)
                {
                    insertIndex = names.IndexOf(dropContent.Name);
                    if (insertIndex >= 0)
                        insertIndex++; // insert after the drop target
                    else
                        insertIndex = names.Count;
                }
                else if (dropContent.Level == 2 && dropContent.Parent != null)
                {
                    insertIndex = names.IndexOf(dropContent.Parent.Name);
                    if (insertIndex >= 0)
                        insertIndex++; // insert after the parent playlist
                    else
                        insertIndex = names.Count;
                }
                else return;

                names.InsertRange(insertIndex, draggedNames);
                Utils.Logger.LogInfo("PlaylistReorder: '{Dragged}' to index {Index}; new order: {Order}",
                    string.Join(", ", draggedNames), insertIndex, string.Join(" > ", names));

                await Task.Run(() => Playlist.ReorderAll(names));

                // Rebuild the tree from disk: WinUI's TreeView leaves the dragged node's visual out of
                // sync after a drag (it mishandles ObservableCollection.Move), so surgically moving
                // nodes rendered wrong even though the model was correct. GetAll reads the Groups
                // array in the order ReorderAll just wrote, and expansion is restored from state, so
                // a clean reload shows the right order reliably.
                var keys = draggedNames.Select(name => SelectionKey(1, root.Name, name)).ToList();
                _pendingTreeUpdate = () => { LoadPlaylists(); RestoreSelection(keys); };
            }
            catch (Exception ex)
            {
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorDragDrop(FormatExceptionMessage(ex)));
            }
        }

        private PlaylistNodeContent? FindContentAtPosition(Windows.Foundation.Point position)
        {
            var elements = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(
                position, PlaylistTreeView);
            foreach (var element in elements)
            {
                DependencyObject? current = element;
                while (current != null)
                {
                    if (current is TreeViewItem tvi &&
                        PlaylistTreeView.ItemFromContainer(tvi) is PlaylistNodeContent content)
                        return content;
                    current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
                }
            }
            return null;
        }

        private async Task AddOrInsertFilesToPlaylistAsync(
            PlaylistNodeContent? targetContent, Playlist targetPlaylist, string[] files)
        {
            if (files == null || files.Length == 0) return;
            SetProgressBarText(AppStrings.Prog_ImportingSongs);
            SetProgressBarPercent(0);

            int insertIndex = -1;
            if (targetContent != null && targetContent.Level == 2 && targetContent.Parent != null)
            {
                if (Playlists.TryGetValue(targetContent.Parent.Name, out var parentPl))
                    insertIndex = parentPl.Options.FindIndex(o => o.Name == targetContent.Name) + 1;
            }

            var dispatcherQueue = _uiDispatcherQueue;
            void ReportProgress(int percent) => dispatcherQueue.TryEnqueue(() => SetProgressBarPercent(percent));

            await Task.Run(() =>
            {
                if (insertIndex >= 0)
                    targetPlaylist.Insert(files, insertIndex, ReportProgress);
                else
                    targetPlaylist.Add(files, ReportProgress);
            });

            // Repopulate just the target playlist's songs instead of rebuilding the whole tree.
            SyncPlaylistNode(targetPlaylist);
            _autoExpand.Release(targetPlaylist.Name);
            var expandNode = FindPlaylistNode(targetPlaylist.Name);
            if (expandNode != null) expandNode.IsExpanded = true;
            ClearProgressDisplay();
            RequestAiScanAfterImport();
        }
    }
}
