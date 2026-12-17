using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tex;
using System.Security.Cryptography;
using Xunit;

namespace ScdAudioTests;

/// <summary>Switching off the Street Sessions desk feed over the V6 laptop screen, and putting it back.</summary>
public sealed class DjLaptopFeedTests : IDisposable
{
    private const string RealV645 = @"E:\Penumbradt\DJ Pickles Base DJ Mod for All V6.45";
    private const string LaptopGame = "vfx/dj_display/black_laptop.atex";
    private const string VenueLaptop = @"venue lasers\matte_black_laptop.atex";
    private const string WhiteLaptop = @"street\world_tour_white\matte_black_laptop.atex";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dj-feed-" + Guid.NewGuid().ToString("N"));
    private readonly string _mod;
    private readonly string _modName = "feedtest-" + Guid.NewGuid().ToString("N");

    public DjLaptopFeedTests()
    {
        _mod = Path.Combine(_root, _modName);
        Directory.CreateDirectory(_mod);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
        try
        {
            string backups = Path.Combine(Playlist.BackupDir, "textures", PenumbraMeta.SnapshotFolderNameForMod(_modName));
            if (Directory.Exists(backups)) Directory.Delete(backups, recursive: true);
        }
        catch { }
    }

    // ---- building effects --------------------------------------------------------------------

    private static readonly (float X, float Y, float Z)[] LaptopQuad =
        { (-0.153f, 0.05f, -0.108f), (0.153f, 0.05f, -0.108f), (0.153f, 0.122f, -0.108f), (-0.153f, 0.122f, -0.108f) };
    private static readonly (float, float, float)[] SmallScreen =
        { (-0.039f, 0.083f, -0.202f), (0.039f, 0.083f, -0.202f), (0.039f, 0.083f, -0.063f), (-0.039f, 0.083f, -0.063f) };
    private static readonly (float, float, float)[] Strip =
        { (-0.08f, 0.035f, 0.086f), (0.08f, 0.035f, 0.086f), (0.08f, 0.035f, 0.096f), (-0.08f, 0.035f, 0.096f) };
    private static readonly (float, float, float)[] WallPanel =
        { (-0.875f, 0.329f, 1.025f), (0.875f, 0.329f, 1.025f), (0.875f, 0.367f, 1.025f), (-0.875f, 0.367f, 1.025f) };

    private static byte[] Model(params (float X, float Y, float Z)[] points)
    {
        var draw = new byte[points.Length * AvfxModel.VertexBytes];
        for (int i = 0; i < points.Length; i++)
        {
            int o = i * AvfxModel.VertexBytes;
            BitConverter.GetBytes((Half)points[i].X).CopyTo(draw, o);
            BitConverter.GetBytes((Half)points[i].Y).CopyTo(draw, o + 2);
            BitConverter.GetBytes((Half)points[i].Z).CopyTo(draw, o + 4);
            BitConverter.GetBytes((Half)1f).CopyTo(draw, o + 6);
        }
        var index = new List<byte>();
        for (int t = 0; t + 2 < points.Length; t++)
            foreach (int v in new[] { 0, t + 1, t + 2 }) index.AddRange(BitConverter.GetBytes((ushort)v));
        var body = AvfxChunk.Container("Modl", new[] { AvfxChunk.Leaf("VDrw", draw), AvfxChunk.Leaf("VIdx", index.ToArray()) }).ToBytes();
        return body[8..];
    }

    private static byte[] Key(ushort type, float value)
    {
        var key = new byte[16];
        BitConverter.GetBytes((ushort)0).CopyTo(key, 0);
        BitConverter.GetBytes(type).CopyTo(key, 2);
        BitConverter.GetBytes(1f).CopyTo(key, 4);
        BitConverter.GetBytes(1f).CopyTo(key, 8);
        BitConverter.GetBytes(value).CopyTo(key, 12);
        return key;
    }

    private static byte[] Int(int v) => BitConverter.GetBytes(v);

    /// <summary>A particle like Pickles' feed: one shown alpha key unless told otherwise.</summary>
    private static AvfxChunk Particle(int texture, int model, string alpha = "keys")
    {
        AvfxChunk col = alpha switch
        {
            "none" => AvfxChunk.Container("Col", new[] { AvfxChunk.Leaf("RGB", new byte[8]) }),
            "nokeys" => AvfxChunk.Container("Col", new[]
            {
                AvfxChunk.Container("A", new[] { AvfxChunk.Leaf("KeyC", Int(0)), AvfxChunk.Leaf("BvPr", Int(0)), AvfxChunk.Leaf("BvPo", Int(0)) }),
            }),
            _ => AvfxChunk.Container("Col", new[]
            {
                AvfxChunk.Container("A", new[]
                {
                    AvfxChunk.Leaf("KeyC", Int(1)), AvfxChunk.Leaf("BvPr", Int(0)), AvfxChunk.Leaf("BvPo", Int(0)),
                    AvfxChunk.Leaf("RanT", Int(0)), AvfxChunk.Leaf("Keys", Key(1, 1f)),
                }),
            }),
        };
        return AvfxChunk.Container("Ptcl", new[]
        {
            AvfxChunk.Leaf("PrVT", Int(5)), AvfxChunk.Leaf("RMT", Int(8)),
            AvfxChunk.Container("Data", new[] { AvfxChunk.Leaf("MdNo", Int(model)) }),
            col,
            AvfxChunk.Container("TC1", new[] { AvfxChunk.Leaf("TLst", Int(texture)) }),
        });
    }

    /// <summary>An effect: textures, models, then (texture, model, alpha) particles.</summary>
    private static byte[] Effect(string[] textures, byte[][] models, params (int Tex, int Model, string Alpha)[] particles)
    {
        var children = new List<AvfxChunk> { AvfxChunk.Leaf("Ver", Int(0x20110913)) };
        children.AddRange(textures.Select(t => AvfxChunk.Leaf("Tex", AvfxChunk.TextBytes(t))));
        children.AddRange(models.Select(m => AvfxChunk.Leaf("Modl", m)));
        children.AddRange(particles.Select(p => Particle(p.Tex, p.Model, p.Alpha)));
        children.Add(Emitter(Enumerable.Range(0, particles.Length)));
        return AvfxChunk.Container("AVFX", children).ToBytes();
    }

    /// <summary>One emitter, as Pickles' effects have: an item per particle, in two cumulative ItPr lists.</summary>
    private static AvfxChunk Emitter(IEnumerable<int> spawned)
    {
        var all = spawned.ToList();
        AvfxChunk List(IEnumerable<int> targets) => AvfxChunk.Container("ItPr", targets.SelectMany(i => new[]
            { AvfxChunk.Leaf("bEnb", Int(1)), AvfxChunk.Leaf("TgtB", Int(i)), AvfxChunk.Leaf("LoDr", Int(0)) }));
        return AvfxChunk.Container("Emit", new[] { AvfxChunk.Leaf("EVT", Int(0)), List(all.Take(Math.Max(1, all.Count - 1))), List(all) });
    }

    private static bool Spawned(byte[] avfx, int particle) =>
        AvfxChunk.Parse(avfx).All("Emit").SelectMany(e => e.All("ItPr")).Any(list =>
        {
            var leaves = list.Children!;
            for (int i = 1; i < leaves.Count; i++)
                if (leaves[i].Name == "TgtB" && BitConverter.ToInt32(leaves[i].Data!, 0) == particle && leaves[i - 1].Data!.Any(b => b != 0)) return true;
            return false;
        });

    /// <summary>Pickles' street booth: the laptop, the feed on the laptop and three other feed displays.</summary>
    private static byte[] Booth(string desk) => Effect(
        new[] { "vfx/pickles_street/sampler.atex", LaptopGame, desk },
        new[] { Model(SmallScreen), Model(LaptopQuad), Model(Strip), Model(WallPanel) },
        (1, 0, "keys"), (2, 0, "keys"), (2, 2, "keys"), (2, 3, "keys"), (2, 1, "keys"));

    private const int BoothQuad = 4;

    private static string Desk(int n) => $"vfx/dj_display/desk_{n:00}.atex";

    private void Put(string relative, byte[] bytes)
    {
        string full = Path.Combine(_mod, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    private byte[] Read(string relative) => File.ReadAllBytes(Path.Combine(_mod, relative));

    private void Meta(params (string Group, string Option, (string Game, string Disk)[] Files)[] options)
    {
        var groups = new JArray(options.GroupBy(o => o.Group).Select(g => new JObject
        {
            ["Name"] = g.Key,
            ["Type"] = "Single",
            ["Options"] = new JArray(g.Select(o => new JObject
            {
                ["Name"] = o.Option,
                ["Files"] = new JObject(o.Files.Select(f => new JProperty(f.Game, f.Disk))),
            })),
        }));
        File.WriteAllText(Path.Combine(_mod, "meta.json"),
            new JObject { ["FileVersion"] = 4, ["Name"] = "Feed test", ["Groups"] = groups }.ToString());
    }

    private static readonly (string, string)[] NoFiles = Array.Empty<(string, string)>();

    /// <summary>Busker (desk_33, the venue laptop) and World Tour (desk_42, its own white laptop).</summary>
    private void StreetMod(params (string Group, string Option, (string Game, string Disk)[] Files)[] extra)
    {
        Put(VenueLaptop, DjTextureV6Tests.Atex(2048, 2048, TexFormat.Bc7, 20, 30, 40, 255, 9));
        Put(WhiteLaptop, DjTextureV6Tests.Atex(2048, 2048, TexFormat.Bc7, 200, 200, 200, 255, 9));
        Put(@"street\busker.avfx", Booth(Desk(33)));
        Put(@"street\world_tour.avfx", Booth(Desk(42)));
        Meta(new[]
        {
            ("v6 Venue Setup", "Blue Scissor", new[] { (LaptopGame, VenueLaptop) }),
            ("v6 Street Sessions", "The Busker", new[] { (Desk(33), @"dj displays\desk_33.atex"), (LaptopGame, VenueLaptop) }),
            ("v6 Street Sessions", "Pickles World Tour", new[] { (Desk(42), @"dj displays\desk_42.atex"), (LaptopGame, WhiteLaptop) }),
            ("v6 Street 0001", "Apply", new[] { ("vfx/pickles23.avfx", @"street\busker.avfx") }),
            ("v6 Street 0002", "Apply", new[] { ("vfx/pickles23.avfx", @"street\world_tour.avfx") }),
        }.Concat(extra).ToArray());
    }

    private DjTextureTarget V6Laptop()
    {
        var found = DjTextureScan.Locate(_mod, _modName, out _);
        var target = Assert.Single(found, t => t.Surface.Key == "v6laptop");
        Assert.Equal(VenueLaptop, target.Relative);
        return target;
    }

    private string State => Path.Combine(DjLaptopFeed.StateFolderFor(_modName), "state.json");
    private string Pristine => Path.Combine(DjLaptopFeed.StateFolderFor(_modName), "pristine");

    private static Func<string, bool> All => _ => true;

    private static byte[] Keys(byte[] avfx, int particle) =>
        AvfxChunk.Parse(avfx).All("Ptcl").ElementAt(particle).Child("Col")!.Child("A")!.Child("Keys")!.Data!;

    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    private static BgraImage Solid(int w, int h)
    {
        var image = new BgraImage(w, h);
        for (int i = 0; i < image.Pixels.Length; i += 4) { image.Pixels[i] = 10; image.Pixels[i + 1] = 200; image.Pixels[i + 2] = 90; image.Pixels[i + 3] = 255; }
        return image;
    }

    // ---- hiding --------------------------------------------------------------------------------

    [Fact] // [AC-v6-laptop-feed-1]
    public void Hide_HidesLaptopQuadOnCoveredBooth()
    {
        StreetMod();
        var target = V6Laptop();
        Assert.True(DjTextures.Apply(target, Solid(816, 460), FitMode.Fill, out _, out string error), error);

        var result = DjLaptopFeed.Hide(target);

        Assert.Equal(1, result.Hidden);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.Failures);
        Assert.Equal(AvfxTableAnimation.HiddenKeys(), Keys(Read(@"street\busker.avfx"), BoothQuad));
    }

    [Fact] // [AC-v6-laptop-feed-1]
    public void Hide_HidesVenueMonitorAndMeterFeeds()
    {
        const string monitor = "vfx/dj_display/venue_monitor.atex", meters = "vfx/dj_display/moon_jelly_meters.atex";
        StreetMod(("v6 Venue Setup", "Aurora", new[] { (LaptopGame, VenueLaptop), (monitor, @"dj displays\desk_09.atex") }),
                  ("v6 Street Sessions", "Moon Jelly", new[] { (LaptopGame, VenueLaptop), (meters, @"street\moon_jelly_meters.atex") }),
                  ("v6 Display 0001", "Apply", new[] { ("vfx/pickles28.avfx", @"sizing\display\aurora.avfx") }),
                  ("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\moon_jelly.avfx") }));
        Put(@"sizing\display\aurora.avfx", Effect(new[] { monitor }, new[] { Model(SmallScreen), Model(LaptopQuad) }, (0, 0, "keys"), (0, 1, "keys")));
        Put(@"street\moon_jelly.avfx", Effect(new[] { LaptopGame, meters }, new[] { Model(LaptopQuad) }, (1, 0, "keys")));

        var result = DjLaptopFeed.Hide(V6Laptop());

        Assert.Empty(result.Failures);
        Assert.Equal(3, result.Written);
        Assert.Equal(AvfxTableAnimation.HiddenKeys(), Keys(Read(@"sizing\display\aurora.avfx"), 1));
        Assert.NotEqual(AvfxTableAnimation.HiddenKeys(), Keys(Read(@"sizing\display\aurora.avfx"), 0));
        Assert.Equal(AvfxTableAnimation.HiddenKeys(), Keys(Read(@"street\moon_jelly.avfx"), 0));
    }

    [Fact] // [EDGE-v6-laptop-feed-27]
    public void Hide_NeverHidesTheLaptopItself()
    {
        // No second laptop file anywhere, so only the laptop exclusion keeps its own texture out.
        Put(VenueLaptop, DjTextureV6Tests.Atex(2048, 2048, TexFormat.Bc7, 20, 30, 40, 255, 9));
        Put(@"street\busker.avfx", Booth(Desk(33)));
        byte[] flat = Effect(new[] { LaptopGame }, new[] { Model(LaptopQuad) }, (0, 0, "keys"));
        Put(@"street\flat.avfx", flat);
        Meta(("v6 Street Sessions", "The Busker", new[] { (Desk(33), @"dj displays\desk_33.atex"), (LaptopGame, VenueLaptop) }),
             ("v6 Street 0001", "Apply", new[] { ("vfx/pickles23.avfx", @"street\busker.avfx") }),
             ("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\flat.avfx") }));

        var result = DjLaptopFeed.Hide(V6Laptop());

        Assert.Equal(1, result.Written);
        Assert.Equal(AvfxTableAnimation.HiddenKeys(), Keys(Read(@"street\busker.avfx"), BoothQuad));
        Assert.Equal(flat, Read(@"street\flat.avfx"));
    }

    [Fact] // [AC-v6-laptop-feed-2]
    public void Hide_OnlyKeyBytesChange()
    {
        StreetMod();
        byte[] before = Read(@"street\busker.avfx");
        DjLaptopFeed.Hide(V6Laptop());
        byte[] after = Read(@"street\busker.avfx");

        Assert.Equal(before.Length, after.Length);
        var a = AvfxChunk.Parse(before).All("Ptcl").ToList();
        var b = AvfxChunk.Parse(after).All("Ptcl").ToList();
        for (int i = 0; i < a.Count; i++)
            if (i != BoothQuad) Assert.Equal(AvfxChunk.Container("Ptcl", a[i].Children!).ToBytes(), AvfxChunk.Container("Ptcl", b[i].Children!).ToBytes());

        // Only the quad's alpha keys and the items spawning it changed: undo those two and it is the original.
        Assert.False(Spawned(after, BoothQuad));
        Assert.All(Enumerable.Range(0, a.Count).Where(i => i != BoothQuad), i => Assert.True(Spawned(after, i)));
        var undo = AvfxChunk.Parse(after);
        undo.All("Ptcl").ElementAt(BoothQuad).Child("Col")!.Child("A")!.Child("Keys")!.Data = Keys(before, BoothQuad);
        foreach (var list in undo.All("Emit").SelectMany(e => e.All("ItPr")))
            for (int i = 1; i < list.Children!.Count; i++)
                if (list.Children[i].Name == "TgtB" && BitConverter.ToInt32(list.Children[i].Data!, 0) == BoothQuad) list.Children[i - 1].Data = Int(1);
        Assert.Equal(before, undo.ToBytes());
    }

    private static int IndexOf(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        return -1;
    }

    [Fact] // [AC-v6-laptop-feed-3]
    public void Restore_ByteExact()
    {
        StreetMod();
        byte[] booth = Read(@"street\busker.avfx"), laptop = Read(VenueLaptop);
        var target = V6Laptop();
        Assert.True(DjTextures.Apply(target, Solid(816, 460), FitMode.Fill, out _, out _));
        DjLaptopFeed.Hide(target);

        var restoreTarget = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "v6laptop");
        Assert.True(DjTextures.Restore(restoreTarget, out string error), error);
        var result = DjLaptopFeed.Restore(restoreTarget);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Hidden);
        Assert.Equal(booth, Read(@"street\busker.avfx"));
        Assert.Equal(laptop, Read(VenueLaptop));
        Assert.Equal(0, DjLaptopFeed.HiddenCount(restoreTarget));
    }

    [Fact] // [AC-v6-laptop-feed-4]
    public void HiddenCount_TracksLiveHides()
    {
        StreetMod();
        var target = V6Laptop();
        Assert.Equal(0, DjLaptopFeed.HiddenCount(target));
        DjLaptopFeed.Hide(target);
        Assert.Equal(1, DjLaptopFeed.HiddenCount(target));
        DjLaptopFeed.Restore(target);
        Assert.Equal(0, DjLaptopFeed.HiddenCount(target));
    }

    [Fact] // [AC-v6-laptop-feed-5]
    public void Hide_SkipsBoothWithOwnLaptop()
    {
        StreetMod();
        byte[] before = Read(@"street\world_tour.avfx");
        DjLaptopFeed.Hide(V6Laptop());
        Assert.Equal(before, Read(@"street\world_tour.avfx"));
    }

    // ---- the table animation's view of the same files ------------------------------------------

    private sealed class ReadOnlyHost(string stateFolder) : IAnimationHost
    {
        public string StateFolder { get; } = stateFolder;
        public byte[] ReadFile(string full) => File.ReadAllBytes(full);
        public void WriteFile(string full, byte[] bytes) => throw new InvalidOperationException();
        public void DeleteFile(string full) => throw new InvalidOperationException();
        public void DeleteDirectory(string full) => throw new InvalidOperationException();
        public void EditGroups(Func<JObject, bool> edit) => throw new InvalidOperationException();
        public string NewToken() => "t";
    }

    [Fact] // [AC-v6-laptop-feed-7] [EDGE-v6-laptop-feed-19]
    public void TableSite_CheckSiteAfterFeedHide()
    {
        StreetMod(("V5 DJ Table", "Default", new[] { ("vfx/atex/eq55.atex", @"common\4\eq55.atex") }));
        Put(@"common\4\eq55.atex", DjTextureV6Tests.Atex(1024, 1024, TexFormat.Bc7, 1, 2, 3, 255, 1));
        var table = new DjTextureTarget
        {
            Surface = DjTextureScan.Surfaces.Single(s => s.Key == "table"),
            ModName = _modName,
            FullPath = Path.Combine(_mod, @"common\4\eq55.atex"),
            Relative = @"common\4\eq55.atex",
        };
        string stateFolder = Path.Combine(_root, "table-state");
        var host = new ReadOnlyHost(stateFolder);

        var stale = DjAnimationScan.Inspect(_mod, table, stateFolder);
        Assert.True(DjTableAnimationCore.CheckSite(host, stale, refuseProblem: false, out _));

        Assert.Equal(1, DjLaptopFeed.Hide(V6Laptop()).Written);

        Assert.False(DjTableAnimationCore.CheckSite(host, stale, refuseProblem: false, out string error));
        Assert.Contains("busker", error, StringComparison.OrdinalIgnoreCase);
        var fresh = DjAnimationScan.Inspect(_mod, table, stateFolder);
        Assert.True(DjTableAnimationCore.CheckSite(host, fresh, refuseProblem: false, out error), error);
    }

    // ---- the table scan's memo of files that name no marker (plan delta: Pictures opens faster) ----

    private string BuskerPath => Path.Combine(_mod, @"street\busker.avfx");
    private string TableState => Path.Combine(_root, "table-state");
    private static SiteAvfx Busker(DjTableAnimationSite site) => site.Avfx.Single(a => a.Relative == @"street\busker.avfx");

    private DjTextureTarget TableMod()
    {
        StreetMod(("V5 DJ Table", "Default", new[] { ("vfx/atex/eq55.atex", @"common\4\eq55.atex") }));
        Put(@"common\4\eq55.atex", DjTextureV6Tests.Atex(1024, 1024, TexFormat.Bc7, 1, 2, 3, 255, 1));
        return new DjTextureTarget
        {
            Surface = DjTextureScan.Surfaces.Single(s => s.Key == "table"),
            ModName = _modName,
            FullPath = Path.Combine(_mod, @"common\4\eq55.atex"),
            Relative = @"common\4\eq55.atex",
        };
    }

    [Fact]
    public void TableScan_RemembersUnmarkedFilesUntilTheyChange()
    {
        var table = TableMod();
        string stateFolder = TableState, busker = BuskerPath;

        var first = DjAnimationScan.Inspect(_mod, table, stateFolder);
        Assert.False(Busker(first).Unreadable);

        // Unchanged: remembered, so a file nobody can open still reads as before.
        using (new FileStream(busker, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var again = DjAnimationScan.Inspect(_mod, table, stateFolder);
            Assert.False(Busker(again).Unreadable);
            Assert.Equal(Busker(first).CurrentSha, Busker(again).CurrentSha);
        }

        // Changed: read again, and now it names the table.
        File.WriteAllBytes(busker, File.ReadAllBytes(busker).Concat(System.Text.Encoding.ASCII.GetBytes("vfx/atex/eq55.atex")).ToArray());
        var changed = DjAnimationScan.Inspect(_mod, table, stateFolder);
        Assert.Equal(first.ParsedCount + 1, changed.ParsedCount);
        Assert.NotEqual(Busker(first).CurrentSha, Busker(changed).CurrentSha);
    }

    [Fact]
    public void TableScan_SameSizeRewrite_ReadsAgain()
    {
        var table = TableMod();
        var first = DjAnimationScan.Inspect(_mod, table, TableState);
        byte[] bytes = File.ReadAllBytes(BuskerPath);
        byte[] marker = System.Text.Encoding.ASCII.GetBytes("vfx/atex/eq55.atex");
        marker.CopyTo(bytes, bytes.Length - marker.Length);   // same length, now names the table
        var written = File.GetLastWriteTimeUtc(BuskerPath);
        File.WriteAllBytes(BuskerPath, bytes);
        File.SetLastWriteTimeUtc(BuskerPath, written.AddSeconds(1));

        var again = DjAnimationScan.Inspect(_mod, table, TableState);
        Assert.Equal(first.ParsedCount + 1, again.ParsedCount);
    }

    [Theory]
    [InlineData("VFX/ATEX/EQ55.ATEX")]
    [InlineData("Vfx/Atex/eq55.atex")]
    public void TableScan_FindsMarkerInAnyCase_AtTheEnd(string spelled)
    {
        var table = TableMod();
        var first = DjAnimationScan.Inspect(_mod, table, TableState, read: File.ReadAllBytes);
        File.WriteAllBytes(BuskerPath, File.ReadAllBytes(BuskerPath).Concat(System.Text.Encoding.ASCII.GetBytes(spelled)).ToArray());
        var again = DjAnimationScan.Inspect(_mod, table, TableState, read: File.ReadAllBytes);
        Assert.Equal(first.ParsedCount + 1, again.ParsedCount);
    }

    [Fact]
    public void TableScan_ListedOrInjectedReads_NeverUseTheMemo()
    {
        var table = TableMod();
        DjAnimationScan.Inspect(_mod, table, TableState);   // remembers busker

        // An injected reader always reads.
        var injected = DjAnimationScan.Inspect(_mod, table, TableState, read: p =>
            p.EndsWith("busker.avfx", StringComparison.OrdinalIgnoreCase) ? throw new IOException("locked") : File.ReadAllBytes(p));
        Assert.True(Busker(injected).Unreadable);

        // A file the state lists is always read.
        Directory.CreateDirectory(TableState);
        var state = new AnimationState { Avfx = { new AnimationAvfx { Relative = @"street\busker.avfx", OriginalSha = new string('A', 64) } } };
        File.WriteAllBytes(DjAnimationScan.StatePath(TableState), state.ToBytes());
        using (new FileStream(BuskerPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.True(Busker(DjAnimationScan.Inspect(_mod, table, TableState)).Unreadable);
    }

    [Fact]
    public void TableScan_InvisibleChange_CheckSiteForgetsIt()
    {
        var table = TableMod();
        var host = new ReadOnlyHost(TableState);
        var stale = DjAnimationScan.Inspect(_mod, table, TableState);
        var written = File.GetLastWriteTimeUtc(BuskerPath);
        var created = File.GetCreationTimeUtc(BuskerPath);
        byte[] bytes = File.ReadAllBytes(BuskerPath);
        bytes[^1] ^= 0x5A;   // same length, no marker
        File.WriteAllBytes(BuskerPath, bytes);
        File.SetLastWriteTimeUtc(BuskerPath, written);
        File.SetCreationTimeUtc(BuskerPath, created);

        Assert.False(DjTableAnimationCore.CheckSite(host, stale, refuseProblem: false, out _));
        var fresh = DjAnimationScan.Inspect(_mod, table, TableState);
        Assert.Equal(Sha(bytes), Busker(fresh).CurrentSha, StringComparer.OrdinalIgnoreCase);
        Assert.True(DjTableAnimationCore.CheckSite(host, fresh, refuseProblem: false, out string error), error);
    }

    [Fact]
    public void UnmarkedMemo_FileMovedDuringRead_NotKept()
    {
        string file = Path.Combine(_root, "moved.avfx");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var before = UnmarkedMemo.StampOf(file)!;
        File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4 });
        UnmarkedMemo.Remember(file, before, 3, "m", "S");
        Assert.False(UnmarkedMemo.TryGet(file, before, "m", out _));
    }

    [Fact]
    public void UnmarkedMemo_KeyedOnStampAndMarkers_ForgetEvicts()
    {
        string file = Path.Combine(_root, "memo.avfx");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var stamp = UnmarkedMemo.StampOf(file)!;
        UnmarkedMemo.Remember(file, stamp, 3, "a|b", "SHA");
        Assert.True(UnmarkedMemo.TryGet(file, stamp, "a|b", out string sha));
        Assert.Equal("SHA", sha);
        Assert.False(UnmarkedMemo.TryGet(file, stamp, "a|c", out _));            // another table
        Assert.False(UnmarkedMemo.TryGet(file, stamp with { Created = stamp.Created.AddTicks(1) }, "a|b", out _));
        UnmarkedMemo.Remember(file, stamp, 2, "x", "S2");                         // read was short: not kept
        Assert.False(UnmarkedMemo.TryGet(file, stamp, "x", out _));
        UnmarkedMemo.Forget(file);
        Assert.False(UnmarkedMemo.TryGet(file, stamp, "a|b", out _));
    }

    [Fact] // [EDGE-v6-laptop-feed-19]
    public void Hide_NothingToDo_WrittenZero()
    {
        StreetMod();
        Put(@"street\busker.avfx", Effect(new[] { Desk(33) }, new[] { Model(SmallScreen) }, (0, 0, "keys")));
        var result = DjLaptopFeed.Hide(V6Laptop());
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.Hidden);
    }

    // ---- the real mod ----------------------------------------------------------------------------

    private const int MarkerFiles = 587;

    /// <summary>
    /// The installed mod may have feeds this app already switched off: read-only, its own backups give
    /// back the shipped bytes, so the real tests always start from Pickles' files.
    /// </summary>
    private void PutShippedBytes()
    {
        string folder = Path.Combine(Playlist.BackupDir, "textures",
            PenumbraMeta.SnapshotFolderNameForMod(Path.GetFileName(RealV645)), "laptop-feed");
        string state = Path.Combine(folder, "state.json");
        if (!File.Exists(state)) return;
        foreach (var entry in ((JArray)JObject.Parse(File.ReadAllText(state))["Files"]!).OfType<JObject>())
        {
            string rel = entry["Relative"]!.ToString(), copy = Path.Combine(_mod, rel);
            string pristine = Path.Combine(folder, "pristine", entry["OriginalSha"]!.ToString().ToUpperInvariant() + ".avfx");
            if (!File.Exists(copy) || !File.Exists(pristine)) continue;
            byte[] shipped = File.ReadAllBytes(pristine);
            if (Sha(shipped).Equals(entry["OriginalSha"]!.ToString(), StringComparison.OrdinalIgnoreCase)) File.WriteAllBytes(copy, shipped);
        }
    }

    private List<string> CopyStreet()
    {
        var meta = JObject.Parse(File.ReadAllText(Path.Combine(RealV645, "meta.json")));
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { VenueLaptop, WhiteLaptop };
        // Every mapped effect the app would parse: the ones naming any dj_display texture.
        foreach (var group in meta["Groups"]!.OfType<JObject>())
            foreach (var option in group["Options"]!.OfType<JObject>())
                foreach (var file in (option["Files"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                    if (file.Name.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)
                        && AvfxLaptopFeed.MayHold(File.ReadAllBytes(Path.Combine(RealV645, file.Value.ToString()))))
                        files.Add(file.Value.ToString());
        foreach (string rel in files) Put(rel, File.ReadAllBytes(Path.Combine(RealV645, rel)));
        File.Copy(Path.Combine(RealV645, "meta.json"), Path.Combine(_mod, "meta.json"));
        PutShippedBytes();
        return files.Where(f => f.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    [SkippableFact] // [AC-v6-laptop-feed-1] [AC-v6-laptop-feed-3] [AC-v6-laptop-feed-5]
    public void RealV645_HidesEveryFeedAndRestoresExact()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        var effects = CopyStreet().Where(f => AvfxLaptopFeed.MayHold(Read(f))).ToList();
        Assert.Equal(MarkerFiles, effects.Count);
        var before = effects.ToDictionary(f => f, Read);

        // The installed mod may already have some feeds off (a picture applied in the app): those are left alone.
        int already = effects.Count(f => AvfxLaptopFeed.IsHidden(before[f], _ => true));
        // With this app's backups on the machine, the copy is Pickles' shipped files again.
        if (File.Exists(Path.Combine(Playlist.BackupDir, "textures", PenumbraMeta.SnapshotFolderNameForMod(Path.GetFileName(RealV645)), "laptop-feed", "state.json")))
            Assert.Equal(0, already);
        var target = V6Laptop();
        var result = DjLaptopFeed.Hide(target);
        Assert.Empty(result.Failures);
        // 21 desk feeds, 9 meter feeds (Moon Jelly, Palma Dorada, Surf Patrol), 224 Venue Setup displays.
        Assert.Equal(254 - already, result.Written);
        Assert.Equal(254 - already, result.Hidden);

        var changed = effects.Where(f => !before[f].AsSpan().SequenceEqual(Read(f))).ToList();
        Assert.Equal(254 - already, changed.Count);
        foreach (string f in changed)
        {
            var a = AvfxChunk.Parse(before[f]).All("Ptcl").ToList();
            var b = AvfxChunk.Parse(Read(f)).All("Ptcl").ToList();
            int differing = a.Zip(b).Count(p => !AvfxChunk.Container("P", p.First.Children!).ToBytes()
                .AsSpan().SequenceEqual(AvfxChunk.Container("P", p.Second.Children!).ToBytes()));
            Assert.Equal(1, differing);
        }
        foreach (string worldTour in new[] { @"sizing\street\9a1766248d69738a966d5f40.avfx", @"sizing\street\b49732fe4c2bbbc4874452dc.avfx", @"street\street_10.avfx" })
            Assert.DoesNotContain(worldTour, changed, StringComparer.OrdinalIgnoreCase);

        var restored = DjLaptopFeed.Restore(target);
        Assert.Equal(254 - already, restored.Written);
        Assert.All(effects, f => Assert.Equal(before[f], Read(f)));
    }

    [SkippableFact] // [AC-v6-laptop-feed-1] [EDGE-v6-laptop-feed-28]
    public void RealV645_EveryFeedHasItemsToSwitchOff()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        var effects = CopyStreet().Select(f => (File: f, Bytes: Read(f))).ToList();
        var feeds = effects.Where(e => AvfxLaptopFeed.FeedQuads(e.Bytes, _ => true).Count > 0).ToList();
        Assert.Equal(257, feeds.Count);
        foreach (var (file, bytes) in feeds)
        {
            int quad = Assert.Single(AvfxLaptopFeed.FeedQuads(bytes, _ => true));
            byte[]? hidden = AvfxLaptopFeed.Hide(bytes, _ => true, out string problem);
            Assert.True(hidden != null, file + ": " + problem);
            Assert.False(Spawned(hidden!, quad), file);
            Assert.True(AvfxLaptopFeed.IsHidden(hidden!, _ => true), file);
        }
    }

    [SkippableFact] // [AC-v6-laptop-feed-2]
    public void RealV645_ParseRoundTrips()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        var effects = CopyStreet().Select(Read).Where(AvfxLaptopFeed.MayHold).ToList();
        Assert.Equal(MarkerFiles, effects.Count);
        Assert.All(effects, b => Assert.Equal(b, AvfxChunk.Parse(b).ToBytes()));
    }

    // ---- edge cases ----------------------------------------------------------------------------

    [Fact] // [EDGE-v6-laptop-feed-1]
    public void Hide_Twice_NoSecondWrite()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        string path = Path.Combine(_mod, @"street\busker.avfx");
        var written = File.GetLastWriteTimeUtc(path);
        string state = File.ReadAllText(State);
        var pristine = Directory.GetFiles(Pristine);

        var again = DjLaptopFeed.Hide(target);

        Assert.Equal(1, again.Hidden);
        Assert.Equal(0, again.Written);
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Equal(state, File.ReadAllText(State));
        Assert.Equal(pristine, Directory.GetFiles(Pristine));
    }

    [Fact] // [EDGE-v6-laptop-feed-2] [AC-v6-laptop-feed-6]
    public void Restore_AfterModUpdate_LeavesFileAlone()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        byte[] updated = Booth(Desk(33)).Concat(new byte[4]).ToArray();
        Put(@"street\busker.avfx", updated);

        var result = DjLaptopFeed.Restore(target);

        Assert.Equal(0, result.Written);
        Assert.Equal(updated, Read(@"street\busker.avfx"));
        Assert.Equal(0, DjLaptopFeed.HiddenCount(target));
        Assert.False(DjLaptopFeed.HasState(_modName));
    }

    [Fact] // [EDGE-v6-laptop-feed-3] [AC-v6-laptop-feed-6]
    public void Hide_AfterModUpdate_Rebaselines()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        var oldPristine = Directory.GetFiles(Pristine);

        // An update: same booth, one extra particle the old one did not have.
        byte[] updated = Effect(new[] { "vfx/pickles_street/sampler.atex", LaptopGame, Desk(33) },
            new[] { Model(SmallScreen), Model(LaptopQuad) }, (1, 0, "keys"), (2, 0, "keys"), (2, 1, "keys"), (0, 0, "keys"));
        Put(@"street\busker.avfx", updated);

        Assert.Equal(1, DjLaptopFeed.Hide(target).Written);
        var newPristine = Directory.GetFiles(Pristine);
        Assert.Single(newPristine);
        Assert.DoesNotContain(oldPristine[0], newPristine);

        DjLaptopFeed.Restore(target);
        Assert.Equal(updated, Read(@"street\busker.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-4]
    public void Hide_AlreadyHidden_NeverBaselined()
    {
        StreetMod();
        var target = V6Laptop();
        byte[] hidden = AvfxLaptopFeed.Hide(Booth(Desk(33)), All, out _)!;
        Put(@"street\busker.avfx", hidden);

        Assert.Equal(0, DjLaptopFeed.Hide(target).Written);
        Assert.Equal(hidden, Read(@"street\busker.avfx"));
        Assert.False(Directory.Exists(Pristine) && Directory.GetFiles(Pristine).Length > 0);

        // An entry with other hashes changes nothing either.
        Directory.CreateDirectory(Path.GetDirectoryName(State)!);
        File.WriteAllText(State, new JObject { ["Files"] = new JArray(new JObject
        {
            ["Relative"] = @"street\busker.avfx", ["OriginalSha"] = new string('A', 64), ["AppliedSha"] = new string('B', 64),
        }) }.ToString());
        Assert.Equal(0, DjLaptopFeed.Hide(target).Written);
        Assert.Equal(hidden, Read(@"street\busker.avfx"));
        Assert.False(Directory.Exists(Pristine) && Directory.GetFiles(Pristine).Length > 0);
    }

    [Fact] // [EDGE-v6-laptop-feed-5]
    public void State_WrittenBeforeAvfx_CrashRecovery()
    {
        StreetMod();
        var target = V6Laptop();
        byte[] original = Read(@"street\busker.avfx");
        byte[] hidden = AvfxLaptopFeed.Hide(original, All, out _)!;
        Directory.CreateDirectory(Pristine);
        File.WriteAllBytes(Path.Combine(Pristine, Sha(original) + ".avfx"), original);
        File.WriteAllText(State, new JObject { ["Files"] = new JArray(new JObject
        {
            ["Relative"] = @"street\busker.avfx", ["OriginalSha"] = Sha(original), ["AppliedSha"] = Sha(hidden),
        }) }.ToString());

        Assert.Equal(0, DjLaptopFeed.HiddenCount(target));
        Assert.Equal(0, DjLaptopFeed.Restore(target).Written);
        Assert.Equal(original, Read(@"street\busker.avfx"));
        Assert.Equal(1, DjLaptopFeed.Hide(target).Written);
        Assert.Equal(hidden, Read(@"street\busker.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-6]
    public void Restore_MissingPristine_Warns()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        byte[] hidden = Read(@"street\busker.avfx");
        foreach (string f in Directory.GetFiles(Pristine)) File.Delete(f);

        var result = DjLaptopFeed.Restore(target);

        var failure = Assert.Single(result.Failures);
        Assert.Contains("busker", failure.File, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(hidden, Read(@"street\busker.avfx"));
        Assert.Equal(1, DjLaptopFeed.HiddenCount(target));
    }

    [Fact] // [EDGE-v6-laptop-feed-28]
    public void Hide_RefusesFeedNoItemSpawns()
    {
        var root = AvfxChunk.Parse(Booth(Desk(33)));
        root.Children!.RemoveAll(c => c.Name == "Emit");
        byte[] orphan = root.ToBytes();

        Assert.Null(AvfxLaptopFeed.Hide(orphan, All, out string problem));
        Assert.Contains("emitter", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // [EDGE-v6-laptop-feed-29]
    public void Hide_RedoesAnOlderAlphaOnlyHide()
    {
        StreetMod();
        var target = V6Laptop();
        byte[] pristine = Read(@"street\busker.avfx");
        DjLaptopFeed.Hide(target);
        byte[] current = Read(@"street\busker.avfx");

        // What an earlier build wrote: zero alpha only, the item still on.
        AlphaOnlyHide(pristine);
        Assert.Equal(1, DjLaptopFeed.HiddenCount(target));

        var again = DjLaptopFeed.Hide(target);

        Assert.Equal(1, again.Written);
        Assert.Equal(current, Read(@"street\busker.avfx"));
        Assert.Equal(Sha(current), JObject.Parse(File.ReadAllText(State))["Files"]![0]!["AppliedSha"]!.ToString());
        Assert.Equal(0, DjLaptopFeed.Hide(target).Written);
        Assert.Equal(1, DjLaptopFeed.Restore(target).Written);
        Assert.Equal(pristine, Read(@"street\busker.avfx"));
    }

    private void AlphaOnlyHide(byte[] pristine)
    {
        var old = AvfxChunk.Parse(pristine);
        AvfxTableAnimation.SetAlpha(old.All("Ptcl").ElementAt(BoothQuad), AvfxTableAnimation.HiddenKeys(), false);
        byte[] alphaOnly = old.ToBytes();
        Put(@"street\busker.avfx", alphaOnly);
        var state = JObject.Parse(File.ReadAllText(State));
        state["Files"]![0]!["AppliedSha"] = Sha(alphaOnly);
        File.WriteAllText(State, state.ToString());
    }

    [Fact] // [EDGE-v6-laptop-feed-30]
    public void Rehide_FailedWriteKeepsTheOldRecord()
    {
        StreetMod();
        var target = V6Laptop();
        byte[] pristine = Read(@"street\busker.avfx");
        DjLaptopFeed.Hide(target);
        AlphaOnlyHide(pristine);
        string before = File.ReadAllText(State);

        string path = Path.Combine(_mod, @"street\busker.avfx");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = DjLaptopFeed.Hide(target);
            Assert.Single(result.Failures);
        }

        Assert.Equal(JObject.Parse(before).ToString(), JObject.Parse(File.ReadAllText(State)).ToString());
        Assert.Equal(1, DjLaptopFeed.HiddenCount(target));
        Assert.Equal(1, DjLaptopFeed.Restore(target).Written);
        Assert.Equal(pristine, Read(@"street\busker.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-31]
    public void Rehide_MissingBackupIsAFailure()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        AlphaOnlyHide(PristineOf());
        byte[] alphaOnly = Read(@"street\busker.avfx");
        foreach (string f in Directory.GetFiles(Pristine)) File.Delete(f);

        var result = DjLaptopFeed.Hide(target);

        var failure = Assert.Single(result.Failures);
        Assert.Contains("busker", failure.File, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(alphaOnly, Read(@"street\busker.avfx"));
    }

    private byte[] PristineOf() => File.ReadAllBytes(Assert.Single(Directory.GetFiles(Pristine)));

    [Fact] // [EDGE-v6-laptop-feed-7]
    public void Hide_RefusesNonRoundTrip()
    {
        StreetMod();
        byte[] truncated = Booth(Desk(33))[..^6];
        Put(@"street\busker.avfx", truncated);
        Assert.Null(AvfxLaptopFeed.Hide(truncated, All, out _));

        DjLaptopFeed.Hide(V6Laptop());
        Assert.Equal(truncated, Read(@"street\busker.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-8]
    public void Hide_SkipsOutsideAndMissing()
    {
        string outside = Path.Combine(_root, "outside.avfx");
        byte[] booth = Booth(Desk(33));
        File.WriteAllBytes(outside, booth);
        StreetMod(("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"..\outside.avfx") }),
                  ("v6 Street 0004", "Apply", new[] { ("vfx/pickles23.avfx", @"street\missing.avfx") }));

        var result = DjLaptopFeed.Hide(V6Laptop());

        Assert.Empty(result.Failures);
        Assert.Equal(booth, File.ReadAllBytes(outside));
        Assert.False(File.Exists(Path.Combine(_mod, @"street\missing.avfx")));
    }

    [Fact] // [EDGE-v6-laptop-feed-9]
    public void Hide_SkipsTableAnimationFiles()
    {
        byte[] withFrame = Effect(new[] { LaptopGame, Desk(33), "vfx/atex/ppe_abcd1234_0_00.atex" },
            new[] { Model(LaptopQuad) }, (1, 0, "keys"));
        StreetMod(("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\framed.avfx") }));
        Put(@"street\framed.avfx", withFrame);

        DjLaptopFeed.Hide(V6Laptop());

        Assert.Equal(withFrame, Read(@"street\framed.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-9]
    public void Hide_SkipsEffectsNamingTheTable()
    {
        StreetMod(("V5 DJ Table", "Default", new[] { ("vfx/atex/eq55.atex", @"common\4\eq55.atex") }),
                  ("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\tabled.avfx") }));
        Put(@"common\4\eq55.atex", DjTextureV6Tests.Atex(1024, 1024, TexFormat.Bc7, 1, 2, 3, 255));
        Assert.Contains(DjTextureScan.Locate(_mod, _modName, out _), t => t.Surface.Key == "table");
        byte[] tabled = Effect(new[] { LaptopGame, Desk(33), "VFX/ATEX/EQ55.ATEX" }, new[] { Model(LaptopQuad) }, (1, 0, "keys"));
        Put(@"street\tabled.avfx", tabled);

        DjLaptopFeed.Hide(V6Laptop());

        Assert.Equal(tabled, Read(@"street\tabled.avfx"));
        var entries = (JArray)JObject.Parse(File.ReadAllText(State))["Files"]!;
        Assert.DoesNotContain(entries, e => e["Relative"]!.ToString().Contains("tabled"));
    }

    [Fact] // [EDGE-v6-laptop-feed-10]
    public void FeedQuads_NearMisses()
    {
        var shapes = new[] { Model(SmallScreen), Model(Strip), Model(WallPanel),
            Model((-0.153f, 0.05f, -0.2f), (0.153f, 0.05f, -0.2f), (0.153f, 0.122f, -0.2f), (-0.153f, 0.122f, -0.2f)),
            Model(LaptopQuad.Concat(new[] { (0f, 0.08f, -0.108f), (0.1f, 0.08f, -0.108f) }).ToArray()) };
        for (int i = 0; i < shapes.Length; i++)
            Assert.Empty(AvfxLaptopFeed.FeedQuads(Effect(new[] { Desk(33) }, new[] { shapes[i] }, (0, 0, "keys")), All));

        byte[] elsewhere = Effect(new[] { "vfx/pickles_street/sampler.atex" }, new[] { Model(LaptopQuad) }, (0, 0, "keys"));
        Assert.Empty(AvfxLaptopFeed.FeedQuads(elsewhere, All));
        Assert.Single(AvfxLaptopFeed.FeedQuads(Effect(new[] { Desk(33) }, new[] { Model(LaptopQuad) }, (0, 0, "keys")), All));
    }

    [Fact] // [EDGE-v6-laptop-feed-11]
    public void CorruptState_NoThrow()
    {
        StreetMod();
        var target = V6Laptop();
        Directory.CreateDirectory(Path.GetDirectoryName(State)!);
        File.WriteAllText(State, "{ not json");

        Assert.Equal(0, DjLaptopFeed.HiddenCount(target));
        Assert.Empty(DjLaptopFeed.Restore(target).Failures);
        Assert.Equal(1, DjLaptopFeed.Hide(target).Written);
    }

    [Fact] // [EDGE-v6-laptop-feed-11]
    public void CorruptState_KeepsEveryPristineCopy()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        var pristine = Directory.GetFiles(Pristine);
        Assert.Single(pristine);
        File.WriteAllText(State, "{ not json");

        DjLaptopFeed.Hide(target);
        DjLaptopFeed.Restore(target);

        Assert.Equal(pristine, Directory.GetFiles(Pristine));
        string bad = Assert.Single(Directory.GetFiles(DjLaptopFeed.StateFolderFor(_modName), "state.json.bad-*"));
        Assert.Equal("{ not json", File.ReadAllText(bad));
    }

    [Fact] // [EDGE-v6-laptop-feed-11]
    public void LockedState_StopsTheRunUntouched()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        var pristine = Directory.GetFiles(Pristine);
        byte[] hidden = Read(@"street\busker.avfx");
        string state = File.ReadAllText(State);

        using (new FileStream(State, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => DjLaptopFeed.Hide(target));
            Assert.Throws<IOException>(() => DjLaptopFeed.Restore(target));
            Assert.Equal(0, DjLaptopFeed.HiddenCount(target));
        }

        Assert.Equal(pristine, Directory.GetFiles(Pristine));
        Assert.Equal(state, File.ReadAllText(State));
        Assert.Equal(hidden, Read(@"street\busker.avfx"));
        Assert.Empty(Directory.GetFiles(DjLaptopFeed.StateFolderFor(_modName), "state.json.bad*"));
    }

    [Fact] // [EDGE-v6-laptop-feed-12]
    public void Hide_TwoQuads_BothHiddenAndRestored()
    {
        byte[] two = Effect(new[] { LaptopGame, Desk(33) }, new[] { Model(LaptopQuad), Model(SmallScreen) },
            (1, 0, "keys"), (1, 1, "keys"), (1, 0, "keys"));
        StreetMod();
        Put(@"street\busker.avfx", two);
        var target = V6Laptop();

        DjLaptopFeed.Hide(target);
        byte[] hidden = Read(@"street\busker.avfx");
        Assert.Equal(AvfxTableAnimation.HiddenKeys(), Keys(hidden, 0));
        Assert.Equal(AvfxTableAnimation.HiddenKeys(), Keys(hidden, 2));
        Assert.NotEqual(AvfxTableAnimation.HiddenKeys(), Keys(hidden, 1));

        DjLaptopFeed.Restore(target);
        Assert.Equal(two, Read(@"street\busker.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-13]
    public void Hide_UncoveredTexture_NotHidden()
    {
        byte[] unmapped = Booth(Desk(37));
        byte[] noLaptop = Booth(Desk(38));
        StreetMod(("v6 Street Sessions", "Sound System", new[] { (Desk(38), @"dj displays\desk_38.atex") }),
                  ("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\unmapped.avfx") }),
                  ("v6 Street 0004", "Apply", new[] { ("vfx/pickles23.avfx", @"street\nolaptop.avfx") }));
        Put(@"street\unmapped.avfx", unmapped);
        Put(@"street\nolaptop.avfx", noLaptop);

        DjLaptopFeed.Hide(V6Laptop());

        Assert.Equal(unmapped, Read(@"street\unmapped.avfx"));
        Assert.Equal(noLaptop, Read(@"street\nolaptop.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-14]
    public void Restore_FeedOnlyWhenPictureNotOurs()
    {
        StreetMod();
        byte[] booth = Read(@"street\busker.avfx");
        var target = V6Laptop();
        Assert.True(DjTextures.Apply(target, Solid(816, 460), FitMode.Fill, out _, out _));
        DjLaptopFeed.Hide(target);
        byte[] update = DjTextureV6Tests.Atex(2048, 2048, TexFormat.Bc7, 90, 90, 90, 255, 9);
        Put(VenueLaptop, update);

        var fresh = DjTextures.Locate(_mod, _modName, out _).Single(t => t.Surface.Key == "v6laptop");
        Assert.False(fresh.IsCustomised);
        Assert.Equal(1, DjLaptopFeed.Restore(fresh).Written);
        Assert.Equal(booth, Read(@"street\busker.avfx"));
        Assert.Equal(update, Read(VenueLaptop));
    }

    [Fact] // [EDGE-v6-laptop-feed-17]
    public void Hide_OneFileLocked_OthersStillHidden()
    {
        StreetMod(("v6 Street Sessions", "Block Party", new[] { (Desk(34), @"dj displays\desk_34.atex"), (LaptopGame, VenueLaptop) }),
                  ("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\block_party.avfx") }));
        Put(@"street\block_party.avfx", Booth(Desk(34)));
        var target = V6Laptop();

        FeedResult result;
        using (new FileStream(Path.Combine(_mod, @"street\block_party.avfx"), FileMode.Open, FileAccess.Read, FileShare.None))
            result = DjLaptopFeed.Hide(target);

        var failure = Assert.Single(result.Failures);
        Assert.Contains("block_party", failure.File, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, result.Hidden);
        Assert.Equal(result.Hidden, DjLaptopFeed.HiddenCount(target));
    }

    [Fact] // [EDGE-v6-laptop-feed-18]
    public void Hide_NoNewFilesInMod()
    {
        StreetMod();
        string[] List() => Directory.GetFiles(_mod, "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray();
        var before = List();
        var target = V6Laptop();

        DjLaptopFeed.Hide(target);
        Assert.Equal(before, List());
        Assert.True(File.Exists(State));
        Assert.NotEmpty(Directory.GetFiles(Pristine));

        DjLaptopFeed.Restore(target);
        Assert.Equal(before, List());
    }

    [Fact] // [EDGE-v6-laptop-feed-20]
    public void Hide_SharedAvfxProcessedOnce()
    {
        StreetMod(("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\busker.avfx") }),
                  ("v6 Street 0004", "Apply", new[] { ("vfx/pickles23.avfx", @"Street\Busker.avfx") }));
        var result = DjLaptopFeed.Hide(V6Laptop());
        Assert.Equal(1, result.Written);
        Assert.Single((JArray)JObject.Parse(File.ReadAllText(State))["Files"]!);
    }

    [Fact] // [EDGE-v6-laptop-feed-22]
    public void State_BadSha_NoTraversal()
    {
        StreetMod();
        var target = V6Laptop();
        string folder = DjLaptopFeed.StateFolderFor(_modName);
        Directory.CreateDirectory(Path.Combine(folder, "pristine"));
        string victim = Path.Combine(folder, "victim.avfx");
        File.WriteAllText(victim, "keep me");
        // AppliedSha names the file as it is, so only the hash check keeps these out.
        string current = Sha(Read(@"street\busker.avfx"));
        File.WriteAllText(State, new JObject { ["Files"] = new JArray(
            new JObject { ["Relative"] = @"street\busker.avfx", ["OriginalSha"] = @"..\victim", ["AppliedSha"] = current },
            new JObject { ["Relative"] = @"street\busker.avfx", ["OriginalSha"] = current + "\n", ["AppliedSha"] = current }) }.ToString());

        Assert.Equal(0, DjLaptopFeed.HiddenCount(target));
        var restored = DjLaptopFeed.Restore(target);
        Assert.Empty(restored.Failures);
        Assert.Equal(0, restored.Written);
        Assert.Empty((JArray)JObject.Parse(File.ReadAllText(State))["Files"]!);
        Assert.Equal("keep me", File.ReadAllText(victim));

        DjLaptopFeed.Hide(target);
        Assert.Equal("keep me", File.ReadAllText(victim));
        var entries = (JArray)JObject.Parse(File.ReadAllText(State))["Files"]!;
        Assert.All(entries, e => Assert.Matches(@"\A[0-9A-F]{64}\z", e["OriginalSha"]!.ToString()));
    }

    [Fact] // [EDGE-v6-laptop-feed-23]
    public void Hide_RefusesQuadWithoutAlphaKeys()
    {
        foreach (string alpha in new[] { "none", "nokeys" })
        {
            byte[] bare = Effect(new[] { LaptopGame, Desk(33) }, new[] { Model(LaptopQuad) }, (1, 0, alpha));
            Assert.Null(AvfxLaptopFeed.Hide(bare, All, out string problem));
            Assert.NotEmpty(problem);
        }

        StreetMod();
        byte[] noA = Effect(new[] { LaptopGame, Desk(33) }, new[] { Model(LaptopQuad) }, (1, 0, "none"));
        Put(@"street\busker.avfx", noA);
        DjLaptopFeed.Hide(V6Laptop());
        Assert.Equal(noA, Read(@"street\busker.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-24]
    public void Hide_ConflictingLaptopMappings_NotHidden()
    {
        StreetMod(("v6 Street Sessions", "Mine", new[] { (Desk(50), @"dj displays\desk_50.atex"), (LaptopGame, VenueLaptop) }),
                  ("v6 Street Sessions", "Theirs", new[] { (Desk(50), @"dj displays\desk_50.atex"), (LaptopGame, WhiteLaptop) }),
                  ("v6 Street 0003", "Apply", new[] { ("vfx/pickles23.avfx", @"street\shared.avfx") }));
        byte[] shared = Booth(Desk(50));
        Put(@"street\shared.avfx", shared);

        DjLaptopFeed.Hide(V6Laptop());

        Assert.Equal(shared, Read(@"street\shared.avfx"));
    }

    [Fact] // [EDGE-v6-laptop-feed-25]
    public void Hide_QuadRemovedByUpdate_DropsEntry()
    {
        StreetMod();
        var target = V6Laptop();
        DjLaptopFeed.Hide(target);
        byte[] noQuad = Effect(new[] { LaptopGame, Desk(33) }, new[] { Model(SmallScreen) }, (1, 0, "keys"));
        Put(@"street\busker.avfx", noQuad);

        var result = DjLaptopFeed.Hide(target);

        Assert.Equal(0, result.Written);
        Assert.Equal(noQuad, Read(@"street\busker.avfx"));
        Assert.False(DjLaptopFeed.HasState(_modName));
        Assert.Empty(Directory.GetFiles(Pristine));
    }
}
