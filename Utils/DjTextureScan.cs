using Pickles_Playlist_Editor.Utils.Tex;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>
    /// One picture on the DJ table that a user can replace.
    ///
    /// <see cref="Rect"/> is the island of the texture atlas that surface occupies, measured off the
    /// shipped art rather than guessed: everything outside it is other parts of the table, and a
    /// paste that overran it would smear the picture across the mixer.
    /// </summary>
    internal sealed record DjTextureSurface(
        string Key,
        string FileName,
        int TextureWidth,
        int TextureHeight,
        TexRect Rect,

        /// <summary>Clockwise quarter turns from the texture's orientation to the upright one.</summary>
        int QuarterTurns)
    {
        /// <summary>Width of the picture as a person sees it, which is not the texture's.</summary>
        public int UprightWidth => QuarterTurns % 2 == 0 ? Rect.Width : Rect.Height;

        public int UprightHeight => QuarterTurns % 2 == 0 ? Rect.Height : Rect.Width;

        /// <summary>The shape the game shows, when it is not the stored one (0 = the rect's own).</summary>
        public int DisplayWidth { get; init; }
        public int DisplayHeight { get; init; }

        /// <summary>Written opaque: the picture replaces the texture's alpha instead of keeping it.</summary>
        public bool Opaque { get; init; }

        /// <summary>Part of the V6 booth (Venue Setup and Street Sessions), not the V5 table.</summary>
        public bool V6 { get; init; }

        /// <summary>Only shows while the option that maps it is on, so the card names that option.</summary>
        public bool NamesOption { get; init; }

        /// <summary>When set, only game paths under this folder count, and the disk name is no fallback.</summary>
        public string GameDirectory { get; init; } = string.Empty;

        public int ShownWidth => DisplayWidth > 0 ? DisplayWidth : UprightWidth;
        public int ShownHeight => DisplayHeight > 0 ? DisplayHeight : UprightHeight;

        /// <summary>
        /// Fits the picture to the panel and turns it into the texture's own orientation.
        ///
        /// Fitted upright first — the orientation the user chose it in — and rotated afterwards. The
        /// other order would crop to the wrong aspect ratio on anything stored on its side, which
        /// both the laptop screen and the lid badge are.
        /// </summary>
        public BgraImage ToTextureSpace(BgraImage picture, FitMode fit)
        {
            var upright = ImageOps.FitTo(picture, ShownWidth, ShownHeight, fit, UprightWidth, UprightHeight);
            if (Opaque) upright = ImageOps.FlattenOntoBlack(upright);
            return ImageOps.Rotate(upright, -QuarterTurns);
        }

        /// <summary>An upright read-back at the shape the game shows; opaque surfaces drawn on black.</summary>
        public BgraImage ToShown(BgraImage upright)
        {
            var shown = upright.Width == ShownWidth && upright.Height == ShownHeight
                ? upright : ImageOps.Resize(upright, ShownWidth, ShownHeight);
            return Opaque ? ImageOps.FlattenOntoBlack(shown) : shown;
        }

        /// <summary>True for a picture already squashed to the stored shape, which wants Stretch.</summary>
        public bool LooksPreSquashed(int width, int height) =>
            width > 0 && height > 0
            && (long)ShownWidth * UprightHeight != (long)ShownHeight * UprightWidth
            && (long)width * UprightHeight == (long)height * UprightWidth;

        /// <summary>What the fit does to the picture as shown; a pre-squashed picture under Stretch shows as designed.</summary>
        public FitEffect DescribeFit(int width, int height, FitMode fit) =>
            fit == FitMode.Stretch && LooksPreSquashed(width, height)
                ? new FitEffect(FitEffectKind.Exact, 0)
                : ImageOps.DescribeFit(width, height, ShownWidth, ShownHeight, fit);
    }

    /// <summary>A surface located in a real mod, with the file backing it.</summary>
    internal sealed class DjTextureTarget
    {
        public required DjTextureSurface Surface { get; init; }
        public required string ModName { get; init; }

        /// <summary>Full path of the .atex this surface lives in.</summary>
        public required string FullPath { get; init; }

        /// <summary>Mod-relative path, backslashed, as the manifest spells it.</summary>
        public required string Relative { get; init; }

        /// <summary>
        /// True once this app has pasted a picture in and nothing has replaced it since.
        ///
        /// Left false by the scan and filled in by <see cref="DjTextures"/>, which is the half that
        /// knows where the pristine copies live.
        /// </summary>
        public bool IsCustomised { get; set; }

        /// <summary>The option whose mapping this file came from; empty for default data.</summary>
        public string OptionGroup { get; init; } = string.Empty;
        public string OptionName { get; init; } = string.Empty;

        /// <summary>The option that must be on for this picture to show, when the surface says so.</summary>
        public (string Group, string Option)? RequiredOption =>
            Surface.NamesOption && OptionGroup.Length > 0 && OptionName.Length > 0 ? (OptionGroup, OptionName) : null;

        public override string ToString() => $"{Surface.Key} -> {Relative}";
    }

    /// <summary>Why a surface could not be found in the chosen mod. Unreferenced: the mod never names it.</summary>
    internal sealed record DjTextureProblem(DjTextureSurface Surface, string Reason, bool Unreferenced = false);

    /// <summary>A mod in the Penumbra folder that holds at least one of these pictures.</summary>
    internal sealed record DjTextureModCandidate(string Name, string Folder, int SurfaceCount)
    {
        public override string ToString() => $"{Name} ({SurfaceCount} pictures)";
    }

    /// <summary>
    /// Finding the DJ table pictures in a mod. Reads; never writes.
    ///
    /// Split from <see cref="DjTextures"/> the way <see cref="DanceMod"/> is split from
    /// <see cref="DanceModWrites"/>, and for a reason this feature learned the hard way. Everything
    /// here depends on nothing but <see cref="PenumbraOptions"/> and the format code, so the offline
    /// harness can run the REAL detection over a real Penumbra folder. The bug that made it worth
    /// doing — a header check that rejected every texture in existence — passed every harness check
    /// there was, because the harness was exercising a different code path from the dialog.
    /// </summary>
    internal static class DjTextureScan
    {
        /// <summary>
        /// The glowing panel on the front of the table, the laptop screen, and the badge on the back
        /// of the laptop lid.
        ///
        /// The laptop is in eq3, not eq2 — the four 4096 atlases share a UV layout, so the same
        /// rectangle is the mixer in one file and the screen in another, and only the content says
        /// which. Every rectangle was measured off the shipped textures rather than guessed, and all
        /// three are stored on their side except the table, which <see cref="DjTextureSurface.QuarterTurns"/>
        /// undoes.
        ///
        /// The lid badge and the screen are two islands of the SAME file, which is why the backups
        /// are keyed per texture file rather than per surface.
        /// </summary>
        public static readonly DjTextureSurface[] Surfaces =
        {
            // The table panel is stored UPSIDE DOWN. Nothing in the Pickles art says so — a wavy
            // line of music notes looks much the same either way up — but DJ Solona ships a neon
            // "DJ Pickles" wordmark in the same island, and it only reads correctly turned through
            // 180 degrees. A picture pasted without this came out inverted on the booth in game.
            new("table", "eq55.atex", 1024, 1024, new TexRect(165, 398, 440, 289), 2),
            new("laptop", "eq3.atex", 4096, 4096, new TexRect(2993, 2759, 387, 656), 1),
            new("lidlogo", "eq3.atex", 4096, 4096, new TexRect(3109, 3660, 196, 196), 1),

            // The V6 booth (DJ Pickles V6.43). The big screen is the "v6 Custom Screen" front panel:
            // shown 4:1 but stored 2:1, and its alpha is a logo mask, so it is written opaque.
            new("screen", "custom_screen.atex", 2048, 1024, new TexRect(0, 0, 2048, 1024), 0)
            {
                DisplayWidth = 2048, DisplayHeight = 512, Opaque = true, V6 = true, NamesOption = true,
                GameDirectory = "vfx/dj_display/",
            },
            new("v6laptop", "black_laptop.atex", 2048, 2048, new TexRect(1108, 840, 816, 460), 0)
            {
                V6 = true, GameDirectory = "vfx/dj_display/",
            },
        };

        /// <summary>Whether the V6 booth section means anything for this mod.</summary>
        public static bool ShowsV6Booth(IEnumerable<DjTextureTarget> targets, IEnumerable<DjTextureProblem> problems) =>
            targets.Any(t => t.Surface.V6) || problems.Any(p => p.Surface.V6 && !p.Unreferenced);

        private readonly record struct Mapping(string GamePath, string Relative, string Group, string Option);

        /// <summary>
        /// Every mod in the Penumbra folder that actually holds one of these pictures, best first.
        ///
        /// A far surer test than the one the dances picker has to make do with: a mod either ships a
        /// texture of the right name, size and format or it does not, so there is no scoring to get
        /// wrong. The caller's remembered mod is preferred on a tie, because a DJ pack normally keeps
        /// its animations and its table art together.
        /// </summary>
        public static List<DjTextureModCandidate> FindCandidates(string penumbraRoot, string? preferredFolder)
        {
            var candidates = new List<DjTextureModCandidate>();
            if (string.IsNullOrWhiteSpace(penumbraRoot) || !Directory.Exists(penumbraRoot))
                return candidates;

            IEnumerable<string> directories;
            try { directories = Directory.EnumerateDirectories(penumbraRoot).ToList(); }
            catch { return candidates; }

            foreach (string directory in directories)
            {
                string folder = Path.GetFileName(directory);
                int count;
                try { count = Locate(directory, folder, out _).Count; }
                catch { continue; }   // a stranger's mod that will not read is one to walk past
                if (count == 0) continue;

                candidates.Add(new DjTextureModCandidate(
                    PenumbraOptions.DisplayName(directory), folder, count));
            }

            return candidates
                .OrderByDescending(c => c.SurfaceCount)
                .ThenByDescending(c => string.Equals(c.Folder, preferredFolder, StringComparison.OrdinalIgnoreCase))
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Locates every surface in the mod, and says why for any it cannot.
        ///
        /// Goes through the mod's own option list rather than globbing the folder: the manifest is
        /// what tells us a file is really the texture the game asks for by that name, and a DJ pack
        /// commonly keeps several unused copies lying around.
        /// </summary>
        public static List<DjTextureTarget> Locate(string modRoot, string modName,
            out List<DjTextureProblem> problems)
        {
            var found = new List<DjTextureTarget>();
            problems = new List<DjTextureProblem>();

            // Two indexes, because the two names can disagree. DJ Solona ships this very texture as
            // common\4\eq55.atex but asks the game for it as vfx/atex/eq56.atex, so a lookup on the
            // game path alone misses a table that is plainly there. The game path is still tried
            // first: it is what the effect actually references, and the file on disk is only storage.
            // Every mapping is kept, in manifest order: V6.43 maps the big screen twice, the Off
            // option's 256x64 blank first, and only the On option's file is the real screen.
            var byGamePath = new Dictionary<string, List<Mapping>>(StringComparer.OrdinalIgnoreCase);
            var byDiskName = new Dictionary<string, List<Mapping>>(StringComparer.OrdinalIgnoreCase);

            foreach (var option in PenumbraOptions.Read(modRoot))
            {
                string group = option.IsDefaultData ? string.Empty : option.GroupName;
                string name = option.IsDefaultData ? string.Empty : option.Name;
                foreach (var (gamePath, relative) in option.Files)
                {
                    var mapping = new Mapping(gamePath, relative, group, name);
                    Add(byGamePath, gamePath[(gamePath.LastIndexOf('/') + 1)..], mapping);
                    Add(byDiskName, relative[(relative.LastIndexOfAny(new[] { '\\', '/' }) + 1)..], mapping);
                }
            }

            foreach (var surface in Surfaces)
            {
                var candidates = Candidates(surface, byGamePath, byDiskName);
                if (candidates.Count == 0)
                {
                    problems.Add(new DjTextureProblem(surface, $"This mod has no {surface.FileName}.", Unreferenced: true));
                    continue;
                }

                // The first mapping whose file passes every check wins; one that fails is never written.
                DjTextureTarget? target = null;
                string? firstReason = null, namedReason = null;
                foreach (var mapping in candidates)
                {
                    string? reason = Check(modRoot, mapping.Relative, surface, out string? full);
                    if (reason == null)
                    {
                        target = new DjTextureTarget
                        {
                            Surface = surface,
                            ModName = modName,
                            FullPath = full!,
                            Relative = mapping.Relative,
                            OptionGroup = mapping.Group,
                            OptionName = mapping.Option,
                        };
                        break;
                    }
                    firstReason ??= reason;
                    if (namedReason == null && string.Equals(DiskName(mapping.Relative), surface.FileName,
                            StringComparison.OrdinalIgnoreCase))
                        namedReason = reason;
                }

                if (target != null) found.Add(target);
                else problems.Add(new DjTextureProblem(surface, namedReason ?? firstReason!));
            }

            return found;
        }

        private static void Add(Dictionary<string, List<Mapping>> index, string key, Mapping mapping)
        {
            if (!index.TryGetValue(key, out var list)) index[key] = list = new List<Mapping>();
            list.Add(mapping);
        }

        private static string DiskName(string relative) => relative[(relative.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];

        /// <summary>Game-path matches then disk-name matches, each file once, in manifest order.</summary>
        private static List<Mapping> Candidates(DjTextureSurface surface,
            Dictionary<string, List<Mapping>> byGamePath, Dictionary<string, List<Mapping>> byDiskName)
        {
            var result = new List<Mapping>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool scoped = surface.GameDirectory.Length > 0;

            if (byGamePath.TryGetValue(surface.FileName, out var games))
                foreach (var mapping in games)
                    if ((!scoped || mapping.GamePath.Replace('\\', '/').StartsWith(surface.GameDirectory,
                            StringComparison.OrdinalIgnoreCase)) && seen.Add(mapping.Relative))
                        result.Add(mapping);

            // A generic name like custom_screen.atex is no evidence on disk alone; eq55 is.
            if (!scoped && byDiskName.TryGetValue(surface.FileName, out var disks))
                foreach (var mapping in disks)
                    if (seen.Add(mapping.Relative)) result.Add(mapping);

            return result;
        }

        /// <summary>Null when this mapping's file is one to edit, else why not.</summary>
        private static string? Check(string modRoot, string relative, DjTextureSurface surface, out string? full)
        {
            // Pasting overwrites this file, so it must be inside the mod.
            full = ModPath.ResolveInside(modRoot, relative);
            if (full == null) return $"The mod lists {relative}, which is outside the mod folder.";
            if (!File.Exists(full)) return $"The mod lists {relative} but that file is not there.";
            return Verify(full, surface);
        }

        /// <summary>Whether this file is the texture the surface expects, or a sentence saying it is not.</summary>
        public static string? Verify(string path, DjTextureSurface surface)
        {
            byte[] head;
            long length;
            try
            {
                using var stream = File.OpenRead(path);
                length = stream.Length;
                head = new byte[TexHeader.Size];
                if (stream.Read(head, 0, head.Length) < head.Length)
                    return $"{surface.FileName} is too small to be a texture.";
            }
            catch (Exception ex)
            {
                return $"{surface.FileName} could not be opened: {ex.Message}";
            }

            // Only the header is read: this runs over every mod in the Penumbra folder, and pulling
            // 22 MB off disk per candidate to answer "is this the right size" would make opening the
            // dialog a visible wait. The real length goes in separately so the offsets still check —
            // passing the 80-byte buffer as the file is what made every texture look truncated.
            var header = TexHeader.TryRead(head, length, out string error);
            if (header == null) return error;

            if (header.Width != surface.TextureWidth || header.Height != surface.TextureHeight)
                return $"{surface.FileName} is {header.Width}x{header.Height}, not the " +
                       $"{surface.TextureWidth}x{surface.TextureHeight} this knows how to edit.";

            // Both block formats these packs actually use. Solona ships its table as BC7 with no mip
            // chain while Pickles ships BC3 with nine, so neither can be assumed.
            if (BlockCodec.For(header.Format, out string unsupported) == null) return unsupported;

            return null;
        }
    }
}
