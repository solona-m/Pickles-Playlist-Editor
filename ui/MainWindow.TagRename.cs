using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    // Rename from tags: "Title - Artist" names for existing songs, and optionally the tags written into their SCDs.
    public sealed partial class MainWindow
    {
        private bool _tagRenameRunning; // UI thread only

        private sealed record TagWriteCounts(int Written, int AlreadyTagged, int CantHold, int LayoutChanged, int ChangedMeanwhile, bool Stopped);
        private sealed record RenameApplyResult(int Renamed, int Reverted, int Reached, bool Stopped, IReadOnlyList<StatsRenameChange> Saved);

        private async void RenameFromTagsMenuItem_Click(object sender, object e)
        {
            string title = AppStrings.Get("Summary_RenameFromTags");
            if (_closingCts.IsCancellationRequested) return;
            if (_tagRenameRunning || _backfillRunning) { await ShowDialogAsync(title, AppStrings.Get("RenameFromTags_AlreadyRunning")); return; }
            if (_artistLookupRunning) { await ShowDialogAsync(title, AppStrings.Get("ArtistLookup_AlreadyRunning")); return; }
            await RenameFromTagsAsync(GetSongTargets(), quiet: false);
        }

        private async Task RenameFromTagsAsync(List<(Playlist playlist, Option option)> songs, bool quiet)
        {
            string title = AppStrings.Get("Summary_RenameFromTags");
            var targets = songs.Where(t => !t.playlist.IsVFXGroup()).ToList();
            string? modRoot = SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            if (targets.Count == 0 || modRoot == null) { if (!quiet) await ShowDialogAsync(title, AppStrings.Dlg_NoSongs); return; }

            _tagRenameRunning = true;
            try { await RunRenameFromTagsAsync(title, targets, modRoot, quiet); }
            catch (Exception ex) { Logger.LogError("Rename from tags failed: {Error}", ex); }
            finally
            {
                ClearProgressDisplay();
                _tagRenameRunning = false;
            }
        }

        private async Task RunRenameFromTagsAsync(string title, List<(Playlist playlist, Option option)> targets, string modRoot, bool quiet = false)
        {
            string modKey = ModKey();
            var ct = _closingCts.Token;
            var entries = StatsPlan.Snapshot(targets, Playlist.GetScdPath, o => _backfilledOptions.Contains(o));
            var namesByPlaylist = targets.Select(t => t.playlist).Distinct().ToDictionary(pl => pl.Name ?? "",
                pl => (IReadOnlyList<string>)pl.Options.Where(o => o?.Name != null).Select(o => o.Name).ToList(), StringComparer.Ordinal);

            SetProgressBarText(AppStrings.Get("Prog_RenameFromTagsReading"));
            var gens = new Dictionary<string, long>(StringComparer.Ordinal);
            var tagsByRel = await Task.Run(() => ResolveTagsForRename(entries, modRoot, gens, ct), ct);
            var plan = TagRename.Plan(entries, rel => tagsByRel.GetValueOrDefault(rel), namesByPlaylist,
                rel => AiScoreCache.Key(SongTagCache.FullPathOf(rel, modRoot)));
            ClearProgressDisplay();
            if (plan.Order.Count == 0 && plan.ToWrite.Count == 0)
            {
                if (!quiet) await ShowDialogAsync(title, AppStrings.Get("RenameFromTags_NothingToRename"));
                return;
            }

            string runRoot = Path.Combine(await Task.Run(BackupDrive.SongFilesRoot), PenumbraMeta.SnapshotFolderNameForMod(),
                DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
            var choice = await ShowDialogAsync(title, TagRenameText.Confirm(plan, runRoot, AppStrings.Get),
                AppStrings.Get("RenameFromTags_Rename"), AppStrings.Get("RenameFromTags_RenameAndSave"), AppStrings.Btn_Cancel);
            if (choice == ContentDialogResult.None || ct.IsCancellationRequested) return;

            SetProgressBarText(AppStrings.Get("Summary_RenameFromTags"));
            var errors = new List<string>();
            var applied = ApplyRenamePlan(plan, modKey, errors, ct);
            int renamed = applied.Renamed, reverted = applied.Reverted, reached = applied.Reached;
            bool stopped = applied.Stopped;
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
            Logger.LogInfo("Rename from tags: {Renamed} of {Planned} renamed, {Written} song files tagged", renamed, plan.Order.Count, written?.Written ?? 0);
            if (_closingCts.IsCancellationRequested) return;
            RefreshSongTooltips();

            var result = new TagRenameResult(renamed, plan.Order.Count, plan.NoTitle, plan.Unchanged, plan.NameTaken,
                Math.Max(0, reached - renamed - reverted), written != null, written?.Written ?? 0, written?.AlreadyTagged ?? 0,
                written?.CantHold ?? 0, written?.LayoutChanged ?? 0, written?.ChangedMeanwhile ?? 0, runRoot, errors,
                stopped || written?.Stopped == true);
            await ShowDialogAsync(title, TagRenameText.Summary(result, AppStrings.Get));
        }

        // Renames playlist by playlist; a playlist whose save fails is reverted and its changes never reach Saved.
        private RenameApplyResult ApplyRenamePlan(TagRenamePlan plan, string modKey, List<string> errors, CancellationToken ct)
        {
            int renamed = 0, reverted = 0, reached = 0; // reached: planned renames in playlists the run got to
            bool stopped = false;
            var saved = new List<StatsRenameChange>(); // only playlists that saved
            var plannedIn = plan.Order.GroupBy(o => o.Entry.PlaylistName).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var snapshots = new SnapshotBatch(); // one manifest snapshot for the whole run
            try
            {
                foreach (string name in plan.Order.Select(o => o.Entry.PlaylistName).Distinct().ToList())
                {
                    ct.ThrowIfCancellationRequested();
                    CheckMod(modKey);
                    reached += plannedIn[name];
                    if (!Playlists.TryGetValue(name, out var pl)) continue; // renamed meanwhile
                    var (changes, dirty, _) = StatsRename.ApplyOne(pl, plan.Names, Playlist.GetScdPath, _backfilledPlaylists.Contains(pl),
                        requireSamePlaylist: true);
                    if (!dirty) continue;
                    try
                    {
                        using (snapshots.Enter()) pl.Save();
                        _backfilledPlaylists.Remove(pl);
                        renamed += changes.Count;
                        saved.AddRange(changes);
                    }
                    catch (Exception ex)
                    {
                        StatsRename.Revert(changes);
                        reverted += changes.Count;
                        errors.Add($"{pl.Name}: {ex.Message}");
                        Logger.LogWarn("Rename from tags: playlist '{Name}' could not be saved: {Error}", pl.Name, ex.Message);
                        continue;
                    }
                    try { UpdateStatsNodes(pl, changes); }
                    catch (Exception ex) { Logger.LogWarn("Rename from tags: tree update failed for '{Name}': {Error}", pl.Name, ex.Message); }
                }
            }
            catch (OperationCanceledException) { stopped = true; }
            return new RenameApplyResult(renamed, reverted, reached, stopped, saved);
        }

        // Cached tags, or the SCD's own read once; generations kept for the write guard. One flush.
        private static Dictionary<string, SongTags?> ResolveTagsForRename(IReadOnlyList<StatsEntry> entries, string modRoot,
            Dictionary<string, long> gens, CancellationToken ct)
        {
            var result = new Dictionary<string, SongTags?>(StringComparer.Ordinal);
            LibraryReadGate.Shared.Enter(ct, "tags");
            try
            {
                using (ThreadPriorityScope.Background())
                {
                    foreach (var e in entries)
                    {
                        if (result.ContainsKey(e.Rel)) continue;
                        ct.ThrowIfCancellationRequested();
                        string full = SongTagCache.FullPathOf(e.Rel, modRoot);
                        long gen = SongTagCache.Default.Generation(full);
                        gens[AiScoreCache.Key(full)] = gen;
                        var tags = SongTagCache.Default.TryGet(full);
                        if (tags == null && ModPath.ResolveInside(modRoot, e.Rel) is { } io && File.Exists(io))
                        {
                            try { tags = SongTagReader.Read(io); }
                            catch (Exception ex) { Logger.LogWarn("Rename from tags: could not read {Rel}: {Error}", e.Rel, ex.Message); }
                            if (tags is { } t) SongTagCache.Default.StoreIfUnchanged(full, t, gen);
                        }
                        result[e.Rel] = tags;
                    }
                }
            }
            finally
            {
                LibraryReadGate.Shared.Exit();
                try { SongTagCache.Default.Flush(); } catch (Exception ex) { Logger.LogWarn("Rename from tags: tag cache not saved: {Error}", ex.Message); }
            }
            return result;
        }

        // One SCD at a time, each through the read gate; closing stops before the next song.
        private TagWriteCounts WriteTagsIntoSongs(IReadOnlyList<(string Rel, SongTags Embed)> toWrite, string modRoot, string runRoot,
            Dictionary<string, long> gens, List<string> errors, CancellationToken ct)
        {
            int written = 0, already = 0, cantHold = 0, layout = 0, changed = 0;
            bool stopped = false;
            var songErrors = new List<string>();
            using (ThreadPriorityScope.Background())
            {
                for (int i = 0; i < toWrite.Count; i++)
                {
                    var (rel, embed) = toWrite[i];
                    try { LibraryReadGate.Shared.Enter(_closingCts.Token, "rewrite"); }
                    catch (OperationCanceledException) { stopped = true; break; }
                    try
                    {
                        SetProgressBarText(string.Format(AppStrings.Get("Prog_SavingTags"), i + 1, toWrite.Count));
                        SetProgressBarPercent(Math.Min(99, Math.Max(1, i * 100 / toWrite.Count)));
                        if (ModPath.ResolveInside(modRoot, rel) is not { } io || TagRename.BackupPathFor(runRoot, rel) is not { } backup)
                        {
                            songErrors.Add($"{rel}: {AppStrings.Get("RenameFromTags_OutsideMod")}");
                            continue;
                        }
                        if (!File.Exists(io)) { changed++; continue; }
                        string full = SongTagCache.FullPathOf(rel, modRoot);
                        long gen = gens.TryGetValue(AiScoreCache.Key(full), out long g) ? g : SongTagCache.Default.Generation(full);
                        var r = ScdTagWriter.Write(io, embed, backup, () => SongTagCache.Default.Generation(full) == gen);
                        switch (r.Outcome)
                        {
                            case TagWriteOutcome.Written:
                                written++;
                                try { WaveformStore.Default.CarryOver(r.OldHash!, r.NewHash!); }
                                catch (Exception ex) { Logger.LogWarn("Rename from tags: waveform not carried for {Rel}: {Error}", rel, ex.Message); }
                                if (SongTagReader.Read(io) is { } now) SongTagCache.Default.StoreIfUnchanged(full, now, gen);
                                break;
                            case TagWriteOutcome.AlreadyTagged: already++; break;
                            case TagWriteOutcome.NotPlainVorbis or TagWriteOutcome.MultiStream: cantHold++; break;
                            case TagWriteOutcome.LayoutChanged or TagWriteOutcome.CommentsLost: layout++; break;
                            case TagWriteOutcome.ChangedMeanwhile: changed++; break;
                        }
                    }
                    catch (Exception ex)
                    {
                        songErrors.Add($"{rel}: {ex.Message}");
                        Logger.LogWarn("Rename from tags: tags not saved into {Rel}: {Error}", rel, ex.Message);
                    }
                    finally { LibraryReadGate.Shared.Exit(); }
                    if (ct.IsCancellationRequested) { stopped = true; break; }
                }
            }
            try { SongTagCache.Default.Flush(); } catch (Exception ex) { Logger.LogWarn("Rename from tags: tag cache not saved: {Error}", ex.Message); }
            lock (errors) errors.AddRange(songErrors);
            return new TagWriteCounts(written, already, cantHold, layout, changed, stopped);
        }
    }
}
