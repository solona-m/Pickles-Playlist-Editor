using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tmb;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>A source effect file the dance will bring with it, before the dance folder is known.</summary>
    internal sealed record CarryCandidate(string GamePath, string CanonicalRelative, string SourceFull, long Bytes,
        IReadOnlyList<string> Spellings, bool SoundStripped = false);

    /// <summary>A source effect file placed in the new dance's folder.</summary>
    internal sealed record CarriedFile(string GamePath, string TargetRelative, string SourceFull, long Bytes,
        IReadOnlyList<string> Spellings, bool SoundStripped = false);

    /// <summary>What a dance's own effects need from its source mod, independent of the dance's name.</summary>
    internal sealed class EffectDiscovery
    {
        public static readonly EffectDiscovery None = new();

        public string SourceModRoot { get; init; } = string.Empty;
        public IReadOnlyList<CarryCandidate> Files { get; init; } = Array.Empty<CarryCandidate>();
        /// <summary>Timeline roots neither mod ships.</summary>
        public IReadOnlyList<string> NotShipped { get; init; } = Array.Empty<string>();
        /// <summary>Timeline roots the source ships but that are not carried (sound, size, cap).</summary>
        public IReadOnlyList<string> SkippedRoots { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Conflicts { get; init; } = Array.Empty<string>();
        /// <summary>What the effects add up to when that is over the limit and none are carried; else 0.</summary>
        public long OverLimitBytes { get; init; }
        public IReadOnlyList<string> UnshippedDependencies { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    /// <summary>The carried files for one add, placed under the dance folder.</summary>
    internal sealed class EffectCarryPlan
    {
        public static readonly EffectCarryPlan None = new();

        public string SourceModRoot { get; init; } = string.Empty;
        public IReadOnlyList<CarriedFile> Files { get; init; } = Array.Empty<CarriedFile>();
        public IReadOnlyList<string> NotShipped { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> SkippedRoots { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public long OverLimitBytes { get; init; }

        /// <summary>Every spelling a timeline may use for a carried path.</summary>
        public IReadOnlySet<string> Spellings =>
            new HashSet<string>(Files.SelectMany(f => f.Spellings), StringComparer.OrdinalIgnoreCase);

        public long Bytes => Files.Sum(f => f.Bytes);

        /// <summary>The same plan without the given game paths.</summary>
        public EffectCarryPlan Without(ICollection<string> gamePaths) => gamePaths.Count == 0 ? this : new()
        {
            SourceModRoot = SourceModRoot,
            Files = Files.Where(f => !gamePaths.Contains(f.GamePath)).ToList(),
            NotShipped = NotShipped,
            SkippedRoots = SkippedRoots,
            Warnings = Warnings,
            OverLimitBytes = OverLimitBytes,
        };
    }

    /// <summary>Holds the last discovery, so typing a dance name doesn't redo the file reads.</summary>
    internal sealed class EffectCarryCache
    {
        private readonly object _lock = new();
        private string? _key;
        private EffectDiscovery? _value;

        public EffectDiscovery GetOrAdd(string key, Func<EffectDiscovery> make)
        {
            lock (_lock)
            {
                if (_value != null && _key == key) return _value;
                _value = make(); // a cancelled discovery throws and leaves the last one in place
                _key = key;
                return _value;
            }
        }
    }

    /// <summary>
    /// Finds the source mod's effect files a dance fires (and the files those reference), so they can
    /// be copied with it instead of having the clips stripped.
    /// </summary>
    internal static class DanceEffectCarry
    {
        public const int MaxFiles = 256;
        public const long MaxAvfxBytes = 16L * 1024 * 1024;
        public const long MaxTotalBytes = 64L * 1024 * 1024;

        private static readonly Regex PathShape = new(@"^[a-z0-9_\-./]+\.(avfx|atex|tex|mdl|scd)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Normalize(string? path) =>
            (path ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');

        /// <summary>The effect strings the given .pap timelines fire, as written. Unreadable files are skipped.</summary>
        public static List<string> OwnEffectPaths(IEnumerable<string> papFiles)
        {
            var paths = new List<string>();
            foreach (string file in papFiles.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (string path in DancePap.OwnEffectPaths(TmbBinary.Walk(PapFile.ReadTimeline(file))))
                        if (!paths.Contains(path)) paths.Add(path);
                }
                catch (Exception ex) when (ex is PapFormatException or TmbFormatException or IOException
                                               or UnauthorizedAccessException) { }
            }
            return paths;
        }

        private enum NodeKind { Carry, TargetDefault, External, NotShipped, Unsafe }

        private sealed class Node
        {
            public string Path = string.Empty;
            public NodeKind Kind;
            public string? Bad;   // why any root reaching this node is not carried
            public string Relative = string.Empty;
            public string SourceFull = string.Empty;
            public string Canonical = string.Empty;
            public long Bytes;
            public bool SoundStripped;
            public readonly List<string> Children = new();
        }

        /// <summary>
        /// Resolves the dance's own effects against the source mod and walks their dependencies. Reads
        /// files; writes nothing. Returns <see cref="EffectDiscovery.None"/> when either mod's options
        /// can't be read.
        /// </summary>
        public static EffectDiscovery Discover(DanceSource source, IReadOnlyCollection<string> sourcePaps,
            string targetModRoot, ISet<string> djPaths, string? danceGroup = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(source.ModRoot) || !Directory.Exists(source.ModRoot))
                return EffectDiscovery.None;

            var targetOptions = PenumbraOptions.Read(targetModRoot);
            if (targetOptions.Count == 0) return EffectDiscovery.None;

            var dj = new HashSet<string>(djPaths.Select(Normalize), StringComparer.OrdinalIgnoreCase);
            var warnings = new List<string>();

            // Target: game path -> suppliers, DefaultData first.
            var targetSuppliers = new Dictionary<string, List<(string Relative, bool IsDefault)>>(StringComparer.OrdinalIgnoreCase);
            // Sibling dances are never active alongside the new one, so they supply nothing to it.
            foreach (var option in targetOptions.Where(o => !DanceRepair.IsSibling(o, danceGroup)).OrderByDescending(o => o.IsDefaultData))
                foreach (var (gamePath, relative) in option.Files)
                {
                    string key = Normalize(gamePath);
                    if (!targetSuppliers.TryGetValue(key, out var list)) targetSuppliers[key] = list = new();
                    list.Add((relative, option.IsDefaultData));
                }

            // Source: the dance's own option, then DefaultData, then manifest order. First wins.
            var sourceFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void AddSource(IEnumerable<KeyValuePair<string, string>> files)
            {
                foreach (var (gamePath, relative) in files) sourceFiles.TryAdd(Normalize(gamePath), relative);
            }
            AddSource(source.OptionFiles);
            var sourceOptions = PenumbraOptions.Read(source.ModRoot);
            foreach (var option in sourceOptions.Where(o => o.IsDefaultData)) AddSource(option.Files);
            foreach (var option in sourceOptions.Where(o => !o.IsDefaultData)) AddSource(option.Files);

            // Roots, with every spelling the timeline uses for each.
            var rootSpellings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in OwnEffectPaths(sourcePaps))
            {
                string path = Normalize(raw);
                if (path.Length == 0 || DanceRepair.IsStockPath(path) || dj.Contains(path)
                    || path.EndsWith(".pap", StringComparison.OrdinalIgnoreCase)) continue;
                if (!rootSpellings.TryGetValue(path, out var spellings)) rootSpellings[path] = spellings = new() { path };
                if (!spellings.Contains(raw, StringComparer.Ordinal)) spellings.Add(raw);
            }

            var nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<Node>();
            var unshippedDeps = new List<string>();
            var conflicts = new List<string>();
            var defaultDiffers = new List<string>();
            var otherLoud = new List<string>();
            int shipped = 0;
            bool truncated = false;

            Node Enqueue(string path)
            {
                if (nodes.TryGetValue(path, out var known)) return known;
                var node = new Node { Path = path };
                nodes[path] = node;
                queue.Enqueue(node);
                return node;
            }

            foreach (string root in rootSpellings.Keys) Enqueue(root);

            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var node = queue.Dequeue();
                bool isRoot = rootSpellings.ContainsKey(node.Path);
                bool isAvfx = node.Path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase);
                targetSuppliers.TryGetValue(node.Path, out var suppliers);

                // Not ours to carry: the game's, or the DJ pack's. Still checked for sound, since it plays.
                if (DanceRepair.IsStockPath(node.Path)) { node.Kind = NodeKind.External; continue; }
                if (dj.Contains(node.Path))
                {
                    node.Kind = NodeKind.External;
                    if (isAvfx) node.Bad = TargetAvfxProblem(targetModRoot, suppliers);
                    continue;
                }

                sourceFiles.TryGetValue(node.Path, out string? relative);

                // Always on in the target, so not carrying it can't leave the clip unsupplied.
                var defaultSupplier = suppliers?.FirstOrDefault(s => s.IsDefault);
                if (defaultSupplier is { Relative: not null } d)
                {
                    string? defaultFull = ModPath.ResolveInside(targetModRoot, d.Relative);
                    if (defaultFull != null && File.Exists(defaultFull))
                    {
                        node.Kind = NodeKind.TargetDefault;
                        string? sourceFull = relative == null ? null : ModPath.ResolveInside(source.ModRoot, relative);
                        if (sourceFull != null && File.Exists(sourceFull) && !(isAvfx
                                ? SameCarriedContent(sourceFull, defaultFull)
                                : SameContent(sourceFull, defaultFull, false)))
                            defaultDiffers.Add(node.Path);
                        if (isAvfx) node.Bad = TargetAvfxProblem(targetModRoot, suppliers);
                        continue;
                    }
                    warnings.Add($"This mod lists '{node.Path}' but its file is missing, so the dance brings its own copy.");
                }

                void NotShipped()
                {
                    node.Kind = NodeKind.NotShipped;
                    if (isRoot) return;
                    // Another option of the target may supply it; that copy plays too, so check it for sound.
                    if (suppliers != null) { if (isAvfx) node.Bad = TargetAvfxProblem(targetModRoot, suppliers); }
                    else unshippedDeps.Add(node.Path);
                }

                if (relative == null) { NotShipped(); continue; }

                string? full = ModPath.ResolveInside(source.ModRoot, relative);
                if (full == null)
                {
                    warnings.Add($"The source mod points '{node.Path}' outside its own folder, so it was not copied.");
                    NotShipped();
                    continue;
                }
                if (!File.Exists(full)) { NotShipped(); continue; }

                string? canonical = ModPath.CanonicalRelative(node.Path);
                if (canonical == null || canonical.Split('\\').Any(ModPath.IsReservedDeviceName))
                {
                    node.Kind = NodeKind.Unsafe;
                    warnings.Add($"The effect path '{node.Path}' is not a safe file name, so it was not copied.");
                    continue;
                }

                if (shipped >= MaxFiles)
                {
                    node.Kind = NodeKind.Carry;
                    node.Bad = "cap";
                    truncated = true;
                    continue;
                }
                shipped++;

                node.Kind = NodeKind.Carry;
                node.Relative = relative;
                node.SourceFull = full;
                node.Canonical = canonical;
                try { node.Bytes = new FileInfo(full).Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { NotShipped(); continue; }

                if (!isAvfx)
                {
                    if (suppliers != null && suppliers.Any(s => !SameContentAt(full, targetModRoot, s.Relative, false)))
                        conflicts.Add(node.Path);
                    continue;
                }
                if (node.Bytes > MaxAvfxBytes) { node.Bad = "size"; continue; }

                byte[] raw;
                try { raw = File.ReadAllBytes(full); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { node.Bad = "unreadable"; continue; }

                // A loud effect is carried with its sounds stripped; one that can't be is skipped.
                byte[]? bytes = CarriedAvfxBytes(raw, out bool stripped);
                if (bytes == null) { node.Bad = "sound"; continue; }
                node.SoundStripped = stripped;
                node.Bytes = bytes.Length;

                if (OtherCopyPlaysSound(targetModRoot, suppliers)) otherLoud.Add(node.Path);
                else if (suppliers != null && suppliers.Any(s => !SameCarriedContentAt(bytes, targetModRoot, s.Relative)))
                    conflicts.Add(node.Path);

                foreach (string reference in AvfxReferences(bytes))
                {
                    if (string.Equals(reference, node.Path, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!node.Children.Contains(reference, StringComparer.OrdinalIgnoreCase)) node.Children.Add(reference);
                    Enqueue(reference);
                }
            }

            // Per root: carried only if nothing it reaches is bad.
            var carried = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            var spellingsFor = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var skipped = new List<string>();
            var carriedRoots = new List<string>();
            var notShipped = new List<string>();

            foreach (var (root, spellings) in rootSpellings)
            {
                var node = nodes[root];
                if (node.Kind == NodeKind.NotShipped)
                {
                    if (!targetSuppliers.ContainsKey(root)) notShipped.Add(root);
                    continue;
                }
                if (node.Kind != NodeKind.Carry) continue;

                var closure = Closure(node, nodes);
                string? bad = closure.Select(n => n.Bad).FirstOrDefault(b => b != null);
                if (bad != null)
                {
                    skipped.Add(root);
                    warnings.Add($"'{root}' was not copied because {Reason(bad)}; " +
                        (targetSuppliers.ContainsKey(root)
                            ? "this mod's other copy is used."
                            : "the dance plays without it."));
                    continue;
                }

                carriedRoots.Add(root);
                foreach (var reached in closure.Where(n => n.Kind == NodeKind.Carry))
                {
                    carried.TryAdd(reached.Path, reached);
                    if (!spellingsFor.ContainsKey(reached.Path)) spellingsFor[reached.Path] = new() { reached.Path };
                }
                foreach (string spelling in spellings)
                    if (!spellingsFor[root].Contains(spelling, StringComparer.Ordinal)) spellingsFor[root].Add(spelling);
            }

            long total = carried.Values.Sum(n => n.Bytes), overLimit = 0;
            if (total > MaxTotalBytes)
            {
                overLimit = total;
                carried.Clear();
                skipped.AddRange(carriedRoots);
            }

            if (truncated)
                warnings.Add($"This dance's effects use more than {MaxFiles} files, so the ones past that were not copied.");

            var carriedLoud = otherLoud.Where(carried.ContainsKey).ToList();
            if (carriedLoud.Count == 1)
                warnings.Add($"'{carriedLoud[0]}' also has a copy in another option of this mod that plays its own " +
                    "sound; while both are on, whichever option takes priority is the one that plays.");
            else if (carriedLoud.Count > 1)
                warnings.Add($"{carriedLoud.Count} effect files also have a copy in another option of this mod that " +
                    $"plays its own sound; while both are on, whichever option takes priority is the one that plays " +
                    $"(for example {carriedLoud[0]}).");

            var carriedConflicts = conflicts.Where(carried.ContainsKey).ToList();
            if (carriedConflicts.Count > 0)
                warnings.Add($"{carriedConflicts.Count} effect file" + (carriedConflicts.Count == 1 ? "" : "s") +
                    $" this dance brings {(carriedConflicts.Count == 1 ? "differs" : "differ")} from ones already in this mod; the dance uses its own copy while " +
                    $"it is selected (for example {carriedConflicts[0]}).");
            if (defaultDiffers.Count > 0)
                warnings.Add($"{defaultDiffers.Count} effect file" + (defaultDiffers.Count == 1 ? "" : "s") +
                    $" this dance uses {(defaultDiffers.Count == 1 ? "differs" : "differ")} from this mod's always-on copy, which is kept " +
                    $"(for example {defaultDiffers[0]}).");

            return new EffectDiscovery
            {
                SourceModRoot = Path.GetFullPath(source.ModRoot),
                Files = carried.Values.Select(n => new CarryCandidate(n.Path, n.Canonical, n.SourceFull, n.Bytes,
                    spellingsFor[n.Path], n.SoundStripped)).ToList(),
                NotShipped = notShipped,
                SkippedRoots = skipped,
                OverLimitBytes = overLimit,
                Conflicts = carriedConflicts,
                UnshippedDependencies = unshippedDeps.Where(p => !DanceRepair.IsStockPath(p)).ToList(),
                Warnings = warnings,
            };
        }

        private static string Reason(string bad) => bad switch
        {
            "sound" => "it plays its own sound",
            "size" => $"an effect file it needs is larger than {MaxAvfxBytes / (1024 * 1024)} MB",
            "cap" => $"it needs more than {MaxFiles} files",
            _ => "an effect file it needs could not be read",
        };

        private static List<Node> Closure(Node root, Dictionary<string, Node> nodes)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.Path };
            var order = new List<Node> { root };
            for (int i = 0; i < order.Count; i++)
                foreach (string child in order[i].Children)
                    if (seen.Add(child) && nodes.TryGetValue(child, out var next)) order.Add(next);
            return order;
        }

        /// <summary>Why a target .avfx that will play alongside the dance blocks carrying, or null if it's fine.</summary>
        private static string? TargetAvfxProblem(string targetModRoot, List<(string Relative, bool IsDefault)>? suppliers)
        {
            if (suppliers == null || suppliers.Count == 0) return "unreadable";
            foreach (var (relative, _) in suppliers)
            {
                string? full = ModPath.ResolveInside(targetModRoot, relative);
                if (full == null || !File.Exists(full)) return "unreadable";
                try
                {
                    if (new FileInfo(full).Length > MaxAvfxBytes) return "size";
                    if (RequestsSound(File.ReadAllBytes(full))) return "sound";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "unreadable"; }
            }
            return null;
        }

        private static bool SameContentAt(string sourceFull, string targetModRoot, string targetRelative, bool compareBytes)
        {
            string? full = ModPath.ResolveInside(targetModRoot, targetRelative);
            return full != null && File.Exists(full) && SameContent(sourceFull, full, compareBytes);
        }

        /// <summary>The bytes a carried .avfx is written as: the original, its sounds stripped, or null if still loud.</summary>
        public static byte[]? CarriedAvfxBytes(byte[] avfx, out bool stripped)
        {
            stripped = false;
            if (!RequestsSound(avfx)) return avfx;
            byte[]? silent = AvfxSoundStrip.Strip(avfx);
            if (silent == null || RequestsSound(silent)) return null;
            stripped = true;
            return silent;
        }

        /// <summary>Whether a target copy of this path that exists, fits the cap and reads requests a sound.</summary>
        private static bool OtherCopyPlaysSound(string targetModRoot, List<(string Relative, bool IsDefault)>? suppliers)
        {
            foreach (var (relative, _) in suppliers ?? new())
            {
                string? full = ModPath.ResolveInside(targetModRoot, relative);
                if (full == null || !File.Exists(full)) continue;
                try
                {
                    if (new FileInfo(full).Length > MaxAvfxBytes) continue;
                    if (RequestsSound(File.ReadAllBytes(full))) return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return false;
        }

        private static bool SameCarriedContentAt(byte[] carried, string targetModRoot, string targetRelative)
        {
            string? full = ModPath.ResolveInside(targetModRoot, targetRelative);
            return full != null && File.Exists(full) && SameBytes(carried, full);
        }

        /// <summary>A source .avfx against a target file: the same if either its raw or its carried bytes match.</summary>
        private static bool SameCarriedContent(string sourceFull, string targetFull)
        {
            try
            {
                if (new FileInfo(sourceFull).Length > MaxAvfxBytes) return SameContent(sourceFull, targetFull, false);
                if (SameContent(sourceFull, targetFull, true)) return true;
                byte[]? carried = CarriedAvfxBytes(File.ReadAllBytes(sourceFull), out bool stripped);
                return stripped && SameBytes(carried!, targetFull);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        private static bool SameBytes(byte[] carried, string targetFull)
        {
            try
            {
                if (new FileInfo(targetFull).Length != carried.Length) return false;
                return File.ReadAllBytes(targetFull).AsSpan().SequenceEqual(carried);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>Sizes first; bytes only for .avfx under the size cap.</summary>
        private static bool SameContent(string a, string b, bool compareBytes)
        {
            try
            {
                if (string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase)) return true;
                long length = new FileInfo(a).Length;
                if (length != new FileInfo(b).Length) return false;
                if (!compareBytes || length > MaxAvfxBytes) return true;
                return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>Places the discovered files under the dance folder.</summary>
        public static EffectCarryPlan Place(EffectDiscovery discovery, string targetModRoot, string danceFolder)
        {
            var files = new List<CarriedFile>();
            var warnings = new List<string>(discovery.Warnings);
            var duplicate = discovery.Files.GroupBy(c => c.CanonicalRelative, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).SelectMany(g => g).ToList();
            foreach (var c in duplicate)
                warnings.Add($"'{c.GamePath}' is spelled two ways in the source mod, so it was not copied.");
            foreach (var c in discovery.Files.Except(duplicate))
            {
                string relative = (danceFolder.Length == 0 ? "" : danceFolder + "\\") + c.CanonicalRelative;
                if (ModPath.ResolveInside(targetModRoot, relative) == null)
                {
                    warnings.Add($"'{c.GamePath}' would land outside this mod, so it was not copied.");
                    continue;
                }
                files.Add(new CarriedFile(c.GamePath, relative, c.SourceFull, c.Bytes, c.Spellings, c.SoundStripped));
            }
            var silenced = files.Where(f => f.SoundStripped).ToList();
            if (silenced.Count == 1)
                warnings.Add($"'{silenced[0].GamePath}' is copied without its own sound.");
            else if (silenced.Count > 1)
                warnings.Add($"{silenced.Count} effect files are copied without their own sounds " +
                    $"(for example {silenced[0].GamePath}).");
            return new EffectCarryPlan
            {
                SourceModRoot = discovery.SourceModRoot,
                Files = files,
                NotShipped = discovery.NotShipped,
                SkippedRoots = discovery.SkippedRoots,
                OverLimitBytes = discovery.OverLimitBytes,
                Warnings = warnings,
            };
        }

        /// <summary>The supplied set plus every carried spelling. Unknown (null) stays unknown.</summary>
        public static HashSet<string>? WithCarried(HashSet<string>? supplied, EffectCarryPlan carry)
        {
            if (supplied == null) return null;
            var result = new HashSet<string>(supplied, StringComparer.OrdinalIgnoreCase);
            result.UnionWith(carry.Spellings);
            return result;
        }

        /// <summary>Paths an .avfx refers to: its texture chunks plus any path-shaped string in it. Never throws.</summary>
        public static List<string> AvfxReferences(byte[] avfx)
        {
            var found = new List<string>();
            void Add(string candidate)
            {
                string path = Normalize(candidate);
                if (path.Length >= 6 && path.Length <= 260 && path.Contains('/') && PathShape.IsMatch(path)
                    && !found.Contains(path, StringComparer.OrdinalIgnoreCase))
                    found.Add(path);
            }

            if (avfx == null) return found;
            try
            {
                foreach (var tex in AvfxChunk.Parse(avfx).All("Tex")) Add(tex.Text());
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) { }

            for (int nul = 0; nul < avfx.Length; nul++)
            {
                if (avfx[nul] != 0) continue;
                int start = nul;
                while (start > 0 && nul - start < 260 && IsPathByte(avfx[start - 1])) start--;
                if (nul - start < 6) continue;

                // Longest first: a chunk's size field sits right before its string and may itself look like a path byte.
                string? hit = null;
                for (int c = start; c <= nul - 6 && hit == null; c++)
                    if (c >= 4 && BitConverter.ToInt32(avfx, c - 4) == nul - c + 1)
                        hit = Encoding.ASCII.GetString(avfx, c, nul - c);
                if (hit == null)
                {
                    int c = start;
                    while (c < nul && !char.IsLetterOrDigit((char)avfx[c])) c++;
                    hit = Encoding.ASCII.GetString(avfx, c, nul - c);
                }
                Add(hit);
            }
            return found;
        }

        private static bool IsPathByte(byte b) =>
            b is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9')
              or (byte)'/' or (byte)'\\' or (byte)'_' or (byte)'-' or (byte)'.';

        /// <summary>Whether this .avfx asks for a sound: an emitter Sound field, or any .scd path in it.</summary>
        public static bool RequestsSound(byte[] avfx) =>
            AvfxSoundPath.RequestedSounds(avfx).Count > 0
            || AvfxReferences(avfx).Any(p => p.EndsWith(".scd", StringComparison.OrdinalIgnoreCase));

        /// <summary>Everything the discovery depends on, including both manifests' last write times.</summary>
        public static string CacheKey(string sourceRoot, IEnumerable<string> sourcePaps, string? danceGroup,
            string targetRoot, ISet<string> djPaths, IReadOnlyDictionary<string, string>? optionFiles = null)
        {
            string option = string.Join("\n", (optionFiles ?? new Dictionary<string, string>())
                .OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(f => f.Key + "=" + f.Value));
            string dj = string.Join("\n", djPaths.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Select(p => p.ToLowerInvariant()));
            string contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dj + "\0" + option)));
            return string.Join("|", sourceRoot, danceGroup ?? "",
                string.Join(";", sourcePaps.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase)),
                targetRoot, ManifestStamp(sourceRoot), ManifestStamp(targetRoot), contentHash);
        }

        private static long ManifestStamp(string modRoot)
        {
            try
            {
                if (!Directory.Exists(modRoot)) return 0;
                return new[] { "meta.json", "default_mod.json" }.Select(f => Path.Combine(modRoot, f))
                    .Concat(Directory.EnumerateFiles(modRoot, "group_*.json"))
                    .Where(File.Exists)
                    .Select(f => File.GetLastWriteTimeUtc(f).Ticks)
                    .DefaultIfEmpty(0).Max();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
        }
    }
}
