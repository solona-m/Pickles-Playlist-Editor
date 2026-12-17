using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;
using Xunit;

namespace ScdAudioTests;

/// <summary>Stepping a particle's UV set through atlas cells, and the V6.45 particles it edits.</summary>
public sealed class AvfxUvStepsTests
{
    private const string RealV645 = @"E:\Penumbradt\DJ Pickles Base DJ Mod for All V6.45";
    private const string RealV507 = @"E:\Penumbradt\DJ Pickles Base Mod Pack For All V5.0.7 (2)";
    private const string Street01 = @"street\street_01.avfx";
    private const string LaptopPath = "vfx/dj_display/black_laptop.atex";
    private static readonly Func<string, bool> Covered = p => !string.Equals(p, LaptopPath, StringComparison.OrdinalIgnoreCase);
    private static readonly HashSet<string> Screen = new(StringComparer.OrdinalIgnoreCase) { "vfx/dj_display/custom_screen.atex" };

    private static FrameTimeline Timeline(int n, int ticks = 3) =>
        new(Enumerable.Range(0, n).Select(k => k * ticks).ToList(), n * ticks);

    private static List<(int Time, int Type, float Value)> Keys(byte[] keys) =>
        Enumerable.Range(0, keys.Length / 16).Select(i => ((int)BitConverter.ToUInt16(keys, i * 16),
            (int)BitConverter.ToUInt16(keys, i * 16 + 2), BitConverter.ToSingle(keys, i * 16 + 12))).ToList();

    [Fact] // [EDGE-v6-screen-atlas-4]
    public void UvSteps_KeyTimesIncreasing()
    {
        var layer = new AtlasLayer("x", AtlasGrids.For(AtlasGrids.Screen, 5)!, new FrameTimeline(new[] { 0, 1, 2, 10, 11 }, 12));
        var keys = Keys(AvfxUvSteps.KeysFor(layer, new float[] { 1, 2, 3, 4, 5 }));
        Assert.Equal(6, keys.Count);
        Assert.True(keys.Zip(keys.Skip(1)).All(p => p.Second.Time > p.First.Time));
        Assert.All(keys.Take(5), k => Assert.Equal(2, k.Type));
        Assert.Equal((12, 1, 5f), keys[^1]);
    }

    [Fact] // [EDGE-v6-screen-atlas-4]
    public void UvSteps_PairedKeys()
    {
        var layer = new AtlasLayer("x", AtlasGrids.For(AtlasGrids.Screen, 3)!, new FrameTimeline(new[] { 0, 1, 5 }, 9), PairedKeys: true);
        var keys = Keys(AvfxUvSteps.KeysFor(layer, new float[] { 1, 2, 3 }));
        // Frame 0 has a one-tick window, so it gets no second key.
        Assert.Equal(new[] { (0, 1, 1f), (1, 1, 2f), (4, 1, 2f), (5, 1, 3f), (8, 1, 3f), (9, 1, 3f) }, keys);
    }

    [Theory] // [AC-v6-screen-atlas-3] [AC-v6-screen-atlas-4]
    [InlineData(1, 0.5, 0)]
    [InlineData(1, 0.5, -0.5)]
    [InlineData(-1, 0.5, 0)]
    [InlineData(0.5, 0.5, 0)]
    public void UvSteps_ModelEdgesLandOnInsetCellEdges(double scale, double offset, double pivot)
    {
        var axis = new AxisMap(scale, offset, pivot);
        var grid = AtlasGrids.For(AtlasGrids.Laptop, 20)!;
        var layer = new AtlasLayer("x", grid, Timeline(20));
        double inset = AtlasGrids.InsetTexels(grid);
        foreach (bool horizontal in new[] { true, false })
        {
            var (scl, scr) = AvfxUvSteps.Steps(layer, -0.5, 0.125, axis, horizontal);
            for (int k = 0; k < 20; k++)
            {
                var cell = grid.Cell(k);
                double start = (horizontal ? cell.X : cell.Y) + inset, end = (horizontal ? cell.X + cell.Width : cell.Y + cell.Height) - inset;
                Assert.Equal(start, axis.Sample(-0.5, scl, scr[k]) * 1024, 2);
                Assert.Equal(end, axis.Sample(0.125, scl, scr[k]) * 1024, 2);
            }
        }
    }

    [SkippableFact] // [AC-v6-screen-atlas-9]
    public void RealV645_UvStLocalRoundTrip()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        int particles = 0;
        foreach (string rel in MappedEffects())
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(RealV645, rel));
            var root = AvfxChunk.Parse(bytes);
            Assert.True(root.ToBytes().AsSpan().SequenceEqual(bytes), rel);
            foreach (var p in root.All("Ptcl"))
                if (p.Child("UvSt")?.Data is { } d)
                {
                    Assert.True(AvfxUvSteps.WriteUvSt(AvfxUvSteps.ReadUvSt(d)).AsSpan().SequenceEqual(d), rel);
                    particles++;
                }
        }
        Assert.True(particles > 1000, $"only {particles} UV sets read");
    }

    [SkippableFact] // [AC-v6-screen-atlas-9]
    public void V5OverlayProfiles_StillMatch()
    {
        Skip.IfNot(Directory.Exists(RealV507), "the V5.0.7 mod is not installed here");
        var found = new HashSet<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(RealV507, "common"), "*.avfx", SearchOption.AllDirectories))
            foreach (var p in AvfxChunk.Parse(File.ReadAllBytes(file)).All("Ptcl"))
                if (p.Child("UvSt")?.Data is { } d)
                    found.Add(Convert.ToHexString(SHA256.HashData(d)));
        Assert.Contains(AvfxTableOverlay.CalibratedUvStSha, found);
        Assert.Contains(AvfxTableOverlay.LaptopUvStSha, found);
    }

    [SkippableFact] // [AC-v6-screen-atlas-3]
    public void Laptop_ScreenRect_V645()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        var shape = AvfxLaptopFeed.ScreenRect(File.ReadAllBytes(Path.Combine(RealV645, Street01)), LaptopPath,
            new TexRect(1108, 840, 816, 460), 2048, out string why);
        Assert.True(shape != null, why);
        Assert.Equal("H+0.5", why);
        Assert.Equal(-0.153, shape!.Left, 0.003);
        Assert.Equal(0.153, shape.Right, 0.003);
        Assert.Equal(0.026, shape.Bottom, 0.003);
        Assert.Equal(0.2045, shape.Top, 0.003);
        Assert.Equal(-0.108, shape.Depth, 0.003);
    }

    [SkippableFact] // [AC-v6-screen-atlas-3]
    public void Laptop_Animate_RetargetsFeedQuad()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        byte[] before = File.ReadAllBytes(Path.Combine(RealV645, Street01));
        var layer = new AtlasLayer("vfx/ppe_v6_atlas/0badf00d_1_laptop.atex", AtlasGrids.For(AtlasGrids.Laptop, 9)!, Timeline(9));
        byte[] after = AvfxLaptopFeed.Animate(before, Covered, layer, V6UvMap.ProbeDefault, null, out string problem)!;
        Assert.True(after != null, problem);

        var a = AvfxChunk.Parse(before);
        var b = AvfxChunk.Parse(after);
        var pa = a.All("Ptcl").ToList();
        var pb = b.All("Ptcl").ToList();
        Assert.Equal(pa.Count, pb.Count);
        var texB = b.All("Tex").Select(t => t.Text()).ToList();
        Assert.Equal(a.All("Tex").Count() + 1, texB.Count);
        Assert.Equal(texB.Count, b.ReadInt("TxCn"));

        var quads = AvfxLaptopFeed.FeedQuads(before, Covered);
        Assert.Single(quads);
        for (int i = 0; i < pa.Count; i++)
        {
            if (quads.Contains(i)) continue;
            Assert.True(pa[i].Children!.Zip(pb[i].Children!).All(c => c.First.ToBytes().AsSpan().SequenceEqual(c.Second.ToBytes())), $"particle {i}");
        }
        var feed = pb[quads[0]];
        Assert.Equal(layer.GamePath, texB[AvfxTableAnimation.Tlst(feed)]);
        Assert.Equal(pa[quads[0]].Child("Col")!.ToBytes(), feed.Child("Col")!.ToBytes());

        var set = AvfxUvSteps.ReadUvSt(feed.Child("UvSt")!.Data!);
        var scr = set.Single(c => c.Name == "Scr");
        Assert.Equal(new[] { "ACT", "ACTR", "X", "Y", "XR", "YR" }, scr.Children!.Select(c => c.Name));
        foreach (string axis in new[] { "X", "Y" })
        {
            var curve = scr.Child(axis)!;
            Assert.Equal((0, 1), (curve.ReadInt("BvPr"), curve.ReadInt("BvPo")));
            var keys = Keys(curve.Child("Keys")!.Data!);
            Assert.Equal(10, keys.Count);
            Assert.All(keys.Take(9), k => Assert.Equal(2, k.Type));
            Assert.Equal(1, keys[^1].Type);
        }
        Assert.Equal(0, set.Single(c => c.Name == "Scl").ReadInt("ACT"));
        Assert.Equal(after, AvfxChunk.Parse(after).ToBytes());
    }

    [SkippableFact] // [AC-v6-screen-atlas-3] [EDGE-v6-screen-atlas-25]
    public void Laptop_Animate_Reshape()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        byte[] before = File.ReadAllBytes(Path.Combine(RealV645, Street01));
        var shape = new LaptopQuadShape(-0.15, 0.15, 0.03, 0.2, -0.108);
        var layer = new AtlasLayer("vfx/ppe_v6_atlas/0badf00d_1_laptop.atex", AtlasGrids.For(AtlasGrids.Laptop, 9)!, Timeline(9));
        byte[] after = AvfxLaptopFeed.Animate(before, Covered, layer, V6UvMap.ProbeDefault, shape, out string problem)!;
        Assert.True(after != null, problem);

        int quad = AvfxLaptopFeed.FeedQuads(before, Covered).Single();
        var a = AvfxChunk.Parse(before);
        var b = AvfxChunk.Parse(after);
        int model = ModelIndex(a.All("Ptcl").ElementAt(quad));
        var oldModel = AvfxModel.Parse(a.All("Modl").ElementAt(model).Data!, out _)!;
        var newModel = AvfxModel.Parse(b.All("Modl").ElementAt(model).Data!, out _)!;
        for (int v = 0; v < 4; v++)
        {
            double x0 = (double)BitConverter.ToHalf(oldModel.Vertices[v], 0), y0 = (double)BitConverter.ToHalf(oldModel.Vertices[v], 2);
            Assert.Equal(x0 < 0 ? shape.Left : shape.Right, (double)BitConverter.ToHalf(newModel.Vertices[v], 0), 0.001);
            Assert.Equal(y0 < 0.086 ? shape.Bottom : shape.Top, (double)BitConverter.ToHalf(newModel.Vertices[v], 2), 0.001);
            Assert.Equal(AvfxModel.Uv(oldModel.Vertices[v]), AvfxModel.Uv(newModel.Vertices[v]));
        }
        Assert.Equal(-0.484, newModel.Vertices.Min(v => AvfxModel.Uv(v).V), 0.002);
        var otherModels = a.All("Modl").Zip(b.All("Modl")).Where((_, i) => i != model);
        Assert.All(otherModels, m => Assert.Equal(m.First.Data, m.Second.Data));

        // A second particle on the same model: refused.
        var shared = AvfxChunk.Parse(before);
        var other = shared.All("Ptcl").Where((_, i) => i != quad).First(p => p.Child("Data")?.Child("MdNo") != null);
        other.Child("Data")!.Child("MdNo")!.Data = (byte[])shared.All("Ptcl").ElementAt(quad).Child("Data")!.Child("MdNo")!.Data!.Clone();
        Assert.Null(AvfxLaptopFeed.Animate(shared.ToBytes(), Covered, layer, V6UvMap.ProbeDefault, shape, out problem));
        Assert.Contains("model", problem);
    }

    [SkippableFact] // [AC-v6-screen-atlas-4]
    public void Screen_Animate_AllScreenParticles()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        var layer = new AtlasLayer("vfx/ppe_v6_atlas/0badf00d_1_screen.atex", AtlasGrids.For(AtlasGrids.Screen, 16)!, Timeline(16));
        int flat = 0, curved = 0;
        foreach (string rel in MappedEffects().Where(r => r.StartsWith(@"sizing\desk", StringComparison.OrdinalIgnoreCase)))
        {
            if (flat > 0 && curved > 0) break;
            byte[] before = File.ReadAllBytes(Path.Combine(RealV645, rel));
            var screens = AvfxScreenAtlas.ScreenParticles(before, Screen);
            if (screens.Count == 0) continue;
            byte[] after = AvfxScreenAtlas.Animate(before, Screen, layer, V6UvMap.ProbeDefault, out string problem)!;
            Assert.True(after != null, $"{rel}: {problem}");
            var a = AvfxChunk.Parse(before);
            var b = AvfxChunk.Parse(after);
            var pa = a.All("Ptcl").ToList();
            var pb = b.All("Ptcl").ToList();
            Assert.Equal(pa.Count, pb.Count);
            var tex = b.All("Tex").Select(t => t.Text()).ToList();
            foreach (int i in screens)
            {
                Assert.Equal(layer.GamePath, tex[AvfxTableAnimation.Tlst(pb[i])]);
                int vertices = AvfxUvSteps.ModelOf(a, pa[i])!.Vertices.Count;
                if (vertices == 4) flat++; else curved++;
            }
            for (int i = 0; i < pa.Count; i++)
                if (!screens.Contains(i))
                    Assert.True(pa[i].Children!.Zip(pb[i].Children!).All(c => c.First.ToBytes().AsSpan().SequenceEqual(c.Second.ToBytes())), $"{rel} particle {i}");
        }
        Assert.True(flat > 0 && curved > 0, $"flat {flat}, curved {curved}");
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-12]
    public void Screen_RefusesBadParticles()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        string rel = MappedEffects().First(r => r.StartsWith(@"sizing\desk", StringComparison.OrdinalIgnoreCase)
            && AvfxScreenAtlas.ScreenParticles(File.ReadAllBytes(Path.Combine(RealV645, r)), Screen).Count > 0);
        byte[] bytes = File.ReadAllBytes(Path.Combine(RealV645, rel));
        var layer = new AtlasLayer("vfx/ppe_v6_atlas/0badf00d_1_screen.atex", AtlasGrids.For(AtlasGrids.Screen, 2)!, Timeline(2));
        int screen = AvfxScreenAtlas.ScreenParticles(bytes, Screen)[0];

        var cuvt = AvfxChunk.Parse(bytes);
        var p = cuvt.All("Ptcl").ElementAt(screen);
        var set = AvfxUvSteps.ReadUvSt(p.Child("UvSt")!.Data!).ToList();
        set.Single(c => c.Name == "CUvT").Data = BitConverter.GetBytes(1);
        p.Child("UvSt")!.Data = AvfxUvSteps.WriteUvSt(set);
        Assert.Null(AvfxScreenAtlas.Animate(cuvt.ToBytes(), Screen, layer, V6UvMap.ProbeDefault, out _));

        var full = AvfxChunk.Parse(bytes);
        int textures = full.All("Tex").Count();
        for (int i = textures; i < 255; i++) AvfxUvSteps.AppendTexture(full, $"vfx/x/{i}.atex");
        Assert.Null(AvfxScreenAtlas.Animate(full.ToBytes(), Screen, layer, V6UvMap.ProbeDefault, out string problem));
        Assert.Contains("room", problem);
    }

    private static int ModelIndex(AvfxChunk particle)
    {
        var d = particle.Child("Data")!.Child("MdNo")!.Data!;
        return d.Length >= 4 ? BitConverter.ToInt32(d, 0) : d[0];
    }

    private static IEnumerable<string> MappedEffects()
    {
        var meta = JObject.Parse(File.ReadAllText(Path.Combine(RealV645, "meta.json")));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in meta["Groups"]!.OfType<JObject>())
            foreach (var o in g["Options"]!.OfType<JObject>())
                foreach (var f in (o["Files"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                    if (f.Name.EndsWith(".avfx") && seen.Add((string)f.Value!) && File.Exists(Path.Combine(RealV645, (string)f.Value!)))
                        yield return (string)f.Value!;
    }
}
