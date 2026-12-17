using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VfxEditor.ScdFormat;
using VfxEditor.ScdFormat.Music.Data;

namespace Pickles_Playlist_Editor
{
    public sealed partial class MainWindow
    {
        // Held so RightTapped can switch it off for a multi-selection; every other item batches.
        private MenuFlyoutItem _renameMenuItem = null!;
        // Refilled on every right-click from all playlists, so ones hidden by the search still show.
        private MenuFlyoutSubItem _moveToMenuItem = null!;

        private MenuFlyout BuildContextMenu()
        {
            var flyout = new MenuFlyout();
            var extract = new MenuFlyoutItem { Text = AppStrings.Menu_ExtractAudio };
            extract.Click += ExtractAudioMenuItem_Click;
            var normalize = new MenuFlyoutItem { Text = AppStrings.Menu_NormalizeAudio };
            normalize.Click += NormalizeAudioMenuItem_Click;
            var rename = new MenuFlyoutItem { Text = AppStrings.Menu_Rename };
            rename.Click += RenameMenuItem_Click;
            _renameMenuItem = rename;
            flyout.Items.Add(rename);
            _moveToMenuItem = new MenuFlyoutSubItem { Text = AppStrings.Menu_MoveToPlaylist };
            flyout.Items.Add(_moveToMenuItem);
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(extract);
            flyout.Items.Add(normalize);
            flyout.Items.Add(new MenuFlyoutSeparator());
            var eq = new MenuFlyoutItem { Text = AppStrings.Menu_ManageEQ };
            eq.Click += ApplyEqSettingsMenuItem_Click;
            flyout.Items.Add(eq);
            flyout.Items.Add(new MenuFlyoutSeparator());
            var computeStats = new MenuFlyoutItem { Text = AppStrings.Menu_ComputeStats };
            computeStats.Click += ComputeStatsMenuItem_Click;
            flyout.Items.Add(computeStats);
            var rerank = new MenuFlyoutItem { Text = AppStrings.Menu_RerankEnergy };
            rerank.Click += RerankEnergyMenuItem_Click;
            flyout.Items.Add(rerank);
            var backfill = new MenuFlyoutItem { Text = AppStrings.Menu_BackfillTags };
            backfill.Click += BackfillTagsMenuItem_Click;
            flyout.Items.Add(backfill);
            var renameFromTags = new MenuFlyoutItem { Text = AppStrings.Menu_RenameFromTags };
            renameFromTags.Click += RenameFromTagsMenuItem_Click;
            flyout.Items.Add(renameFromTags);
            var lookUpArtists = new MenuFlyoutItem { Text = AppStrings.Menu_LookUpArtists };
            lookUpArtists.Click += LookUpArtistsMenuItem_Click;
            flyout.Items.Add(lookUpArtists);
            flyout.Items.Add(new MenuFlyoutSeparator());
            _addToBlendMenuItem = new MenuFlyoutItem { Text = AppStrings.Menu_AddToBlend };
            _addToBlendMenuItem.Click += AddToBlendMenuItem_Click;
            flyout.Items.Add(_addToBlendMenuItem);
            _blendItMenuItem = new MenuFlyoutItem { Text = AppStrings.Menu_BlendIt };
            _blendItMenuItem.Click += BlendItMenuItem_Click;
            flyout.Items.Add(_blendItMenuItem);
            return flyout;
        }

        private MenuFlyout BuildRootContextMenu()
        {
            var flyout = new MenuFlyout();
            var normalize = new MenuFlyoutItem { Text = AppStrings.Menu_NormalizeAudio };
            normalize.Click += NormalizeAudioMenuItem_Click;
            flyout.Items.Add(normalize);
            var computeStats = new MenuFlyoutItem { Text = AppStrings.Menu_ComputeStats };
            computeStats.Click += ComputeStatsMenuItem_Click;
            flyout.Items.Add(computeStats);
            var rerank = new MenuFlyoutItem { Text = AppStrings.Menu_RerankEnergy };
            rerank.Click += RerankEnergyMenuItem_Click;
            flyout.Items.Add(rerank);
            var backfill = new MenuFlyoutItem { Text = AppStrings.Menu_BackfillTags };
            backfill.Click += BackfillTagsMenuItem_Click;
            flyout.Items.Add(backfill);
            var renameFromTags = new MenuFlyoutItem { Text = AppStrings.Menu_RenameFromTags };
            renameFromTags.Click += RenameFromTagsMenuItem_Click;
            flyout.Items.Add(renameFromTags);
            var lookUpArtists = new MenuFlyoutItem { Text = AppStrings.Menu_LookUpArtists };
            lookUpArtists.Click += LookUpArtistsMenuItem_Click;
            flyout.Items.Add(lookUpArtists);
            return flyout;
        }

        private void PopulateMoveToMenu()
        {
            try
            {
                var songNodes = _contextMenuNodes.Where(n => n.Level == 2 && !SongMove.IsPlaceholder(n.Name)).ToList();
                bool show = _contextMenuNodes.Count > 0 && _contextMenuNodes.All(n => n.Level == 2) && songNodes.Count > 0;
                _moveToMenuItem.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                _moveToMenuItem.Items.Clear();
                if (!show) return;
                var sourceNames = songNodes.Select(n => n.Parent?.Name ?? "").ToList();
                var targets = SongMove.Targets(Playlists.Values, sourceNames, p => p.IsVFXGroup());
                foreach (var p in targets)
                {
                    var item = new MenuFlyoutItem { Text = p.Name, Tag = p.Name };
                    item.Click += MoveToPlaylistMenuItem_Click;
                    _moveToMenuItem.Items.Add(item);
                }
                _moveToMenuItem.IsEnabled = targets.Count > 0;
            }
            catch (Exception ex)
            {
                Utils.Logger.LogError("Move-to menu: {Error}", ex);
                _moveToMenuItem.Visibility = Visibility.Collapsed;
            }
        }

        private async void MoveToPlaylistMenuItem_Click(object sender, object e)
        {
            try
            {
                if ((sender as MenuFlyoutItem)?.Tag is string name)
                    await MoveSongsToPlaylistAsync(name);
            }
            catch (Exception ex)
            {
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorMoveSongs(FormatExceptionMessage(ex)));
            }
        }

        // Resolved by name at click time, with no await before the batch, so nothing can swap Playlists mid-move.
        private async Task MoveSongsToPlaylistAsync(string targetName)
        {
            if (!Playlists.TryGetValue(targetName, out var target) || target == null)
            {
                await ShowDialogAsync(AppStrings.Dlg_Error,
                    AppStrings.ErrorMoveSongs(FormatExceptionMessage(new PlaylistSaveException(targetName))));
                return;
            }
            var moves = ResolveDraggedSongs(_contextMenuNodes.Where(n => n.Level == 2 && !SongMove.IsPlaceholder(n.Name)));
            if (moves.Count == 0) return;

            var touched = new HashSet<Playlist> { target };
            foreach (var (source, _) in moves) touched.Add(source);
            var referenceCounts = Playlist.ScdReferenceCounts(touched);

            var batch = SongMove.Run(target, moves, null, InTargetPolicy.StayPut,
                (s, t, song, i) => MoveSongAcrossPlaylists(s, t, song, i, referenceCounts), p => p.Save());

            _playlistExpandedStates[target.Name] = true;
            _autoExpand.Release(target.Name); // songs moved in by the user
            if (IsFilterActive) LoadPlaylists(SearchTextBox.Text.Trim());
            else
            {
                foreach (var playlist in touched) SyncPlaylistNode(playlist);
                var targetNode = FindPlaylistNode(target.Name);
                if (targetNode != null) targetNode.IsExpanded = true;
            }
            RestoreSelection(batch.Landed.Select(s => SelectionKey(2, target.Name, s.Name)).ToList());

            if (IsFilterActive)
            {
                string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
                int hidden = SongMove.CountHiddenBySearch(SearchTextBox.Text.Trim(), target.Name, batch.Moved,
                    song => SongTagCache.Default.TryGetForRel(Playlist.GetScdPath(song) ?? "", modRoot),
                    song => PassesSearchFilter(song, Playlist.GetScdPath(song), modRoot));
                if (hidden > 0) ShowStatusNotice(AppStrings.MovedHiddenBySearch(hidden, target.Name));
            }

            if (batch.Errors.Count > 0)
            {
                var lines = batch.Errors.Select(e => SongMove.Describe(e, FormatExceptionMessage));
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorMoveSongs(string.Join("\n", lines.Take(10))));
            }
        }

        private async void RenameMenuItem_Click(object sender, object e)
        {
            var node = _contextMenuNode;
            if (node == null || (node.Level != 1 && node.Level != 2))
                return;

            await RenameNodeAsync(node);
        }

        private async void ExtractAudioMenuItem_Click(object sender, object e)
        {
            var targetSongs = GetSongTargets();
            if (targetSongs.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_ExtractAudio_Title, AppStrings.Dlg_ExtractAudio_NoSongs); return; }
            // A folder per playlist whenever a whole playlist was picked, or the extraction spans
            // several, so same-named songs can't land on each other. Just some songs out of one
            // playlist go straight into the folder the user chose.
            bool foldersPerPlaylist = _contextMenuNodes.Any(n => n.Level != 2)
                || targetSongs.Select(t => t.playlist).Distinct().Count() > 1;
            string? outputFolder = await PickFolderAsync("Choose output folder for extracted OGG files");
            if (string.IsNullOrWhiteSpace(outputFolder)) return;
            SetProgressBarText(AppStrings.Prog_ExtractingAudio);
            SetProgressBarPercent(0);
            int extracted = 0;
            var errors = new List<string>();
            await Task.Run(() =>
            {
                foreach (var (playlist, option) in targetSongs)
                {
                    try
                    {
                        string outputDir = foldersPerPlaylist
                            ? Path.Combine(outputFolder, SanitizeFileName(playlist.Name))
                            : outputFolder;
                        // Base name only — the stats suffix is for display, not for filenames.
                        string outPath = GetUniquePath(outputDir, SanitizeFileName(OptionStatsNaming.BaseName(option.Name)), ".ogg");
                        string fullScdPath = Path.Combine(Settings.PenumbraLocation, Settings.ModName, Playlist.GetScdPath(option));
                        ScdOggExtractor.ExtractOgg(fullScdPath, outPath);
                        extracted++;
                    }
                    catch (Exception ex) { errors.Add($"{playlist.Name}/{option.Name}: {ex.Message}"); }
                    finally { SetProgressBarPercent((int)((extracted + errors.Count) / (double)targetSongs.Count * 100)); }
                }
            });
            SetProgressBarPercent(100);
            ShowOperationSummary(AppStrings.Summary_ExtractAudio, extracted, targetSongs.Count, errors);
        }

        private async void NormalizeAudioMenuItem_Click(object sender, object e)
        {
            var targetSongs = GetSongTargets();
            if (targetSongs.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_NormalizeAudio_Title, AppStrings.Dlg_NoSongs); return; }
            var confirm = await ShowDialogAsync(AppStrings.Dlg_NormalizeAudio_Title,
                AppStrings.NormalizeConfirm(targetSongs.Count),
                AppStrings.Btn_Yes, null, AppStrings.Btn_No);
            if (confirm != ContentDialogResult.Primary) return;
            SetProgressBarText(AppStrings.Prog_NormalizingAudio);
            SetProgressBarPercent(0);
            int normalized = 0;
            var errors = new List<string>();
            string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            bool cancelled = false;
            await Task.Run(() =>
            {
                foreach (var (playlist, option) in targetSongs)
                {
                    // One reader of the library at a time, so a stats analysis can't store features of the old audio.
                    bool waited = !LibraryReadGate.Shared.IsFree;
                    if (waited) SetProgressBarText(AppStrings.Prog_WaitingForLibraryScan);
                    try { LibraryReadGate.Shared.Enter(_closingCts.Token, "rewrite"); }
                    catch (OperationCanceledException) { cancelled = true; break; }
                    try
                    {
                        if (waited) SetProgressBarText(AppStrings.Prog_NormalizingAudio);
                        NormalizeSongAudio(option, modRoot); normalized++;
                    }
                    catch (Exception ex) { errors.Add($"{playlist.Name}/{option.Name}: {ex.Message}"); }
                    finally
                    {
                        LibraryReadGate.Shared.Exit();
                        SetProgressBarPercent((int)((normalized + errors.Count) / (double)targetSongs.Count * 100));
                    }
                }
            });
            if (cancelled) return;
            SetProgressBarPercent(100);
            RecomputePlaylistDurations();
            ShowOperationSummary(AppStrings.Summary_NormalizeAudio, normalized, targetSongs.Count, errors);
        }

        private async void ApplyEqSettingsMenuItem_Click(object sender, object e)
        {
            await OpenEqualizerWorkflowAsync();
        }

        private async void ComputeStatsMenuItem_Click(object sender, object e)
        {
            var targetSongs = GetSongTargets();
            if (targetSongs.Count == 0) { await ShowDialogAsync(AppStrings.Menu_ComputeStats, AppStrings.Dlg_NoSongs); return; }
            // In the background (status bar, no overlay); the summary and the AI phase follow when it finishes.
            if (!StartStatsRun(targetSongs, StatsPassKind.Manual))
                await ShowDialogAsync(AppStrings.Menu_ComputeStats, AppStrings.Get("Stats_AlreadyRunning"));
        }

        /// <summary>
        /// The songs the open context menu acts on: every row it was opened over — the selection, or
        /// the single right-clicked row — expanded to songs. Deduped, because selecting a playlist
        /// and some of its songs must not process those songs twice.
        /// </summary>
        private List<(Playlist playlist, Option option)> GetSongTargets() => SongTargetsFor(_contextMenuNodes);

        private List<(Playlist playlist, Option option)> SongTargetsFor(IEnumerable<PlaylistNodeContent> nodes)
        {
            var results = new List<(Playlist, Option)>();
            var seen = new HashSet<Option>();
            foreach (var node in nodes)
                foreach (var target in GetSongTargetsForNode(node))
                    if (seen.Add(target.option))
                        results.Add(target);
            return results;
        }

        private List<(Playlist playlist, Option option)> GetSongTargetsForNode(PlaylistNodeContent node)
        {
            var results = new List<(Playlist, Option)>();
            if (node.Level == 2 && node.Parent != null)
            {
                if (Playlists.TryGetValue(node.Parent.Name, out var pl))
                {
                    var opt = pl.Options.FirstOrDefault(x => x.Name == node.Name);
                    if (opt != null && !string.IsNullOrEmpty(Playlist.GetScdPath(opt)))
                        results.Add((pl, opt));
                }
                return results;
            }
            if (node.Level == 1 && Playlists.TryGetValue(node.Name, out var playlist))
            {
                foreach (var opt in playlist.Options)
                    if (!string.IsNullOrEmpty(Playlist.GetScdPath(opt)))
                        results.Add((playlist, opt));
                return results;
            }
            if (node.Level == 0)
                return Library.SongTargets(Playlists.Values);
            return results;
        }

        private async Task OpenEqualizerWorkflowAsync()
        {
            var targets = GetSongTargets();
            if (targets.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_Equalizer_Title, AppStrings.Dlg_NoSongs); return; }
            var dialog = new EqualizerDialog { XamlRoot = this.Content.XamlRoot };
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;
            await ApplyEqualizerSettingsToTargetsAsync(targets, dialog.SelectedSettings);
        }

        private async Task ApplyEqualizerSettingsToTargetsAsync(
            List<(Playlist playlist, Option option)> targets, EqualizerSettings settings)
        {
            var confirm = await ShowDialogAsync(AppStrings.Dlg_ApplyEQ_Title,
                AppStrings.ApplyEQConfirm(targets.Count),
                AppStrings.Btn_Yes, null, AppStrings.Btn_No);
            if (confirm != ContentDialogResult.Primary) return;
            SetProgressBarText(AppStrings.Prog_ApplyingEQSettings);
            SetProgressBarPercent(0);
            int updated = 0;
            var errors = new List<string>();
            string filterChain = settings.ToFilterChain();
            string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            bool cancelled = false;
            await Task.Run(() =>
            {
                int total = targets.Count, current = 0;
                foreach (var (playlist, option) in targets)
                {
                    current++;
                    if (!LibraryReadGate.Shared.IsFree) SetProgressBarText(AppStrings.Prog_WaitingForLibraryScan);
                    try { LibraryReadGate.Shared.Enter(_closingCts.Token, "rewrite"); }
                    catch (OperationCanceledException) { cancelled = true; break; }
                    try
                    {
                        SetProgressBarText(AppStrings.ApplyingEQ(current, total));
                        ApplyEqualizerSettingsToSongAudio(option, filterChain, modRoot);
                        updated++;
                    }
                    catch (Exception ex) { errors.Add($"{playlist.Name}/{option.Name}: {ex.Message}"); }
                    finally
                    {
                        LibraryReadGate.Shared.Exit();
                        SetProgressBarPercent((int)((updated + errors.Count) / (double)total * 100));
                    }
                }
            });
            if (cancelled) return;
            SetProgressBarPercent(100);
            RecomputePlaylistDurations();
            ShowOperationSummary(AppStrings.Summary_ApplyEQ, updated, targets.Count, errors);
        }

        private static void NormalizeSongAudio(Option option, string? modRoot)
        {
            string fullScdPath = ContainedScdPath(option, modRoot);
            if (!File.Exists(fullScdPath)) throw new FileNotFoundException("SCD not found.", fullScdPath);
            string tempRoot = Path.Combine(Path.GetTempPath(), "pickles-normalize", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            string ogg = Path.Combine(tempRoot, "source.ogg");
            try
            {
                ScdOggExtractor.ExtractOgg(fullScdPath, ogg);
                // Normalize explicitly so the right-click action works regardless of the
                // "Normalize volume" setting, then suppress ImportOgg's implicit pass so
                // we don't normalize twice when that setting happens to be enabled.
                FFMpeg.NormalizeVolume(ogg);
                bool oldNorm = Settings.NormalizeVolume;
                Settings.NormalizeVolume = false;
                try
                {
                    var scd = ScdFile.Import(fullScdPath);
                    if (scd.Audio.Count == 0) throw new InvalidOperationException("No audio entries in SCD.");
                    var old = scd.Audio[0];
                    scd.Replace(old, ScdVorbis.ImportOgg(ogg, old));
                    using var w = new BinaryWriter(new FileStream(fullScdPath, FileMode.Create, FileAccess.Write, FileShare.None));
                    scd.Write(w);
                    EnergyDetector.Forget(fullScdPath); // new audio, new measurement
                }
                finally { Settings.NormalizeVolume = oldNorm; }
            }
            finally { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
        }

        // The song's .scd, refused before any I/O when the mod is unset or the path leaves the mod folder.
        private static string ContainedScdPath(Option option, string? modRoot)
        {
            if (modRoot == null) throw new InvalidOperationException("Mod folder is not set.");
            return ModPath.ResolveInside(modRoot, Playlist.GetScdPath(option))
                ?? throw new InvalidOperationException("Song file is outside the mod folder; it was not changed.");
        }

        private static void ApplyEqualizerSettingsToSongAudio(Option option, string filterChain, string? modRoot)
        {
            string fullScdPath = ContainedScdPath(option, modRoot);
            if (!File.Exists(fullScdPath)) throw new FileNotFoundException("SCD not found.", fullScdPath);
            string tempRoot = Path.Combine(Path.GetTempPath(), "pickles-equalizer", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            string ogg = Path.Combine(tempRoot, "source.ogg");
            try
            {
                ScdOggExtractor.ExtractOgg(fullScdPath, ogg);
                FFMpeg.Equalize(ogg, filterChain);
                bool oldNorm = Settings.NormalizeVolume;
                Settings.NormalizeVolume = false;
                var scd = ScdFile.Import(fullScdPath);
                Settings.NormalizeVolume = oldNorm;
                if (scd.Audio.Count == 0) throw new InvalidOperationException("No audio entries in SCD.");
                var old = scd.Audio[0];
                scd.Replace(old, ScdVorbis.ImportOgg(ogg, old));
                using var w = new BinaryWriter(new FileStream(fullScdPath, FileMode.Create, FileAccess.Write, FileShare.None));
                scd.Write(w);
                EnergyDetector.Forget(fullScdPath); // new audio, new measurement
            }
            finally { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
        }

        private static string SanitizeFileName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "audio";
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            return string.IsNullOrWhiteSpace(cleaned) ? "audio" : cleaned;
        }

        private static string GetUniquePath(string folder, string fileNameNoExt, string extension)
        {
            Directory.CreateDirectory(folder);
            string candidate = Path.Combine(folder, fileNameNoExt + extension);
            if (!File.Exists(candidate)) return candidate;
            int idx = 1;
            while (true)
            {
                candidate = Path.Combine(folder, $"{fileNameNoExt}_{idx}{extension}");
                if (!File.Exists(candidate)) return candidate;
                idx++;
            }
        }
    }
}
