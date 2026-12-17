using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Utils.Avfx
{
    /// <summary>
    /// The animated feed DJ Pickles V6 draws over the laptop screen on its stages and booths:
    /// finding that one quad and hiding it with the alpha curve the table panel already uses in game.
    /// </summary>
    internal static class AvfxLaptopFeed
    {
        // Pickles' laptop-screen quad, in model space (V6.45).
        private const double HalfWidth = 0.153, Bottom = 0.05, Top = 0.122, Depth = -0.108, Tolerance = 0.003;

        private static readonly Regex FeedTexture = new(@"^vfx/dj_display/[^/]+\.atex$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly byte[] Marker = "dj_display/"u8.ToArray();

        /// <summary>Cheap pre-check before a parse: does the file name a dj_display texture at all.</summary>
        public static bool MayHold(byte[] avfx) => ContainsLower(avfx, Marker);

        public static bool IsFeedTexture(string gamePath) => FeedTexture.IsMatch(gamePath);

        /// <summary>Particles drawing a covered dj_display texture on the laptop-screen quad.</summary>
        public static IReadOnlyList<int> FeedQuads(byte[] avfx, Func<string, bool> covered)
        {
            try { return FeedQuads(AvfxChunk.Parse(avfx), covered); }
            catch { return Array.Empty<int>(); }
        }

        /// <summary>The file with every feed quad hidden, or null (with why) when there is nothing safe to do.</summary>
        public static byte[]? Hide(byte[] avfx, Func<string, bool> covered, out string problem)
        {
            problem = string.Empty;
            AvfxChunk root;
            try { root = AvfxChunk.Parse(avfx); }
            catch (Exception ex) { problem = ex.Message; return null; }

            if (!root.ToBytes().AsSpan().SequenceEqual(avfx)) { problem = "The effect does not read back byte for byte."; return null; }

            var quads = FeedQuads(root, covered);
            if (quads.Count == 0) { problem = "No laptop feed in this effect."; return null; }

            var particles = root.All("Ptcl").ToList();
            if (quads.Any(i => particles[i].Child("Col")?.Child("A")?.Child("Keys")?.Data == null))
            {
                problem = "The laptop feed has no alpha curve to change.";
                return null;
            }
            var spawns = quads.Select(i => SpawnFlags(root, i)).ToList();
            if (spawns.Any(s => s.Count == 0)) { problem = "No emitter item spawns the laptop feed."; return null; }

            // Zero alpha alone leaves some feeds as a dark bar in game: the items that spawn them go off too.
            foreach (int i in quads) AvfxTableAnimation.SetAlpha(particles[i], AvfxTableAnimation.HiddenKeys(), false);
            foreach (var flag in spawns.SelectMany(s => s)) flag.Data = new byte[flag.Data!.Length];
            return root.ToBytes();
        }

        /// <summary>The bEnb flag of every emitter item, in every ItPr list, that spawns this particle.</summary>
        private static List<AvfxChunk> SpawnFlags(AvfxChunk root, int particle)
        {
            var flags = new List<AvfxChunk>();
            foreach (var list in root.All("Emit").SelectMany(e => e.All("ItPr")))
            {
                AvfxChunk? enabled = null;
                foreach (var leaf in list.Children ?? new List<AvfxChunk>())
                {
                    if (leaf.Name == "bEnb") enabled = leaf;
                    else if (leaf.Name == "TgtB" && enabled?.Data is { Length: > 0 } && leaf.Data is { Length: >= 4 }
                        && BitConverter.ToInt32(leaf.Data, 0) == particle)
                        flags.Add(enabled);
                }
            }
            return flags;
        }

        /// <summary>True when a feed quad already carries the hidden curve or is never spawned.</summary>
        public static bool IsHidden(byte[] avfx, Func<string, bool> covered)
        {
            try
            {
                var root = AvfxChunk.Parse(avfx);
                var particles = root.All("Ptcl").ToList();
                var hidden = AvfxTableAnimation.HiddenKeys();
                return FeedQuads(root, covered).Any(i =>
                    particles[i].Child("Col")?.Child("A")?.Child("Keys")?.Data is { } keys && keys.AsSpan().SequenceEqual(hidden)
                    || SpawnFlags(root, i) is { Count: > 0 } flags && flags.All(f => f.Data!.All(b => b == 0)));
            }
            catch
            {
                return false;
            }
        }

        private static List<int> FeedQuads(AvfxChunk root, Func<string, bool> covered)
        {
            var textures = root.All("Tex").Select(t => t.Text()).ToList();
            var models = root.All("Modl").ToList();
            var particles = root.All("Ptcl").ToList();
            var result = new List<int>();
            for (int i = 0; i < particles.Count; i++)
            {
                int tex = AvfxTableAnimation.Tlst(particles[i]);
                if (tex < 0 || tex >= textures.Count || !IsFeedTexture(textures[tex]) || !covered(textures[tex])) continue;
                int model = ModelOf(particles[i]);
                if (model < 0 || model >= models.Count || models[model].Data is not { } data) continue;
                if (IsLaptopQuad(data)) result.Add(i);
            }
            return result;
        }

        private static int ModelOf(AvfxChunk particle)
        {
            var data = particle.Child("Data")?.Child("MdNo")?.Data;
            if (data is not { Length: > 0 }) return -1;
            return data.Length >= 4 ? BitConverter.ToInt32(data, 0) : data[0];
        }

        private static bool IsLaptopQuad(byte[] modl)
        {
            var model = AvfxModel.Parse(modl, out _);
            if (model == null || model.Vertices.Count != 4) return false;
            var p = model.Vertices.Select(v => (X: (double)BitConverter.ToHalf(v, 0), Y: (double)BitConverter.ToHalf(v, 2),
                Z: (double)BitConverter.ToHalf(v, 4))).ToList();
            static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance;
            return Near(p.Min(v => v.X), -HalfWidth) && Near(p.Max(v => v.X), HalfWidth)
                && Near(p.Min(v => v.Y), Bottom) && Near(p.Max(v => v.Y), Top)
                && p.All(v => Near(v.Z, Depth));
        }

        /// <summary>Whether the bytes contain a lower-case ASCII needle, ignoring case.</summary>
        internal static bool ContainsLower(byte[] haystack, byte[] lowerNeedle)
        {
            for (int i = 0; i + lowerNeedle.Length <= haystack.Length; i++)
            {
                int k = 0;
                while (k < lowerNeedle.Length && Lower(haystack[i + k]) == lowerNeedle[k]) k++;
                if (k == lowerNeedle.Length) return true;
            }
            return false;
        }

        private static byte Lower(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
    }
}
