using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    public sealed partial class MainWindow
    {
        private MenuFlyoutItem _blendMenuItem = null!;
        private bool _blendRunning;   // update offers wait while set
        private bool _blendSaving;    // the window refuses to close while set
        private bool _updateOfferDeferred;

        private void BlendButton_Click(object sender, RoutedEventArgs e) => _ = DoBlendAsync(SongTargetsFor(SelectedNodes()));

        private void BlendMenuItem_Click(object sender, RoutedEventArgs e) => _ = DoBlendAsync(GetSongTargets());

        /// <summary>Mixes the songs DJ-style, off the UI thread, then imports the mix into the Blends playlist.</summary>
        private async Task DoBlendAsync(List<(Playlist playlist, Option option)> targets)
        {
            if (_blendRunning || targets.Count < 2) return;
            _blendRunning = true; // before the dialog, so a second click can't queue another blend
            BlendRequest request;
            try
            {
                var tracks = targets.Select(t =>
                {
                    string rel = Playlist.GetScdPath(t.option) ?? "";
                    return new BlendDialog.Track(new BlendSource(OptionStatsNaming.BaseName(t.option.Name ?? "").Trim(), t.playlist.Name ?? "", rel),
                        BPMDetector.TryGetCachedBpm(rel), KeyDetector.TryGetCachedKey(rel), BPMDetector.TryGetCachedDuration(rel));
                }).ToList();
                var blendsNames = Playlists.TryGetValue(BlendJob.PlaylistName, out var current)
                    ? current.Options.Select(o => o.Name ?? "").ToList() : new List<string>();

                var dialog = new BlendDialog(tracks, blendsNames) { XamlRoot = this.Content.XamlRoot };
                if (await ShowGatedAsync(dialog) != ContentDialogResult.Primary || dialog.Request is not { } chosen) { EndBlendRun(); return; }
                request = chosen;
            }
            catch { EndBlendRun(); throw; }

            string modRoot = PenumbraMeta.ModRoot;
            string vfxRefusal = AppStrings.Blend_BlendsNotPlaylist;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
            ShowBusyCancel(() => { try { cts.Cancel(); } catch (ObjectDisposedException) { } });

            void Show(BlendProgress p)
            {
                SetBusyCancelEnabled(p.CanCancel);
                SetProgressBarText(p.Waiting ? AppStrings.Prog_WaitingForLibraryScan : p.Phase switch
                {
                    BlendPhase.Preparing => AppStrings.ProgBlendPreparing(p.Done + 1, p.Total),
                    BlendPhase.Analysing => AppStrings.ProgBlendAnalysing(p.Done + 1, p.Total),
                    BlendPhase.Rendering => AppStrings.Prog_BlendRendering,
                    _ => AppStrings.Prog_BlendSaving,
                });
                SetProgressBarPercent(Math.Min(p.Percent, 99)); // 100 would clear the overlay mid-blend
            }

            bool saved = false;
            try
            {
                Show(new BlendProgress(BlendPhase.Preparing, 0, request.Sources.Count, 0, true));
                var progress = new Progress<BlendProgress>(Show);
                using var render = await Task.Run(() => BlendJob.Run(request, modRoot, progress, cts.Token));

                cts.Token.ThrowIfCancellationRequested(); // a Cancel or close after the last render check still wins
                _blendSaving = true;
                Show(new BlendProgress(BlendPhase.Saving, 0, 1, 85, false));
                var dispatcherQueue = _uiDispatcherQueue;
                void ReportProgress(int percent) => dispatcherQueue.TryEnqueue(() => SetProgressBarPercent(85 + Math.Clamp(percent, 0, 100) * 14 / 100));

                bool existed = false;
                string songName = request.Name;

                try
                {
                    await Task.Run(() =>
                    {
                    PenumbraMeta.AssertModRootUnchanged(modRoot);
                    existed = Playlist.GetAll().ContainsKey(BlendJob.PlaylistName);
                    if (existed && Playlist.GetAll()[BlendJob.PlaylistName].IsVFXGroup()) throw new InvalidOperationException(vfxRefusal);
                    if (!existed) Playlist.Create(BlendJob.PlaylistName, "", null);
                    var blends = Playlist.GetAll()[BlendJob.PlaylistName];
                    blends.Add(new[] { render.Wav }, ReportProgress, modRoot, ImportOptions.ForBlend(request.Name));
                    songName = blends.Options.Last().Name;
                    });
                }
                catch { _blendSaving = false; LoadPlaylists(SearchText); throw; } // a half-finished save may have touched Blends
                _blendSaving = false; // saved: closing is fine again, even with the summary open
                saved = true;

                AddCreatedPlaylist(BlendJob.PlaylistName, existed);
                var playlistNode = FindPlaylistNode(BlendJob.PlaylistName);
                if (playlistNode != null && FindSongNode(playlistNode, songName) != null)
                    RestoreSelection(new[] { SelectionKey(2, BlendJob.PlaylistName, songName) });
                else
                    ShowStatusNotice(AppStrings.BlendSavedHidden(songName));
                UpdateSelectionCommands();
                RequestAiScanAfterImport();

                ClearProgressDisplay();
                await ShowDialogAsync(AppStrings.Dlg_BlendComplete_Title, Summary(songName, render));
            }
            catch (OperationCanceledException)
            {
                ShowStatusNotice(AppStrings.Blend_Cancelled);
            }
            catch (Exception ex)
            {
                Logger.LogError("Blend failed: {Error}", ex);
                ClearProgressDisplay();
                string message = ex switch
                {
                    BlendNotEnoughSongsException e => AppStrings.Blend_NotEnoughSongs + SkippedText(e.Skipped),
                    BlendNoDiskSpaceException e => AppStrings.BlendNoDiskSpace($"{e.NeededBytes / (1024 * 1024)} MB"),
                    BlendTooLongException e => AppStrings.BlendTooLong(BlendDialog.Format(e.Length)),
                    BlendTrackTooShortException e => AppStrings.BlendTrackTooShort(e.Track),
                    InvalidOperationException e when e.Message == vfxRefusal => vfxRefusal,
                    _ => AppStrings.ErrorBlend(FormatExceptionMessage(ex)),
                };
                await ShowDialogAsync(AppStrings.Dlg_Error, message);
                if (saved) LoadPlaylists(SearchText); // the mix is on disk; rebuild the tree a failed refresh left behind
            }
            finally
            {
                _blendSaving = false;
                ClearProgressDisplay();
                EndBlendRun();
            }
        }

        private void EndBlendRun()
        {
            _blendRunning = false;
            if (_updateOfferDeferred) { _updateOfferDeferred = false; _ = CheckForUpdatesAsync(); }
        }

        private static string Summary(string songName, BlendRender render)
        {
            var sb = new StringBuilder(AppStrings.BlendComplete(songName, BlendJob.PlaylistName));
            if (render.Transitions.Count > 0) sb.AppendLine().AppendLine();
            foreach (var (from, to, t) in render.Transitions)
                sb.AppendLine(AppStrings.BlendTransitionLine(from, to, AppStrings.BlendReason(t.Reason, t.Bars, t.BarPhaseUncertain)));
            sb.Append(SkippedText(render.Skipped));
            return sb.ToString().TrimEnd();
        }

        private static string SkippedText(IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> skipped)
        {
            if (skipped.Count == 0) return "";
            var sb = new StringBuilder().AppendLine().AppendLine().AppendLine(AppStrings.Blend_SkippedHeader);
            foreach (var (name, reason, error) in skipped)
                sb.AppendLine($"• {name}: " + reason switch
                {
                    BlendSkipReason.OutsideMod => AppStrings.Blend_SkipOutsideMod,
                    BlendSkipReason.Silent => AppStrings.Blend_SkipSilent,
                    _ => error,
                });
            return sb.ToString();
        }
    }
}
