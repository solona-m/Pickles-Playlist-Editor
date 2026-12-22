using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils.Avfx
{
    /// <summary>The V6 booth-front big screen: every particle drawing it steps through the atlas.</summary>
    internal static class AvfxScreenAtlas
    {
        public static IReadOnlyList<int> ScreenParticles(byte[] avfx, ISet<string> screenGamePaths)
        {
            try { return ScreenParticles(AvfxChunk.Parse(avfx), screenGamePaths); }
            catch { return Array.Empty<int>(); }
        }

        /// <summary>The file with every screen particle on the atlas, or null (with why).</summary>
        public static byte[]? Animate(byte[] avfx, ISet<string> screenGamePaths, AtlasLayer layer, V6UvMap map, out string problem)
        {
            problem = string.Empty;
            AvfxChunk root;
            try { root = AvfxChunk.Parse(avfx); }
            catch (Exception ex) { problem = ex.Message; return null; }
            if (!root.ToBytes().AsSpan().SequenceEqual(avfx)) { problem = "The effect does not read back byte for byte."; return null; }

            var screens = ScreenParticles(root, screenGamePaths);
            if (screens.Count == 0) { problem = "No big screen in this effect."; return null; }
            if (root.All("Tex").Count() >= 255) { problem = "The effect has no room for another texture."; return null; }

            var particles = root.All("Ptcl").ToList();
            var bounds = new List<(double, double, double, double)>();
            foreach (int i in screens)
            {
                if (particles[i].Child("UvSt") == null) { problem = "A big-screen particle has no UV set."; return null; }
                if (AvfxUvSteps.ModelUvBounds(root, particles[i]) is not { } b)
                {
                    problem = "A big-screen particle's UV set or model is not a plain one.";
                    return null;
                }
                bounds.Add(b);
            }

            int tex = AvfxUvSteps.AppendTexture(root, layer.GamePath);
            for (int k = 0; k < screens.Count; k++)
            {
                AvfxLaptopFeed.Retarget(particles[screens[k]], tex);
                AvfxUvSteps.Apply(particles[screens[k]], bounds[k], layer, map);
            }
            return root.ToBytes();
        }

        private static List<int> ScreenParticles(AvfxChunk root, ISet<string> screenGamePaths)
        {
            var textures = root.All("Tex").Select(t => t.Text()).ToList();
            var result = new List<int>();
            int i = 0;
            foreach (var particle in root.All("Ptcl"))
            {
                int tex = AvfxTableAnimation.Tlst(particle);
                if (tex >= 0 && tex < textures.Count && screenGamePaths.Contains(textures[tex])) result.Add(i);
                i++;
            }
            return result;
        }
    }
}
