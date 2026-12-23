using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;

namespace ScdAudioTests;

/// <summary>
/// A made-up V6 booth, small and with none of DJ Pickles' assets: a desk with the big screen, a display with two laptop
/// feeds, a street booth with both, and the gear whose laptop lid places the picture. Each effect comes in an old and a
/// new release: in the new one the booth stands 0.4 further back and other particles and textures come first.
/// </summary>
internal sealed class BoothSyntheticMod : IDisposable
{
    public const string Desk = @"sizing\desk\desk.avfx", Display = @"sizing\display\display.avfx", Both = @"street\both.avfx",
        Gear = @"sizing\gear\gear.avfx";
    public static readonly string[] Booths = { Desk, Display, Both };

    private const string ScreenGame = "vfx/dj_display/custom_screen.atex", LaptopGame = "vfx/dj_display/black_laptop.atex";
    private const string ScreenTex = @"venue lasers\custom_screen.atex", LaptopTex = @"venue lasers\black_laptop.atex";
    private const string FeedA = "vfx/dj_display/feed_a.atex", FeedB = "vfx/dj_display/feed_b.atex", Wood = "vfx/booth/wood.atex";
    private static readonly byte[] ScreenBytes = DjTextureV6Tests.Atex(2048, 1024, TexFormat.Bc7, 200, 200, 200, 32, 9);
    private static readonly byte[] LaptopBytes = DjTextureV6Tests.Atex(2048, 2048, TexFormat.Bc7, 20, 30, 40, 255, 9);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "booth-synthetic-" + Guid.NewGuid().ToString("N"));
    private readonly string _name = "boothsynthetic-" + Guid.NewGuid().ToString("N");

    public BoothSyntheticMod(bool newRelease)
    {
        foreach (string rel in Booths) Write(rel, Stock(rel, newRelease));
        Write(Gear, GearEffect());
        Write(ScreenTex, ScreenBytes);
        Write(LaptopTex, LaptopBytes);
        static JObject Option(string name, params (string Game, string Disk)[] files) => new()
        {
            ["Name"] = name, ["Files"] = new JObject(files.Select(f => new JProperty(f.Game, f.Disk))),
        };
        File.WriteAllText(MetaPath, new JObject
        {
            ["FileVersion"] = 4, ["Name"] = "Booth test", ["Identifier"] = "0f9d1c2e-1111-4a5b-8c7d-123456789abc",
            ["Groups"] = new JArray(
                new JObject { ["Name"] = "v6 Custom Screen", ["Type"] = "Single", ["Options"] = new JArray(Option("On", (ScreenGame, ScreenTex))) },
                new JObject
                {
                    ["Name"] = "v6 Venue Setup", ["Type"] = "Single",
                    ["Options"] = new JArray(
                        Option("Stage", ("vfx/booth/desk.avfx", Desk), ("vfx/booth/gear.avfx", Gear), ("vfx/booth/display.avfx", Display),
                            (LaptopGame, LaptopTex), (FeedA, @"feeds\a.atex"), (FeedB, @"feeds\b.atex")),
                        Option("Street", ("vfx/booth/desk.avfx", Both), (LaptopGame, LaptopTex), (FeedA, @"feeds\a.atex"))),
                }),
        }.ToString());
        // A fixed token in place of the random one: every run writes the same bytes.
        Directory.CreateDirectory(Folder);
        File.WriteAllText(LayersPath, "{\"Token\":\"0badf00d\",\"Laptop\":{\"Mode\":\"None\",\"Live\":null},\"Screen\":{\"Live\":null},\"Pending\":[],\"Retired\":[]}");
    }

    public string Mod => Path.Combine(_root, _name);
    public string MetaPath => Path.Combine(Mod, "meta.json");
    public string Folder => DjBoothEffects.StateFolderFor(_name);
    public string StatePath => Path.Combine(Folder, "state.json");
    public string LayersPath => Path.Combine(Folder, "layers.json");
    public DjTextureTarget Screen => Target("screen");
    public DjTextureTarget Laptop => Target("v6laptop");
    public BoothStatus Status => DjBoothEffects.Status(Screen);

    public string PathOf(string rel) => Path.Combine(Mod, rel);
    public byte[] Read(string rel) => File.ReadAllBytes(PathOf(rel));
    public string Atlas(int generation, string kind) => PathOf(Path.Combine(DjBoothEffects.AtlasFolder, $"0badf00d_{generation}_{kind}.atex"));
    public static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    public void Write(string rel, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(rel))!);
        File.WriteAllBytes(PathOf(rel), bytes);
    }

    public JObject Entry(string rel) =>
        ((JArray)JObject.Parse(File.ReadAllText(StatePath))["Files"]!).OfType<JObject>().Single(e => string.Equals((string?)e["Relative"], ModPath.Key(rel), StringComparison.OrdinalIgnoreCase));

    public BoothResult AnimateScreen(int frames = 2) => DjBoothEffects.SetScreen(Screen, Cells(AtlasGrids.Screen, frames), Timeline(frames));
    public BoothResult ClearScreen() => DjBoothEffects.SetScreen(Screen, null, null);
    public BoothResult AnimateLaptop(int frames = 2) =>
        DjBoothEffects.SetLaptop(Laptop, LaptopLayerMode.Animated, Cells(AtlasGrids.Laptop, frames), Timeline(frames));
    public BoothResult SetLaptop(LaptopLayerMode mode) => DjBoothEffects.SetLaptop(Laptop, mode);

    /// <summary>What Cue-cumber does to the editor's folder: the clean copy, then the entry for a file it is about to replace.</summary>
    public void HandOver(string rel, byte[] target, byte[] generated, string laptop, int? laptopGen, int? screenGen)
    {
        string pristine = Path.Combine(Folder, "pristine");
        Directory.CreateDirectory(pristine);
        File.WriteAllBytes(Path.Combine(pristine, Sha(target) + ".avfx"), target);
        var state = JObject.Parse(File.ReadAllText(StatePath));
        var entry = ((JArray)state["Files"]!).OfType<JObject>().Single(e => string.Equals((string?)e["Relative"], ModPath.Key(rel), StringComparison.OrdinalIgnoreCase));
        entry["OriginalSha"] = Sha(target);
        entry["AppliedSha"] = Sha(generated);
        entry["PriorSha"] = Sha(Read(rel));
        entry["Laptop"] = laptop;
        entry["LaptopGen"] = laptopGen is { } l ? l : JValue.CreateNull();
        entry["ScreenGen"] = screenGen is { } s ? s : JValue.CreateNull();
        File.WriteAllText(StatePath, state.ToString());
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
        foreach (string sub in new[] { "textures", "meta" })
            try
            {
                string dir = Path.Combine(Playlist.BackupDir, sub, PenumbraMeta.SnapshotFolderNameForMod(_name));
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch { }
    }

    private DjTextureTarget Target(string key) => DjTextureScan.Locate(Mod, _name, out _).Single(t => t.Surface.Key == key);

    private static FrameTimeline Timeline(int n) => new(Enumerable.Range(0, n).Select(i => i * 3).ToArray(), n * 3);

    private static List<BgraImage> Cells(AtlasShape shape, int n) => TexAtlas.FitCells(Enumerable.Range(0, n).Select(i =>
    {
        var image = new BgraImage(64, 36);
        for (int p = 0; p < image.Pixels.Length; p += 4)
        {
            image.Pixels[p] = (byte)(i * 20); image.Pixels[p + 1] = 90; image.Pixels[p + 2] = (byte)(255 - i * 20); image.Pixels[p + 3] = 255;
        }
        return image;
    }).ToList(), AtlasGrids.For(shape, n)!, FitMode.Fill);

    // ---- the effects ---------------------------------------------------------------------------

    public static byte[] Stock(string rel, bool newRelease)
    {
        double z = newRelease ? 1.08 : 0.68;
        var parts = new List<(string Texture, byte[] Model, bool Feed)> { (Wood, Quad(-0.5, 0.5, 0, 0.8, z, 0, 1, 0, 1), false) };
        var screen = (ScreenGame, Quad(-0.4, 0.4, 0.1, 0.3, z + 0.01, -0.5, 0.5, -0.5, 0.5), false);
        var feedA = (FeedA, Quad(-0.153, 0.153, 0.05, 0.122, -0.108, -0.5, 0.5, -0.5, 0.5), true);
        var feedB = (FeedB, Quad(-0.153, 0.153, 0.05, 0.122, -0.108, -0.5, 0.25, -0.5, 0.25), true);
        if (rel == Desk) parts.Add(screen);
        else if (rel == Display) { parts.Add(feedA); parts.Add(feedB); }
        else { parts.Add(feedA); parts.Add(screen); }
        if (newRelease) parts.Insert(0, ("vfx/booth/new_trim.atex", Quad(-0.6, 0.6, 0, 0.1, z, 0, 1, 0, 1), false));
        return Effect(parts);
    }

    /// <summary>The laptop lid: its UVs put the picture's rectangle of the 2048 texture over the feed quad.</summary>
    private static byte[] GearEffect() => Effect(new List<(string, byte[], bool)>
    {
        (LaptopGame, Quad(-0.16, 0.16, 0.04, 0.13, -0.108, 1108 / 2048.0 - 0.5, 1924 / 2048.0 - 0.5, 840 / 2048.0 - 0.5, 1300 / 2048.0 - 0.5), false),
    });

    private static byte[] Int(int v) => BitConverter.GetBytes(v);

    private static byte[] Effect(List<(string Texture, byte[] Model, bool Feed)> parts)
    {
        var root = new List<AvfxChunk> { AvfxChunk.Leaf("Ver", Int(0x20110913)), AvfxChunk.Leaf("PrCn", Int(parts.Count)), AvfxChunk.Leaf("TxCn", Int(parts.Count)) };
        root.Add(AvfxChunk.Container("Emit", new[]
        {
            AvfxChunk.Leaf("SdNm", new byte[] { 1, 2, 3 }),
            AvfxChunk.Container("ItPr", parts.SelectMany((_, i) => new[] { AvfxChunk.Leaf("bEnb", Int(1)), AvfxChunk.Leaf("TgtB", Int(i)) })),
        }));
        root.AddRange(parts.Select((p, i) => AvfxChunk.Container("Ptcl", new[]
        {
            AvfxChunk.Leaf("PrVT", Int(5)),
            AvfxChunk.Container("Col", new[]
            {
                AvfxChunk.Container("A", new[]
                {
                    AvfxChunk.Leaf("KeyC", Int(2)), AvfxChunk.Leaf("BvPr", Int(1)), AvfxChunk.Leaf("BvPo", Int(1)), AvfxChunk.Leaf("RanT", Int(0)),
                    AvfxChunk.Leaf("Keys", AvfxUvSteps.Key(0, 1, 1).Concat(AvfxUvSteps.Key(30, 1, 0.5f)).ToArray()),
                }),
            }),
            AvfxChunk.Leaf("UvSt", UvSet()),
            AvfxChunk.Container("Data", new[] { AvfxChunk.Leaf("MdNo", Int(i)) }),
            AvfxChunk.Container("TC1", new[]
            {
                AvfxChunk.Leaf("bEna", Int(1)), AvfxChunk.Leaf("UvSN", Int(0)), AvfxChunk.Leaf("TxNo", Int(i)),
                AvfxChunk.Leaf("TLst", p.Feed ? new[] { (byte)i } : Int(i)),
            }),
        })));
        root.AddRange(parts.Select(p => AvfxChunk.Leaf("Tex", AvfxChunk.TextBytes(p.Texture))));
        root.AddRange(parts.Select(p => AvfxChunk.Leaf("Modl", p.Model)));
        return AvfxChunk.Container("AVFX", root).ToBytes();
    }

    private static byte[] UvSet()
    {
        AvfxChunk Curve(string name, float value) => AvfxChunk.Container(name, new[]
        {
            AvfxChunk.Leaf("KeyC", Int(1)), AvfxChunk.Leaf("BvPr", Int(0)), AvfxChunk.Leaf("BvPo", Int(0)), AvfxChunk.Leaf("RanT", Int(0)),
            AvfxChunk.Leaf("Keys", AvfxUvSteps.Key(0, 1, value)),
        });
        return AvfxUvSteps.WriteUvSt(new[]
        {
            AvfxChunk.Leaf("CUvT", Int(0)), AvfxChunk.Container("Scl", new[] { AvfxChunk.Leaf("ACT", Int(0)), Curve("X", 1), Curve("Y", 1) }),
            AvfxChunk.Container("Scr", new[] { AvfxChunk.Leaf("ACT", Int(0)), Curve("X", 0), Curve("Y", 0), Curve("XR", 0.25f) }),
            AvfxChunk.Leaf("RotR", new byte[] { 0, 0, 0, 0 }),
        });
    }

    private static byte[] Quad(double x0, double x1, double y0, double y1, double z, double u0, double u1, double v0, double v1)
    {
        var draw = new List<byte>();
        foreach (var (x, y, u, v) in new[] { (x0, y0, u0, v0), (x1, y0, u1, v0), (x1, y1, u1, v1), (x0, y1, u0, v1) })
        {
            var vertex = new byte[AvfxModel.VertexBytes];
            foreach (var (at, value) in new[] { (0, x), (2, y), (4, z), (6, 1.0) }) BitConverter.GetBytes((Half)value).CopyTo(vertex, at);
            for (int pair = 0; pair < 4; pair++)
            {
                BitConverter.GetBytes((Half)u).CopyTo(vertex, 20 + pair * 4);
                BitConverter.GetBytes((Half)v).CopyTo(vertex, 22 + pair * 4);
            }
            draw.AddRange(vertex);
        }
        var index = new[] { 0, 1, 2, 0, 2, 3 }.SelectMany(i => BitConverter.GetBytes((ushort)i)).ToArray();
        return AvfxChunk.Container("Modl", new[] { AvfxChunk.Leaf("VDrw", draw.ToArray()), AvfxChunk.Leaf("VIdx", index) }).ToBytes()[8..];
    }
}
