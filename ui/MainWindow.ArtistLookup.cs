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
    // Look up artists: title-only songs matched by audio fingerprint on AcoustID, renamed "Title - Artist".
    public sealed partial class MainWindow
    {
        private bool _artistLookupRunning; // UI thread only

        private async void LookUpArtistsMenuItem_Click(object sender, object e)
        {
            string title = AppStrings.Summary_LookUpArtists;
            if (_closingCts.IsCancellationRequested) return;
            if (_tagRenameRunning || _backfillRunning || _artistLookupRunning) { await ShowDialogAsync(title, AppStrings.Get("ArtistLookup_AlreadyRunning")); return; }
            await LookUpArtistsAsync(GetSongTargets(), quiet: false);
        }

        private async Task LookUpArtistsAsync(List<(Playlist playlist, Option option)> songs, bool quiet)
        {
            string title = AppStrings.Summary_LookUpArtists;
            if (AcoustIdKey.Value is not { } key) { if (!quiet) await ShowDialogAsync(title, AppStrings.Get("ArtistLookup_NoKey")); return; }
            if (!Fpcalc.Available) { if (!quiet) await ShowDialogAsync(title, AppStrings.Get("ArtistLookup_NoFpcalc")); return; }
            var targets = songs.Where(t => !t.playlist.IsVFXGroup()).ToList();
            string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            if (targets.Count == 0 || modRoot == null) { if (!quiet) await ShowDialogAsync(title, AppStrings.Dlg_NoSongs); return; }

            _artistLookupRunning = true;
            try { await RunArtistLookupAsync(title, targets, modRoot, key, quiet); }
            catch (OperationCanceledException) when (_closingCts.IsCancellationRequested) { }
            catch (Exception ex) { Logger.LogError("Look up artists failed: {Error}", ex); }
            finally
            {
                HideBusyCancel();
                ClearProgressDisplay();
                _artistLookupRunning = false;
            }
        }

        private async Task RunArtistLookupAsync(string title, List<(Playlist playlist, Option option)> targets, string modRoot, string key, bool quiet = false)
        {
            string modKey = ModKey();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
            var ct = cts.Token;
            var entries = StatsPlan.Snapshot(targets, Playlist.GetScdPath, o => _backfilledOptions.Contains(o));
            var namesByPlaylist = targets.Select(t => t.playlist).Distinct().ToDictionary(pl => pl.Name ?? "",
                pl => (IReadOnlyList<string>)pl.Options.Where(o => o?.Name != null).Select(o => o.Name).ToList(), StringComparer.Ordinal);

            // Tags only: no audio is read before the user agrees.
            SetProgressBarText(AppStrings.Get("Prog_RenameFromTagsReading"));
            var gens = new Dictionary<string, long>(StringComparer.Ordinal);
            var tagsByRel = await Task.Run(() => ResolveTagsForRename(entries, modRoot, gens, ct), ct);
            var selection = ArtistLookupPlan.Select(entries, rel => tagsByRel.GetValueOrDefault(rel));
            ClearProgressDisplay();
            if (selection.Candidates.Count == 0)
            {
                var notLookedUp = new Dictionary<ArtistSkip, int> { [ArtistSkip.Mashup] = selection.Mashup, [ArtistSkip.NoUsableTitle] = selection.NoUsableTitle };
                if (!quiet) await ShowDialogAsync(title, ArtistLookupText.NothingToLookUp(notLookedUp, AppStrings.Get));
                return;
            }

            if (!Settings.ArtistLookupConsented)
            {
                var answer = await ShowDialogAsync(AppStrings.Get("ArtistLookup_Consent_Title"), AppStrings.Get("ArtistLookup_Consent"),
                    AppStrings.Get("ArtistLookup_Consent_Continue"), null, AppStrings.Btn_Cancel);
                if (answer != ContentDialogResult.Primary || ct.IsCancellationRequested) return;
                Settings.ArtistLookupConsented = true;
            }

            var paths = selection.Candidates.Select(c => SongTagCache.FullPathOf(c.Entry.Rel, modRoot)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            ShowBusyCancel(() => { try { cts.Cancel(); } catch (ObjectDisposedException) { } });
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                SetProgressBarText(string.Format(AppStrings.Get("Prog_ArtistLookup"), Math.Min(p.Done + 1, p.Total), p.Total));
                SetProgressBarPercent(Math.Min(99, Math.Max(1, p.Done * 100 / Math.Max(1, p.Total))));
            });
            SetProgressBarText(string.Format(AppStrings.Get("Prog_ArtistLookup"), 1, paths.Count));
            ArtistLookupResults results;
            using (var client = new AcoustIdClient(key))
            {
                var deps = new ArtistLookupDeps(t => LibraryReadGate.Shared.Enter(t, "acoustid"), () => LibraryReadGate.Shared.Exit(),
                    WaveformStore.Default.HashOf, Fpcalc.OfScd, (fp, t) => client.LookupAsync(fp.Duration, fp.Value, t), AcoustIdCache.Default);
                results = await Task.Run(() => ArtistLookupRun.RunAsync(paths, deps, progress, ct));
            }
            HideBusyCancel();
            ClearProgressDisplay();
            Logger.LogInfo("Look up artists: {Songs} songs, {Hits} from cache, {Queried} asked, stop: {Stop}, rejected: {Rejected}",
                paths.Count, results.CacheHits, results.Queried, results.Stop, results.RejectedText);
            if (_closingCts.IsCancellationRequested) return;
            switch (results.Stop)
            {
                case LookupStop.Cancelled: await ShowDialogAsync(title, AppStrings.Get("ArtistLookup_Stopped")); return;
                case LookupStop.InvalidKey: await ShowDialogAsync(title, AppStrings.Get("ArtistLookup_InvalidKey")); return;
                case LookupStop.Refused: await ShowDialogAsync(title, string.Format(AppStrings.Get("ArtistLookup_Refused"), results.StopCode)); return;
                case LookupStop.Unreachable: await ShowDialogAsync(title, AppStrings.Get("ArtistLookup_Unreachable")); return;
            }

            var (plan, built) = ArtistLookupPlan.Build(selection.Candidates,
                rel => results.Recordings.TryGetValue(SongTagCache.FullPathOf(rel, modRoot), out var recs) ? recs : null,
                rel => results.Failures.TryGetValue(SongTagCache.FullPathOf(rel, modRoot), out var why) ? why : null,
                namesByPlaylist, rel => AiScoreCache.Key(SongTagCache.FullPathOf(rel, modRoot)));
            var skipped = new Dictionary<ArtistSkip, int>(built);
            if (selection.Mashup > 0) skipped[ArtistSkip.Mashup] = selection.Mashup;
            if (selection.NoUsableTitle > 0) skipped[ArtistSkip.NoUsableTitle] = selection.NoUsableTitle;
            if (plan.Order.Count == 0 && plan.ToWrite.Count == 0) { await ShowDialogAsync(title, ArtistLookupText.Skips(skipped, AppStrings.Get)); return; }

            string runRoot = Path.Combine(await Task.Run(BackupDrive.SongFilesRoot), PenumbraMeta.SnapshotFolderNameForMod(),
                DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
            var choice = await ShowDialogAsync(title, ArtistLookupText.Confirm(plan, skipped, selection.Candidates.Count, runRoot, AppStrings.Get),
                AppStrings.Get("RenameFromTags_Rename"), AppStrings.Get("ArtistLookup_RenameAndSave"), AppStrings.Btn_Cancel);
            if (choice == ContentDialogResult.None || ct.IsCancellationRequested) return;

            SetProgressBarText(title);
            var errors = new List<string>();
            var applied = ApplyRenamePlan(plan, modKey, errors, ct);
            bool stopped = applied.Stopped;
            string? renamesFile = null;
            if (applied.Saved.Count > 0)
            {
                string file = runRoot + ".renames.txt"; // beside the dated backup folder, so copying that folder back stays the restore
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, ArtistLookupText.RenameList(applied.Saved), new UTF8Encoding(false));
                    renamesFile = file;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.LogWarn("Look up artists: renames list not saved: {Error}", ex.Message);
                }
            }
            if (IsFilterActive) LoadPlaylists(SearchTextBox.Text.Trim());

            TagWriteCounts? written = null;
            if (choice == ContentDialogResult.Secondary && !stopped && plan.ToWrite.Count > 0)
            {
                try
                {
                    CheckMod(modKey);
                    written = await Task.Run(() => WriteTagsIntoSongs(plan.ToWrite, modRoot, runRoot, gens, errors, ct));
                }
                catch (OperationCanceledException) { stopped = true; }
            }
            ClearProgressDisplay();
            Logger.LogInfo("Look up artists: {Renamed} of {Planned} renamed, {Written} song files tagged", applied.Renamed, plan.Order.Count, written?.Written ?? 0);
            if (_closingCts.IsCancellationRequested) return;
            RefreshSongTooltips();

            var result = new TagRenameResult(applied.Renamed, plan.Order.Count, 0, 0, plan.NameTaken,
                Math.Max(0, applied.Reached - applied.Renamed - applied.Reverted), written != null, written?.Written ?? 0, written?.AlreadyTagged ?? 0,
                written?.CantHold ?? 0, written?.LayoutChanged ?? 0, written?.ChangedMeanwhile ?? 0, runRoot, errors,
                stopped || written?.Stopped == true);
            await ShowDialogAsync(title, ArtistLookupText.Summary(skipped, result, renamesFile, AppStrings.Get));
        }
    }
}
