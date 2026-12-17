using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    // Update Metadata: backfill tags, rename from tags, look up artists, compute stats, re-rank energy, in that order.
    public sealed partial class MainWindow
    {
        private bool _metadataRunning; // UI thread only

        private async void UpdateMetadataMenuItem_Click(object sender, object e)
        {
            string title = AppStrings.Get("Summary_UpdateMetadata");
            if (_closingCts.IsCancellationRequested) return;
            if (_metadataRunning || _backfillRunning || _tagRenameRunning || _artistLookupRunning || _statsGate.IsRunning)
            {
                await ShowDialogAsync(title, AppStrings.Get("UpdateMetadata_AlreadyRunning"));
                return;
            }
            var targets = GetSongTargets();
            if (targets.Count == 0) { await ShowDialogAsync(title, AppStrings.Dlg_NoSongs); return; }

            _metadataRunning = true;
            try
            {
                // Tags first, so the renames and the artist lookup see them; renames keep the same Option objects.
                await BackfillTagsAsync(targets, quiet: true);
                if (_closingCts.IsCancellationRequested) return;
                await RenameFromTagsAsync(targets, quiet: true);
                if (_closingCts.IsCancellationRequested) return;
                await LookUpArtistsAsync(targets, quiet: true);
                if (_closingCts.IsCancellationRequested) return;
                if (_statsGate.TryBegin(StatsPassKind.Manual, out var stats))
                    await RunStatsPassAsync(stats, targets);
                if (_closingCts.IsCancellationRequested) return;
                if (Settings.ShowEnergyInName && _statsGate.TryBegin(StatsPassKind.Manual, out var rerank))
                    await RunStatsPassAsync(rerank, targets, rerankEnergy: true);
            }
            catch (Exception ex) { Logger.LogError("Update metadata failed: {Error}", ex); }
            finally { _metadataRunning = false; }
        }
    }
}
