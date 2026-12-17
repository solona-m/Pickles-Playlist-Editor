using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;
using Xunit;

namespace ScdAudioTests;

/// <summary>Synthetic edge cases for the V6 atlas helpers.</summary>
public sealed class AvfxV6EdgeTests
{
    private const string Laptop = "vfx/dj_display/black_laptop.atex";
    private const double Depth = -0.108;

    private static byte[] Int(int v) => BitConverter.GetBytes(v);

    /// <summary>One quad per entry: position rect at a depth, UV rect.</summary>
    private static byte[] Model(params (double X0, double X1, double Y0, double Y1, double Z, double U0, double U1, double V0, double V1)[] quads)
    {
        var draw = new List<byte>();
        var index = new List<byte>();
        int n = 0;
        foreach (var q in quads)
        {
            foreach (var (x, y, u, v) in new[] { (q.X0, q.Y0, q.U0, q.V0), (q.X1, q.Y0, q.U1, q.V0), (q.X1, q.Y1, q.U1, q.V1), (q.X0, q.Y1, q.U0, q.V1) })
            {
                var vertex = new byte[AvfxModel.VertexBytes];
                BitConverter.GetBytes((Half)x).CopyTo(vertex, 0);
                BitConverter.GetBytes((Half)y).CopyTo(vertex, 2);
                BitConverter.GetBytes((Half)q.Z).CopyTo(vertex, 4);
                BitConverter.GetBytes((Half)1).CopyTo(vertex, 6);
                for (int pair = 0; pair < 4; pair++)
                {
                    BitConverter.GetBytes((Half)u).CopyTo(vertex, 20 + pair * 4);
                    BitConverter.GetBytes((Half)v).CopyTo(vertex, 22 + pair * 4);
                }
                draw.AddRange(vertex);
            }
            foreach (int i in new[] { 0, 1, 2, 0, 2, 3 }) index.AddRange(BitConverter.GetBytes((ushort)(n + i)));
            n += 4;
        }
        return AvfxChunk.Container("Modl", new[] { AvfxChunk.Leaf("VDrw", draw.ToArray()), AvfxChunk.Leaf("VIdx", index.ToArray()) }).ToBytes()[8..];
    }

    private static AvfxChunk UvSt(int cuvt) =>
        AvfxChunk.Leaf("UvSt", AvfxUvSteps.WriteUvSt(new[] { AvfxChunk.Leaf("CUvT", Int(cuvt)) }));

    private static byte[] Effect(byte[] model, bool uvSt = true, int uvSn = 0, string texture = Laptop)
    {
        var particle = new List<AvfxChunk>
        {
            AvfxChunk.Leaf("PrVT", Int(5)), AvfxChunk.Leaf("RMT", Int(8)),
            AvfxChunk.Container("Data", new[] { AvfxChunk.Leaf("MdNo", Int(0)) }),
            AvfxChunk.Container("TC1", new[] { AvfxChunk.Leaf("UvSN", Int(uvSn)), AvfxChunk.Leaf("TLst", Int(0)) }),
        };
        if (uvSt) particle.Add(UvSt(0));
        return AvfxChunk.Container("AVFX", new[]
        {
            AvfxChunk.Leaf("Ver", Int(0x20110913)), AvfxChunk.Leaf("TxCn", Int(1)),
            AvfxChunk.Container("Ptcl", particle),
            AvfxChunk.Leaf("Tex", AvfxChunk.TextBytes(texture)),
            AvfxChunk.Leaf("Modl", model),
        }).ToBytes();
    }

    private static readonly TexRect Quarter = new(512, 512, 256, 256);

    [Fact] // [EDGE-v6-screen-atlas-25]
    public void Laptop_ScreenRect_Ambiguous()
    {
        // The same rect lands on one quad under H and on the other under H+0.5.
        var model = Model((-0.1, 0.1, 0, 0.1, Depth, 0.5, 0.75, 0.5, 0.75), (0.2, 0.4, 0, 0.1, Depth, 0, 0.25, 0, 0.25));
        Assert.Null(AvfxLaptopFeed.ScreenRect(Effect(model), Laptop, Quarter, 1024, out string why));
        Assert.StartsWith("More than one UV map", why);
    }

    [Fact] // [EDGE-v6-screen-atlas-25]
    public void Laptop_ScreenRect_NoCoplanarTriangles()
    {
        var model = Model((-0.1, 0.1, 0, 0.1, 0.0, 0.5, 0.75, 0.5, 0.75));
        Assert.Null(AvfxLaptopFeed.ScreenRect(Effect(model), Laptop, Quarter, 1024, out string why));
        Assert.Contains("no triangles on the screen's plane", why);
    }

    [Fact] // [EDGE-v6-screen-atlas-25]
    public void Laptop_ScreenRect_PartlyOffClampsToFace()
    {
        // A quarter of the rect hangs off the quad's left edge: kept, clamped to the face.
        var model = Model((-0.1, 0.1, 0, 0.1, Depth, 0.5, 0.75, 0.5, 0.75));
        var shape = AvfxLaptopFeed.ScreenRect(Effect(model), Laptop, new TexRect(448, 512, 320, 256), 1024, out string why);
        Assert.NotNull(shape);
        Assert.Equal("H", why);
        Assert.Equal(-0.1, shape!.Left, 3);
        Assert.Equal(0.1, shape.Right, 3);
        Assert.Equal(Depth, shape.Depth, 3);

        // Mostly off: refused.
        Assert.Null(AvfxLaptopFeed.ScreenRect(Effect(model), Laptop, new TexRect(64, 512, 576, 256), 1024, out _));
    }

    [Fact] // [EDGE-v6-screen-atlas-12]
    public void ModelUvBounds_NullCases()
    {
        var good = AvfxChunk.Parse(Effect(Model((-0.1, 0.1, 0, 0.1, Depth, 0.5, 0.75, 0.5, 0.75))));
        Assert.NotNull(AvfxUvSteps.ModelUvBounds(good, good.All("Ptcl").Single()));

        var flat = AvfxChunk.Parse(Effect(Model((-0.1, 0.1, 0, 0.1, Depth, 0.5, 0.5, 0.5, 0.75))));
        Assert.Null(AvfxUvSteps.ModelUvBounds(flat, flat.All("Ptcl").Single()));

        var pair = AvfxChunk.Parse(Effect(Model((-0.1, 0.1, 0, 0.1, Depth, 0.5, 0.75, 0.5, 0.75)), uvSn: 4));
        Assert.Null(AvfxUvSteps.ModelUvBounds(pair, pair.All("Ptcl").Single()));

        var noModel = AvfxChunk.Parse(Effect(Model((-0.1, 0.1, 0, 0.1, Depth, 0.5, 0.75, 0.5, 0.75))));
        noModel.Children!.RemoveAll(c => c.Name == "Modl");
        Assert.Null(AvfxUvSteps.ModelUvBounds(noModel, noModel.All("Ptcl").Single()));

        var noSet = AvfxChunk.Parse(Effect(Model((-0.1, 0.1, 0, 0.1, Depth, 0.5, 0.75, 0.5, 0.75)), uvSt: false));
        Assert.Null(AvfxUvSteps.ModelUvBounds(noSet, noSet.All("Ptcl").Single()));
    }

    [Fact] // [EDGE-v6-screen-atlas-12]
    public void Screen_Animate_RefusesMissingUvSt()
    {
        var screen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vfx/dj_display/custom_screen.atex" };
        byte[] bytes = Effect(Model((-0.1, 0.1, 0, 0.1, 0, -0.5, 0.5, -0.5, 0.5)), uvSt: false, texture: "vfx/dj_display/custom_screen.atex");
        var layer = new AtlasLayer("vfx/ppe_v6_atlas/0badf00d_1_screen.atex", AtlasGrids.For(AtlasGrids.Screen, 2)!,
            new FrameTimeline(new[] { 0, 3 }, 6));
        Assert.Single(AvfxScreenAtlas.ScreenParticles(bytes, screen));
        Assert.Null(AvfxScreenAtlas.Animate(bytes, screen, layer, V6UvMap.ProbeDefault, out string problem));
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Fact] // [AC-v6-screen-atlas-9]
    public void ReadUvSt_RefusesMalformed()
    {
        byte[] good = AvfxUvSteps.WriteUvSt(new[] { AvfxChunk.Leaf("CUvT", Int(0)) });
        Assert.Single(AvfxUvSteps.ReadUvSt(good));

        var negative = (byte[])good.Clone();
        BitConverter.GetBytes(-4).CopyTo(negative, 4);
        var overLong = (byte[])good.Clone();
        BitConverter.GetBytes(64).CopyTo(overLong, 4);
        var trailing = good.Concat(new byte[4]).ToArray();
        byte[] odd = AvfxUvSteps.WriteUvSt(new[] { AvfxChunk.Leaf("Zzz", new byte[] { 1, 2 }) });
        odd[^1] = 7;
        foreach (var bad in new[] { negative, overLong, trailing, odd })
            Assert.Throws<InvalidDataException>(() => AvfxUvSteps.ReadUvSt(bad));
    }

    [Fact] // [AC-v6-screen-atlas-3]
    public void AppendTexture_InsertsBeforeModelsAndStopsAt255()
    {
        var root = AvfxChunk.Container("AVFX", new[]
        {
            AvfxChunk.Leaf("Ver", Int(1)), AvfxChunk.Leaf("TxCn", Int(0)), AvfxChunk.Leaf("Modl", new byte[8]),
        });
        Assert.Equal(0, AvfxUvSteps.AppendTexture(root, "vfx/a.atex"));
        Assert.Equal(new[] { "Ver", "TxCn", "Tex", "Modl" }, root.Children!.Select(c => c.Name));
        Assert.Equal(1, root.ReadInt("TxCn"));
        for (int i = 1; i < 255; i++) AvfxUvSteps.AppendTexture(root, $"vfx/{i}.atex");
        Assert.Equal(255, root.ReadInt("TxCn"));
        Assert.Throws<InvalidDataException>(() => AvfxUvSteps.AppendTexture(root, "vfx/over.atex"));
        Assert.Equal(255, root.All("Tex").Count());
    }

    [Fact] // [EDGE-v6-screen-atlas-16]
    public void TexAtlas_RefusesVolumeDonorAndTooManyCells()
    {
        var grid = AtlasGrids.For(AtlasGrids.Screen, 2)!;
        var volume = V6AtlasGridTests.Donor();
        BitConverter.GetBytes((ushort)2).CopyTo(volume, 12);
        Assert.Null(TexAtlas.Build(volume, grid, V6AtlasGridTests.Cells(grid, 2), out string error));
        Assert.Contains("Volume", error);

        Assert.Null(TexAtlas.Build(V6AtlasGridTests.Donor(), grid, V6AtlasGridTests.Cells(grid, grid.Capacity + 1), out error));
        Assert.Contains("do not fit", error);
    }
}
