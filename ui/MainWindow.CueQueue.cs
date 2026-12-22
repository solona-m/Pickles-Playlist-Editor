using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    // Load Queue: a queue saved in Cue-cumber becomes a playlist of copies of its songs.
    public sealed partial class MainWindow
    {
        private bool _queueSaving; // the window refuses to close while set

        private bool _queueDialogOpen; // one Load Queue at a time: a second dialog would hold a stale list of taken names

        private void LoadQueueButton_Click(object sender, RoutedEventArgs e) => _ = LoadCueQueueAsync();

        private async Task LoadCueQueueAsync()
        {
            if (_queueDialogOpen) return;
            _queueDialogOpen = true;
            // The caller discards the task, so everything is inside the try.
            try
            {
                string path = CueQueueFile.DefaultPath;
                if (!File.Exists(path))
                {
                    string dir = Path.GetDirectoryName(path)!;
                    var picked = await PickSingleFileFromAsync(Directory.Exists(dir) ? dir : null, ".json");
                    if (picked == null) return;
                    path = picked;
                }

                IReadOnlyList<CueSavedQueue> queues;
                try { queues = await Task.Run(() => CueQueueFile.Read(path)); }
                catch (CueQueueFileException ex)
                {
                    await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.CueQueueReadFailed(path, ex.Message));
                    return;
                }
                if (queues.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_CueQueue_Title, AppStrings.CueQueueNoQueues(path)); return; }
                if (_blendRunning) { ShowStatusNotice(AppStrings.BlendIt_Busy); return; }

                string? modRoot0 = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
                bool HasAudio(Option o) => ModPath.ResolveInside(modRoot0, Playlist.GetScdPath(o)) is { } f && File.Exists(f);
                CueResolution Resolve(CueSavedQueue q) =>
                    CueQueueResolver.Resolve(q, Settings.ModName, Playlists.Values.ToList(), HasAudio, p => p.IsVFXGroup());

                var dialog = new CueQueueDialog(queues, Resolve, Playlists.Keys.ToList()) { XamlRoot = this.Content.XamlRoot };
                if (await ShowGatedAsync(dialog) != ContentDialogResult.Primary || dialog.SelectedQueue is not { } queue) return;
                if (_blendRunning) { ShowStatusNotice(AppStrings.BlendIt_Busy); return; }

                string name = dialog.ChosenName;
                var resolution = Resolve(queue);
                if (resolution.Found.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_CueQueue_Title, AppStrings.CueQueueNoneFound(queue.Name)); return; }
                await LoadCueQueueIntoAsync(queue, name, resolution);
            }
            catch (Exception ex)
            {
                Logger.LogError("Load queue failed: {Error}", ex);
                ClearProgressDisplay();
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorCueQueue(FormatExceptionMessage(ex)));
            }
            finally { _queueDialogOpen = false; }
        }

        private async Task LoadCueQueueIntoAsync(CueSavedQueue queue, string name, CueResolution resolution)
        {
            _blendRunning = true; // before any await: update offers and blends wait, as for a blend
            RefreshBlendGate();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
            ShowBusyCancel(() => { try { cts.Cancel(); } catch (ObjectDisposedException) { } });
            try
            {
                // Wait for the gate before any write; closing is still allowed here and cancels the wait.
                if (!LibraryReadGate.Shared.IsFree) SetProgressBarText(AppStrings.Prog_WaitingForLibraryScan);
                try { await LibraryReadGate.Shared.EnterAsync(cts.Token, "copy"); }
                catch (OperationCanceledException) { return; }
                SetBusyCancelEnabled(false); // the write phase can't be cancelled

                CueImportResult? result = null;
                Exception? failure = null;
                try
                {
                    _queueSaving = true;
                    SetProgressBarText(AppStrings.Prog_CueQueueCopying);
                    string modRoot = PenumbraMeta.ModRoot;
                    string takenError = AppStrings.CueQueueNameTaken(name); // resources are read on the UI thread
                    var dispatcherQueue = _uiDispatcherQueue;
                    void ReportProgress(int percent) => dispatcherQueue.TryEnqueue(() => SetProgressBarPercent(Math.Min(percent, 99)));

                    result = await Task.Run(() =>
                    {
                        PenumbraMeta.AssertModRootUnchanged(modRoot);
                        if (Playlist.GetAll().Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException(takenError);
                        bool createdByUs = false;
                        Playlist? target = null;
                        CueImportResult imported;
                        try
                        {
                            Playlist.Create(name, "", null);
                            createdByUs = true;
                            target = Playlist.GetAll()[name];
                            var dest = target;
                            imported = CueQueueImport.Run(dest, resolution, new CueImportIo(
                                rel => NewCopyRel(modRoot, dest, rel),
                                (from, to) => CopySongFile(modRoot, from, to),
                                rel => DeleteCopiedFile(modRoot, rel),
                                () => { PenumbraMeta.AssertModRootUnchanged(modRoot); dest.Save(); }),
                                ReportProgress, cts.Token);
                        }
                        catch
                        {
                            if (createdByUs && target == null) Playlist.GetAll().TryGetValue(name, out target);
                            if (createdByUs && target != null)
                            {
                                try { RemoveCreatedPlaylist(modRoot, target); } // the original error is the one to report
                                catch (Exception ex) { Logger.LogWarn("Load queue: could not remove playlist '{Name}': {Error}", name, ex.Message); }
                            }
                            throw;
                        }
                        if (imported.Added == 0) // nothing copied: the empty playlist goes again
                        {
                            try { RemoveCreatedPlaylist(modRoot, target!); }
                            catch (Exception ex) { Logger.LogWarn("Load queue: could not remove playlist '{Name}': {Error}", name, ex.Message); }
                            return imported;
                        }
                        // Saved: a cache error must never undo that.
                        try { CopyCaches(modRoot, imported.Copied); }
                        catch (Exception ex) { Logger.LogWarn("Load queue: stats cache copy failed ({Count} songs): {Error}", imported.Copied.Count, ex.Message); }
                        return imported;
                    });
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    _queueSaving = false;
                    LibraryReadGate.Shared.Exit();
                }

                ClearProgressDisplay();
                if (failure != null || result == null)
                {
                    Logger.LogError("Load queue failed: {Error}", failure);
                    LoadPlaylists(SearchText);
                    await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorCueQueue(FormatExceptionMessage(failure ?? new InvalidOperationException())));
                    return;
                }
                if (result.Added == 0)
                {
                    LoadPlaylists(SearchText);
                    await ShowDialogAsync(AppStrings.Dlg_CueQueue_Title, CueQueueSummary(name, queue.Items.Count, result));
                    return;
                }
                ClearSearchAndFilters(); // a filter left on could hide the new playlist
                AddCreatedPlaylist(name, false);
                RequestAiScanAfterImport();
                await ShowDialogAsync(AppStrings.Dlg_CueQueue_Title, CueQueueSummary(name, queue.Items.Count, result));
            }
            finally
            {
                ClearProgressDisplay();
                EndBlendRun();
            }
        }

        /// <summary>Removes a playlist this run created, and its folder only if empty. Skipped if the mod changed: the name could be another mod's playlist.</summary>
        private static void RemoveCreatedPlaylist(string modRoot, Playlist created)
        {
            if (!string.Equals(PenumbraMeta.ModRoot, modRoot, StringComparison.OrdinalIgnoreCase))
            {
                Logger.LogWarn("Not removing playlist '{Name}': the mod folder changed.", created.Name);
                return;
            }
            created.DeleteGroupOnly();
            var referenced = Playlist.GetAll().Values.SelectMany(p => p.Options ?? new List<Option>())
                .Where(o => o?.Files != null).SelectMany(o => o.Files.Values);
            Playlist.ReclaimUnusedAudioDirectories(modRoot, new[] { created.GetScdDirectoryForNewFiles() }, referenced, onlyIfEmpty: true);
        }

        // The copy goes in the new playlist's own folder, under the source file's name (numbered if taken).
        private static string NewCopyRel(string modRoot, Playlist target, string srcRel)
        {
            string dir = target.GetScdDirectoryForNewFiles();
            string fullDir = ModPath.ResolveInside(modRoot, dir) ?? throw new InvalidOperationException("Playlist folder is outside the mod folder.");
            Directory.CreateDirectory(fullDir);
            string full = Playlist.GetNonCollidingPath(Path.Combine(fullDir, Path.GetFileName(Playlist.NormalizeRelativeModPath(srcRel))));
            return Path.Combine(dir, Path.GetFileName(full));
        }

        private static void CopySongFile(string modRoot, string fromRel, string toRel)
        {
            string from = ModPath.ResolveInside(modRoot, fromRel) ?? throw new InvalidOperationException("The song's file is outside the mod folder.");
            string to = ModPath.ResolveInside(modRoot, toRel) ?? throw new InvalidOperationException("The copy would be outside the mod folder.");
            File.Copy(from, to, overwrite: false);
        }

        private static void DeleteCopiedFile(string modRoot, string rel)
        {
            try { if (ModPath.ResolveInside(modRoot, rel) is { } full && File.Exists(full)) File.Delete(full); }
            catch (Exception ex) { Logger.LogWarn("Load queue: could not remove copy '{Rel}': {Error}", rel, ex.Message); }
        }

        // BPM, key and energy per file; AI score and tags in one batch each.
        private static void CopyCaches(string modRoot, IReadOnlyList<(string FromRel, string ToRel)> copied)
        {
            var full = copied.Select(c => (From: Path.Combine(modRoot, c.FromRel), To: Path.Combine(modRoot, c.ToRel))).ToList();
            foreach (var (from, to) in full)
            {
                BPMDetector.CopyCacheForSCD(from, to);
                KeyDetector.CopyCacheForSCD(from, to);
                EnergyDetector.CopyCacheForSCD(from, to);
            }
            AiScoreCache.Default.CopyCacheForSCD(full);
            SongTagCache.Default.CopyCacheForSCD(full);
        }

        private static string CueQueueSummary(string name, int total, CueImportResult result)
        {
            var sb = new StringBuilder(result.Added == 0 ? AppStrings.CueQueueNoneCopied(name) : AppStrings.CueQueueCreated(name, result.Added, total));
            if (result.Missed.Count > 0) sb.AppendLine().AppendLine().AppendLine(AppStrings.CueQueue_SkippedHeader);
            foreach (var m in result.Missed.Take(10))
            {
                string reason = m.Reason switch
                {
                    CueMissReason.OtherMod => AppStrings.CueQueueSkipOtherMod(m.Detail),
                    CueMissReason.NotFound => AppStrings.CueQueue_SkipNotFound,
                    CueMissReason.NoAudio => AppStrings.CueQueue_SkipNoAudio,
                    CueMissReason.Repeat => AppStrings.CueQueue_SkipRepeat,
                    _ => AppStrings.CueQueueSkipCopyFailed(m.Detail),
                };
                sb.AppendLine($"• {OptionStatsNaming.BaseName(m.Item.OptionName).Trim()}: {reason}");
            }
            if (result.Missed.Count > 10) sb.AppendLine(AppStrings.AndMore(result.Missed.Count - 10));
            return sb.ToString().TrimEnd();
        }
    }
}
