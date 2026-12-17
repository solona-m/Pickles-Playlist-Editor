using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Pickles_Playlist_Editor.Utils.Tex;

namespace Pickles_Playlist_Editor.Utils.Avfx
{
    /// <summary>sampled = Scale·(Scl·(uv − Pivot) + Pivot + Scr) + Offset, for one axis.</summary>
    internal readonly record struct AxisMap(double Scale, double Offset, double Pivot)
    {
        public double Sample(double uv, double scl, double scr) => Scale * (scl * (uv - Pivot) + Pivot + scr) + Offset;
    }

    internal readonly record struct V6UvMap(AxisMap U, AxisMap V)
    {
        public static readonly V6UvMap Pinned = new(new(1, 0.5, 0), new(1, 0.5, 0));   // H+0.5, pivot 0: pinned in game by probe option 2a
    }

    internal sealed record AtlasLayer(string GamePath, AtlasGrid Grid, FrameTimeline Timeline, bool PairedKeys = false);

    /// <summary>
    /// A particle's UV set stepped through atlas cells: Scr jumps from cell to cell on step keys, Scl
    /// fits the model's UVs to one cell. UvSt stays a leaf for everyone else; it is parsed here only.
    /// </summary>
    internal static class AvfxUvSteps
    {
        private const uint One = 0x3F800000;
        private static readonly string[] Curves = { "X", "Y", "XR", "YR", "Z", "ZR" };

        // ---- local UvSt reader -------------------------------------------------------------------

        public static IReadOnlyList<AvfxChunk> ReadUvSt(byte[] uvStData) =>
            ParseList(uvStData, 0, uvStData.Length, 1) ?? throw new InvalidDataException("The UV set does not parse.");

        public static byte[] WriteUvSt(IReadOnlyList<AvfxChunk> children)
        {
            using var ms = new MemoryStream();
            foreach (var child in children)
            {
                byte[] bytes = child.ToBytes();
                ms.Write(bytes);
                int pad = ((bytes.Length + 3) & ~3) - bytes.Length;
                ms.Write(new byte[pad]);
            }
            return ms.ToArray();
        }

        private static List<AvfxChunk>? ParseList(byte[] data, int start, int end, int depth)
        {
            var list = new List<AvfxChunk>();
            int o = start;
            while (o + 8 <= end)
            {
                string name = NameOf(data, o);
                int size = BitConverter.ToInt32(data, o + 4);
                int body = o + 8;
                if (size < 0 || body + size > end) return null;
                int padded = (size + 3) & ~3;
                if (padded > size && data.Skip(body + size).Take(Math.Min(padded, end - body) - size).Any(b => b != 0)) return null;

                var children = depth < 3 && size >= 8 && size % 4 == 0 && (depth == 1 ? name is "Scl" or "Scr" or "Rot" : Curves.Contains(name))
                    ? ParseList(data, body, body + size, depth + 1)
                    : null;
                list.Add(children != null ? AvfxChunk.Container(name, children) : AvfxChunk.Leaf(name, data[body..(body + size)]));
                o = body + padded;
            }
            return o == end ? list : null;
        }

        private static string NameOf(byte[] data, int at)
        {
            var tag = data[at..(at + 4)];
            Array.Reverse(tag);
            return System.Text.Encoding.ASCII.GetString(tag).Trim('\0');
        }

        // ---- the edit ----------------------------------------------------------------------------

        /// <summary>
        /// Rewrites the particle's UvSt so model UVs [U0,U1]x[V0,V1] show one inset cell per frame,
        /// V0 at the cell's top. Scl ACT 0 with constant X/Y; Scr X and Y step per frame.
        /// </summary>
        public static void Apply(AvfxChunk particle, (double U0, double U1, double V0, double V1) modelUv,
            AtlasLayer layer, V6UvMap map)
        {
            var (sclU, scrU) = Steps(layer, modelUv.U0, modelUv.U1, map.U, horizontal: true);
            var (sclV, scrV) = Steps(layer, modelUv.V0, modelUv.V1, map.V, horizontal: false);
            SetCurves(particle, sclU, sclV, KeysFor(layer, scrU), KeysFor(layer, scrV), looping: true);
        }

        /// <summary>A fixed Scl and Scr, for calibration.</summary>
        public static void ApplyConstant(AvfxChunk particle, float sclU, float sclV, float scrU, float scrV) =>
            SetCurves(particle, sclU, sclV, Key(0, 1, scrU), Key(0, 1, scrV), looping: false);

        private static void SetCurves(AvfxChunk particle, float sclU, float sclV, byte[] scrU, byte[] scrV, bool looping)
        {
            var uvSt = particle.Child("UvSt") ?? throw new InvalidDataException("The particle has no UV set.");
            var children = ReadUvSt(uvSt.Data ?? Array.Empty<byte>()).ToList();
            var cuvt = children.FirstOrDefault(c => c.Name == "CUvT")?.Data;
            if (cuvt == null || cuvt.Length < 4 || BitConverter.ToInt32(cuvt, 0) != 0)
                throw new InvalidDataException("The UV set is not a plain one.");

            var scl = Container("Scl", Leaf("ACT", 0), Leaf("ACTR", 0),
                Curve("X", Key(0, 1, sclU), looping: false), Curve("Y", Key(0, 1, sclV), looping: false));
            var oldScr = children.FirstOrDefault(c => c.Name == "Scr");
            var scr = Container("Scr", Leaf("ACT", 0), Leaf("ACTR", 0),
                Curve("X", scrU, looping), Curve("Y", scrV, looping),
                oldScr?.Child("XR")?.Clone() ?? Curve("XR", Key(0, 1, 0), looping: false),
                oldScr?.Child("YR")?.Clone() ?? Curve("YR", Key(0, 1, 0), looping: false));

            Replace(children, scl);
            Replace(children, scr);
            uvSt.Data = WriteUvSt(children);
        }

        /// <summary>The constant Scl and per-frame Scr that put [m0,m1] on each cell, inset.</summary>
        internal static (float Scl, float[] Scr) Steps(AtlasLayer layer, double m0, double m1, AxisMap axis, bool horizontal)
        {
            var g = layer.Grid;
            double inset = AtlasGrids.InsetTexels(g) / AtlasGrid.Side;
            int frames = layer.Timeline.StartTicks.Count;
            double span = ((horizontal ? g.CellWidth : g.CellHeight) / (double)AtlasGrid.Side) - 2 * inset;
            double scl = span / (axis.Scale * (m1 - m0));
            var scr = new float[frames];
            for (int k = 0; k < frames; k++)
            {
                var cell = g.Cell(k);
                double start = (horizontal ? cell.X : cell.Y) / (double)AtlasGrid.Side + inset;
                scr[k] = (float)((start - axis.Offset) / axis.Scale - scl * (m0 - axis.Pivot) - axis.Pivot);
            }
            return ((float)scl, scr);
        }

        /// <summary>One type-2 step key per frame and a closing type-1 key; paired keys hold each value to the tick before the next.</summary>
        internal static byte[] KeysFor(AtlasLayer layer, float[] values)
        {
            var t = layer.Timeline;
            var keys = new List<byte[]>();
            for (int k = 0; k < values.Length; k++)
            {
                int start = t.StartTicks[k], end = k + 1 < values.Length ? t.StartTicks[k + 1] : t.LoopTicks;
                if (layer.PairedKeys)
                {
                    keys.Add(Key(start, 1, values[k]));
                    if (end - 1 > start) keys.Add(Key(end - 1, 1, values[k]));
                }
                else keys.Add(Key(start, 2, values[k]));
            }
            keys.Add(Key(t.LoopTicks, 1, values[^1]));
            return keys.SelectMany(k => k).ToArray();
        }

        // ---- other particle helpers --------------------------------------------------------------

        /// <summary>Adds a Tex chunk after the last one and bumps TxCn; returns its index.</summary>
        public static int AppendTexture(AvfxChunk root, string gamePath)
        {
            var list = root.Children ?? throw new InvalidDataException("The effect has no chunks.");
            int count = list.Count(c => c.Name == "Tex");
            if (count >= 255) throw new InvalidDataException("The effect already has 255 textures.");
            int last = list.FindLastIndex(c => c.Name == "Tex");
            var tex = AvfxChunk.Leaf("Tex", AvfxChunk.TextBytes(gamePath));
            if (last >= 0) list.Insert(last + 1, tex);
            else
            {
                int before = list.FindIndex(c => c.Name == "Modl");
                list.Insert(before < 0 ? list.Count : before, tex);
            }
            if (root.Child("TxCn") != null) root.SetInt("TxCn", count + 1);
            return count;
        }

        /// <summary>The UV bounds of the particle's model, read from the pair TC1/UvSN names; null if CUvT is not 0.</summary>
        public static (double U0, double U1, double V0, double V1)? ModelUvBounds(AvfxChunk root, AvfxChunk particle)
        {
            var uvSt = particle.Child("UvSt")?.Data;
            if (uvSt == null) return null;
            List<AvfxChunk> set;
            try { set = ReadUvSt(uvSt).ToList(); }
            catch (InvalidDataException) { return null; }
            var cuvt = set.FirstOrDefault(c => c.Name == "CUvT")?.Data;
            if (cuvt == null || cuvt.Length < 4 || BitConverter.ToInt32(cuvt, 0) != 0) return null;

            int pair = Math.Max(0, particle.Child("TC1")?.ReadInt("UvSN") ?? 0);
            var model = ModelOf(root, particle);
            if (model == null || model.Vertices.Count == 0 || pair > 3) return null;
            var uvs = model.Vertices.Select(v => AvfxModel.Uv(v, pair)).ToList();
            double u0 = uvs.Min(p => p.U), u1 = uvs.Max(p => p.U), v0 = uvs.Min(p => p.V), v1 = uvs.Max(p => p.V);
            // A zero span would divide by zero in Steps.
            return u1 - u0 < 1e-6 || v1 - v0 < 1e-6 ? null : (u0, u1, v0, v1);
        }

        internal static AvfxModel? ModelOf(AvfxChunk root, AvfxChunk particle)
        {
            var data = particle.Child("Data")?.Child("MdNo")?.Data;
            int index = data is { Length: >= 4 } ? BitConverter.ToInt32(data, 0) : data is { Length: > 0 } ? data[0] : -1;
            var modl = root.All("Modl").ElementAtOrDefault(index)?.Data;
            return index < 0 || modl == null ? null : AvfxModel.Parse(modl, out _);
        }

        // ---- encoding ----------------------------------------------------------------------------

        private static void Replace(List<AvfxChunk> children, AvfxChunk chunk)
        {
            int at = children.FindIndex(c => c.Name == chunk.Name);
            if (at >= 0) children[at] = chunk;
            else children.Add(chunk);
        }

        private static AvfxChunk Container(string name, params AvfxChunk[] children) => AvfxChunk.Container(name, children);

        private static AvfxChunk Leaf(string name, int value) => AvfxChunk.Leaf(name, BitConverter.GetBytes(value));

        private static AvfxChunk Curve(string name, byte[] keys, bool looping) => Container(name,
            Leaf("KeyC", keys.Length / 16), Leaf("BvPr", 0), Leaf("BvPo", looping ? 1 : 0), Leaf("RanT", 0),
            AvfxChunk.Leaf("Keys", keys));

        internal static byte[] Key(int time, int type, float value)
        {
            var key = new byte[16];
            BitConverter.GetBytes((ushort)time).CopyTo(key, 0);
            BitConverter.GetBytes((ushort)type).CopyTo(key, 2);
            BitConverter.GetBytes(One).CopyTo(key, 4);
            BitConverter.GetBytes(One).CopyTo(key, 8);
            BitConverter.GetBytes(value).CopyTo(key, 12);
            return key;
        }
    }
}
