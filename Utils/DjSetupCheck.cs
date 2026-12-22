using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum DjSetupIssueKind { ModHasNoSongs, KeyNotUsedBySongs, EffectsAskForOtherPath, NothingFoundAskingForKey }

    internal enum DjSetupScope { Quick, Deep }

    internal enum ModReadState { Unreadable, NoSongs, HasSongs }

    internal enum ModHintKind { NoSongsVfx, NoSongs, InsideMod, IsPenumbraRoot }

    internal sealed record ModHint(ModHintKind Kind, string? UseFolder, string? UseName);

    internal sealed record DjSetupInput(string PenumbraRoot, string ModName, string SavedKey,
        IReadOnlyList<string> StockKeys, IReadOnlyCollection<string> ExtraOldPaths, string DanceModName)
    {
        public string ModFolder => Path.Combine(PenumbraRoot ?? string.Empty, ModName ?? string.Empty);
    }

    internal sealed record DjEffectsMod(string Folder, string DisplayName, string Version,
        IReadOnlyList<string> RequestedPaths, string DismissKey);

    /// <summary>The Sound Path dialog's finished repoint scan, for the check that runs as it closes.</summary>
    internal sealed record DjSetupDialogScan(string Key, string ModRoot, IReadOnlyList<RepointMod> Mods);

    internal sealed class DjSetupIssue
    {
        public DjSetupIssueKind Kind { get; init; }
        public string ModFolder { get; init; } = string.Empty;
        public bool LooksLikeVfx { get; init; }
        public MusicModCandidate? SuggestedMod { get; init; }
        public string KeyToSave { get; init; } = string.Empty;
        public int OtherCandidates { get; init; }
        public string SavedKey { get; init; } = string.Empty;
        public string SuggestedKey { get; init; } = string.Empty;
        public string Target { get; init; } = string.Empty;
        public IReadOnlyList<string> CandidatePaths { get; init; } = Array.Empty<string>();
        public IReadOnlyList<DjEffectsMod> Mods { get; init; } = Array.Empty<DjEffectsMod>();
        public IReadOnlyList<string> DismissKeys { get; init; } = Array.Empty<string>();
        public bool HasFix { get; init; }

        /// <summary>This issue minus what was dismissed, or null when nothing is left to ask.</summary>
        public DjSetupIssue? Without(IReadOnlySet<string> dismissed)
        {
            if (Kind != DjSetupIssueKind.EffectsAskForOtherPath)
                return DismissKeys.Any(dismissed.Contains) ? null : this;
            var left = Mods.Where(m => !dismissed.Contains(m.DismissKey)).ToList();
            if (left.Count == 0) return null;
            return left.Count == Mods.Count ? this : WithMods(left);
        }

        public DjSetupIssue WithMods(IReadOnlyList<DjEffectsMod> mods) => new()
        {
            Kind = Kind, ModFolder = ModFolder, SavedKey = SavedKey, Target = Target, CandidatePaths = CandidatePaths,
            Mods = mods, DismissKeys = mods.Select(m => m.DismissKey).ToList(), HasFix = true,
        };
    }

    internal sealed record DjSetupResult(IReadOnlyList<DjSetupIssue> Issues, IReadOnlyList<string> Rescanned);

    /// <summary>
    /// Spots the usual DJ setup mistakes: the VFX mod set as the music mod, a sound path no song uses, DJ
    /// effects mods still asking for a stock path, and nothing at all asking for the saved path. Reads only.
    /// </summary>
    internal static class DjSetupCheck
    {
        private const string MetaFile = "meta.json";
        private static readonly Regex DjWord = new(@"\b(DJ|VFX)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <param name="beforeRead">Called before each .avfx of another mod is read; for tests.</param>
        public static DjSetupResult Evaluate(DjSetupInput input, IReadOnlySet<string> dismissed, DjSetupScope scope,
            DjSetupScanCache? cache, CancellationToken ct, Action<string>? beforeRead = null)
        {
            var none = new DjSetupResult(Array.Empty<DjSetupIssue>(), Array.Empty<string>());
            string modFolder = input.ModFolder;
            if (string.IsNullOrWhiteSpace(input.PenumbraRoot) || string.IsNullOrWhiteSpace(input.ModName)
                || !Directory.Exists(input.PenumbraRoot) || !File.Exists(Path.Combine(modFolder, MetaFile)))
                return none;

            var quick = Quick(input, out bool blocked);
            if (scope == DjSetupScope.Quick)
                return new DjSetupResult(Filter(quick, dismissed), Array.Empty<string>());
            if (blocked || IsStock(input.SavedKey, input.StockKeys))
                return none;

            var rescanned = new List<string>();
            var deep = Deep(input, dismissed, cache, rescanned, ct, beforeRead);
            return new DjSetupResult(Filter(deep, dismissed), rescanned);
        }

        private static IReadOnlyList<DjSetupIssue> Filter(IEnumerable<DjSetupIssue> issues, IReadOnlySet<string> dismissed) =>
            issues.Select(i => i.Without(dismissed)).Where(i => i != null).Cast<DjSetupIssue>().ToList();

        // ---- quick: A and B --------------------------------------------------------------------

        private static List<DjSetupIssue> Quick(DjSetupInput input, out bool blocked)
        {
            blocked = true;
            string modFolder = input.ModFolder;
            string key = PenumbraMeta.NormalizeScdKey(input.SavedKey);
            var (state, keys) = ReadModStrictKeys(modFolder);
            if (state == ModReadState.Unreadable)
                return new();

            if (state == ModReadState.NoSongs)
            {
                var candidates = MusicModScan.FindCandidates(input.PenumbraRoot);
                var (suggested, hasKey) = SuggestMusicMod(candidates, key, modFolder, c => PenumbraMeta.CollectScdKeys(c.FullPath));
                string toSave = suggested == null ? string.Empty : KeyToSaveOnSwitch(key, input.StockKeys, suggested, hasKey);
                int others = candidates.Count(c => !MusicModScan.SameFolder(c.FullPath, modFolder)) - (suggested == null ? 0 : 1);
                return new()
                {
                    new DjSetupIssue
                    {
                        Kind = DjSetupIssueKind.ModHasNoSongs,
                        ModFolder = modFolder,
                        LooksLikeVfx = LooksLikeVfxMod(modFolder),
                        SuggestedMod = suggested,
                        KeyToSave = toSave,
                        OtherCandidates = Math.Max(0, others),
                        SavedKey = key,
                        DismissKeys = new[] { $"nosongs|{modFolder}|{suggested?.FullPath ?? "-"}" },
                        HasFix = suggested != null,
                    },
                };
            }

            if (!keys.Contains(key))
            {
                string suggestedKey = PenumbraMeta.NormalizeScdKey(MusicModScan.Inspect(modFolder)?.SoundPath);
                return new()
                {
                    new DjSetupIssue
                    {
                        Kind = DjSetupIssueKind.KeyNotUsedBySongs,
                        ModFolder = modFolder,
                        SavedKey = key,
                        SuggestedKey = suggestedKey,
                        DismissKeys = new[] { $"key|{modFolder}|{key}|{suggestedKey}" },
                        HasFix = suggestedKey.Length > 0,
                    },
                };
            }

            blocked = false;
            return new();
        }

        /// <summary>Readable with no .scd, readable with some, or unreadable (any parse or IO error).</summary>
        public static ModReadState ReadModStrict(string? dir) => ReadModStrictKeys(dir).State;

        private static (ModReadState State, HashSet<string> Keys) ReadModStrictKeys(string? dir)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return (ModReadState.Unreadable, keys);
                var root = JObject.Parse(File.ReadAllText(Path.Combine(dir, MetaFile), Encoding.UTF8));
                PenumbraMeta.AddScdKeysDeep(root, keys);
                if (PenumbraMeta.DetectFormat(root, dir) == ModFormat.V3)
                {
                    var files = Directory.EnumerateFiles(dir, "group_*.json", SearchOption.TopDirectoryOnly)
                        .Concat(Directory.EnumerateFiles(dir, PenumbraMeta.LegacyDefaultMod, SearchOption.TopDirectoryOnly));
                    foreach (string file in files)
                        PenumbraMeta.AddScdKeysDeep(JObject.Parse(File.ReadAllText(file, Encoding.UTF8)), keys);
                }
                return (keys.Count > 0 ? ModReadState.HasSongs : ModReadState.NoSongs, keys);
            }
            catch (Exception ex)
            {
                Logger.LogWarn("DJ setup check: could not read '{Mod}': {Error}", Path.GetFileName(dir ?? string.Empty), ex.Message);
                return (ModReadState.Unreadable, keys);
            }
        }

        /// <summary>
        /// The music mod to offer instead of <paramref name="excludeFolder"/>: one with songs on the saved key
        /// first, then most songs. Returns whether the pick has songs on the saved key.
        /// </summary>
        public static (MusicModCandidate? Mod, bool HasSavedKey) SuggestMusicMod(IReadOnlyList<MusicModCandidate> candidates,
            string savedKey, string? excludeFolder, Func<MusicModCandidate, IReadOnlyCollection<string>> keysOf)
        {
            var pool = candidates.Where(c => !MusicModScan.SameFolder(c.FullPath, excludeFolder)).ToList();
            string key = PenumbraMeta.NormalizeScdKey(savedKey);
            if (key.Length > 0)
            {
                foreach (var c in pool) // already most songs first
                {
                    IReadOnlyCollection<string> keys;
                    try { keys = keysOf(c); }
                    catch { continue; }
                    if (keys.Any(k => string.Equals(PenumbraMeta.NormalizeScdKey(k), key, StringComparison.OrdinalIgnoreCase)))
                        return (c, true);
                }
            }
            return (pool.FirstOrDefault(), false);
        }

        /// <summary>A switch keeps the user's own (non-stock) key when the new mod has songs on it, else uses its most-used path.</summary>
        public static string KeyToSaveOnSwitch(string savedKey, IReadOnlyList<string> stockKeys, MusicModCandidate candidate, bool candidateHasSavedKey)
        {
            string key = PenumbraMeta.NormalizeScdKey(savedKey);
            return candidateHasSavedKey && key.Length > 0 && !IsStock(key, stockKeys)
                ? key
                : PenumbraMeta.NormalizeScdKey(candidate.SoundPath);
        }

        public static bool IsStock(string key, IEnumerable<string> stockKeys) =>
            stockKeys.Any(s => string.Equals(PenumbraMeta.NormalizeScdKey(s), PenumbraMeta.NormalizeScdKey(key), StringComparison.OrdinalIgnoreCase));

        // ---- deep: C and D ---------------------------------------------------------------------

        private static List<DjSetupIssue> Deep(DjSetupInput input, IReadOnlySet<string> dismissed, DjSetupScanCache? cache,
            List<string> rescanned, CancellationToken ct, Action<string>? beforeRead)
        {
            string modFolder = input.ModFolder;
            string key = PenumbraMeta.NormalizeScdKey(input.SavedKey);
            var candidates = SoundPathRepoint.CandidatePaths(input.StockKeys.Concat(input.ExtraOldPaths), key);

            // The configured mod changes with every playlist edit, so it is read live, never cached.
            bool keyAsked;
            try
            {
                keyAsked = SoundPathRename.ScanRequestedScd(modFolder, ct).Values.Any(v => HasPath(v.Paths, key))
                    || SoundPathRename.ScanForBlockers(modFolder, new[] { key }, ct)[key].Count > 0;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Unknown counts as asked: no "nothing asks" notice we can't back up; C still runs.
                Logger.LogWarn("DJ setup check: could not read the music mod's effects: {Error}", ex.Message);
                keyAsked = true;
            }

            List<string> dirs;
            try { dirs = Directory.EnumerateDirectories(input.PenumbraRoot).Where(d => !MusicModScan.SameFolder(d, modFolder)).ToList(); }
            catch (Exception ex)
            {
                Logger.LogWarn("DJ setup check: could not list '{Root}': {Error}", input.PenumbraRoot, ex.Message);
                return new();
            }

            bool IsDance(string d) => input.DanceModName.Length > 0
                && string.Equals(Path.GetFileName(d), input.DanceModName, StringComparison.OrdinalIgnoreCase);

            int start = cache?.BeginScan() ?? 0;
            var entries = new List<(string Dir, DjModEntry Entry)>();
            var changed = new List<DjModEntry>();
            bool unknown = false; // a mod we couldn't read might be the one asking for the key
            try
            {
                foreach (string dir in dirs)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = Current(dir, cache, out bool fresh);
                    if (entry == null) continue;
                    if ((entry.IsDj || IsDance(dir)) && !entry.Scanned && !ScanAvfx(dir, entry, rescanned, ct, beforeRead))
                    {
                        unknown = true;
                        continue;
                    }
                    if (fresh || entry.Scanned && rescanned.Contains(dir)) changed.Add(entry);
                    entries.Add((dir, entry));
                }

                // C: DJ-looking mods asking for a stock (or renamed-from) path that can be patched safely.
                var offered = new List<DjEffectsMod>();
                foreach (var (dir, e) in entries.Where(x => x.Entry.IsDj && x.Entry.Scanned))
                {
                    var requested = e.RequestedScd.Keys.Where(p => HasPath(candidates, p))
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                    if (requested.Count == 0) continue;
                    if (EnsureTmbPap(dir, e, requested, ct)) Touch(changed, e);
                    int blockers = requested.Sum(p => e.TmbPapHits.GetValueOrDefault(p));
                    if (SoundPathRepoint.Classify(e.ScdKeyCount, blockers, requested, key) != RepointBlock.None) continue;
                    var mod = EffectsMod(Path.GetFileName(dir), e.DisplayName, e.Version, requested, key);
                    if (!dismissed.Contains(mod.DismissKey)) offered.Add(mod); // a No here still leaves D to warn
                }
                if (offered.Count > 0)
                    return new() { EffectsIssue(modFolder, key, candidates, offered) };

                // D: is anything at all asking for the key? DJ and dance mods first, everyone else last.
                keyAsked = keyAsked || entries.Any(x => x.Entry.Scanned && x.Entry.RequestedScd.ContainsKey(key));
                foreach (var (dir, e) in entries.Where(x => !keyAsked && (x.Entry.IsDj || IsDance(x.Dir)) && x.Entry.Scanned))
                {
                    if (EnsureTmbPap(dir, e, new[] { key }, ct)) Touch(changed, e);
                    keyAsked = e.TmbPapHits.GetValueOrDefault(key) > 0;
                }
                foreach (var (dir, e) in entries.Where(x => !x.Entry.Scanned))
                {
                    if (keyAsked) break;
                    ct.ThrowIfCancellationRequested();
                    if (!ScanAvfx(dir, e, rescanned, ct, beforeRead)) { unknown = true; continue; }
                    Touch(changed, e);
                    keyAsked = e.RequestedScd.ContainsKey(key);
                }
                if (keyAsked || unknown)
                    return new();

                return new()
                {
                    new DjSetupIssue
                    {
                        Kind = DjSetupIssueKind.NothingFoundAskingForKey,
                        ModFolder = modFolder,
                        SavedKey = key,
                        Target = key,
                        DismissKeys = new[] { $"noone|{modFolder}|{key}" },
                    },
                };
            }
            finally
            {
                // Whatever finished is kept, even when cancelled.
                cache?.Put(start, changed);
            }
        }

        private static void Touch(List<DjModEntry> changed, DjModEntry e)
        {
            if (!changed.Contains(e)) changed.Add(e);
        }

        private static bool HasPath(IEnumerable<string> paths, string path) =>
            paths.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

        // The cached entry while its meta.json and every requesting .avfx are unchanged; else a fresh light one.
        private static DjModEntry? Current(string dir, DjSetupScanCache? cache, out bool fresh)
        {
            fresh = false;
            string meta = Path.Combine(dir, MetaFile);
            string? stamp = ManifestStamp(dir);
            if (stamp == null) return null;

            if (cache != null && cache.TryGet(dir, out var cached) && cached.MetaStamp == stamp
                && (!cached.Scanned || cached.HitStamps.All(h => Stamp(Path.Combine(dir, h.RelPath)) == $"{h.Ticks}|{h.Size}"))
                && (!cached.IsDj || cached.ContentStamp == ContentStamp(dir)))
                return cached;

            fresh = true;
            JObject? root = null;
            try { root = JObject.Parse(File.ReadAllText(meta, Encoding.UTF8)); }
            catch { }
            string name = Text(root?["Name"]) is { Length: > 0 } n ? n : Path.GetFileName(dir);
            bool isDj = LooksLikeDj(root, name, Path.GetFileName(dir));
            return new DjModEntry
            {
                Folder = dir,
                MetaStamp = stamp,
                ContentStamp = isDj ? ContentStamp(dir) : string.Empty,
                IsDj = isDj,
                DisplayName = name,
                Version = Text(root?["Version"]) ?? string.Empty,
                ScdKeyCount = isDj ? PenumbraMeta.CollectScdKeys(dir).Count : 0,
            };
        }

        // meta.json plus v3's default_mod.json and group files, which change without meta.json.
        private static string? ManifestStamp(string dir)
        {
            string? meta = Stamp(Path.Combine(dir, MetaFile));
            if (meta == null) return null;
            try
            {
                var extra = Directory.EnumerateFiles(dir, "group_*.json", SearchOption.TopDirectoryOnly)
                    .Append(Path.Combine(dir, PenumbraMeta.LegacyDefaultMod))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .Select(f => Path.GetFileName(f) + "=" + Stamp(f));
                return meta + ";" + string.Join(";", extra);
            }
            catch { return meta; }
        }

        // Count, newest write and total size of every .avfx/.tmb/.pap: catches files added or changed anywhere.
        private static string ContentStamp(string dir)
        {
            try
            {
                long count = 0, newest = 0, size = 0;
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    string ext = f.Extension;
                    if (!ext.Equals(".avfx", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".tmb", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".pap", StringComparison.OrdinalIgnoreCase)) continue;
                    count++;
                    size += f.Length;
                    newest = Math.Max(newest, f.LastWriteTimeUtc.Ticks);
                }
                return $"{count}|{newest}|{size}";
            }
            catch { return string.Empty; }
        }

        // A meta.json string or number as text; objects and arrays aren't names.
        private static string? Text(JToken? token) =>
            token?.Type is JTokenType.String or JTokenType.Integer or JTokenType.Float ? token.ToString() : null;

        private static string? Stamp(string file)
        {
            try
            {
                var info = new FileInfo(file);
                return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}|{info.Length}" : null;
            }
            catch { return null; }
        }

        private static bool ScanAvfx(string dir, DjModEntry e, List<string> rescanned, CancellationToken ct, Action<string>? beforeRead)
        {
            try
            {
                var found = SoundPathRename.ScanRequestedScd(dir, ct, beforeRead);
                e.RequestedScd = new(StringComparer.OrdinalIgnoreCase);
                foreach (var hit in found.Values)
                    foreach (string p in hit.Paths)
                        e.RequestedScd[p] = e.RequestedScd.GetValueOrDefault(p) + 1;
                e.HitStamps = found.Select(kv => new HitStamp(kv.Key, kv.Value.Ticks, kv.Value.Size)).ToList();
                e.Scanned = true;
                rescanned.Add(dir);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Logger.LogWarn("DJ setup check: skipped '{Mod}': {Error}", Path.GetFileName(dir), ex.Message);
                return false;
            }
        }

        // Reads .tmb/.pap only for paths this entry hasn't checked yet; true when it read anything.
        private static bool EnsureTmbPap(string dir, DjModEntry e, IReadOnlyCollection<string> paths, CancellationToken ct)
        {
            var missing = paths.Where(p => !e.TmbPapScanned.Contains(p)).ToList();
            if (missing.Count == 0) return false;
            foreach (var kv in SoundPathRename.ScanForBlockers(dir, missing, ct))
            {
                e.TmbPapHits[kv.Key] = kv.Value.Count;
                e.TmbPapScanned.Add(kv.Key);
            }
            return true;
        }

        private static DjEffectsMod EffectsMod(string folder, string displayName, string version, IReadOnlyList<string> requested, string target) =>
            new(folder, displayName, version, requested,
                $"fx|{folder}|{(version.Length > 0 ? version : "-")}|{string.Join(",", requested)}|{target}");

        private static DjSetupIssue EffectsIssue(string modFolder, string key, IReadOnlyList<string> candidates, IReadOnlyList<DjEffectsMod> mods) =>
            new DjSetupIssue { Kind = DjSetupIssueKind.EffectsAskForOtherPath, ModFolder = modFolder, SavedKey = key, Target = key, CandidatePaths = candidates }
                .WithMods(mods);

        /// <summary>The C issue from the Sound Path dialog's own finished scan, when it was for this mod and key.</summary>
        public static IReadOnlyList<DjSetupIssue> EffectsFromDialogScan(DjSetupInput input, DjSetupDialogScan scan, IReadOnlySet<string> dismissed)
        {
            string key = PenumbraMeta.NormalizeScdKey(input.SavedKey);
            if (!string.Equals(PenumbraMeta.NormalizeScdKey(scan.Key), key, StringComparison.OrdinalIgnoreCase)
                || !MusicModScan.SameFolder(scan.ModRoot, input.ModFolder) || IsStock(key, input.StockKeys))
                return Array.Empty<DjSetupIssue>();

            var mods = scan.Mods.Where(m => m.Selectable && LooksLikeDjEffectsMod(m.FullPath))
                .Select(m =>
                {
                    var (name, version) = NameAndVersion(m.FullPath);
                    return EffectsMod(m.Name, name, version, m.RequestedPaths, key);
                }).ToList();
            if (mods.Count == 0) return Array.Empty<DjSetupIssue>();
            var candidates = SoundPathRepoint.CandidatePaths(input.StockKeys.Concat(input.ExtraOldPaths), key);
            return Filter(new[] { EffectsIssue(input.ModFolder, key, candidates, mods) }, dismissed);
        }

        // ---- re-checks -------------------------------------------------------------------------

        /// <summary>Whether an A or B issue still holds; C and D are re-checked by their fix.</summary>
        public static bool Recheck(DjSetupIssue issue, DjSetupInput input)
        {
            if (!MusicModScan.SameFolder(issue.ModFolder, input.ModFolder)) return false;
            switch (issue.Kind)
            {
                case DjSetupIssueKind.ModHasNoSongs:
                    return ReadModStrict(issue.ModFolder) == ModReadState.NoSongs;
                case DjSetupIssueKind.KeyNotUsedBySongs:
                    var (state, keys) = ReadModStrictKeys(issue.ModFolder);
                    return state == ModReadState.HasSongs && !keys.Contains(PenumbraMeta.NormalizeScdKey(input.SavedKey))
                        && string.Equals(PenumbraMeta.NormalizeScdKey(input.SavedKey), issue.SavedKey, StringComparison.OrdinalIgnoreCase);
                default:
                    return true;
            }
        }

        public static bool StillCurrent(DjSetupInput input, string? root, string? mod, string? key) =>
            MusicModScan.SameFolder(input.PenumbraRoot, root)
            && string.Equals((input.ModName ?? string.Empty).Trim(), (mod ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(PenumbraMeta.NormalizeScdKey(input.SavedKey), PenumbraMeta.NormalizeScdKey(key), StringComparison.OrdinalIgnoreCase);

        // ---- heuristics ------------------------------------------------------------------------

        /// <summary>Has any .avfx, or a "VFX" mod tag.</summary>
        public static bool LooksLikeVfxMod(string dir)
        {
            try
            {
                if (Tags(ReadMeta(dir)).Contains("VFX")) return true;
                return Directory.EnumerateFiles(dir, "*.avfx", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
                }).Any();
            }
            catch { return false; }
        }

        /// <summary>A "DJ" or "VFX" mod tag, or either as a word in the mod's name or folder.</summary>
        public static bool LooksLikeDjEffectsMod(string dir)
        {
            var root = ReadMeta(dir);
            string name = Text(root?["Name"]) ?? string.Empty;
            return LooksLikeDj(root, name, Path.GetFileName(dir.TrimEnd('\\', '/')));
        }

        private static bool LooksLikeDj(JObject? meta, string name, string folder)
        {
            var tags = Tags(meta);
            return tags.Contains("DJ") || tags.Contains("VFX") || DjWord.IsMatch(name) || DjWord.IsMatch(folder);
        }

        private static HashSet<string> Tags(JObject? meta) =>
            (meta?["ModTags"] as JArray)?.Select(t => t.ToString().Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static JObject? ReadMeta(string dir)
        {
            try { return JObject.Parse(File.ReadAllText(Path.Combine(dir, MetaFile), Encoding.UTF8)); }
            catch { return null; }
        }

        private static (string Name, string Version) NameAndVersion(string dir)
        {
            var root = ReadMeta(dir);
            string name = Text(root?["Name"]) is { Length: > 0 } n ? n : Path.GetFileName(dir.TrimEnd('\\', '/'));
            return (name, Text(root?["Version"]) ?? string.Empty);
        }

        /// <summary>The nearest folder holding meta.json at or above <paramref name="path"/>, never the root or above it.</summary>
        public static string? EnclosingModFolder(string? path, string? penumbraRoot)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(penumbraRoot)) return null;
                string root = Path.GetFullPath(penumbraRoot.Trim()).TrimEnd('\\', '/');
                string? p = Path.GetFullPath(path.Trim()).TrimEnd('\\', '/');
                if (!p.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
                while (p != null && p.Length > root.Length)
                {
                    if (File.Exists(Path.Combine(p, MetaFile))) return p;
                    p = Path.GetDirectoryName(p);
                }
            }
            catch { }
            return null;
        }

        /// <summary>The Settings hint for the mod box, or null for none.</summary>
        public static ModHint? ModHintFor(string? box, string? penumbraRoot, bool boxIsModFolder, ModReadState? boxState,
            bool boxLooksVfx, MusicModCandidate? suggested)
        {
            if (string.IsNullOrWhiteSpace(box)) return null;
            if (boxIsModFolder)
            {
                if (boxState != ModReadState.NoSongs) return null;
                var use = suggested != null && !MusicModScan.SameFolder(suggested.FullPath, box) ? suggested : null;
                return new ModHint(boxLooksVfx ? ModHintKind.NoSongsVfx : ModHintKind.NoSongs, use?.FullPath, use?.Name);
            }
            if (MusicModScan.SameFolder(box, penumbraRoot))
                return new ModHint(ModHintKind.IsPenumbraRoot, suggested?.FullPath, suggested?.Name);
            string? enclosing = EnclosingModFolder(box, penumbraRoot);
            return enclosing == null ? null
                : new ModHint(ModHintKind.InsideMod, enclosing, Path.GetFileName(enclosing));
        }

        // ---- dismissals ------------------------------------------------------------------------

        /// <summary>The list plus the new keys, one copy of each, newest last, at most <paramref name="cap"/>.</summary>
        public static IReadOnlyList<string> AddDismissed(IReadOnlyList<string> existing, IEnumerable<string> keys, int cap = 100)
        {
            var all = existing.Concat(keys).Where(k => !string.IsNullOrWhiteSpace(k)).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var newestFirst = new List<string>();
            for (int i = all.Count - 1; i >= 0; i--)
                if (seen.Add(all[i])) newestFirst.Add(all[i]);
            newestFirst.Reverse();
            return newestFirst.Skip(Math.Max(0, newestFirst.Count - cap)).ToList();
        }
    }
}
