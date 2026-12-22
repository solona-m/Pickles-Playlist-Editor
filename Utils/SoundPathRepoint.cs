using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum RepointBlock { None, OwnsSounds, AnimationFiles, LengthMismatch }

    /// <summary>Another mod whose effects ask for a stock DJ path instead of the saved one.</summary>
    internal sealed class RepointMod
    {
        public string Name { get; init; } = string.Empty;
        public string FullPath { get; init; } = string.Empty;

        /// <summary>The candidate paths it has validated refs to, sorted.</summary>
        public IReadOnlyList<string> RequestedPaths { get; init; } = Array.Empty<string>();
        public IReadOnlyList<AvfxHit> Avfx { get; init; } = Array.Empty<AvfxHit>();
        public IReadOnlyList<string> ScdKeys { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> BlockingFiles { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> SuspectFiles { get; init; } = Array.Empty<string>();
        public RepointBlock Block { get; init; }

        public bool Selectable => Block == RepointBlock.None;
        public int RefCount => Avfx.Sum(a => a.Refs.Count);
    }

    internal sealed class RepointPlan
    {
        public string PenumbraRoot { get; init; } = string.Empty;
        public string ConfiguredModName { get; init; } = string.Empty;
        public string TargetPath { get; init; } = string.Empty;
        public IReadOnlyList<RepointMod> Mods { get; init; } = Array.Empty<RepointMod>();
        public IReadOnlyList<string> SuspectFiles { get; init; } = Array.Empty<string>();

        /// <summary>Whether the configured mod has songs on the target path.</summary>
        public bool TargetSupplied { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        public bool CanApply => Errors.Count == 0;
        public int RefCount => Mods.Sum(m => m.RefCount);
    }

    /// <summary>
    /// Points other mods' effects at the configured mod's saved sound path. Effects packs often ship
    /// separately from the songs and ask for a stock path; this moves just their .avfx, reusing the
    /// rename's backup, patch-or-restore and reload steps. Never touches the configured mod or Settings.
    /// </summary>
    internal static class SoundPathRepoint
    {
        /// <summary>The stock DJ paths other than the saved one.</summary>
        public static IReadOnlyList<string> CandidatePaths(IEnumerable<string> stock, string savedKey)
        {
            string saved = PenumbraMeta.NormalizeScdKey(savedKey);
            return stock.Select(PenumbraMeta.NormalizeScdKey)
                .Where(p => p.Length > 0 && !string.Equals(p, saved, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static List<RepointMod> FindRepointMods(string penumbraRoot, string configuredModName,
            string targetPath, IReadOnlyCollection<string> candidatePaths)
        {
            var mods = new List<RepointMod>();
            if (string.IsNullOrWhiteSpace(penumbraRoot) || !Directory.Exists(penumbraRoot) || candidatePaths.Count == 0)
                return mods;

            IEnumerable<string> directories;
            try { directories = Directory.EnumerateDirectories(penumbraRoot).ToList(); }
            catch (Exception ex)
            {
                Logger.LogWarn("Repoint scan: could not list '{Root}': {Error}", penumbraRoot, ex.Message);
                return mods;
            }

            foreach (string directory in directories)
            {
                if (string.Equals(Path.GetFileName(directory), configuredModName, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    if (ScanMod(directory, targetPath, candidatePaths) is { } mod)
                        mods.Add(mod);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Repoint scan: skipped '{Mod}': {Error}", Path.GetFileName(directory), ex.Message);
                }
            }

            return ModCheckOrder.Sort(mods, m => m.Selectable, m => m.RefCount, m => m.Name);
        }

        private static RepointMod? ScanMod(string directory, string targetPath, IReadOnlyCollection<string> candidates)
        {
            // Only a Penumbra mod has meta.json; a loose folder of packs would hide their own songs.
            if (!File.Exists(Path.Combine(directory, PenumbraMeta.MetaFile)))
                return null;

            var suspects = new List<string>();
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var avfx = SoundPathRename.ScanForAvfx(directory, candidates, suspects, found);
            if (avfx.Count == 0)
                return null;

            var requested = found.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            var scdKeys = PenumbraMeta.CollectScdKeys(directory);
            var blockers = requested.SelectMany(p => SoundPathRename.ScanForBlockers(directory, p))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var block = Classify(scdKeys.Count, blockers.Count, requested, targetPath);

            return new RepointMod
            {
                Name = Path.GetFileName(directory),
                FullPath = directory,
                RequestedPaths = requested,
                Avfx = avfx,
                ScdKeys = scdKeys,
                BlockingFiles = blockers,
                SuspectFiles = suspects,
                Block = block,
            };
        }

        /// <summary>Why a mod asking for <paramref name="requested"/> can't be pointed at <paramref name="target"/>, if at all.</summary>
        internal static RepointBlock Classify(int scdKeyCount, int blockerFileCount, IReadOnlyCollection<string> requested, string target) =>
            scdKeyCount > 0 ? RepointBlock.OwnsSounds
            : blockerFileCount > 0 ? RepointBlock.AnimationFiles
            : requested.Any(p => !AvfxSoundPath.FitsBucket(p, target)) ? RepointBlock.LengthMismatch
            : RepointBlock.None;

        /// <summary>The ticked mods, freshly rescanned, and every reason not to proceed. Reads only.</summary>
        public static RepointPlan BuildRepointPlan(string penumbraRoot, string configuredModName,
            string targetPath, IReadOnlyCollection<string> candidatePaths, IReadOnlyCollection<string> selectedNames)
        {
            string target = PenumbraMeta.NormalizeScdKey(targetPath);
            var errors = new List<string>();
            var mods = new List<RepointMod>();

            if (selectedNames.Count == 0)
                errors.Add("No mods were selected.");
            if (string.IsNullOrWhiteSpace(penumbraRoot) || !Directory.Exists(penumbraRoot))
                errors.Add($"The Penumbra folder does not exist: {penumbraRoot}");
            else
            {
                string rootFull = Path.GetFullPath(penumbraRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                foreach (string name in selectedNames.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (string.Equals(name, configuredModName, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add($"'{name}' is the mod this app is set to, so it is renamed with " +
                                   "\"Change sound path\" instead.");
                        continue;
                    }
                    if (!IsPlainFolderName(name, rootFull))
                    {
                        errors.Add($"'{name}' is not a mod folder in the Penumbra folder.");
                        continue;
                    }

                    string dir = Path.Combine(penumbraRoot, name);
                    var mod = Directory.Exists(dir) ? ScanMod(dir, target, candidatePaths) : null;
                    if (mod == null)
                    {
                        errors.Add($"'{name}' no longer asks for a stock sound path.");
                        continue;
                    }

                    switch (mod.Block)
                    {
                        case RepointBlock.OwnsSounds:
                            errors.Add($"'{name}' redirects sound files of its own, so it is left alone.");
                            break;
                        case RepointBlock.AnimationFiles:
                            errors.Add($"'{name}' has animation files that name the path, so it cannot be " +
                                       "changed safely.");
                            break;
                        case RepointBlock.LengthMismatch:
                            errors.Add($"'{name}' asks for a path whose length is too different from " +
                                       $"'{target}' to patch safely.");
                            break;
                    }
                    foreach (string path in mod.RequestedPaths)
                    {
                        string? shape = SoundPathRename.ValidateNewPath(path, target);
                        if (shape != null && mod.Block != RepointBlock.LengthMismatch)
                            errors.Add($"'{name}': {shape}");
                    }
                    mods.Add(mod);
                }
            }

            bool supplied = false;
            try
            {
                supplied = PenumbraMeta.CollectScdKeys(Path.Combine(penumbraRoot ?? string.Empty, configuredModName ?? string.Empty))
                    .Any(k => string.Equals(k, target, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Repoint plan: could not read the configured mod's songs: {Error}", ex.Message);
            }

            return new RepointPlan
            {
                PenumbraRoot = penumbraRoot ?? string.Empty,
                ConfiguredModName = configuredModName ?? string.Empty,
                TargetPath = target,
                Mods = mods,
                SuspectFiles = mods.SelectMany(m => m.SuspectFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                TargetSupplied = supplied,
                Errors = errors.Distinct().ToList(),
            };
        }

        // A direct child of the root, never a path that walks out of it.
        private static bool IsPlainFolderName(string name, string rootFull)
        {
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(new[] { '\\', '/' }) >= 0
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
            string full = Path.GetFullPath(Path.Combine(rootFull, name));
            return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetDirectoryName(full.TrimEnd('\\', '/')) + Path.DirectorySeparatorChar, rootFull,
                    StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Penumbra closed or busy stays quiet; a real failure is worth saying.</summary>
        public static string? ReloadWarning(string name, PenumbraApi.ApiResult result) =>
            result == PenumbraApi.ApiResult.Failed
                ? $"Penumbra could not reload '{name}'. It will pick the change up the next time it reloads."
                : null;

        /// <param name="backupRoot">Replaces <see cref="Playlist.BackupDir"/>; for tests.</param>
        /// <param name="observeWrite">Called before each write, after the stale-offset check; for tests.</param>
        public static SoundPathRenameResult ApplyRepoint(RepointPlan plan,
            Func<string, PenumbraApi.ApiResult>? reload = null,
            string? backupRoot = null,
            Action<AvfxHit, byte[]>? observeWrite = null)
        {
            if (!plan.CanApply)
                return new SoundPathRenameResult { Error = string.Join("\n\n", plan.Errors) };

            var warnings = new List<string>();
            var targets = plan.Mods
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .SelectMany(m => m.Avfx
                    .OrderBy(h => h.RelativePath, StringComparer.OrdinalIgnoreCase)
                    .Select(h => (ModName: m.Name, ModRoot: m.FullPath, Hit: h)))
                .ToList();

            if (plan.Mods.SelectMany(m => m.RequestedPaths).Any(p => !AvfxSoundPath.FitsBucket(p, plan.TargetPath)))
                return new SoundPathRenameResult { Error = "A path cannot be patched to that length. Nothing was changed." };

            var pathsByFile = plan.Mods.SelectMany(m => m.Avfx.Select(h => (h.FullPath, m.RequestedPaths)))
                .ToDictionary(x => x.FullPath, x => x.RequestedPaths, StringComparer.OrdinalIgnoreCase);

            string backupFolder;
            try
            {
                backupFolder = SoundPathRename.BackUp(plan.ConfiguredModName, targets, backupRoot);
            }
            catch (Exception ex)
            {
                Logger.LogError("Repoint: backup failed, nothing was changed: {Error}", ex);
                return new SoundPathRenameResult
                {
                    Error = "The effect files could not be backed up, so nothing was changed.\n\n" + ex.Message,
                };
            }

            string? error = SoundPathRename.PatchAllOrRestore(targets, plan.TargetPath, backupFolder, warnings,
                (hit, bytes) =>
                {
                    Guard(hit, bytes, pathsByFile[hit.FullPath]);
                    observeWrite?.Invoke(hit, bytes);
                });
            if (error != null)
                return new SoundPathRenameResult { Error = error, BackupFolder = backupFolder, Warnings = warnings };

            var names = plan.Mods.Select(m => m.Name).ToList();
            SoundPathRename.ReloadMods(names, warnings, name => SafeReload(name, reload));

            foreach (var mod in plan.Mods)
            {
                try
                {
                    int left = mod.RequestedPaths.Sum(p => SoundPathRename.CountAvfxReferences(mod.FullPath, p));
                    if (left > 0)
                        warnings.Add($"{left} effect reference(s) in '{mod.Name}' still ask for a stock path. " +
                                     "Check them before playing.");
                }
                catch (Exception ex)
                {
                    warnings.Add($"'{mod.Name}' could not be verified afterwards: {ex.Message}");
                }
            }

            Logger.LogInfo("Repointed {Files} effect file(s) in {Mods} mod(s) onto '{Target}'.",
                targets.Count, names.Count, plan.TargetPath);

            return new SoundPathRenameResult
            {
                Succeeded = true,
                AvfxPatched = targets.Count,
                CompanionsPatched = names,
                BackupFolder = backupFolder,
                Warnings = warnings,
            };
        }

        // The bytes about to be patched must be the size scanned and hold every planned ref at its offset.
        private static void Guard(AvfxHit hit, byte[] bytes, IReadOnlyList<string> paths)
        {
            var now = paths.SelectMany(p => AvfxSoundPath.FindReferences(bytes, p)).Select(r => r.PathOffset).ToHashSet();
            if (bytes.Length != hit.Length || hit.Refs.Any(r => !now.Contains(r.PathOffset)))
                throw new InvalidOperationException($"'{hit.RelativePath}' changed on disk after it was scanned.");
        }

        private static string? SafeReload(string name, Func<string, PenumbraApi.ApiResult>? reload)
        {
            try
            {
                var result = reload != null ? reload(name) : PenumbraApi.ReloadMod(name, name).GetAwaiter().GetResult();
                return ReloadWarning(name, result);
            }
            catch (Exception ex)
            {
                return $"Penumbra could not reload '{name}'. It will pick the change up the next time it reloads. ({ex.Message})";
            }
        }
    }
}
