using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils.Tmb;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum WingMode
    {
        /// <summary>The mod's dances carry their own wings, or it has none. Nothing changes for it.</summary>
        None,

        /// <summary>A shared timeline fires the wings, so its dances must not.</summary>
        Shared,

        /// <summary>Some of the shared wings are mapped, but not all of them.</summary>
        Incomplete,
    }

    /// <summary>How a mod supplies its wings. <paramref name="Problem"/> says what is missing, if anything.</summary>
    internal sealed record WingSupport(WingMode Mode, string Problem = "")
    {
        public static readonly WingSupport None = new(WingMode.None);

        /// <summary>Whether a dance added to this mod must be free of wing events.</summary>
        public bool KeepOut => Mode != WingMode.None;
    }

    /// <summary>
    /// Whether a DJ Pickles mod supplies its wings through the shared Step Dance timeline (V6.588 and later).
    /// Read from the manifest's ids and conditions, never from its version or what is switched on.
    /// </summary>
    internal static class DanceWings
    {
        public const string SharedTimeline = "chara/action/emote/dance_male_loop.tmb";

        /// <summary>The mod's own paths, which a dance added to it must never bring along.</summary>
        public static readonly string[] ReservedPaths = { TmbWings.EffectPath, SharedTimeline };

        internal static readonly Guid ModIdentifier = new("0ef099cb-c38e-5fca-afa5-7d4e0f584fcf");
        internal static readonly Guid WingsGroup = new("c1831c86-a91e-56a9-8268-5fce21283d08");
        internal static readonly Guid WingsOff = new("16530c14-24b4-5012-8515-5ce7ce5fcc5d");
        internal static readonly Guid HeightGroup = new("c94ee3dd-672a-57c0-a4ec-36b2fa7e3cf4");
        /// <summary>Reused from the older Butterfly Offset group, so it proves nothing by itself.</summary>
        internal static readonly Guid DepthGroup = new("1adf04e8-7023-5442-a0b7-3c1783f6f380");
        internal static readonly Guid ScaleGroup = new("7d1ce326-1f03-5e15-997e-736c53794bed");

        private static readonly (Guid Id, string Name)[] Sliders =
            { (HeightGroup, "height"), (DepthGroup, "depth"), (ScaleGroup, "scale") };

        /// <summary>One option mapping the shared timeline while the wings are on.</summary>
        private sealed record Fit(HashSet<Guid> Needs, string Relative);

        /// <param name="root">The mod's manifest, already parsed: it can be 27 MB. Not needed for a v3 mod.</param>
        public static WingSupport Detect(DanceGroupRef group, JObject? root)
        {
            if (group.Format == ModFormat.V3) return WingSupport.None;
            if (root == null)
                throw new PenumbraMetaException($"The manifest of {group.ModName} could not be read, so its dances can't be checked.");

            var known = new Dictionary<Guid, JObject>();
            var fits = new List<Fit>();
            foreach (var entry in (root["Groups"] as JArray ?? new JArray()).OfType<JObject>())
            {
                if (IdOf(entry) is { } id && (id == WingsGroup || Sliders.Any(s => s.Id == id))) known.TryAdd(id, entry);
                AddFits(entry, fits);
            }

            bool hasControls = known.ContainsKey(HeightGroup) || known.ContainsKey(ScaleGroup);
            if (!Guid.TryParse(root["Identifier"]?.ToString(), out var identifier) || identifier != ModIdentifier)
            {
                if (hasControls || fits.Count > 0)
                    Logger.LogWarn("{Mod} has DJ Pickles wing controls but another identifier ({Id}); its dances are left as they are.",
                        group.ModName, root["Identifier"]?.ToString() ?? "none");
                return WingSupport.None;
            }

            // Without a mapping nothing else fires the wings, so taking them out of a dance would lose them.
            if (fits.Count == 0)
                return hasControls ? new WingSupport(WingMode.None, "nothing maps the shared dance timeline") : WingSupport.None;

            string missing = FirstMissing(known, fits, group.ModRoot);
            return missing.Length == 0 ? new WingSupport(WingMode.Shared) : new WingSupport(WingMode.Incomplete, missing);
        }

        private static string FirstMissing(Dictionary<Guid, JObject> known, List<Fit> fits, string modRoot)
        {
            if (!known.TryGetValue(WingsGroup, out var wings)) return "the V6 Wings group is missing";
            var designs = Options(wings).ToList();
            var off = designs.FirstOrDefault(o => IdOf(o) == WingsOff);
            if (off == null) return "the Off choice in V6 Wings is missing";
            if (MapsWings(off)) return "the Off choice in V6 Wings still supplies wings";
            if (!designs.Any(o => o != off && MapsWings(o))) return "V6 Wings has no wing designs";

            var steps = new List<HashSet<Guid>>();
            foreach (var (id, name) in Sliders)
            {
                var ids = known.TryGetValue(id, out var slider)
                    ? Options(slider).Select(IdOf).OfType<Guid>().ToHashSet()
                    : new HashSet<Guid>();
                if (ids.Count == 0) return $"the wing {name} group is missing";
                steps.Add(ids);
            }

            var covered = new HashSet<(Guid, Guid, Guid)>();
            foreach (var fit in fits)
            {
                var picks = steps.Select(s => fit.Needs.Where(s.Contains).ToList()).ToList();
                if (picks.All(p => p.Count == 1)) covered.Add((picks[0][0], picks[1][0], picks[2][0]));
            }
            long wanted = (long)steps[0].Count * steps[1].Count * steps[2].Count;
            if (covered.Count < wanted) return $"{wanted - covered.Count} of {wanted} wing height, depth and scale combinations are missing";

            // One listing per folder: thousands of fits share one.
            var folders = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string relative in fits.Select(f => f.Relative).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string? full = ModPath.ResolveInside(modRoot, relative);
                if (full == null || !FilesIn(folders, Path.GetDirectoryName(full)!).Contains(Path.GetFileName(full)))
                    return $"the wing timeline '{relative}' is missing";
            }
            return string.Empty;
        }

        private static HashSet<string> FilesIn(Dictionary<string, HashSet<string>> folders, string folder)
        {
            if (folders.TryGetValue(folder, out var names)) return names;
            try { names = Directory.EnumerateFiles(folder).Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { names = new(); }
            return folders[folder] = names;
        }

        private static void AddFits(JObject group, List<Fit> into)
        {
            foreach (var option in Options(group))
            {
                string? relative = Mapped(option, SharedTimeline);
                if (relative == null) continue;
                var needs = new HashSet<Guid>();
                var unless = new HashSet<Guid>();
                Flatten(group["Condition"] as JObject, needs, unless);
                if (unless.Contains(WingsOff)) into.Add(new Fit(needs, relative));
            }
        }

        /// <summary>The settings an And condition needs on and off. Any other shape says nothing certain, so it adds nothing.</summary>
        private static void Flatten(JObject? condition, HashSet<Guid> needs, HashSet<Guid> unless)
        {
            switch (condition?["Type"]?.ToString())
            {
                case "And":
                    foreach (var part in (condition["Conditions"] as JArray ?? new JArray()).OfType<JObject>())
                        Flatten(part, needs, unless);
                    break;
                case "Setting":
                    if (Guid.TryParse(condition["Setting"]?.ToString(), out var on)) needs.Add(on);
                    break;
                case "Not":
                    if (condition["Condition"] is JObject inner && inner["Type"]?.ToString() == "Setting"
                        && Guid.TryParse(inner["Setting"]?.ToString(), out var off)) unless.Add(off);
                    break;
            }
        }

        private static IEnumerable<JObject> Options(JObject group) =>
            (group["Options"] as JArray ?? new JArray()).OfType<JObject>();

        private static Guid? IdOf(JObject item) => Guid.TryParse(item["Id"]?.ToString(), out var id) ? id : null;

        private static bool MapsWings(JObject option) => Mapped(option, TmbWings.EffectPath) != null;

        private static string? Mapped(JObject option, string gamePath)
        {
            if (option["Files"] is not JObject files) return null;
            foreach (var file in files.Properties())
                if (string.Equals(PenumbraMeta.NormalizeScdKey(file.Name), gamePath, StringComparison.OrdinalIgnoreCase))
                    return file.Value.ToString();
            return null;
        }
    }
}
