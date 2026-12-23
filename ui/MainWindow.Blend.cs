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
        private bool _blendRunning;   // update offers wait while set
        private bool _blendSaving;    // the window refuses to close while set
        private bool _updateOfferDeferred;

        /// <summary>Mixes the queued songs DJ-style, off the UI thread, then imports the mix into the Blends playlist.</summary>
        private async Task DoBlendAsync(BlendRequest request)
        {
            if (_blendRunning || request.Sources.Count < 2) return;
            _blendRunning = true; // before any await, so a second click can't start another blend
            RefreshBlendGate();   // disables the pane until the run ends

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
                    BlendPhase.Separating => StemsProgressText(p),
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
                var stems = request.AiStems ? CreateStemsResolver() : null;
                using var render = await Task.Run(() => BlendJob.Run(request, modRoot, progress, cts.Token, resolveStems: stems == null ? null : stems.Resolve));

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

                ClearSearchAndFilters(); // a filter left on could hide the new mix
                AddCreatedPlaylist(BlendJob.PlaylistName, existed);
                RefreshBlendDefaultName(force: true); // after the refresh: the queue stays, its old name is taken now
                var playlistNode = FindPlaylistNode(BlendJob.PlaylistName);
                if (playlistNode != null && FindSongNode(playlistNode, songName) is { } songNode)
                {
                    RestoreSelection(new[] { SelectionKey(2, BlendJob.PlaylistName, songName) });
                    BringNodeIntoView(songNode, playlistNode);
                }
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
                    BlendTooLongException e => AppStrings.BlendTooLong(BlendPreview.Format(e.Length)),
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
            RefreshBlendGate();
            if (_updateOfferDeferred) { _updateOfferDeferred = false; _ = CheckForUpdatesAsync(); }
        }

        private static string Summary(string songName, BlendRender render)
        {
            var sb = new StringBuilder(AppStrings.BlendComplete(songName, BlendJob.PlaylistName));
            if (render.Transitions.Count > 0) sb.AppendLine().AppendLine();
            int i = 0;
            foreach (var (from, to, t) in render.Transitions)
            {
                string reason = AppStrings.BlendReason(t.Reason, t.Bars, t.BarPhaseUncertain, t.Mode);
                if (t.DrumSwapBeat != null) reason = AppStrings.BlendDrumsFirst(reason);
                if (render.StemTransitions.Contains(i++)) reason = AppStrings.BlendAiStems(reason);
                if (render.StemTransitions.Contains(i - 1)) reason = AppStrings.BlendStemMoves(reason, RenderedMovesText(t.Moves, t.AutoMoves, t.Bars));
                else if (!t.Moves.IsAuto) reason = AppStrings.BlendStemMovesUnused(reason);
                sb.AppendLine(AppStrings.BlendTransitionLine(from, to, reason));
            }
            AppendStemsFallback(sb, render);
            sb.Append(SkippedText(render.Skipped));
            sb.Append(ShortenedText(render.Shortened));
            return sb.ToString().TrimEnd();
        }

        private static string ShortenedText(IReadOnlyList<string> songs) =>
            songs.Count == 0 ? "" : new StringBuilder().AppendLine().AppendLine().AppendLine(AppStrings.BlendLongPause(string.Join(", ", songs))).ToString();

        private static string SkippedText(IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> skipped)
        {
            if (skipped.Count == 0) return "";
            var sb = new StringBuilder().AppendLine().AppendLine().AppendLine(AppStrings.Blend_SkippedHeader);
            foreach (var (name, reason, error) in skipped)
                sb.AppendLine($"• {name}: " + reason switch
                {
                    BlendSkipReason.OutsideMod => AppStrings.Blend_SkipOutsideMod,
                    BlendSkipReason.Silent => AppStrings.Blend_SkipSilent,
                    BlendSkipReason.TooShort => AppStrings.Blend_SkipTooShort,
                    _ => error,
                });
            return sb.ToString();
        }
    }
}
