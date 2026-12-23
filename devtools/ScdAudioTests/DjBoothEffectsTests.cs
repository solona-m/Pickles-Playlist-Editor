using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;
using Xunit;

namespace ScdAudioTests;

/// <summary>
/// The V6 booth effects engine on a small copy of DJ Pickles V6.45: its manifest, a desk, a display,
/// a gear rig and three street booths. Every animating test lives in this class, so the static
/// collision seam never fires for another class's test.
/// </summary>
[Collection("booth effects")]
public sealed class DjBoothEffectsTests : IDisposable
{
    private const string RealV645 = @"E:\Penumbradt\DJ Pickles Base DJ Mod for All V6.45";
    private const string Desk = @"sizing\desk\6ad7e180f54294a6cf26a347.avfx";
    private const string Display = @"sizing\display\c3e4a6fad22c9e0d708380f3.avfx";
    private const string Gear = @"sizing\gear\f32ad2b453b2ba92beda2b17.avfx";
    private const string Palma = @"street\palma_dorada.avfx";
    private const string Busker = @"street\street_01.avfx";
    private const string WorldTour = @"street\street_10.avfx";
    private const string LaptopTex = @"venue lasers\matte_black_laptop.atex";
    private const string ScreenTex = @"venue lasers\custom_screen.atex";

    private static readonly string[] Copied =
    {
        Desk, Display, Gear, Palma, Busker, WorldTour, LaptopTex, ScreenTex,
        @"venue lasers\screen_off.atex", @"street\world_tour_white\matte_black_laptop.atex",
    };

    private static readonly string[] Effects = { Desk, Display, Gear, Palma, Busker, WorldTour };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dj-booth-" + Guid.NewGuid().ToString("N"));
    private readonly string _modName = "boothtest-" + Guid.NewGuid().ToString("N");
    private readonly string _mod;

    public DjBoothEffectsTests()
    {
        _mod = Path.Combine(_root, _modName);
        Directory.CreateDirectory(_mod);
    }

    public void Dispose()
    {
        DjBoothEffects.BeforeCollisionCheck = null;
        try { Directory.Delete(_root, recursive: true); } catch { }
        foreach (string sub in new[] { "textures", "meta" })
            try
            {
                string dir = Path.Combine(Playlist.BackupDir, sub, PenumbraMeta.SnapshotFolderNameForMod(_modName));
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch { }
    }

    // ---- fixture -----------------------------------------------------------------------------

    private void Mini()
    {
        Skip.IfNot(Directory.Exists(RealV645), "DJ Pickles V6.45 is not on this machine");
        foreach (string rel in Copied)
        {
            string to = Path.Combine(_mod, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.WriteAllBytes(to, Shipped(rel));
        }
        // The installed mod may carry this app's atlas keys: the copy starts without them.
        var meta = JObject.Parse(File.ReadAllText(Path.Combine(RealV645, "meta.json")));
        foreach (var files in meta.Descendants().OfType<JProperty>().Where(p => p.Name == "Files").Select(p => p.Value).OfType<JObject>())
            foreach (var key in files.Properties().Where(p => p.Name.StartsWith(DjBoothEffects.AtlasGamePrefix)).ToList())
                key.Remove();
        File.WriteAllText(MetaPath, meta.ToString());
    }

    /// <summary>The shipped bytes: the installed mod may already carry this app's edits, so those come from its backup.</summary>
    internal static byte[] Shipped(string rel)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(RealV645, rel));
        string folder = DjBoothEffects.StateFolderFor(Path.GetFileName(RealV645));
        string state = Path.Combine(folder, "state.json");
        if (!File.Exists(state)) return bytes;
        string sha = Sha(bytes);
        foreach (var e in ((JArray?)JObject.Parse(File.ReadAllText(state))["Files"] ?? new JArray()).OfType<JObject>())
        {
            if (!string.Equals((string?)e["Relative"], rel, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals((string?)e["AppliedSha"], sha, StringComparison.OrdinalIgnoreCase)) continue;
            string original = (string)e["OriginalSha"]!;
            Skip.IfNot(System.Text.RegularExpressions.Regex.IsMatch(original, @"\A[0-9A-Fa-f]{64}\z"), "bad backup record");
            string copy = Path.Combine(folder, "pristine", original.ToUpperInvariant() + ".avfx");
            Skip.IfNot(File.Exists(copy), "the app's backup of " + rel + " is missing");
            return File.ReadAllBytes(copy);
        }
        Skip.If(AvfxLaptopFeed.ContainsLower(bytes, "ppe_v6_atlas/"u8.ToArray()), rel + " carries an atlas this test cannot undo");
        return bytes;
    }

    private DjTextureTarget Target(string key) =>
        Assert.Single(DjTextureScan.Locate(_mod, _modName, out _), t => t.Surface.Key == key);

    private DjTextureTarget Screen => Target("screen");
    private DjTextureTarget Laptop => Target("v6laptop");

    private string Folder => DjBoothEffects.StateFolderFor(_modName);
    private string StatePath => Path.Combine(Folder, "state.json");
    private string LayersPath => Path.Combine(Folder, "layers.json");
    private string AtlasDir => Path.Combine(_mod, DjBoothEffects.AtlasFolder);
    private string MetaPath => Path.Combine(_mod, "meta.json");

    private static FrameTimeline Timeline(int n) => new(Enumerable.Range(0, n).Select(i => i * 3).ToArray(), n * 3);

    private static List<BgraImage> Frames(int n) => Enumerable.Range(0, n).Select(i =>
    {
        var image = new BgraImage(64, 36);
        for (int p = 0; p < image.Pixels.Length; p += 4)
        {
            image.Pixels[p] = (byte)(i * 20); image.Pixels[p + 1] = 90; image.Pixels[p + 2] = (byte)(255 - i * 20); image.Pixels[p + 3] = 255;
        }
        return image;
    }).ToList();

    private static List<BgraImage> Cells(AtlasShape shape, int n) => TexAtlas.FitCells(Frames(n), AtlasGrids.For(shape, n)!, FitMode.Fill);

    private BoothResult AnimateScreen(int n = 4) => DjBoothEffects.SetScreen(Screen, Cells(AtlasGrids.Screen, n), Timeline(n));

    private BoothResult AnimateLaptop(int n = 4) =>
        DjBoothEffects.SetLaptop(Laptop, LaptopLayerMode.Animated, Cells(AtlasGrids.Laptop, n), Timeline(n));

    private byte[] Read(string rel) => File.ReadAllBytes(Path.Combine(_mod, rel));
    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    private Dictionary<string, string> Snapshot() => Directory.GetFiles(_mod, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(_mod, f), f => Sha(File.ReadAllBytes(f)), StringComparer.OrdinalIgnoreCase);

    private JObject Layers => JObject.Parse(File.ReadAllText(LayersPath));
    private JArray Entries => (JArray)JObject.Parse(File.ReadAllText(StatePath))["Files"]!;

    private static IEnumerable<string> Textures(byte[] avfx) => AvfxChunk.Parse(avfx).All("Tex").Select(t => t.Text());

    private static bool Names(byte[] avfx, string gamePath) => Textures(avfx).Contains(gamePath, StringComparer.OrdinalIgnoreCase);

    private string? LiveGamePath(string kind) => Layers[kind == "laptop" ? "Laptop" : "Screen"]!["Live"] is JObject live ? (string)live["GamePath"]! : null;

    private IEnumerable<(string Option, string Game, string Value)> AtlasKeys() =>
        ((JArray)JObject.Parse(File.ReadAllText(MetaPath))["Groups"]!).OfType<JObject>()
            .SelectMany(g => ((JArray)g["Options"]!).OfType<JObject>().SelectMany(o =>
                ((o["Files"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                    .Where(p => p.Name.StartsWith(DjBoothEffects.AtlasGamePrefix))
                    .Select(p => ($"{g["Name"]}/{o["Name"]}", p.Name, (string)p.Value!))));

    // ---- reshape -----------------------------------------------------------------------------

    [SkippableFact] // [AC-v6-screen-atlas-3]
    public void ReshapeFor_V645_AllSourcesAgree()
    {
        Skip.IfNot(Directory.Exists(RealV645), "DJ Pickles V6.45 is not on this machine");
        var options = PenumbraOptions.Read(RealV645);
        var rels = options.SelectMany(o => o.Files).Where(f => f.Key.EndsWith(".avfx")).Select(f => f.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(r => File.Exists(Path.Combine(RealV645, r))).ToList();
        var needle = "vfx/dj_display/black_laptop.atex";
        var rect = new TexRect(1108, 840, 816, 460);

        var shapes = new List<LaptopQuadShape>();
        foreach (string rel in rels)
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(RealV645, rel));
            if (!AvfxLaptopFeed.ContainsLower(bytes, System.Text.Encoding.ASCII.GetBytes(needle))) continue;
            if (AvfxLaptopFeed.ScreenRect(bytes, needle, rect, 2048, out _) is { } s) shapes.Add(s);
        }
        Assert.NotEmpty(shapes);
        foreach (var s in shapes)
        {
            Assert.InRange(s.Left, shapes[0].Left - 0.003, shapes[0].Left + 0.003);
            Assert.InRange(s.Right, shapes[0].Right - 0.003, shapes[0].Right + 0.003);
            Assert.InRange(s.Bottom, shapes[0].Bottom - 0.003, shapes[0].Bottom + 0.003);
            Assert.InRange(s.Top, shapes[0].Top - 0.003, shapes[0].Top + 0.003);
            Assert.InRange(s.Depth, shapes[0].Depth - 0.003, shapes[0].Depth + 0.003);
        }

        var all = AvfxLaptopFeed.ReshapeFor(rels.Select(r => (r, File.ReadAllBytes(Path.Combine(RealV645, r)))),
            new[] { needle }, rect, 2048, out string why);
        Assert.NotNull(all);
        Assert.Equal(shapes[0], all);
    }

    [SkippableFact] // [AC-v6-screen-atlas-3]
    public void ReshapeFor_V645_ContainsFeedQuad()
    {
        Mini();
        var shape = AvfxLaptopFeed.ReshapeFor(new[] { (Gear, Read(Gear)) }, new[] { "vfx/dj_display/black_laptop.atex" },
            new TexRect(1108, 840, 816, 460), 2048, out string why);
        Assert.NotNull(shape);
        Assert.True(AvfxLaptopFeed.Holds(shape!), why);
        Assert.True(shape!.Left < AvfxLaptopFeed.FeedQuad.Left && shape.Top > AvfxLaptopFeed.FeedQuad.Top);
    }

    [SkippableFact] // [AC-v6-screen-atlas-3]
    public void ReshapeFor_PrefiltersSources()
    {
        Mini();
        var parsed = new List<string>();
        IEnumerable<(string, byte[])> Sources()
        {
            foreach (string rel in Effects)
            {
                parsed.Add(rel);
                yield return (rel, Read(rel));
            }
        }
        // Wrap ScreenRect's input: a source without the laptop path must never reach it.
        var withLaptop = Effects.Where(r => AvfxLaptopFeed.ContainsLower(Read(r), "vfx/dj_display/black_laptop.atex"u8.ToArray())).ToList();
        var shape = AvfxLaptopFeed.ReshapeFor(Sources(), new[] { "vfx/dj_display/black_laptop.atex" }, new TexRect(1108, 840, 816, 460), 2048, out _);
        Assert.NotNull(shape);
        Assert.Equal(Effects, parsed);   // every source is offered, lazily, once
        Assert.Contains(Gear, withLaptop);
        Assert.DoesNotContain(Display, withLaptop);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-42]
    public void ReshapeFor_SourcesDisagree_Refuses()
    {
        Mini();
        byte[] gear = Read(Gear);
        byte[] Shifted(double dz)
        {
            var root = AvfxChunk.Parse(gear);
            foreach (var modl in root.All("Modl"))
            {
                var m = AvfxModel.Parse(modl.Data!, out _)!;
                foreach (var v in m.Vertices) BitConverter.GetBytes((Half)((double)BitConverter.ToHalf(v, 0) + dz)).CopyTo(v, 0);
                modl.Data = m.ToData();
            }
            return root.ToBytes();
        }
        var paths = new[] { "vfx/dj_display/black_laptop.atex" };
        var rect = new TexRect(1108, 840, 816, 460);

        Assert.Null(AvfxLaptopFeed.ReshapeFor(new[] { ("a", gear), ("b", Shifted(0.01)) }, paths, rect, 2048, out string why));
        Assert.Contains(AvfxLaptopFeed.Disagree, why);
        var first = AvfxLaptopFeed.ReshapeFor(new[] { ("a", gear) }, paths, rect, 2048, out _);
        Assert.Equal(first, AvfxLaptopFeed.ReshapeFor(new[] { ("a", gear), ("b", Shifted(0.002)) }, paths, rect, 2048, out _));
    }

    private static byte[] ShiftAcross(byte[] avfx, double dx)
    {
        var root = AvfxChunk.Parse(avfx);
        foreach (var modl in root.All("Modl"))
        {
            var m = AvfxModel.Parse(modl.Data!, out _)!;
            foreach (var v in m.Vertices) BitConverter.GetBytes((Half)((double)BitConverter.ToHalf(v, 0) + dx)).CopyTo(v, 0);
            modl.Data = m.ToData();
        }
        return root.ToBytes();
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-42]
    public void ReshapeFor_GuardFails_Refuses()
    {
        Mini();
        var shape = AvfxLaptopFeed.ReshapeFor(new[] { (Gear, ShiftAcross(Read(Gear), 0.2)) }, new[] { "vfx/dj_display/black_laptop.atex" },
            new TexRect(1108, 840, 816, 460), 2048, out string why);
        Assert.Null(shape);
        Assert.Contains("does not cover the feed quad", why);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-42]
    public void Laptop_GuardFails_RefusesBeforeWrite()
    {
        Mini();
        foreach (string rel in Effects.Where(r => AvfxLaptopFeed.ContainsLower(Read(r), "vfx/dj_display/black_laptop.atex"u8.ToArray())))
            File.WriteAllBytes(Path.Combine(_mod, rel), ShiftAcross(Read(rel), 0.2));
        var before = Snapshot();

        var result = AnimateLaptop();

        Assert.Contains("does not cover the feed quad", result.Refusal);
        Assert.Equal(0, result.Written);
        Assert.Equal(before, Snapshot());
        Assert.False(File.Exists(LayersPath));
    }

    [Fact] // [EDGE-v6-screen-atlas-42]
    public void ReshapeFor_GuardRejects()
    {
        Assert.False(AvfxLaptopFeed.Holds(new LaptopQuadShape(-0.1, 0.1, 0.06, 0.1, -0.108)));      // inside the feed quad
        Assert.False(AvfxLaptopFeed.Holds(new LaptopQuadShape(-0.2, 0.2, 0.02, 0.21, -0.2)));       // another depth
        Assert.False(AvfxLaptopFeed.Holds(new LaptopQuadShape(0.2, -0.2, 0.02, 0.21, -0.108)));     // inverted
        Assert.False(AvfxLaptopFeed.Holds(new LaptopQuadShape(double.NaN, 0.2, 0.02, 0.21, -0.108)));
        Assert.True(AvfxLaptopFeed.Holds(new LaptopQuadShape(-0.153, 0.153, 0.026, 0.2045, -0.108)));
        Assert.Null(AvfxLaptopFeed.ReshapeFor(Array.Empty<(string, byte[])>(), new[] { "vfx/dj_display/black_laptop.atex" },
            new TexRect(1108, 840, 816, 460), 2048, out _));
    }

    [Fact] // [AC-v6-screen-atlas-3] [AC-v6-screen-atlas-4]
    public void V6UvMap_PinnedIsH05()
    {
        Assert.Equal(new AxisMap(1, 0.5, 0), V6UvMap.Pinned.U);
        Assert.Equal(new AxisMap(1, 0.5, 0), V6UvMap.Pinned.V);
        string repo = RuntimeTargetTests.RepoRoot();
        foreach (string file in Directory.GetFiles(Path.Combine(repo, "ui"), "*.cs").Append(Path.Combine(repo, "Utils", "DjBoothEffects.cs")))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain("PairedKeys", text);
            Assert.DoesNotContain("ProbeDefault", text);
        }
    }

    // ---- the screen layer ----------------------------------------------------------------------

    [SkippableFact] // [AC-v6-screen-atlas-4] [EDGE-v6-screen-atlas-5]
    public void Screen_Keys_OnAndOff()
    {
        Mini();
        var result = AnimateScreen();
        Assert.Null(result.Refusal);
        Assert.Empty(result.Failures);

        string game = LiveGamePath("screen")!;
        var keys = AtlasKeys().ToList();
        var on = Assert.Single(keys, k => k.Option == "v6 Custom Screen/On");
        var off = Assert.Single(keys, k => k.Option == "v6 Custom Screen/Off");
        Assert.Equal(game, on.Game);
        Assert.Matches(@"^ppe-v6-atlas\\[0-9a-f]{8}_1_screen\.atex$", on.Value);
        Assert.Equal(@"venue lasers\screen_off.atex", off.Value);
        Assert.True(File.Exists(Path.Combine(_mod, on.Value)));
    }

    [SkippableFact] // [AC-v6-screen-atlas-4]
    public void RealV645_ScreenAnimate_DeskAndStreet()
    {
        Mini();
        AnimateScreen(6);
        string game = LiveGamePath("screen")!;
        foreach (string rel in new[] { Desk, Palma, Busker })
        {
            byte[] after = Read(rel);
            Assert.True(Names(after, game), rel);
            Assert.Equal(AvfxChunk.Parse(Shipped(rel)).All("Ptcl").Count(), AvfxChunk.Parse(after).All("Ptcl").Count());
        }
        Assert.Equal(Shipped(Gear), Read(Gear));
        var status = DjBoothEffects.Status(Screen);
        Assert.Equal(6, status.ScreenAnimation!.Value.Frames);
        Assert.True(status.ScreenAnimated >= 3);
        Assert.Equal(0, status.LaptopAnimated);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-13]
    public void Screen_SharedTexIndexUntouched()
    {
        Mini();
        var before = AvfxChunk.Parse(Shipped(Palma));
        var screenTex = Textures(Shipped(Palma)).ToList().FindIndex(t => t == "vfx/dj_display/custom_screen.atex");
        AnimateScreen();
        var after = AvfxChunk.Parse(Read(Palma));
        // The old Tex stays where it was, so any other particle naming that index still draws it.
        Assert.Equal("vfx/dj_display/custom_screen.atex", after.All("Tex").ElementAt(screenTex).Text());
        Assert.Equal(before.All("Tex").Count() + 1, after.All("Tex").Count());
    }

    // ---- the laptop layer ----------------------------------------------------------------------

    [SkippableFact] // [AC-v6-screen-atlas-3]
    public void RealV645_LaptopAnimate_AllCoveredFiles()
    {
        Mini();
        var hidden = new Dictionary<string, byte[]>();
        DjLaptopFeed.Hide(Laptop);
        foreach (string rel in Effects) hidden[rel] = Read(rel);
        var changedByHide = Effects.Where(r => !hidden[r].SequenceEqual(Shipped(r))).ToHashSet();
        DjLaptopFeed.Restore(Laptop);

        var result = AnimateLaptop(8);
        Assert.Null(result.Refusal);
        Assert.Empty(result.Failures);
        string game = LiveGamePath("laptop")!;
        var changed = Effects.Where(r => !Read(r).SequenceEqual(Shipped(r))).ToHashSet();
        Assert.Equal(changedByHide, changed);

        var reshape = Layers["Laptop"]!["Live"]!["Reshape"]!;
        foreach (string rel in changed)
        {
            var before = AvfxChunk.Parse(Shipped(rel));
            var after = AvfxChunk.Parse(Read(rel));
            Assert.Equal(before.All("Ptcl").Count(), after.All("Ptcl").Count());
            Assert.Equal(before.All("Tex").Count() + 1, after.All("Tex").Count());
            Assert.True(Names(Read(rel), game));
            int tex = Textures(Read(rel)).ToList().IndexOf(game);
            foreach (var p in after.All("Ptcl").Where(p => AvfxTableAnimation.Tlst(p) == tex))
            {
                var model = AvfxUvSteps.ModelOf(after, p)!;
                var xs = model.Vertices.Select(v => BitConverter.ToHalf(v, 0)).Distinct().OrderBy(x => x).ToList();
                var ys = model.Vertices.Select(v => BitConverter.ToHalf(v, 2)).Distinct().OrderBy(y => y).ToList();
                Assert.Equal(new[] { (Half)(double)reshape["Left"]!, (Half)(double)reshape["Right"]! }, xs);
                Assert.Equal(new[] { (Half)(double)reshape["Bottom"]!, (Half)(double)reshape["Top"]! }, ys);
                // Drawn just in front of the lid face, never on it (the two would fight for depth).
                var lifted = (Half)((double)reshape["Depth"]! + AvfxLaptopFeed.Lift);
                Assert.All(model.Vertices, v => Assert.Equal(lifted, BitConverter.ToHalf(v, 4)));
                Assert.True((double)lifted > (double)reshape["Depth"]! + 0.001);
            }
        }
        var expected = AvfxLaptopFeed.ReshapeFor(Effects.Select(r => (r, Shipped(r))), new[] { "vfx/dj_display/black_laptop.atex" },
            new TexRect(1108, 840, 816, 460), 2048, out _)!;
        Assert.Equal(expected.Left, (double)reshape["Left"]!);
        Assert.Equal(expected.Top, (double)reshape["Top"]!);

        var key = Assert.Single(AtlasKeys(), k => k.Option == "v6 Venue Setup/Aurora");
        Assert.Equal(game, key.Game);
        Assert.DoesNotContain(AtlasKeys(), k => k.Option.EndsWith("/Pickles World Tour"));
        Assert.Equal(Shipped(WorldTour), Read(WorldTour));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-42]
    public void Laptop_NoReshape_RefusesBeforeWrite()
    {
        Mini();
        File.Delete(Path.Combine(_mod, Gear));
        File.Delete(Path.Combine(_mod, Palma));
        File.Delete(Path.Combine(_mod, Busker));
        File.Delete(Path.Combine(_mod, WorldTour));
        var before = Snapshot();

        var result = AnimateLaptop();

        Assert.NotNull(result.Refusal);
        Assert.Equal(0, result.Written);
        Assert.Equal(before, Snapshot());
        Assert.False(File.Exists(LayersPath));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-43]
    public void Laptop_FileRefused_GetsHiddenBuild()
    {
        Mini();
        // Palma's feed quad loses its UV set: that file cannot animate, so its feed goes off instead.
        var root = AvfxChunk.Parse(Read(Palma));
        var covered = AvfxLaptopFeed.FeedQuads(Read(Palma), _ => true);
        Assert.NotEmpty(covered);
        var particle = root.All("Ptcl").ElementAt(covered[0]);
        particle.Children!.RemoveAll(c => c.Name == "UvSt");
        File.WriteAllBytes(Path.Combine(_mod, Palma), root.ToBytes());

        var result = AnimateLaptop();

        Assert.Null(result.Refusal);
        var palma = Assert.Single(Entries.OfType<JObject>(), e => (string)e["Relative"]! == Palma);
        Assert.Equal("Hidden", (string)palma["Laptop"]!);
        Assert.Equal(JTokenType.Null, palma["LaptopGen"]!.Type);
        var status = DjBoothEffects.Status(Laptop);
        Assert.True(status.LaptopAnimated > 0);
        Assert.Equal(1, status.Hidden);
    }

    // ---- both layers, restore ------------------------------------------------------------------

    [SkippableFact] // [AC-v6-screen-atlas-7] [AC-v6-screen-atlas-8] [EDGE-v6-screen-atlas-7]
    public void StreetFile_LayersIndependent()
    {
        Mini();
        AnimateScreen();
        AnimateLaptop();
        byte[] both = Read(Palma);
        Assert.True(Names(both, LiveGamePath("screen")!));
        Assert.True(Names(both, LiveGamePath("laptop")!));

        DjLaptopFeed.Restore(Laptop);
        byte[] screenOnly = Read(Palma);
        Assert.True(Names(screenOnly, LiveGamePath("screen")!));
        Assert.Null(LiveGamePath("laptop"));

        DjBoothEffects.SetScreen(Screen, null, null);
        Assert.Equal(Shipped(Palma), Read(Palma));
    }

    [SkippableFact] // [AC-v6-screen-atlas-7]
    public void Restore_ByteExact_BothLayers()
    {
        Mini();
        byte[] meta = File.ReadAllBytes(MetaPath);
        DjBoothEffects.SetScreen(Screen, null, null);   // no-op: nothing to remove
        AnimateScreen();
        AnimateLaptop();

        DjLaptopFeed.Restore(Laptop);
        DjBoothEffects.SetScreen(Screen, null, null);

        foreach (string rel in Effects) Assert.Equal(Shipped(rel), Read(rel));
        Assert.False(Directory.Exists(AtlasDir));
        Assert.Empty(AtlasKeys());
        Assert.True(JToken.DeepEquals(JObject.Parse(Encoding(meta)), JObject.Parse(Encoding(File.ReadAllBytes(MetaPath)))));
        Assert.Empty(Entries);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-14]
    public void DroppedRecord_KeepsEveryBackup()
    {
        Mini();
        AnimateScreen();
        string pristine = Path.Combine(Folder, "pristine");
        var copies = Directory.GetFiles(pristine).Select(Path.GetFileName).OrderBy(n => n).ToList();
        var state = JObject.Parse(File.ReadAllText(Path.Combine(Folder, "state.json")));
        var desk = ((JArray)state["Files"]!).OfType<JObject>().First(e => (string?)e["Relative"] == Desk);
        desk["AppliedSha"] = "not-a-hash";
        File.WriteAllText(Path.Combine(Folder, "state.json"), state.ToString());

        DjBoothEffects.SetScreen(Screen, null, null);

        Assert.Equal(copies, Directory.GetFiles(pristine).Select(Path.GetFileName).OrderBy(n => n).ToList());
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-10]
    public void FailedFirstWrite_DropsTheCopyItWrote()
    {
        Mini();
        string desk = Path.Combine(_mod, Desk);
        string copy = Path.Combine(Folder, "pristine", Sha(Shipped(Desk)).ToUpperInvariant() + ".avfx");
        File.SetAttributes(desk, FileAttributes.ReadOnly);
        try { AnimateScreen(); }
        finally { File.SetAttributes(desk, FileAttributes.Normal); }

        Assert.Equal(Shipped(Desk), Read(Desk));
        Assert.DoesNotContain(Entries.OfType<JObject>(), e => (string?)e["Relative"] == Desk);
        Assert.False(File.Exists(copy), "the run's own copy of a file it never wrote is dropped");
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-14]
    public void StateLost_KeepsEveryBackup()
    {
        Mini();
        AnimateScreen();
        AnimateLaptop();
        string pristine = Path.Combine(Folder, "pristine");
        var copies = Directory.GetFiles(pristine).Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.NotEmpty(copies);

        File.Delete(Path.Combine(Folder, "state.json"));
        DjLaptopFeed.Restore(Laptop);
        DjBoothEffects.SetScreen(Screen, null, null);

        // The files can no longer be proven ours; their only shipped copies must survive.
        Assert.Equal(copies, Directory.GetFiles(pristine).Select(Path.GetFileName).OrderBy(n => n).ToList());
    }

    private static string Encoding(byte[] b) => System.Text.Encoding.UTF8.GetString(b).TrimStart('\uFEFF');

    [SkippableFact] // [AC-v6-screen-atlas-7]
    public void LaptopRestore_KeepsScreenLayer()
    {
        Mini();
        AnimateScreen();
        AnimateLaptop();
        string screenAtlas = (string)Layers["Screen"]!["Live"]!["Relative"]!;

        DjLaptopFeed.Restore(Laptop);

        Assert.True(File.Exists(Path.Combine(_mod, screenAtlas)));
        Assert.Contains(AtlasKeys(), k => k.Value == screenAtlas);
        Assert.DoesNotContain(AtlasKeys(), k => k.Value.EndsWith("_laptop.atex"));
        Assert.True(DjBoothEffects.Status(Screen).ScreenAnimated > 0);
    }

    [SkippableFact] // [AC-v6-screen-atlas-7]
    public void LaptopRestore_HiddenOnlyState_StillRestores()
    {
        foreach (string shape in new[] { "hidden", "legacy", "hidden+layers" })
        {
            Dispose();
            Directory.CreateDirectory(_mod);
            Mini();
            DjLaptopFeed.Hide(Laptop);
            Assert.True(DjLaptopFeed.HiddenCount(Laptop) > 0);
            var state = JObject.Parse(File.ReadAllText(StatePath));
            if (shape == "legacy")
                foreach (var e in ((JArray)state["Files"]!).OfType<JObject>()) { e.Remove("Laptop"); e.Remove("LaptopGen"); e.Remove("ScreenGen"); }
            File.WriteAllText(StatePath, state.ToString());
            if (shape != "hidden+layers" && File.Exists(LayersPath)) File.Delete(LayersPath);

            var result = DjBoothEffects.SetLaptop(Laptop, LaptopLayerMode.None);

            Assert.True(result.Written > 0, shape);
            foreach (string rel in Effects) Assert.Equal(Shipped(rel), Read(rel));
            Assert.Empty(Entries);
        }
    }

    [SkippableFact] // [AC-v6-screen-atlas-6] [EDGE-v6-screen-atlas-21]
    public void StillReplacesAnimation()
    {
        Mini();
        AnimateScreen();
        AnimateLaptop();

        DjLaptopFeed.Hide(Laptop);                       // the still path for the laptop
        DjBoothEffects.SetScreen(Screen, null, null);    // the still path for the screen

        var status = DjBoothEffects.Status(Laptop);
        Assert.Equal(0, status.LaptopAnimated);
        Assert.Equal(0, status.ScreenAnimated);
        Assert.True(status.Hidden > 0);
        Assert.Empty(AtlasKeys());
        Assert.False(Directory.Exists(AtlasDir));
        Assert.Equal(Shipped(Desk), Read(Desk));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-22]
    public void Reapply_NewGeneration()
    {
        Mini();
        AnimateScreen(4);
        string first = (string)Layers["Screen"]!["Live"]!["Relative"]!;
        AnimateScreen(20);
        string second = (string)Layers["Screen"]!["Live"]!["Relative"]!;

        Assert.NotEqual(first, second);
        Assert.Matches(@"_2_screen\.atex$", second);
        Assert.False(File.Exists(Path.Combine(_mod, first)));
        Assert.DoesNotContain(AtlasKeys(), k => k.Value == first);
        Assert.Empty((JArray)Layers["Retired"]!);
        Assert.Equal(20, DjBoothEffects.Status(Screen).ScreenAnimation!.Value.Frames);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-24]
    public void Reapply_LockedFile_KeepsOldGeneration()
    {
        Mini();
        AnimateScreen(4);
        string first = (string)Layers["Screen"]!["Live"]!["Relative"]!;
        using (new FileStream(Path.Combine(_mod, Palma), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = AnimateScreen(6);
            Assert.Contains(result.Failures, f => f.File.Contains("palma", StringComparison.OrdinalIgnoreCase));
        }
        Assert.True(File.Exists(Path.Combine(_mod, first)));
        Assert.Single((JArray)Layers["Retired"]!);

        AnimateScreen(6);   // the lock is gone: the old generation is now unreferenced
        Assert.False(File.Exists(Path.Combine(_mod, first)));
        Assert.Empty((JArray)Layers["Retired"]!);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-10]
    public void FirstApply_OneFileLocked()
    {
        Mini();
        using (new FileStream(Path.Combine(_mod, Desk), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = AnimateScreen();
            Assert.Single(result.Failures);
        }
        Assert.Equal(Shipped(Desk), Read(Desk));
        Assert.True(Names(Read(Palma), LiveGamePath("screen")!));
        Assert.DoesNotContain(Entries.OfType<JObject>(), e => (string)e["Relative"]! == Desk);
    }

    // ---- refusals --------------------------------------------------------------------------------

    [SkippableFact] // [EDGE-v6-screen-atlas-9]
    public void Collision_Refused()
    {
        Mini();
        var before = Snapshot();
        string meta = File.ReadAllText(MetaPath);
        string? planted = null;
        DjBoothEffects.BeforeCollisionCheck = rel =>
        {
            planted = rel;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_mod, rel))!);
            File.WriteAllText(Path.Combine(_mod, rel), "someone else");
        };

        var result = AnimateScreen();

        Assert.NotNull(result.Refusal);
        var after = Snapshot();
        after.Remove(planted!);
        Assert.Equal(before, after);
        Assert.Equal(meta, File.ReadAllText(MetaPath));
        Assert.False(File.Exists(LayersPath));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-9] [EDGE-v6-screen-atlas-16] [EDGE-v6-screen-atlas-31]
    public void ScreenRefusal_OverLiveAnimation_ShowsStill()
    {
        foreach (string trigger in new[] { "collision", "donor", "v3" })
        {
            Dispose();
            Directory.CreateDirectory(_mod);
            Mini();
            AnimateScreen();
            var gen1 = (JObject)Layers["Screen"]!["Live"]!;
            string gen1File = (string)gen1["Relative"]!;

            if (trigger == "collision")
                DjBoothEffects.BeforeCollisionCheck = rel => File.WriteAllText(Path.Combine(_mod, rel), "planted");
            var screen = Screen;
            if (trigger == "donor")
            {
                byte[] tex = Read(ScreenTex);
                tex[15] = 2;   // an array texture: Locate still finds it, but it cannot donate a header
                File.WriteAllBytes(Path.Combine(_mod, ScreenTex), tex);
            }
            if (trigger == "v3")
            {
                var meta = JObject.Parse(File.ReadAllText(MetaPath));
                meta["FileVersion"] = 3;
                File.WriteAllText(MetaPath, meta.ToString());
            }

            var refused = DjBoothEffects.SetScreen(screen, Cells(AtlasGrids.Screen, 6), Timeline(6));
            Assert.NotNull(refused.Refusal);
            DjBoothEffects.BeforeCollisionCheck = null;
            DjBoothEffects.SetScreen(screen, null, null);

            foreach (string rel in Effects) Assert.Equal(Shipped(rel), Read(rel));
            Assert.Equal(0, DjBoothEffects.Status(screen).ScreenAnimated);
            if (trigger == "v3")
            {
                var kept = Assert.Single(((JArray)Layers["Retired"]!).OfType<JObject>());
                Assert.Equal(gen1File, (string)kept["Relative"]!);
                Assert.Equal((string)gen1["Sha"]!, Sha(Read(gen1File)));
            }
            else
            {
                Assert.False(File.Exists(Path.Combine(_mod, gen1File)), trigger);
                Assert.DoesNotContain(AtlasKeys(), k => k.Value == gen1File);
            }
        }
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-31]
    public void V3Layout_RefusesAnimation()
    {
        Mini();
        var meta = JObject.Parse(File.ReadAllText(MetaPath));
        meta["FileVersion"] = 3;
        File.WriteAllText(MetaPath, meta.ToString());
        var before = Snapshot();

        var result = AnimateScreen();

        Assert.NotNull(result.Refusal);
        Assert.Equal(before, Snapshot());
        Assert.Empty(((JArray)Layers["Pending"]!));
    }

    // ---- crash safety and state ------------------------------------------------------------------

    [SkippableFact] // [EDGE-v6-screen-atlas-8]
    public void ModUpdate_RestoreLeavesAlone_ApplyRebaselines()
    {
        Mini();
        AnimateScreen();
        byte[] update = Shipped(Desk).Concat(new byte[4]).ToArray();
        File.WriteAllBytes(Path.Combine(_mod, Desk), update);

        DjBoothEffects.SetScreen(Screen, null, null);
        Assert.Equal(update, Read(Desk));

        File.WriteAllBytes(Path.Combine(_mod, Desk), Shipped(Desk));
        AnimateScreen();
        Assert.True(Names(Read(Desk), LiveGamePath("screen")!));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-11]
    public void LegacyState_ReadsAsHidden()
    {
        Mini();
        DjLaptopFeed.Hide(Laptop);
        var state = JObject.Parse(File.ReadAllText(StatePath));
        foreach (var e in ((JArray)state["Files"]!).OfType<JObject>()) { e.Remove("Laptop"); e.Remove("LaptopGen"); e.Remove("ScreenGen"); }
        File.WriteAllText(StatePath, state.ToString());
        File.Delete(LayersPath);
        int hidden = DjBoothEffects.Status(Laptop).Hidden;
        Assert.True(hidden > 0);

        AnimateScreen();   // the legacy hide stays on while the screen layer is added

        Assert.Equal(hidden, DjBoothEffects.Status(Laptop).Hidden);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-14] [EDGE-v6-screen-atlas-32]
    public void State_BadAtlasOrKeys_NoDelete()
    {
        Mini();
        AnimateScreen();
        var layers = Layers;
        var live = (JObject)layers["Screen"]!["Live"]!;
        string atlas = (string)live["Relative"]!;
        foreach (string bad in new[] { @"..\..\victim.atex", @"ppe-v6-atlas\nothex00_1_screen.atex" })
        {
            var copy = (JObject)live.DeepClone();
            copy["Relative"] = bad;
            ((JArray)layers["Retired"]!).Add(copy);
        }
        File.WriteAllText(LayersPath, layers.ToString());
        string victim = Path.Combine(_root, "victim.atex");
        File.WriteAllText(victim, "keep");

        DjBoothEffects.SetScreen(Screen, null, null);

        Assert.Equal("keep", File.ReadAllText(victim));
        Assert.Empty((JArray)Layers["Retired"]!);
        Assert.False(File.Exists(Path.Combine(_mod, atlas)));

        // A laptop record that is valid except for its reshape is dropped without touching its file.
        AnimateLaptop();
        layers = Layers;
        var wrong = (JObject)layers["Laptop"]!["Live"]!.DeepClone();
        string from = $"_{(int)wrong["Generation"]!}_", to = "_9_";
        wrong["Generation"] = 9;
        wrong["Relative"] = ((string)wrong["Relative"]!).Replace(from, to);
        wrong["GamePath"] = ((string)wrong["GamePath"]!).Replace(from, to);
        foreach (var k in (JArray)wrong["Keys"]!) k["GamePath"] = wrong["GamePath"];
        wrong["Reshape"] = new JObject { ["Left"] = 0.2, ["Right"] = -0.2, ["Bottom"] = 0.026, ["Top"] = 0.2045, ["Depth"] = -0.108 };
        string badFile = Path.Combine(_mod, (string)wrong["Relative"]!);
        File.Copy(Path.Combine(_mod, (string)layers["Laptop"]!["Live"]!["Relative"]!), badFile);
        wrong["Sha"] = Sha(File.ReadAllBytes(badFile));
        ((JArray)layers["Retired"]!).Add(wrong);
        File.WriteAllText(LayersPath, layers.ToString());

        DjBoothEffects.SetLaptop(Laptop, LaptopLayerMode.None);

        Assert.True(File.Exists(badFile));
        Assert.DoesNotContain(((JArray)Layers["Retired"]!).OfType<JObject>(), r => (int)r["Generation"]! == 9);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-15]
    public void Restore_AtlasAlreadyGone()
    {
        Mini();
        AnimateScreen();
        File.Delete(Path.Combine(_mod, (string)Layers["Screen"]!["Live"]!["Relative"]!));
        var result = DjBoothEffects.SetScreen(Screen, null, null);
        Assert.Empty(result.Failures);
        foreach (string rel in Effects) Assert.Equal(Shipped(rel), Read(rel));
        Assert.Empty(AtlasKeys());
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-27]
    public void Status_ScreenOnlyAndAnimatedLaptop()
    {
        Mini();
        AnimateScreen();
        var status = DjBoothEffects.Status(Screen);
        Assert.Equal(0, status.Hidden);
        Assert.True(status.ScreenAnimated > 0);
        Assert.True(status.ScreenRecords);
        Assert.False(status.LaptopRecords);

        AnimateLaptop();
        status = DjBoothEffects.Status(Laptop);
        Assert.True(status.LaptopAnimated > 0);
        Assert.Equal(4, status.LaptopAnimation!.Value.Frames);
        Assert.Equal(12 / 30.0, status.LaptopAnimation!.Value.Seconds, 3);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-28]
    public void ForeignEditOfOurFile_NotRebaselined()
    {
        Mini();
        AnimateScreen();
        byte[] edited = Read(Desk).Concat(new byte[4]).ToArray();
        File.WriteAllBytes(Path.Combine(_mod, Desk), edited);
        var pristine = Directory.GetFiles(Path.Combine(Folder, "pristine"));

        var result = AnimateScreen(5);

        Assert.Contains(result.Failures, f => f.Error.Contains("reinstall", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(edited, Read(Desk));
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(Folder, "pristine")), p => !pristine.Contains(p) && File.ReadAllBytes(p).SequenceEqual(edited));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-29]
    public void CrashBeforeFileWrite_PriorShaAccepted()
    {
        Mini();
        AnimateScreen();
        byte[] applied = Read(Desk);
        var state = JObject.Parse(File.ReadAllText(StatePath));
        var desk = ((JArray)state["Files"]!).OfType<JObject>().Single(e => (string)e["Relative"]! == Desk);
        desk["PriorSha"] = desk["AppliedSha"];
        desk["AppliedSha"] = new string('C', 64);   // a write that never landed
        File.WriteAllText(StatePath, state.ToString());

        Assert.Empty(DjBoothEffects.SetScreen(Screen, null, null).Failures);
        Assert.Equal(Shipped(Desk), Read(Desk));
        Assert.NotEqual(applied, Read(Desk));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-30]
    public void StalePending_Cleaned()
    {
        Mini();
        AnimateScreen();
        var layers = Layers;
        var stale = (JObject)layers["Screen"]!["Live"]!.DeepClone();
        stale["Generation"] = 7;
        stale["Relative"] = ((string)stale["Relative"]!).Replace("_1_", "_7_");
        stale["GamePath"] = ((string)stale["GamePath"]!).Replace("_1_", "_7_");
        foreach (var k in (JArray)stale["Keys"]!) k["GamePath"] = stale["GamePath"];
        File.Copy(Path.Combine(_mod, (string)layers["Screen"]!["Live"]!["Relative"]!), Path.Combine(_mod, (string)stale["Relative"]!));
        ((JArray)layers["Pending"]!).Add(stale);
        File.WriteAllText(LayersPath, layers.ToString());

        AnimateScreen();

        Assert.False(File.Exists(Path.Combine(_mod, (string)stale["Relative"]!)));
        Assert.Empty((JArray)Layers["Pending"]!);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-33]
    public void OldBuildRewroteState_LayersSurvive()
    {
        Mini();
        AnimateScreen();
        string atlas = (string)Layers["Screen"]!["Live"]!["Relative"]!;
        // An older build rewrites state.json with three fields per entry; layers.json is untouched.
        var state = JObject.Parse(File.ReadAllText(StatePath));
        foreach (var e in ((JArray)state["Files"]!).OfType<JObject>()) { e.Remove("Laptop"); e.Remove("LaptopGen"); e.Remove("ScreenGen"); }
        File.WriteAllText(StatePath, state.ToString());

        DjBoothEffects.SetScreen(Screen, null, null);

        Assert.False(File.Exists(Path.Combine(_mod, atlas)));
        Assert.Empty(AtlasKeys());
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-34]
    public void ReshapedEntry_NotDropped()
    {
        Mini();
        AnimateLaptop();
        int before = DjBoothEffects.Status(Laptop).LaptopAnimated;
        AnimateScreen();
        Assert.Equal(before, DjBoothEffects.Status(Laptop).LaptopAnimated);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-35]
    public void LostLayersJson_ReapplySucceeds()
    {
        Mini();
        AnimateScreen();
        AnimateLaptop();
        File.Delete(LayersPath);

        Assert.Null(AnimateScreen().Refusal);
        Assert.Null(AnimateLaptop().Refusal);
        Assert.Matches(@"_[3-9]_screen\.atex$", (string)Layers["Screen"]!["Live"]!["Relative"]!);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-36]
    public void StillApply_CleansStrayScreenRecords()
    {
        Mini();
        AnimateScreen();
        foreach (string rel in Effects) File.WriteAllBytes(Path.Combine(_mod, rel), Shipped(rel));
        File.WriteAllText(StatePath, new JObject { ["Files"] = new JArray() }.ToString());
        var layers = Layers;
        var live = (JObject)layers["Screen"]!["Live"]!;
        layers["Screen"]!["Live"] = null;
        ((JArray)layers["Retired"]!).Add(live);
        File.WriteAllText(LayersPath, layers.ToString());

        DjBoothEffects.SetScreen(Screen, null, null);   // (a) a Retired generation

        Assert.False(File.Exists(Path.Combine(_mod, (string)live["Relative"]!)));
        Assert.Empty(AtlasKeys());

        // (b) a Pending-only record with its file and one key.
        AnimateScreen();
        layers = Layers;
        live = (JObject)layers["Screen"]!["Live"]!;
        layers["Screen"]!["Live"] = null;
        ((JArray)layers["Pending"]!).Add(live);
        File.WriteAllText(LayersPath, layers.ToString());
        foreach (string rel in Effects) File.WriteAllBytes(Path.Combine(_mod, rel), Shipped(rel));
        File.WriteAllText(StatePath, new JObject { ["Files"] = new JArray() }.ToString());

        DjBoothEffects.SetScreen(Screen, null, null);

        Assert.False(File.Exists(Path.Combine(_mod, (string)live["Relative"]!)));
        Assert.Empty(AtlasKeys());
        Assert.Empty((JArray)Layers["Pending"]!);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-38]
    public void Cleanup_AtlasHashMismatch_LeavesFile()
    {
        Mini();
        AnimateScreen();
        string atlas = Path.Combine(_mod, (string)Layers["Screen"]!["Live"]!["Relative"]!);
        File.WriteAllText(atlas, "edited");

        DjBoothEffects.SetScreen(Screen, null, null);

        Assert.Equal("edited", File.ReadAllText(atlas));
        Assert.Empty(AtlasKeys());
        Assert.Empty((JArray)Layers["Retired"]!);
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-39]
    public void Cleanup_MutateFails_KeepsFileAndRecord()
    {
        Mini();
        AnimateScreen();
        string atlas = (string)Layers["Screen"]!["Live"]!["Relative"]!;
        var screen = Screen;
        string meta = File.ReadAllText(MetaPath);
        var v3 = JObject.Parse(meta);
        v3["FileVersion"] = 3;
        File.WriteAllText(MetaPath, v3.ToString());   // Mutate refuses a v3 layout

        DjBoothEffects.SetScreen(screen, null, null);

        Assert.True(File.Exists(Path.Combine(_mod, atlas)));
        Assert.Single((JArray)Layers["Retired"]!);
        foreach (string rel in Effects) Assert.Equal(Shipped(rel), Read(rel));

        File.WriteAllText(MetaPath, meta);
        DjBoothEffects.SetScreen(screen, null, null);
        Assert.False(File.Exists(Path.Combine(_mod, atlas)));
        Assert.Empty(AtlasKeys());
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-40]
    public void GarbledState_NeverBaselinesOurFiles()
    {
        Mini();
        AnimateScreen();
        byte[] ours = Read(Desk);
        File.WriteAllText(StatePath, "{ not json");

        var result = AnimateScreen(5);

        Assert.Contains(result.Failures, f => f.File == Desk && f.Error.Contains("reinstall", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ours, Read(Desk));
        Assert.Single(Directory.GetFiles(Folder, "state.json.bad-*"));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-44]
    public void SetScreenNull_NothingToRemove_TouchesNothing()
    {
        // (a) A fresh mod with no state at all.
        Mini();
        byte[] meta = File.ReadAllBytes(MetaPath);
        var stamp = File.GetLastWriteTimeUtc(MetaPath);
        var times = Effects.ToDictionary(r => r, r => File.GetLastWriteTimeUtc(Path.Combine(_mod, r)));
        foreach (var result in new[] { DjBoothEffects.SetScreen(Screen, null, null), DjBoothEffects.SetLaptop(Laptop, LaptopLayerMode.None) })
        {
            Assert.Equal(0, result.Written);
            Assert.Empty(result.Failures);
            Assert.Null(result.Refusal);
        }
        Assert.Equal(meta, File.ReadAllBytes(MetaPath));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(MetaPath));
        Assert.All(Effects, r => Assert.Equal(times[r], File.GetLastWriteTimeUtc(Path.Combine(_mod, r))));
        Assert.False(Directory.Exists(Folder));
        Assert.False(Directory.Exists(Path.Combine(Playlist.BackupDir, "meta", PenumbraMeta.SnapshotFolderNameForMod(_modName))));

        // (b) After a full restore of an animated mod.
        AnimateScreen();
        DjBoothEffects.SetScreen(Screen, null, null);
        string state = File.ReadAllText(StatePath), layers = File.ReadAllText(LayersPath);
        Assert.Equal(0, DjBoothEffects.SetScreen(Screen, null, null).Written);
        Assert.Equal(state, File.ReadAllText(StatePath));
        Assert.Equal(layers, File.ReadAllText(LayersPath));

        // (c) Laptop-None entries without ScreenGen take the fast path.
        File.WriteAllText(StatePath, new JObject { ["Files"] = new JArray(new JObject
        {
            ["Relative"] = Desk, ["OriginalSha"] = Sha(Read(Desk)), ["AppliedSha"] = Sha(Read(Desk)),
            ["Laptop"] = "None", ["LaptopGen"] = null, ["ScreenGen"] = null,
        }) }.ToString());
        state = File.ReadAllText(StatePath);
        times = Effects.ToDictionary(r => r, r => File.GetLastWriteTimeUtc(Path.Combine(_mod, r)));
        Assert.Equal(0, DjBoothEffects.SetScreen(Screen, null, null).Written);
        Assert.Equal(state, File.ReadAllText(StatePath));
        Assert.All(Effects, r => Assert.Equal(times[r], File.GetLastWriteTimeUtc(Path.Combine(_mod, r))));

        // (d) A garbled state with an animated file present runs the full pass.
        AnimateScreen();
        File.WriteAllText(StatePath, "{ garbled");
        var full = DjBoothEffects.SetScreen(Screen, null, null);
        Assert.Single(Directory.GetFiles(Folder, "state.json.bad-*"));
        Assert.Contains(full.Failures, f => f.Error.Contains("reinstall", StringComparison.OrdinalIgnoreCase));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-12]
    public void Screen_FileRefused_NoScreenLayer()
    {
        Mini();
        // Desk loses its screen particles' UV sets: that file keeps its shipped screen.
        var root = AvfxChunk.Parse(Read(Desk));
        var screens = AvfxScreenAtlas.ScreenParticles(Read(Desk), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vfx/dj_display/custom_screen.atex" });
        Assert.NotEmpty(screens);
        foreach (int i in screens) root.All("Ptcl").ElementAt(i).Children!.RemoveAll(c => c.Name == "UvSt");
        byte[] broken = root.ToBytes();
        File.WriteAllBytes(Path.Combine(_mod, Desk), broken);

        var result = AnimateScreen();

        Assert.Empty(result.Failures);
        Assert.Equal(broken, Read(Desk));
        Assert.True(Names(Read(Palma), LiveGamePath("screen")!));
    }

    [SkippableFact] // [AC-v6-screen-atlas-9]
    public void BoothWrites_CarryNoTableFramePrefix()
    {
        Mini();
        AnimateScreen();
        AnimateLaptop();
        // Nothing the booth layers write may look like a table animation to the V5 scan.
        foreach (string rel in Effects)
            Assert.False(AvfxLaptopFeed.ContainsLower(Read(rel), System.Text.Encoding.ASCII.GetBytes(AvfxTableAnimation.FramePrefix)), rel);
    }

    [SkippableFact] // [AC-v6-screen-atlas-4]
    public void StillThenAnimation_DonorIsTheAppliedTexture()
    {
        Mini();
        var still = Frames(1)[0];
        var screen = Screen;
        try
        {
            Assert.True(DjTextures.Apply(screen, still, FitMode.Fill, out _, out string error), error);
            var result = AnimateScreen(5);
            Assert.Null(result.Refusal);
            Assert.Equal(5, DjBoothEffects.Status(screen).ScreenAnimation!.Value.Frames);
        }
        finally
        {
            DjTextures.Restore(screen, out _);
        }
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-28] [EDGE-v6-screen-atlas-40]
    public void FileLeftNamingAtlas_KeepsThatAtlas()
    {
        Mini();
        AnimateScreen();
        string first = (string)Layers["Screen"]!["Live"]!["Relative"]!;
        File.WriteAllBytes(Path.Combine(_mod, Desk), Read(Desk).Concat(new byte[4]).ToArray());   // not ours any more

        var result = AnimateScreen(6);

        Assert.Contains(result.Failures, f => f.File == Desk);
        Assert.True(File.Exists(Path.Combine(_mod, first)), "the desk still names the first atlas");
        Assert.Contains(((JArray)Layers["Retired"]!).OfType<JObject>(), r => (string)r["Relative"]! == first);
    }

    [SkippableFact] // [AC-v6-screen-atlas-7]
    public void ScreenPictureMissing_RefusesLaptopRun()
    {
        Mini();
        AnimateScreen();
        var laptop = Laptop;
        Unmap("vfx/dj_display/custom_screen.atex");
        var before = Snapshot();

        var result = DjBoothEffects.SetLaptop(laptop, LaptopLayerMode.Hidden);

        Assert.Contains("big screen picture is missing", result.Refusal);
        Assert.Equal(before, Snapshot());
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-44]
    public void LaptopRestore_PersistedHiddenMode_NotFastPath()
    {
        Mini();
        AnimateScreen();
        var layers = Layers;
        layers["Laptop"]!["Mode"] = "Hidden";
        File.WriteAllText(LayersPath, layers.ToString());

        DjBoothEffects.SetLaptop(Laptop, LaptopLayerMode.None);

        Assert.Equal("None", (string)Layers["Laptop"]!["Mode"]!);
    }

    private void Unmap(string gamePath)
    {
        var meta = JObject.Parse(File.ReadAllText(MetaPath));
        foreach (var files in meta.Descendants().OfType<JProperty>().Where(p => p.Name == "Files").Select(p => p.Value).OfType<JObject>())
            files.Remove(gamePath);
        File.WriteAllText(MetaPath, meta.ToString());
    }

    [SkippableFact] // [AC-v6-screen-atlas-7]
    public void PictureMissing_RemovalsReportIt()
    {
        Mini();
        var laptop = Laptop;
        var screen = Screen;
        AnimateScreen();
        DjLaptopFeed.Hide(laptop);
        string meta = File.ReadAllText(MetaPath);

        // The laptop picture gone: removing the screen would drop the laptop layer, so it is refused and said.
        Unmap("vfx/dj_display/black_laptop.atex");
        var before = Snapshot();
        var removed = DjBoothEffects.SetScreen(screen, null, null);
        Assert.Contains("laptop picture is missing", removed.Refusal);
        Assert.Contains(removed.Failures, f => f.Error.Contains("laptop picture is missing"));
        Assert.Equal(before, Snapshot());

        // The screen picture gone: the facade's restore reports the refusal as a failure.
        File.WriteAllText(MetaPath, meta);
        Unmap("vfx/dj_display/custom_screen.atex");
        before = Snapshot();
        var feed = DjLaptopFeed.Restore(laptop);
        Assert.Contains(feed.Failures, f => f.Error.Contains("big screen picture is missing"));
        Assert.Equal(before, Snapshot());
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-24]
    public void Reapply_ReadLockedFile_KeepsOldGeneration()
    {
        Mini();
        AnimateScreen(4);
        string first = (string)Layers["Screen"]!["Live"]!["Relative"]!;
        using (new FileStream(Path.Combine(_mod, Palma), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = AnimateScreen(6);
            Assert.Contains(result.Failures, f => f.File == Palma);
        }
        Assert.True(File.Exists(Path.Combine(_mod, first)));
        Assert.Contains(Entries.OfType<JObject>(), e => (string)e["Relative"]! == Palma);
        Assert.Contains(AtlasKeys(), k => k.Value == first);

        AnimateScreen(6);
        Assert.False(File.Exists(Path.Combine(_mod, first)));
        Assert.True(Names(Read(Palma), LiveGamePath("screen")!));
    }

    [SkippableFact] // [EDGE-v6-screen-atlas-29]
    public void CrashThenReadLock_KeepsPriorSha() => CrashThenReadLock(forwardSlashes: false);

    [SkippableFact] // [EDGE-v6-screen-atlas-29]
    public void CrashThenReadLock_ForwardSlashMeta_KeepsPriorSha() => CrashThenReadLock(forwardSlashes: true);

    private void CrashThenReadLock(bool forwardSlashes)
    {
        Mini();
        if (forwardSlashes)
            File.WriteAllText(MetaPath, File.ReadAllText(MetaPath).Replace(@"street\\palma_dorada.avfx", "street/palma_dorada.avfx"));
        AnimateScreen();
        var state = JObject.Parse(File.ReadAllText(StatePath));
        var palma = ((JArray)state["Files"]!).OfType<JObject>().Single(e => (string)e["Relative"]! == Palma);
        string prior = (string)palma["AppliedSha"]!;
        palma["PriorSha"] = prior;
        palma["AppliedSha"] = new string('C', 64);   // a write that never landed
        File.WriteAllText(StatePath, state.ToString());

        using (new FileStream(Path.Combine(_mod, Palma), FileMode.Open, FileAccess.Read, FileShare.None))
            AnimateScreen(6);

        var kept = Entries.OfType<JObject>().Single(e => (string)e["Relative"]! == Palma);
        Assert.Equal(prior, (string)kept["PriorSha"]!);
        Assert.Empty(DjBoothEffects.SetScreen(Screen, null, null).Failures);
        Assert.Equal(Shipped(Palma), Read(Palma));
    }
}
