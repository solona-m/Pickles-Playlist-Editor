using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    // Blend it: every N songs of a playlist mixed into one, saved in a new "<playlist> Blends".
    public sealed partial class MainWindow
    {
        private MenuFlyoutItem _blendItMenuItem = null!;

        // Songs Blend it could use, without file I/O (the menu is gated on this).
        private int BlendItSongCount(PlaylistNodeContent node) =>
            Playlists.TryGetValue(node.Name, out var pl)
                ? pl.Options.Count(o => !IsPlaceholder(o) && !string.IsNullOrEmpty(Playlist.GetScdPath(o))) : 0;

        private async void BlendItMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_blendRunning) { ShowStatusNotice(AppStrings.BlendIt_Busy); return; }
                if (_contextMenuNode is not { Level: 1 } node || !Playlists.TryGetValue(node.Name, out var playlist)) return;

                // The whole playlist, filter or not; songs whose file is gone are left out.
                string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
                var songs = GetSongTargetsForNode(node)
                    .Where(t => !IsPlaceholder(t.option) && !string.IsNullOrEmpty(Playlist.GetScdPath(t.option)))
                    .Where(t => ModPath.ResolveInside(modRoot, Playlist.GetScdPath(t.option)) is { } f && File.Exists(f))
                    .Select(t => new BlendSource(OptionStatsNaming.BaseName(t.option.Name ?? "").Trim(), t.playlist.Name ?? "", Playlist.GetScdPath(t.option)))
                    .ToList();
                int size = Settings.BlendItGroupSize;
                var groups = BlendIt.Groups(songs, size);
                if (groups.Count == 0) { await ShowDialogAsync(AppStrings.Dlg_BlendIt_Title, AppStrings.BlendItTooFew(playlist.Name)); return; }

                string target = BlendIt.TargetName(playlist.Name, Playlists.Keys);
                var answer = await ShowDialogAsync(AppStrings.Dlg_BlendIt_Title,
                    AppStrings.BlendItConfirm(songs.Count, playlist.Name, size, groups.Count, target), AppStrings.Btn_Yes, null, AppStrings.Btn_No);
                if (answer != ContentDialogResult.Primary) return;
                await DoBlendItAsync(playlist.Name, groups);
            }
            catch (Exception ex)
            {
                Logger.LogError("Blend it failed: {Error}", ex);
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorBlend(FormatExceptionMessage(ex)));
            }
        }

        /// <summary>One mix per group, in order. A failed group is listed and the run goes on; mixes saved are kept on cancel.</summary>
        private async Task DoBlendItAsync(string source, IReadOnlyList<IReadOnlyList<BlendSource>> groups)
        {
            if (_blendRunning || groups.Count == 0) return;
            _blendRunning = true; // before any await
            RefreshBlendGate();

            // Captured once: a stems decline unticks the box mid-run.
            var options = BlendOptionsFromPane();
            bool stems = BlendAiStemsCheckBox.IsChecked == true;
            string modRoot = PenumbraMeta.ModRoot;
            string takenFormat = AppStrings.BlendItTargetTaken("{0}");
            var dispatcherQueue = _uiDispatcherQueue;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
            ShowBusyCancel(() => { try { cts.Cancel(); } catch (ObjectDisposedException) { } });

            string? target = null;
            bool createdThisRun = false;
            int savedInTarget = 0;
            var savedNames = new List<string>();
            var skipped = new List<(string Name, BlendSkipReason Reason, string Error)>();
            int m = groups.Count;

            Exception? TooLong(IReadOnlyList<BlendSource> group)
            {
                var full = group.Select(s => Path.Combine(modRoot, s.ScdRel)).ToList();
                var estimate = BlendPreview.EstimateLength(full.Select(BPMDetector.TryGetCachedDurationAt).ToList(),
                    full.Select(BPMDetector.TryGetCachedBpmAt).ToList(), options);
                return BlendPreview.IsTooLong(estimate) ? new BlendTooLongException(estimate!.Value) : null;
            }

            async Task<string> BlendAndSave(int k, IReadOnlyList<BlendSource> group, CancellationToken ct)
            {
                int slice = k * 100 / m, span = Math.Max(1, 100 / m);
                void Show(BlendProgress p)
                {
                    SetBusyCancelEnabled(p.CanCancel);
                    SetProgressBarText(AppStrings.ProgBlendIt(k + 1, m, p.Waiting ? AppStrings.Prog_WaitingForLibraryScan : p.Phase switch
                    {
                        BlendPhase.Preparing => AppStrings.ProgBlendPreparing(p.Done + 1, p.Total),
                        BlendPhase.Analysing => AppStrings.ProgBlendAnalysing(p.Done + 1, p.Total),
                        BlendPhase.Separating => StemsProgressText(p),
                        BlendPhase.Rendering => AppStrings.Prog_BlendRendering,
                        _ => AppStrings.Prog_BlendSaving,
                    }));
                    SetProgressBarPercent(Math.Min(slice + p.Percent * span / 100, 99)); // 100 would clear the overlay mid-run
                }

                string mixName = BlendIt.NextMixName(group.Select(s => s.DisplayName).ToList(), savedNames);
                Show(new BlendProgress(BlendPhase.Preparing, 0, group.Count, 0, true));
                var resolver = stems ? CreateStemsResolver() : null;
                using var render = await Task.Run(() => BlendJob.Run(new BlendRequest(mixName, group, options, stems), modRoot,
                    new Progress<BlendProgress>(Show), ct, resolveStems: resolver == null ? null : resolver.Resolve));
                ct.ThrowIfCancellationRequested();

                Show(new BlendProgress(BlendPhase.Saving, 0, 1, 85, false));
                void ReportProgress(int percent) => dispatcherQueue.TryEnqueue(() =>
                    SetProgressBarPercent(Math.Min(slice + (85 + Math.Clamp(percent, 0, 100) * 14 / 100) * span / 100, 99)));
                string songName = mixName;
                try
                {
                    _blendSaving = true;
                    await Task.Run(() =>
                    {
                        PenumbraMeta.AssertModRootUnchanged(modRoot);
                        if (target == null || !Playlist.GetAll().ContainsKey(target))
                        {
                            var all = Playlist.GetAll();
                            target = BlendIt.TargetName(source, all.Keys);
                            if (all.ContainsKey(target)) throw new InvalidOperationException(string.Format(takenFormat, target));
                            Playlist.Create(target, "", null);
                            createdThisRun = true;
                            savedInTarget = 0;
                        }
                        var blends = Playlist.GetAll()[target];
                        blends.Add(new[] { render.Wav }, ReportProgress, modRoot, ImportOptions.ForBlend(mixName));
                        songName = blends.Options.Last().Name;
                    });
                }
                catch
                {
                    // A target this run made that holds none of its mixes goes again, so nothing empty is left behind.
                    if (createdThisRun && savedInTarget == 0 && target != null)
                    {
                        string empty = target;
                        await Task.Run(() => RemoveEmptyBlendItTarget(modRoot, empty));
                        createdThisRun = false;
                    }
                    LoadPlaylists(SearchText);
                    throw;
                }
                finally { _blendSaving = false; }

                savedInTarget++;
                savedNames.Add(songName);
                skipped.AddRange(render.Skipped);
                return songName;
            }

            try
            {
                var result = await BlendItRunner.RunAsync(groups, BlendAndSave, cts.Token, TooLong);
                if (result.Saved > 0 && target != null)
                {
                    ClearSearchAndFilters(); // a filter left on could hide the new mixes
                    AddCreatedPlaylist(target, false);
                    RequestAiScanAfterImport();
                }
                ClearProgressDisplay();
                if (result.Cancelled) ShowStatusNotice(AppStrings.BlendItCancelled(result.Saved, m));
                if (result.Cancelled && result.Groups.All(g => g.Error == null)) return;
                await ShowDialogAsync(AppStrings.Dlg_BlendIt_Title, BlendItSummary(result, m, target, skipped));
            }
            catch (Exception ex)
            {
                Logger.LogError("Blend it failed: {Error}", ex);
                ClearProgressDisplay();
                await ShowDialogAsync(AppStrings.Dlg_Error, AppStrings.ErrorBlend(FormatExceptionMessage(ex)));
            }
            finally
            {
                _blendSaving = false;
                ClearProgressDisplay();
                EndBlendRun();
            }
        }

        private static void RemoveEmptyBlendItTarget(string modRoot, string name)
        {
            try
            {
                if (!Playlist.GetAll().TryGetValue(name, out var pl)) return;
                pl.DeleteGroupOnly();
                var referenced = Playlist.GetAll().Values.SelectMany(p => p.Options ?? new List<Option>())
                    .Where(o => o?.Files != null).SelectMany(o => o.Files.Values);
                Playlist.ReclaimUnusedAudioDirectories(modRoot, new[] { pl.GetScdDirectoryForNewFiles() }, referenced, onlyIfEmpty: true);
            }
            catch (Exception ex) { Logger.LogWarn("Blend it: could not remove the empty playlist '{Name}': {Error}", name, ex.Message); }
        }

        private static string BlendItSummary(BlendItResult result, int total, string? target,
            IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> skipped)
        {
            var sb = new StringBuilder(result.Saved > 0 && target != null ? AppStrings.BlendItDone(result.Saved, total, target) : AppStrings.BlendIt_NoneSaved);
            var failed = result.Groups.Where(g => g.Error != null).ToList();
            if (failed.Count > 0) sb.AppendLine().AppendLine().AppendLine(AppStrings.BlendIt_FailedHeader);
            foreach (var g in failed)
                sb.AppendLine(AppStrings.BlendItGroupLine(string.Join(", ", g.Songs.Select(s => s.DisplayName)), BlendItFailureText(g.Error!)));
            sb.Append(SkippedText(skipped));
            return sb.ToString().TrimEnd();
        }

        // As DoBlendAsync words them.
        private static string BlendItFailureText(Exception ex) => ex switch
        {
            BlendNotEnoughSongsException e => AppStrings.Blend_NotEnoughSongs + SkippedText(e.Skipped).TrimEnd(),
            BlendNoDiskSpaceException e => AppStrings.BlendNoDiskSpace($"{e.NeededBytes / (1024 * 1024)} MB"),
            BlendTooLongException e => AppStrings.BlendTooLong(BlendPreview.Format(e.Length)),
            BlendTrackTooShortException e => AppStrings.BlendTrackTooShort(e.Track),
            _ => FormatExceptionMessage(ex),
        };
    }
}
