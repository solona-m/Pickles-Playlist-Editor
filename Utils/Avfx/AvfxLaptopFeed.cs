using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using Pickles_Playlist_Editor.Utils.Tex;

namespace Pickles_Playlist_Editor.Utils.Avfx
{
    /// <summary>A flat quad on the laptop lid, in model space.</summary>
    internal sealed record LaptopQuadShape(double Left, double Right, double Bottom, double Top, double Depth);

    /// <summary>
    /// The animated feed DJ Pickles V6 draws over the laptop screen on its stages and booths:
    /// finding that one quad and hiding it with the alpha curve the table panel already uses in game.
    /// </summary>
    internal static class AvfxLaptopFeed
    {
        // Pickles' laptop-screen quad, in model space (V6.45).
        public const string NoLaptopParticle = "No particle draws the laptop.";

        private const double HalfWidth = 0.153, Bottom = 0.05, Top = 0.122, Depth = -0.108, Tolerance = 0.003;
        // Toward the keyboard side, so the quad never shares the lid face's depth (they flicker).
        internal const double Lift = 0.002;

        /// <summary>The shipped feed quad.</summary>
        public static readonly LaptopQuadShape FeedQuad = new(-HalfWidth, HalfWidth, Bottom, Top, Depth);

        public const string Disagree = "the laptop rectangles disagree";

        /// <summary>
        /// The one picture rect every effect drawing the laptop agrees on, or null with why. Sources
        /// without a laptop game path are never parsed; the rect must contain the feed quad at its depth.
        /// </summary>
        public static LaptopQuadShape? ReshapeFor(IEnumerable<(string Relative, byte[] Bytes)> sources,
            IReadOnlyCollection<string> laptopGamePaths, TexRect pictureRect, int textureSize, out string why)
        {
            var needles = laptopGamePaths.Select(p => (Path: p, Lower: System.Text.Encoding.ASCII.GetBytes(p.ToLowerInvariant()))).ToList();
            LaptopQuadShape? agreed = null;
            string from = string.Empty;
            foreach (var (relative, bytes) in sources)
            {
                foreach (var needle in needles.Where(n => ContainsLower(bytes, n.Lower)))
                {
                    var shape = ScreenRect(bytes, needle.Path, pictureRect, textureSize, out _);
                    if (shape == null) continue;
                    if (agreed == null) { agreed = shape; from = relative; }
                    else if (!Agrees(agreed, shape))
                    {
                        why = $"{Disagree} ({from} and {relative}).";
                        return null;
                    }
                }
            }
            if (agreed == null) { why = "No effect places the laptop picture."; return null; }
            if (!Holds(agreed)) { why = "The laptop picture does not cover the feed quad."; return null; }
            why = from;
            return agreed;
        }

        /// <summary>A stored reshape the app may write: finite, not inverted, over the feed quad at its depth.</summary>
        public static bool Holds(LaptopQuadShape s) =>
            new[] { s.Left, s.Right, s.Bottom, s.Top, s.Depth }.All(double.IsFinite) && s.Left < s.Right && s.Bottom < s.Top
            && s.Left <= FeedQuad.Left + Tolerance && s.Right >= FeedQuad.Right - Tolerance
            && s.Bottom <= FeedQuad.Bottom + Tolerance && s.Top >= FeedQuad.Top - Tolerance
            && Math.Abs(s.Depth - FeedQuad.Depth) <= Tolerance;

        private static bool Agrees(LaptopQuadShape a, LaptopQuadShape b) =>
            Math.Abs(a.Left - b.Left) <= Tolerance && Math.Abs(a.Right - b.Right) <= Tolerance
            && Math.Abs(a.Bottom - b.Bottom) <= Tolerance && Math.Abs(a.Top - b.Top) <= Tolerance
            && Math.Abs(a.Depth - b.Depth) <= Tolerance;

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

        /// <summary>
        /// The file with every feed quad stepping through the atlas instead: a new Tex, the UV set
        /// rewritten, and optionally each quad vertex moved to its own-side corner of the reshape.
        /// Alpha and emitter items stay as given.
        /// </summary>
        public static byte[]? Animate(byte[] avfx, Func<string, bool> covered, AtlasLayer layer, V6UvMap map,
            LaptopQuadShape? reshape, out string problem)
        {
            problem = string.Empty;
            AvfxChunk root;
            try { root = AvfxChunk.Parse(avfx); }
            catch (Exception ex) { problem = ex.Message; return null; }
            if (!root.ToBytes().AsSpan().SequenceEqual(avfx)) { problem = "The effect does not read back byte for byte."; return null; }

            var quads = FeedQuads(root, covered);
            if (quads.Count == 0) { problem = "No laptop feed in this effect."; return null; }
            var particles = root.All("Ptcl").ToList();
            var bounds = quads.Select(i => AvfxUvSteps.ModelUvBounds(root, particles[i])).ToList();
            if (bounds.Any(b => b == null)) { problem = "The laptop feed's UV set is not a plain one."; return null; }
            if (root.All("Tex").Count() >= 255) { problem = "The effect has no room for another texture."; return null; }

            if (reshape != null)
            {
                var models = root.All("Modl").ToList();
                foreach (int i in quads)
                {
                    int model = ModelOf(particles[i]);
                    if (particles.Where((p, j) => j != i && ModelOf(p) == model).Any())
                    {
                        problem = "Another particle draws the laptop feed's model.";
                        return null;
                    }
                    var parsed = AvfxModel.Parse(models[model].Data!, out problem);
                    if (parsed == null) return null;
                    Reshape(parsed, reshape);
                    models[model].Data = parsed.ToData();
                }
            }

            int tex = AvfxUvSteps.AppendTexture(root, layer.GamePath);
            for (int k = 0; k < quads.Count; k++)
            {
                var particle = particles[quads[k]];
                Retarget(particle, tex);
                AvfxUvSteps.Apply(particle, bounds[k]!.Value, layer, map);
            }
            return root.ToBytes();
        }

        /// <summary>Points the particle's first texture slot at texture <paramref name="tex"/>.</summary>
        internal static void Retarget(AvfxChunk particle, int tex)
        {
            var tc1 = particle.Child("TC1") ?? throw new InvalidDataException("The particle has no texture slot.");
            var tlst = tc1.Child("TLst") ?? throw new InvalidDataException("The particle has no texture list.");
            tlst.Data = tlst.Data is { Length: >= 4 } ? BitConverter.GetBytes(tex) : new[] { (byte)tex };
            if (tc1.Child("TxNo") is { } txNo) txNo.Data = BitConverter.GetBytes(tex);
        }

        private static void Reshape(AvfxModel model, LaptopQuadShape shape)
        {
            double midX = model.Vertices.Average(v => (double)BitConverter.ToHalf(v, 0));
            double midY = model.Vertices.Average(v => (double)BitConverter.ToHalf(v, 2));
            foreach (var v in model.Vertices)
            {
                double x = (double)BitConverter.ToHalf(v, 0), y = (double)BitConverter.ToHalf(v, 2);
                BitConverter.GetBytes((Half)(x < midX ? shape.Left : shape.Right)).CopyTo(v, 0);
                BitConverter.GetBytes((Half)(y < midY ? shape.Bottom : shape.Top)).CopyTo(v, 2);
                BitConverter.GetBytes((Half)(shape.Depth + Lift)).CopyTo(v, 4);
            }
        }

        /// <summary>
        /// The picture rect on the laptop mesh's lid face, in model space: coplanar triangles only,
        /// one affine UV→position map, under exactly one candidate UV map. Null with why otherwise.
        /// </summary>
        public static LaptopQuadShape? ScreenRect(byte[] avfx, string laptopGamePath, TexRect pictureRect, int textureSize, out string why)
        {
            why = string.Empty;
            AvfxChunk root;
            try { root = AvfxChunk.Parse(avfx); }
            catch (Exception ex) { why = ex.Message; return null; }

            var textures = root.All("Tex").Select(t => t.Text()).ToList();
            var particles = root.All("Ptcl").ToList();
            var laptop = particles.FirstOrDefault(p => AvfxTableAnimation.Tlst(p) is int t && t >= 0 && t < textures.Count
                && string.Equals(textures[t], laptopGamePath, StringComparison.OrdinalIgnoreCase));
            if (laptop == null) { why = NoLaptopParticle; return null; }
            var model = AvfxUvSteps.ModelOf(root, laptop);
            if (model == null) { why = "The laptop model does not parse."; return null; }
            int pair = Math.Clamp(laptop.Child("TC1")?.ReadInt("UvSN") ?? 0, 0, 3);

            var lid = new List<((double X, double Y, double Z)[] P, (double U, double V)[] Uv)>();
            foreach (var (a, b, c) in model.Triangles)
            {
                var idx = new[] { a, b, c };
                var p = idx.Select(i => Position(model.Vertices[i])).ToArray();
                if (p.Any(q => Math.Abs(q.Z - Depth) > Tolerance)) continue;
                var n = Cross(Sub(p[1], p[0]), Sub(p[2], p[0]));
                double len = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
                if (len < 1e-9 || Math.Abs(n.Z) / len < Math.Cos(2 * Math.PI / 180)) continue;
                lid.Add((p, idx.Select(i => AvfxModel.Uv(model.Vertices[i], pair)).ToArray()));
            }
            if (lid.Count == 0) { why = "The laptop has no triangles on the screen's plane."; return null; }

            var candidates = new (string Name, Func<double, double> Map)[]
            {
                ("H", x => x), ("H+0.5", x => x + 0.5), ("0.5x+0.5", x => 0.5 * x + 0.5),
            };
            double s0 = pictureRect.X / (double)textureSize, s1 = (pictureRect.X + pictureRect.Width) / (double)textureSize;
            double t0 = pictureRect.Y / (double)textureSize, t1 = (pictureRect.Y + pictureRect.Height) / (double)textureSize;

            // Sample the rect; a map counts only if its hits fit one affine map onto the lid face.
            const int Samples = 9;
            var found = new List<(string Name, LaptopQuadShape Shape)>();
            foreach (var (name, map) in candidates)
            {
                var tris = lid.Select(t => (t.P, St: t.Uv.Select(uv => (S: map(uv.U), T: map(uv.V))).ToArray()))
                    .Where(t => Math.Abs((t.St[1].S - t.St[0].S) * (t.St[2].T - t.St[0].T) - (t.St[2].S - t.St[0].S) * (t.St[1].T - t.St[0].T)) > 1e-7)
                    .ToList();
                var hits = new List<(double S, double T, (double X, double Y, double Z) P)>();
                var hitTris = new List<(double X, double Y, double Z)[]>();
                for (int i = 0; i < Samples; i++)
                    for (int j = 0; j < Samples; j++)
                    {
                        double s = s0 + (s1 - s0) * (i + 0.5) / Samples, t = t0 + (t1 - t0) * (j + 0.5) / Samples;
                        var tri = tris.FirstOrDefault(x => Inside(x.St, s, t));
                        if (tri.P == null) continue;
                        hits.Add((s, t, ToPosition(tri, s, t)));
                        hitTris.Add(tri.P);
                    }
                if (hits.Count < Samples * Samples / 4) continue;
                var fit = Fit(hits);
                if (fit == null || hits.Any(h => Distance(Apply(fit, h.S, h.T), h.P) > Tolerance)) continue;

                var corners = new[] { (s0, t0), (s1, t0), (s0, t1), (s1, t1) }.Select(c => Apply(fit, c.Item1, c.Item2)).ToList();
                var face = hitTris.SelectMany(t => t).ToList();
                found.Add((name, new LaptopQuadShape(
                    Math.Max(face.Min(q => q.X), corners.Min(c => c.X)), Math.Min(face.Max(q => q.X), corners.Max(c => c.X)),
                    Math.Max(face.Min(q => q.Y), corners.Min(c => c.Y)), Math.Min(face.Max(q => q.Y), corners.Max(c => c.Y)),
                    corners.Average(c => c.Z))));
            }

            if (found.Count != 1)
            {
                why = found.Count == 0 ? "No UV map places the picture on the screen's plane."
                    : "More than one UV map places the picture: " + string.Join(", ", found.Select(f => f.Name)) + ".";
                return null;
            }
            why = found[0].Name;
            return found[0].Shape;
        }

        /// <summary>Least-squares position = A·(s, t, 1) per axis; null when the samples are collinear.</summary>
        private static double[][]? Fit(List<(double S, double T, (double X, double Y, double Z) P)> hits)
        {
            double ss = 0, st = 0, s1 = 0, tt = 0, t1 = 0, n = hits.Count;
            foreach (var h in hits) { ss += h.S * h.S; st += h.S * h.T; s1 += h.S; tt += h.T * h.T; t1 += h.T; }
            var m = new[,] { { ss, st, s1 }, { st, tt, t1 }, { s1, t1, n } };
            double det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
                + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
            if (Math.Abs(det) < 1e-15) return null;
            var result = new double[3][];
            for (int axis = 0; axis < 3; axis++)
            {
                double bs = 0, bt = 0, b1 = 0;
                foreach (var h in hits)
                {
                    double v = axis == 0 ? h.P.X : axis == 1 ? h.P.Y : h.P.Z;
                    bs += h.S * v; bt += h.T * v; b1 += v;
                }
                var rhs = new[] { bs, bt, b1 };
                result[axis] = new double[3];
                for (int c = 0; c < 3; c++)
                {
                    var mc = (double[,])m.Clone();
                    for (int r = 0; r < 3; r++) mc[r, c] = rhs[r];
                    result[axis][c] = (mc[0, 0] * (mc[1, 1] * mc[2, 2] - mc[1, 2] * mc[2, 1]) - mc[0, 1] * (mc[1, 0] * mc[2, 2] - mc[1, 2] * mc[2, 0])
                        + mc[0, 2] * (mc[1, 0] * mc[2, 1] - mc[1, 1] * mc[2, 0])) / det;
                }
            }
            return result;
        }

        private static (double X, double Y, double Z) Apply(double[][] fit, double s, double t) =>
            (fit[0][0] * s + fit[0][1] * t + fit[0][2], fit[1][0] * s + fit[1][1] * t + fit[1][2], fit[2][0] * s + fit[2][1] * t + fit[2][2]);

        private static (double X, double Y, double Z) Position(byte[] v) =>
            ((double)BitConverter.ToHalf(v, 0), (double)BitConverter.ToHalf(v, 2), (double)BitConverter.ToHalf(v, 4));

        private static (double X, double Y, double Z) Sub((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            (a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        private static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        private static double Distance((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

        private static (double W0, double W1, double W2) Barycentric((double S, double T)[] t, double s, double u)
        {
            double d = (t[1].T - t[2].T) * (t[0].S - t[2].S) + (t[2].S - t[1].S) * (t[0].T - t[2].T);
            if (Math.Abs(d) < 1e-12) return (-1, -1, -1);
            double w0 = ((t[1].T - t[2].T) * (s - t[2].S) + (t[2].S - t[1].S) * (u - t[2].T)) / d;
            double w1 = ((t[2].T - t[0].T) * (s - t[2].S) + (t[0].S - t[2].S) * (u - t[2].T)) / d;
            return (w0, w1, 1 - w0 - w1);
        }

        private static bool Inside((double S, double T)[] t, double s, double u)
        {
            var (a, b, c) = Barycentric(t, s, u);
            return a >= -1e-6 && b >= -1e-6 && c >= -1e-6;
        }

        /// <summary>The triangle's affine UV→position map, extended past its edges.</summary>
        private static (double X, double Y, double Z) ToPosition(((double X, double Y, double Z)[] P, (double S, double T)[] St) tri, double s, double u)
        {
            var (a, b, c) = Barycentric(tri.St, s, u);
            return (a * tri.P[0].X + b * tri.P[1].X + c * tri.P[2].X,
                a * tri.P[0].Y + b * tri.P[1].Y + c * tri.P[2].Y,
                a * tri.P[0].Z + b * tri.P[1].Z + c * tri.P[2].Z);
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
