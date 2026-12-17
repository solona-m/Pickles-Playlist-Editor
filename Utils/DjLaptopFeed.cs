using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils.Avfx;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>Hidden: files still hidden by this app after the call. Written: files this call wrote.</summary>
    internal sealed record FeedResult(int Hidden, int Written, IReadOnlyList<(string File, string Error)> Failures);

    /// <summary>
    /// Switches off the animated feed over the V6 laptop screen on the stages and booths that use the
    /// laptop texture the picture went into, and puts it back.
    ///
    /// Same rules as <see cref="DjTextures"/>: a pristine copy of every effect file outside the mod,
    /// taken before the first edit, and never a write over a file this app did not write last.
    /// </summary>
    internal static class DjLaptopFeed
    {
        private static readonly Regex Hash = new(@"\A[0-9A-Fa-f]{64}\z", RegexOptions.CultureInvariant);

        private sealed class Entry
        {
            public required string Relative { get; init; }
            public required string OriginalSha { get; init; }
            public required string AppliedSha { get; init; }
        }

        public static string StateFolderFor(string modName) => Path.Combine(
            Playlist.BackupDir, "textures", PenumbraMeta.SnapshotFolderNameForMod(modName), "laptop-feed");

        public static FeedResult Hide(DjTextureTarget v6Laptop)
        {
            string root = DjTableAnimation.ModRoot(v6Laptop);
            string folder = StateFolderFor(v6Laptop.ModName);
            var failures = new List<(string, string)>();
            var state = ReadForWrite(folder);
            int written = 0;

            var options = PenumbraOptions.Read(root);
            var covered = Coverage(options, v6Laptop.Relative);
            var keepOut = KeepOut(root, v6Laptop.ModName, options);

            var candidates = options.SelectMany(o => o.Files.Where(f => f.Key.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value))
                .Concat(state.Select(e => e.Relative))
                .GroupBy(ModPath.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First());

            foreach (string relative in candidates)
            {
                try
                {
                    string? full = ModPath.ResolveInside(root, relative);
                    var entry = Find(state, relative);
                    if (full == null || !File.Exists(full))
                    {
                        if (entry != null) state.Remove(entry);
                        continue;
                    }

                    byte[] bytes = File.ReadAllBytes(full);
                    bool candidate = AvfxLaptopFeed.MayHold(bytes) && !keepOut.Any(m => AvfxLaptopFeed.ContainsLower(bytes, m));
                    if (entry == null && !candidate) continue;
                    string sha = Sha(bytes);
                    if (entry != null && Same(sha, entry.AppliedSha))
                    {
                        if (candidate && Rehide(folder, full, relative, entry, state, covered, failures)) written++;
                        continue;
                    }
                    if (!candidate) continue;

                    if (AvfxLaptopFeed.FeedQuads(bytes, covered).Count == 0)
                    {
                        if (entry != null) state.Remove(entry);
                        continue;
                    }
                    if (AvfxLaptopFeed.IsHidden(bytes, covered))
                    {
                        Logger.LogInfo("Left {File} alone: its laptop feed is already hidden.", relative);
                        continue;
                    }

                    byte[]? hidden = AvfxLaptopFeed.Hide(bytes, covered, out string problem);
                    if (hidden == null)
                    {
                        Logger.LogInfo("Left {File} alone: {Problem}", relative, problem);
                        continue;
                    }

                    // Pristine copy, then the state naming the file we are about to write, then the file.
                    KeepPristine(folder, bytes, sha);
                    if (entry != null) state.Remove(entry);
                    state.Add(new Entry { Relative = ModPath.Key(relative), OriginalSha = sha, AppliedSha = Sha(hidden) });
                    WriteState(folder, state);
                    PenumbraMeta.AtomicWrite(full, hidden);
                    written++;
                    Logger.LogInfo("Switched off the laptop feed in {File} of {Mod}.", relative, v6Laptop.ModName);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Switching off the laptop feed in {File} failed: {Error}", relative, ex.Message);
                    failures.Add((relative, ex.Message));
                }
            }

            Finish(folder, state);
            return new FeedResult(Count(root, state), written, failures);
        }

        public static FeedResult Restore(DjTextureTarget v6Laptop)
        {
            string root = DjTableAnimation.ModRoot(v6Laptop);
            string folder = StateFolderFor(v6Laptop.ModName);
            var failures = new List<(string, string)>();
            var state = ReadForWrite(folder);
            int written = 0;

            foreach (var entry in state.ToList())
            {
                try
                {
                    string? full = ModPath.ResolveInside(root, entry.Relative);
                    if (full == null || !File.Exists(full)) { state.Remove(entry); continue; }

                    // Anything but our own write is the shipped feed or a mod update: leave it be.
                    if (!Same(Sha(File.ReadAllBytes(full)), entry.AppliedSha)) { state.Remove(entry); continue; }

                    string pristine = PristinePath(folder, entry.OriginalSha);
                    byte[]? original = File.Exists(pristine) ? File.ReadAllBytes(pristine) : null;
                    if (original == null || !Same(Sha(original), entry.OriginalSha))
                        throw new IOException("The backup of this effect is missing or damaged.");

                    PenumbraMeta.AtomicWrite(full, original);
                    state.Remove(entry);
                    WriteState(folder, state);
                    written++;
                    Logger.LogInfo("Put the laptop feed back in {File} of {Mod}.", entry.Relative, v6Laptop.ModName);
                }
                catch (Exception ex)
                {
                    Logger.LogWarn("Putting the laptop feed back in {File} failed: {Error}", entry.Relative, ex.Message);
                    failures.Add((entry.Relative, ex.Message));
                }
            }

            Finish(folder, state);
            return new FeedResult(Count(root, state), written, failures);
        }

        /// <summary>Effect files still hidden by this app. Never throws.</summary>
        public static int HiddenCount(DjTextureTarget v6Laptop)
        {
            try { return Count(DjTableAnimation.ModRoot(v6Laptop), ReadState(StateFolderFor(v6Laptop.ModName))); }
            catch (Exception ex)
            {
                Logger.LogWarn("Reading the laptop feed state failed: {Error}", ex.Message);
                return 0;
            }
        }

        /// <summary>Whether any hide is on record for this mod. Never throws.</summary>
        public static bool HasState(string modName)
        {
            try { return ReadState(StateFolderFor(modName)).Count > 0; }
            catch { return false; }
        }

        // ---- which files and which textures ------------------------------------------------------

        /// <summary>
        /// A feed texture counts when a booth maps it together with the laptop file the picture is in,
        /// and no booth maps it with a different laptop file.
        /// </summary>
        private static Func<string, bool> Coverage(List<ModOption> options, string laptopRelative)
        {
            var laptopPaths = new HashSet<string>(options.SelectMany(o => o.Files)
                .Where(f => DjAnimationScan.SameRelative(f.Value, laptopRelative)).Select(f => f.Key), StringComparer.OrdinalIgnoreCase);

            var ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var option in options)
            {
                var laptops = option.Files.Where(f => laptopPaths.Contains(f.Key)).Select(f => f.Value).ToList();
                if (laptops.Count == 0) continue;
                bool mine = laptops.Any(v => DjAnimationScan.SameRelative(v, laptopRelative));
                bool theirs = laptops.Any(v => !DjAnimationScan.SameRelative(v, laptopRelative));
                foreach (string game in option.Files.Keys.Where(k => AvfxLaptopFeed.IsFeedTexture(k) && !laptopPaths.Contains(k)))
                {
                    if (mine) ours.Add(game);
                    if (theirs) others.Add(game);
                }
            }
            return tex => ours.Contains(tex) && !others.Contains(tex);
        }

        /// <summary>Game paths that mark an effect the table animation may own: never two backups for one file.</summary>
        private static List<byte[]> KeepOut(string root, string modName, List<ModOption> options)
        {
            var tables = DjTextureScan.Locate(root, modName, out _)
                .Where(t => t.Surface.Key is "table" or "laptop").Select(t => t.Relative).ToList();
            return options.SelectMany(o => o.Files)
                .Where(f => tables.Any(r => DjAnimationScan.SameRelative(f.Value, r)))
                .Select(f => f.Key.ToLowerInvariant()).Append(AvfxTableAnimation.FramePrefix)
                .Distinct().Select(Encoding.ASCII.GetBytes).ToList();
        }

        // ---- state and pristine copies -----------------------------------------------------------

        private static int Count(string root, List<Entry> state) => state.Count(e =>
        {
            try
            {
                string? full = ModPath.ResolveInside(root, e.Relative);
                return full != null && File.Exists(full) && Same(Sha(File.ReadAllBytes(full)), e.AppliedSha);
            }
            catch
            {
                return false;
            }
        });

        private static Entry? Find(List<Entry> state, string relative) =>
            state.FirstOrDefault(e => string.Equals(ModPath.Key(e.Relative), ModPath.Key(relative), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// A file this app hid with an older recipe is hidden again from its pristine copy, so a
        /// better hide reaches files applied before it.
        /// </summary>
        private static bool Rehide(string folder, string full, string relative, Entry entry, List<Entry> state,
            Func<string, bool> covered, List<(string, string)> failures)
        {
            string path = PristinePath(folder, entry.OriginalSha);
            byte[]? pristine = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (pristine == null || !Same(Sha(pristine), entry.OriginalSha))
            {
                Logger.LogWarn("Could not update the laptop feed in {File}: its backup is missing or damaged.", relative);
                failures.Add((relative, "The backup of this effect is missing or damaged."));
                return false;
            }
            byte[]? hidden = AvfxLaptopFeed.Hide(pristine, covered, out string problem);
            if (hidden == null)
            {
                Logger.LogInfo("Left {File} as it is: {Problem}", relative, problem);
                return false;
            }
            string applied = Sha(hidden);
            if (Same(applied, entry.AppliedSha)) return false;

            // Record the new result before writing, as a first hide does; a failed write puts the old record back.
            int at = state.IndexOf(entry);
            state[at] = new Entry { Relative = entry.Relative, OriginalSha = entry.OriginalSha, AppliedSha = applied };
            WriteState(folder, state);
            try
            {
                PenumbraMeta.AtomicWrite(full, hidden);
            }
            catch
            {
                state[at] = entry;
                WriteState(folder, state);
                throw;
            }
            Logger.LogInfo("Updated the laptop feed switch-off in {File}.", relative);
            return true;
        }

        private static void KeepPristine(string folder, byte[] bytes, string sha)
        {
            string path = PristinePath(folder, sha);
            if (File.Exists(path) && Same(Sha(File.ReadAllBytes(path)), sha)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PenumbraMeta.AtomicWrite(path, bytes);
            if (!Same(Sha(File.ReadAllBytes(path)), sha)) throw new IOException("The backup of this effect did not read back.");
        }

        // Only ever called with a hash that passed the 64-hex check.
        private static string PristinePath(string folder, string sha) =>
            Path.Combine(folder, "pristine", sha.ToUpperInvariant() + ".avfx");

        /// <summary>Writes the state and drops pristine copies no entry needs any more.</summary>
        private static void Finish(string folder, List<Entry> state)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                WriteState(folder, state);
                // A state we could not read may still name these copies: keep every one of them.
                string pristine = Path.Combine(folder, "pristine");
                if (!Directory.Exists(pristine) || Directory.GetFiles(folder, BadState + "*").Length > 0) return;
                var keep = new HashSet<string>(state.Select(e => e.OriginalSha.ToUpperInvariant() + ".avfx"), StringComparer.OrdinalIgnoreCase);
                foreach (string file in Directory.GetFiles(pristine, "*.avfx"))
                {
                    string name = Path.GetFileName(file);
                    if (Hash.IsMatch(Path.GetFileNameWithoutExtension(name)) && !keep.Contains(name)) File.Delete(file);
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Tidying the laptop feed backups failed: {Error}", ex.Message);
            }
        }

        private const string BadState = "state.json.bad";

        private enum StateRead { Ok, Garbled, Locked }

        /// <summary>
        /// The state for a run that writes. A locked file stops the run untouched; a garbled one is
        /// moved aside under its own name first, so nothing ever writes over it.
        /// </summary>
        private static List<Entry> ReadForWrite(string folder)
        {
            var state = ReadState(folder, out var read);
            if (read == StateRead.Locked) throw new IOException("The laptop feed state could not be read.");
            if (read == StateRead.Garbled)
                File.Move(Path.Combine(folder, "state.json"),
                    Path.Combine(folder, $"{BadState}-{DateTime.UtcNow:yyyyMMddHHmmssfff}"));
            return state;
        }

        private static List<Entry> ReadState(string folder) => ReadState(folder, out _);

        private static List<Entry> ReadState(string folder, out StateRead read)
        {
            read = StateRead.Ok;
            var result = new List<Entry>();
            string path = Path.Combine(folder, "state.json");
            try
            {
                if (!File.Exists(path)) return result;
                var files = JObject.Parse(File.ReadAllText(path, Encoding.UTF8))["Files"] as JArray;
                foreach (var node in files?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    string? relative = node["Relative"]?.ToString(), original = node["OriginalSha"]?.ToString(),
                        applied = node["AppliedSha"]?.ToString();
                    if (string.IsNullOrWhiteSpace(relative) || original == null || applied == null
                        || !Hash.IsMatch(original) || !Hash.IsMatch(applied))
                    {
                        Logger.LogWarn("Dropped a laptop feed record that does not look like ours.");
                        continue;
                    }
                    result.Add(new Entry { Relative = relative, OriginalSha = original, AppliedSha = applied });
                }
            }
            catch (Exception ex)
            {
                read = ex is IOException or UnauthorizedAccessException ? StateRead.Locked : StateRead.Garbled;
                Logger.LogWarn("The laptop feed state could not be read: {Error}", ex.Message);
            }
            return result;
        }

        private static void WriteState(string folder, List<Entry> state)
        {
            Directory.CreateDirectory(folder);
            var node = new JObject
            {
                ["Files"] = new JArray(state.Select(e => new JObject
                {
                    ["Relative"] = e.Relative,
                    ["OriginalSha"] = e.OriginalSha,
                    ["AppliedSha"] = e.AppliedSha,
                })),
            };
            PenumbraMeta.AtomicWrite(Path.Combine(folder, "state.json"), node.ToString());
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    }
}
