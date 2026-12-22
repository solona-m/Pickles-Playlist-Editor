using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>A Penumbra mod that holds songs: options mapping a game path to an .scd.</summary>
    internal sealed record MusicModCandidate(string Name, string Folder, string FullPath, int SongCount, string SoundPath);

    /// <summary>Finds the music mods in a Penumbra folder, most songs first, for the Settings mod picker.</summary>
    internal static class MusicModScan
    {
        private const string MetaFile = "meta.json";

        /// <summary>Every mod with at least one song and a readable meta.json; empty for a missing root. Never throws for a bad mod.</summary>
        public static List<MusicModCandidate> FindCandidates(string? penumbraRoot)
        {
            var found = new List<MusicModCandidate>();
            if (string.IsNullOrWhiteSpace(penumbraRoot)) return found;

            List<string> dirs;
            try { dirs = Directory.EnumerateDirectories(penumbraRoot).ToList(); }
            catch (Exception ex)
            {
                Logger.LogWarn("Music mod scan: could not list {Root}: {Error}", penumbraRoot, ex.Message);
                return found;
            }

            foreach (string dir in dirs)
            {
                try
                {
                    if (Inspect(dir) is { } candidate) found.Add(candidate);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Music mod scan: skipped {Mod}: {Error}", Path.GetFileName(dir), ex.Message);
                }
            }

            return found
                .OrderByDescending(c => c.SongCount)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(c => c.Folder, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>The mod as a candidate, or null without a readable meta.json or any song.</summary>
        public static MusicModCandidate? Inspect(string? modDirectory)
        {
            if (string.IsNullOrWhiteSpace(modDirectory)) return null;
            string meta = Path.Combine(modDirectory, MetaFile);
            if (!File.Exists(meta)) return null;

            var (count, soundPath) = Rank(PenumbraOptions.Read(modDirectory));
            if (count == 0) return null;

            // A corrupt meta.json beside group files reads as v3 here, but the app can't use that mod.
            try { JObject.Parse(File.ReadAllText(meta, Encoding.UTF8)); }
            catch { return null; }

            string dir = modDirectory.TrimEnd('\\', '/');
            return new MusicModCandidate(PenumbraOptions.DisplayName(dir), Path.GetFileName(dir), dir, count, soundPath);
        }

        /// <summary>
        /// Songs, and the .scd game path most of them use, spelled as most options spell it.
        /// An option counts once; a Combining group counts its distinct (path, file) pairs, not its containers.
        /// </summary>
        internal static (int SongCount, string SoundPath) Rank(IEnumerable<ModOption> options)
        {
            int count = 0;
            var uses = new Dictionary<string, int>(StringComparer.Ordinal); // verbatim spelling → uses

            var list = options.ToList();
            foreach (var option in list.Where(o => !o.IsCombination))
            {
                var keys = ScdKeys(option).GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
                if (keys.Count == 0) continue;
                count++;
                foreach (var k in keys) uses[k] = uses.GetValueOrDefault(k) + 1;
            }

            foreach (var group in list.Where(o => o.IsCombination).GroupBy(o => o.GroupName, StringComparer.Ordinal))
            {
                var seen = new HashSet<string>(StringComparer.Ordinal); // path (any case) + file
                foreach (var option in group)
                    foreach (var kv in option.Files)
                    {
                        string key = Normalize(kv.Key);
                        if (!IsScd(key)) continue;
                        if (seen.Add(key.ToUpperInvariant() + "\n" + kv.Value))
                        {
                            count++;
                            uses[key] = uses.GetValueOrDefault(key) + 1;
                        }
                    }
            }

            if (count == 0) return (0, string.Empty);

            var best = uses
                .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Total: g.Sum(kv => kv.Value), Group: g.Key, Spellings: g.ToList()))
                .OrderByDescending(g => g.Total)
                .ThenBy(g => g.Group, StringComparer.OrdinalIgnoreCase)
                .First();
            string spelling = best.Spellings
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .First().Key;
            return (count, spelling);
        }

        private static IEnumerable<string> ScdKeys(ModOption option) =>
            option.Files.Keys.Select(Normalize).Where(IsScd);

        private static string Normalize(string key) => key.Trim().Replace('\\', '/').TrimStart('/');

        private static bool IsScd(string key) => key.EndsWith(".scd", StringComparison.OrdinalIgnoreCase);

        /// <summary>Same folder once trimmed, trailing separators dropped and made absolute; blank never matches.</summary>
        internal static bool SameFolder(string? a, string? b)
        {
            string? A = Canonical(a), B = Canonical(b);
            return A != null && B != null && string.Equals(A, B, StringComparison.OrdinalIgnoreCase);
        }

        private static string? Canonical(string? path)
        {
            string p = (path ?? string.Empty).Trim().TrimEnd('\\', '/');
            if (p.Length == 0) return null;
            try { return Path.GetFullPath(p).TrimEnd('\\', '/'); }
            catch { return p; }
        }

        /// <summary>The picked mod's sound path to save on OK, or null when the mod in use is kept (its own key stays).</summary>
        internal static string? SoundPathToSave(string? committedFolder, string? currentFolder, string? pickedSoundPath)
        {
            if (string.IsNullOrWhiteSpace(pickedSoundPath)) return null;
            if (currentFolder != null && SameFolder(committedFolder, currentFolder)) return null;
            return pickedSoundPath.Trim();
        }

        /// <summary>
        /// The top mod to put in an untouched box on a first run, or null. Never replaces a saved mod or a
        /// working guess, so an OK for an unrelated setting can't switch mods.
        /// </summary>
        internal static string? FirstRunPreselect(string? savedModName, string currentBoxText, string initialBoxText,
            bool currentBoxIsModFolder, IReadOnlyList<MusicModCandidate> candidates)
        {
            if (!string.IsNullOrWhiteSpace(savedModName) || candidates.Count == 0) return null;
            if (!string.Equals((currentBoxText ?? string.Empty).Trim(), (initialBoxText ?? string.Empty).Trim(), StringComparison.Ordinal)) return null;
            if (currentBoxIsModFolder) return null;
            return candidates[0].FullPath;
        }
    }
}
