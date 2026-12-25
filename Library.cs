using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using VfxEditor.ScdFormat;

namespace Pickles_Playlist_Editor
{
    public static partial class Library
    {
        /// <summary>Every song in these playlists that has an SCD, in playlist then option order; not deduped.</summary>
        internal static List<(Playlist playlist, Option option)> SongTargets(IEnumerable<Playlist> playlists)
        {
            var results = new List<(Playlist, Option)>();
            foreach (var pl in playlists)
                foreach (var opt in pl.Options)
                    if (!string.IsNullOrEmpty(Playlist.GetScdPath(opt)))
                        results.Add((pl, opt));
            return results;
        }

        public static void Cleanup()
        {
            var failed = new List<string>();
            // Counted once for the pass, not once per playlist. If that read fails, each playlist counts for itself.
            Dictionary<string, int>? referenceCounts = null;
            try { referenceCounts = Playlist.ScdReferenceCounts(MainWindow.Playlists.Values); }
            catch (Exception ex) { Utils.Logger.LogWarn("Cleanup: could not count shared audio up front: {Error}", ex.Message); }
            foreach (var playlist in MainWindow.Playlists.Values)
            {
                // One unsaveable playlist must not abort the organize pass for every other one,
                // nor escape into the void event handler that invokes this and crash the app.
                try { playlist.Cleanup(referenceCounts); }
                catch (Exception ex)
                {
                    Utils.Logger.LogError("Cleanup skipped '{Name}': {Error}", playlist.Name, ex);
                    failed.Add(playlist.Name);
                }
            }
            if (failed.Count > 0)
                Utils.Logger.LogWarn("Cleanup: skipped {Count} playlist(s) that could not be saved: {Names}",
                    failed.Count, string.Join(", ", failed));
        }

        // Rewrites every song's name suffix to match the current display settings. Reads the
        // BPM/key/duration caches only — never re-detects — so this stays fast enough to run
        // straight after the settings dialog closes. Songs with nothing cached keep a bare name.
        public static List<string> RefreshStatNames()
        {
            var errors = new List<string>();
            var parts = OptionStatsNaming.Parts.FromSettings();
            var all = Playlist.GetAll();
            string modRoot = Path.Combine(Settings.PenumbraLocation, Settings.ModName);
            // One ranking per pass; a tag is only ever added here, never changed.
            EnergyLibraryState? energy = null;
            try { energy = EnergyLibrary.FromCaches(all.Values.Where(p => p.Options != null).SelectMany(p => p.Options), modRoot, Settings.BaselineScdKey); }
            catch (Exception ex) { Utils.Logger.LogWarn("RefreshStatNames: no energy tags this pass: {Error}", ex.Message); }

            foreach (var playlist in all.Values)
            {
                bool touched = false;
                foreach (var option in playlist.Options)
                {
                    // string.Equals, not option.Name.Equals: Name comes straight from the manifest
                    // and a missing key leaves it null, which must not abort the whole pass.
                    if (option == null) continue;
                    if (string.Equals(option.Name, "Off", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(option.Name, "Default", StringComparison.OrdinalIgnoreCase)) continue;

                    string rel = Playlist.GetScdPath(option);
                    if (string.IsNullOrEmpty(rel)) continue;

                    string before = option.Name;
                    OptionStatsNaming.UpdateName(
                        option,
                        BPMDetector.TryGetCachedBpm(rel),
                        KeyDetector.TryGetCachedKey(rel),
                        BPMDetector.TryGetCachedDuration(rel),
                        energy?.ScoreOf(AiScoreCache.Key(Path.Combine(modRoot, rel))),
                        parts);
                    touched |= option.Name != before;
                }

                if (!touched) continue;

                // As in Cleanup: one unsaveable playlist must not abort the pass for the rest.
                try { playlist.Save(); }
                catch (Exception ex)
                {
                    Utils.Logger.LogError("RefreshStatNames skipped '{Name}': {Error}", playlist.Name, ex);
                    errors.Add(playlist.Name);
                }
            }

            return errors;
        }

        // Rebuilds every library SCD's headers from the canonical default.scd plus the app's
        // current settings, keeping each file's existing audio. Copies NumChannels from
        // default.scd. Self-heals older files written with the now-fixed Bypass bug.
        public static List<string> ConvertToStereo(Action<int> progress)
        {
            var errors = new List<string>();

            var allOptions = Playlist.GetAll().Values
                .SelectMany(p => p.Options)
                .ToList();
            int total = allOptions.Count;
            int done = 0;

            byte[] defaultBytes = File.ReadAllBytes(Path.Combine(Directory.GetCurrentDirectory(), "default.scd"));

            string? modRoot = Utils.SongTagCache.ModRootOrNull(Settings.PenumbraLocation, Settings.ModName);
            if (modRoot == null)
                return new List<string> { "Mod folder is not set." };

            foreach (var option in allOptions)
            {
                string rel = Playlist.GetScdPath(option);
                if (!string.IsNullOrEmpty(rel))
                {
                    string? scdPath = Utils.ModPath.ResolveInside(modRoot, rel);
                    if (scdPath == null)
                        errors.Add($"{rel}: outside the mod folder, skipped");
                    else if (File.Exists(scdPath))
                    {
                        try
                        {
                            // Read the existing file purely to recover its audio (read by offset,
                            // so it survives any header misalignment from the old Bypass bug).
                            ScdFile existing;
                            using (var reader = new BinaryReader(File.Open(scdPath, FileMode.Open, FileAccess.Read, FileShare.Read)))
                                existing = new ScdFile(reader, false);

                            if (existing.Audio.Count == 0)
                            {
                                progress?.Invoke((int)(++done / (double)total * 100));
                                continue;
                            }

                            // Fresh canonical skeleton from default.scd.
                            ScdFile rebuilt;
                            using (var defReader = new BinaryReader(new MemoryStream(defaultBytes)))
                                rebuilt = new ScdFile(defReader, false);

                            int defChannels = rebuilt.Audio[0].NumChannels;
                            rebuilt.Audio.Clear();
                            rebuilt.Audio.Add(existing.Audio[0]);
                            rebuilt.Audio[0].NumChannels = defChannels;
                            rebuilt.ApplyCurrentSettings();

                            using (var writer = new BinaryWriter(File.Open(scdPath, FileMode.Create)))
                                rebuilt.Write(writer);
                        }
                        catch (Exception ex)
                        {
                            errors.Add($"{Path.GetFileName(scdPath)}: {ex.Message}");
                        }
                    }
                }
                progress?.Invoke((int)(++done / (double)total * 100));
            }

            return errors;
        }

        [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int MessageBox(IntPtr hWnd, string text, string caption, uint type);

        public static List<string> Repair()
        {
            try
            {
                return RepairCore();
            }
            catch (Exception ex)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
                MessageBox(hwnd,
                    "Repair failed, please screenshot and report this error.\n\n" + ex.ToString(),
                    "Error",
                    0x00000010); // MB_ICONERROR
                return null;
            }
        }

        // Which passes make sense depends on the layout. Under v4 the whole library is one meta.json,
        // so a broken manifest is the catastrophic case and there are no filenames left to go wrong.
        // Under v3 the manifest holds no playlists at all, the group files do, and the reorder can
        // strand them as .reorder_tmp sidecars. The last two passes are format-neutral: they go
        // through Playlist.GetAll/Save and so follow whichever store is live.
        private static List<string> RepairCore()
        {
            var log = new List<string>();

            string base_ = Path.Combine(Settings.PenumbraLocation, Settings.ModName);
            if (!Directory.Exists(base_))
            {
                log.Add($"ERROR: mod directory not found: {base_}");
                return log;
            }

            var format = PenumbraMeta.DetectFormat();
            log.Add(format switch
            {
                ModFormat.V4 => "Mod format: Penumbra v4 (one meta.json).\n",
                ModFormat.V3 => "Mod format: Penumbra v3 (one file per playlist).\n",
                _ => "Mod format: not recognized.\n",
            });

            // 1. Verify (and if need be restore) whatever holds the playlists in this layout.
            switch (format)
            {
                case ModFormat.V4:
                    log.AddRange(VerifyOrRestoreManifest());
                    break;
                case ModFormat.V3:
                    log.AddRange(VerifyOrRestoreGroupFiles(base_));
                    break;
                default:
                    // Never run the destructive passes against a folder we can't identify - they
                    // rewrite playlists and delete audio, and we don't know what we're looking at.
                    log.Add("ERROR: this is not a recognizable Penumbra mod folder (meta.json is " +
                            "missing or unreadable). Nothing was changed. Check the mod folder in " +
                            "Settings.");
                    return log;
            }

            // 2. Repoint playlists at .scd files whose names drifted.
            log.AddRange(StripRedundantScdSuffixes(base_));

            // 3. Drop songs whose audio no longer exists on disk.
            log.AddRange(DropMissingSongs(base_));

            PenumbraMeta.CleanLegacyFiles();
            Playlist.RefreshPenumbraMod();
            log.Add("\nDone.");
            return log;
        }

        // Under v4 meta.json holds every playlist. If it is unreadable or has lost its Groups array,
        // the library is gone - fall back to the newest pre-write snapshot that still has groups.
        //
        // Note a missing Groups array is NOT proof of damage: Penumbra omits the key entirely for a
        // mod with no option groups. A snapshot of this same mod that still has some is the only
        // evidence that separates "damaged" from "empty", which is why the absence of one is reported
        // as OK rather than as an unfixable problem.
        private static List<string> VerifyOrRestoreManifest()
        {
            var log = new List<string>();

            var groups = PenumbraMeta.TryReadGroups();
            if (groups != null && groups.Count > 0)
            {
                log.Add($"meta.json OK: {groups.Count} playlist(s).\n");
                return log;
            }

            string snapshot = PenumbraMeta.NewestUsableSnapshot();
            if (snapshot == null)
            {
                log.Add("meta.json OK: this mod has no playlists yet, and no backup says otherwise.\n");
                return log;
            }

            log.Add("PROBLEM: meta.json has no playlists, but a backup of this mod does.");

            try
            {
                // Snapshot the broken file first: if restoring turns out to be the wrong call, the
                // current state is still recoverable.
                PenumbraMeta.TrySnapshot();
                PenumbraMeta.AtomicWrite(PenumbraMeta.MetaPath,
                    File.ReadAllText(snapshot, System.Text.Encoding.UTF8));
                int restored = PenumbraMeta.TryReadGroups()?.Count ?? 0;
                log.Add($"RESTORED meta.json from {Path.GetFileName(snapshot)} ({restored} playlist(s)).\n");
            }
            catch (Exception ex)
            {
                log.Add($"ERROR: restore from {Path.GetFileName(snapshot)} failed: {ex.Message}\n");
            }

            return log;
        }

        // Under v3 the playlists are the group_NNN_*.json files; meta.json holds none of them, so it
        // is left strictly alone here - overwriting it from a backup would be all risk and no benefit.
        private static List<string> VerifyOrRestoreGroupFiles(string base_)
        {
            var log = new List<string>();

            // An interrupted reorder leaves playlists as .reorder_tmp sidecars. Recover those before
            // counting, or a perfectly recoverable folder looks empty.
            log.AddRange(V3GroupFileStore.ReclaimReorderTempFiles());

            int found = Directory.GetFiles(base_, "group_*.json").Length;
            if (found > 0)
            {
                log.Add($"Group files OK: {found} playlist(s).\n");
                return log;
            }

            log.Add("PROBLEM: no group_*.json files - this mod's playlists are missing.");

            var set = V3GroupFileStore.NewestUsableSnapshotSet();
            if (set == null)
            {
                log.Add("No usable backup found - nothing to restore from.\n");
                return log;
            }

            try
            {
                // Record the current state first, in case restoring turns out to be the wrong call.
                V3GroupFileStore.TrySnapshotSet();

                int restored = 0;
                foreach (var file in set.GetFiles("group_*.json"))
                {
                    File.Copy(file.FullName, Path.Combine(base_, file.Name), overwrite: true);
                    restored++;
                }
                log.Add($"RESTORED {restored} group file(s) from backup {set.Name}.\n");
            }
            catch (Exception ex)
            {
                log.Add($"ERROR: restore from backup {set.Name} failed: {ex.Message}\n");
            }

            return log;
        }

        // Removes options whose referenced audio file is gone. These are dead entries: selecting one
        // in Penumbra silently does nothing.
        private static List<string> DropMissingSongs(string base_)
        {
            var log = new List<string>();
            int removed = 0, touched = 0;

            foreach (var playlist in Playlist.GetAll().Values)
            {
                if (playlist.Options == null) continue;

                var dead = playlist.Options
                    .Where(o => o?.Files != null && o.Files.Count > 0)
                    .Where(o =>
                    {
                        string rel = Playlist.GetScdPath(o);
                        if (string.IsNullOrEmpty(rel)) return false;
                        return !File.Exists(Path.Combine(base_, Playlist.NormalizeRelativeModPath(rel)));
                    })
                    .ToList();

                if (dead.Count == 0) continue;

                foreach (var o in dead)
                {
                    playlist.Options.Remove(o);
                    log.Add($"REMOVED (audio missing): {playlist.Name} / {o.Name}");
                }

                try
                {
                    playlist.Save();
                    removed += dead.Count;
                    touched++;
                }
                catch (Exception ex)
                {
                    log.Add($"SKIPPED (could not save): {playlist.Name} - {ex.Message}");
                }
            }

            log.Add(removed > 0
                ? $"Removed {removed} dead song entr(ies) across {touched} playlist(s).\n"
                : "No dead song entries found.\n");
            return log;
        }

        // Peels one numeric suffix at a time off rel's file while the shorter name is free. Only files
        // strictly inside base_ are touched; returns the final rel and the moves made (the caller migrates caches).
        internal static (string NewRel, List<(string OldFull, string NewFull)> Moves) UnsuffixOnDisk(
            string base_, string rel, List<string> log)
        {
            var suffix = new Regex(@"^(.*)_\d+$");
            var moves = new List<(string, string)>();
            string currentRel = rel;
            while (true)
            {
                var m = suffix.Match(Path.GetFileNameWithoutExtension(currentRel));
                if (!m.Success || m.Groups[1].Value.Length == 0) break;

                string dirPrefix = currentRel.Substring(0, currentRel.Length - Path.GetFileName(currentRel).Length);
                string candidateRel = dirPrefix + m.Groups[1].Value + Path.GetExtension(currentRel);

                string? currentFull = Utils.ModPath.ResolveInside(base_, currentRel);
                string? candidateFull = Utils.ModPath.ResolveInside(base_, candidateRel);
                if (currentFull == null || candidateFull == null)
                {
                    log.Add($"SKIP (outside mod folder): {rel}");
                    break;
                }

                if (!File.Exists(currentFull)) break;   // referenced file missing
                if (File.Exists(candidateFull)) break;  // shorter name taken - keep suffix

                try { File.Move(currentFull, candidateFull); }
                catch (Exception ex)
                {
                    log.Add($"SKIP (rename failed {Path.GetFileName(currentFull)}): {ex.Message}");
                    break;
                }

                moves.Add((currentFull, candidateFull));
                currentRel = candidateRel;
            }
            return (currentRel, moves);
        }

        // Reverses the leftover "_1" (or "_2", ...) suffixes the old same-playlist song-reorder bug
        // appended to .scd filenames (Creep.scd -> Creep_1.scd) via GetNonCollidingPath. That bug
        // renamed base -> base_1, so the base name is now free and we can safely rename each file
        // back and repoint the playlist at it. Only strips when the shorter name is actually free on
        // disk, so distinct files never collide and genuinely-suffixed names are left alone.
        private static List<string> StripRedundantScdSuffixes(string base_)
        {
            var log = new List<string>();
            int renamed = 0, playlistsTouched = 0;

            foreach (var playlist in Playlist.GetAll().Values)
            {
                if (playlist.Options == null) continue;
                bool changed = false;

                foreach (var option in playlist.Options)
                {
                    if (option?.Files == null) continue;
                    foreach (var key in option.Files.Keys.ToList())
                    {
                        string rel = option.Files[key];
                        if (string.IsNullOrEmpty(rel) || !rel.EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var (currentRel, moves) = UnsuffixOnDisk(base_, rel, log);
                        foreach (var (oldFull, newFull) in moves)
                        {
                            Utils.BPMDetector.UpdateCacheForSCD(oldFull, newFull);
                            Utils.KeyDetector.UpdateCacheForSCD(oldFull, newFull);
                            Utils.AiScoreCache.Default.UpdateCacheForSCD(oldFull, newFull);
                            Utils.SongTagCache.Default.UpdateCacheForSCD(oldFull, newFull);
                            Utils.EnergyDetector.UpdateCacheForSCD(oldFull, newFull);
                            Utils.SongFileMoves.Report(oldFull, newFull);
                        }

                        if (currentRel != rel)
                        {
                            option.Files[key] = currentRel;
                            changed = true;
                            renamed++;
                            log.Add($"UNSUFFIXED: {rel} -> {currentRel}");
                        }
                    }
                }

                if (changed)
                {
                    // A playlist whose group can't be resolved must not abort the whole heal pass -
                    // this runs on the load path, so throwing here would break startup.
                    try
                    {
                        playlist.Save();
                        playlistsTouched++;
                    }
                    catch (Exception ex)
                    {
                        log.Add($"SKIPPED (could not save): {playlist.Name} - {ex.Message}");
                    }
                }
            }

            log.Add(renamed > 0
                ? $"Removed {renamed} redundant _N suffix(es) across {playlistsTouched} playlist(s).\n"
                : "No redundant _N .scd suffixes found.\n");
            return log;
        }
    }
}
