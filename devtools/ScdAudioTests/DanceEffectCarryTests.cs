using System.Text;
using System.Xml.Linq;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Avfx;
using Pickles_Playlist_Editor.Utils.Tmb;
using Xunit;
using F = ScdAudioTests.DanceFixtures;

namespace ScdAudioTests;

// Copying a dance's own effect files from its source mod when it is added to a DJ pack.
public sealed class DanceEffectCarryTests : IDisposable
{
    private const string LoopGame = "chara/human/c0101/animation/a0001/bt_common/emote/dance_loop.pap";
    private const string Pap = "chara/c0101/dance_loop.pap";

    private readonly string _sandbox = Path.Combine(Path.GetTempPath(), "dvc-" + Guid.NewGuid().ToString("N"));
    private string Src => Path.Combine(_sandbox, "Penumbra", "Src");
    private string Dst => Path.Combine(_sandbox, "Penumbra", "Dst");

    public void Dispose()
    {
        try { if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, true); } catch { }
    }

    private static readonly HashSet<string> NoDj = new(StringComparer.OrdinalIgnoreCase);
    private static byte[] B(string s) => Encoding.ASCII.GetBytes(s);

    private static (string, string, byte[]?) E(string game, byte[]? bytes = null, string? rel = null) =>
        (game, rel ?? "fx\\" + game.Replace('/', '\\'), bytes ?? B("data:" + game));

    // A target with one existing dance so its option list is readable.
    private string Target(params (string, string, byte[]?)[] defaultData) =>
        F.WriteMod(Dst, defaultData, ("Dances", "Old", new[] { (LoopGame, "dances\\old\\a.pap", (byte[]?)B("pap")) }));

    private string Target((string, string, byte[]?)[] defaultData, params (string, string, (string, string, byte[]?)[])[] options)
    {
        var all = options.Append(("Dances", "Old", new[] { (LoopGame, "dances\\old\\a.pap", (byte[]?)B("pap")) })).ToArray();
        return F.WriteMod(Dst, defaultData, all);
    }

    /// <summary>A source mod whose dance option holds the .pap plus the given files; extra options alongside.</summary>
    private (DanceSource Source, string PapFull) Source((string Magic, string Path)[] effects,
        (string, string, byte[]?)[]? own = null, (string, string, byte[]?)[]? defaultData = null,
        params (string, string, (string, string, byte[]?)[])[] others)
    {
        byte[] pap = F.SyntheticPap(101, effects);
        var ownFiles = new List<(string, string, byte[]?)> { (LoopGame, Pap, pap) };
        ownFiles.AddRange(own ?? Array.Empty<(string, string, byte[]?)>());
        var options = new[] { ("Dance", "Mine", ownFiles.ToArray()) }.Concat(others).ToArray();
        F.WriteMod(Src, defaultData, options);
        var opt = PenumbraOptions.Read(Src).First(o => o.Name == "Mine");
        string full = Path.Combine(Src, Pap.Replace('/', '\\'));
        return (new DanceSource
        {
            Label = "Mine",
            Slot = "dance",
            LoopByRace = new Dictionary<string, string> { ["c0101"] = full },
            ModRoot = Path.GetFullPath(Src),
            OptionFiles = opt.Files,
        }, full);
    }

    private EffectDiscovery Discover(DanceSource s, string pap, ISet<string>? dj = null) =>
        DanceEffectCarry.Discover(s, new[] { pap }, Dst, dj ?? NoDj);

    private static string[] Carried(EffectDiscovery d) => d.Files.Select(f => f.GamePath).OrderBy(p => p).ToArray();

    // ---- PlanAdd ----

    private AddDancePlan PlanAdd(DanceSource s, string dance = "New One", bool start = false, TmbTrackBundle? bundle = null)
    {
        var group = new DanceGroupRef { ModRoot = Dst, ModName = "Dst", Format = ModFormat.V4, Name = "Dances" };
        return DanceModWrites.PlanAdd(group, Array.Empty<DanceEntry>(), s, new[] { "c0101" }, dance, start,
            bundle ?? new TmbTrackBundle(), NoDj);
    }

    [Fact] // [AC-dance-vfx-carry-1]
    public void PlanAdd_ShippedAsyncEffect_RegisteredInOptionAndNotDropped()
    {
        Target();
        var (s, _) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            others: ("Common", "Fx", new[] { E("vfx/custom/a.avfx", F.Avfx()) }));
        var plan = PlanAdd(s);
        Assert.Equal("dances\\new_one\\vfx\\custom\\a.avfx".Replace("new_one", plan.FolderSlug),
            plan.Files["vfx/custom/a.avfx"]);
        Assert.Single(plan.Carry.Files);
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("removed"));
    }

    [Fact] // [EDGE-dance-vfx-carry-13]
    public void PlanAdd_StartPapEffect_Carried()
    {
        Target();
        var (s, _) = Source(new[] { ("C173", "vfx/custom/loop.avfx") },
            own: new[] { E("vfx/custom/loop.avfx", F.Avfx()), E("vfx/custom/start.avfx", F.Avfx()) });
        string startFull = Path.Combine(Src, "chara", "start.pap");
        File.WriteAllBytes(startFull, F.SyntheticPap(101, ("C173", "vfx/custom/start.avfx")));
        s = new DanceSource
        {
            Label = s.Label, Slot = s.Slot, LoopByRace = s.LoopByRace, ModRoot = s.ModRoot, OptionFiles = s.OptionFiles,
            StartByRace = new Dictionary<string, string> { ["c0101"] = startFull },
        };
        var plan = PlanAdd(s, start: true);
        Assert.Contains("vfx/custom/start.avfx", plan.Carry.Files.Select(f => f.GamePath));
        Assert.True(plan.Files.ContainsKey("vfx/custom/start.avfx"));
    }

    [Fact] // [EDGE-dance-vfx-carry-13]
    public void OwnEffectPaths_ReadsStartPapToo()
    {
        Directory.CreateDirectory(_sandbox);
        string loop = Path.Combine(_sandbox, "l.pap"), start = Path.Combine(_sandbox, "s.pap");
        File.WriteAllBytes(loop, F.SyntheticPap(101, ("C173", "vfx/a.avfx")));
        File.WriteAllBytes(start, F.SyntheticPap(101, ("C012", "vfx/b.avfx")));
        File.WriteAllBytes(Path.Combine(_sandbox, "bad.pap"), B("nope"));
        var paths = DanceEffectCarry.OwnEffectPaths(new[] { loop, start, Path.Combine(_sandbox, "bad.pap") });
        Assert.Equal(new[] { "vfx/a.avfx", "vfx/b.avfx" }, paths);
    }

    [Fact] // [EDGE-dance-vfx-carry-14] [EDGE-dance-vfx-carry-35]
    public void PlanAdd_EffectPathCollidingWithPapKey_PapMappingKept()
    {
        Target();
        var (s, _) = Source(new[] { ("C012", LoopGame), ("C012", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var plan = PlanAdd(s);
        Assert.All(plan.Files.Where(f => f.Key.EndsWith(".pap")), f => Assert.EndsWith(".pap", f.Value));
        Assert.Contains("vfx/custom/a.avfx", plan.Carry.Files.Select(f => f.GamePath));
        Assert.DoesNotContain(plan.Carry.Files, f => f.GamePath.EndsWith(".pap"));
        Assert.Equal(plan.Files.Count - plan.Carry.Files.Count, plan.Files.Count(f => f.Key.EndsWith(".pap")));
    }

    [Fact] // [EDGE-dance-vfx-carry-35]
    public void PlanAdd_TryAddLoser_RemovedFromCarry()
    {
        var file = new CarriedFile("chara/x.pap", "d\\x.pap", "s", 1, new[] { "chara/x.pap" });
        var keep = new CarriedFile("vfx/a.avfx", "d\\a.avfx", "s", 2, new[] { "vfx/a.avfx", "/vfx/a.avfx" });
        var plan = new EffectCarryPlan { Files = new[] { file, keep } }.Without(new HashSet<string> { "chara/x.pap" });
        Assert.Equal(new[] { keep }, plan.Files);
        Assert.DoesNotContain("chara/x.pap", plan.Spellings);
        Assert.Contains("/vfx/a.avfx", plan.Spellings);
    }

    [Fact] // [EDGE-dance-vfx-carry-19]
    public void PlanAdd_CustomC012_CarriedLikeC173()
    {
        Target();
        var (s, _) = Source(new[] { ("C012", "vfx/custom/c.avfx") }, own: new[] { E("vfx/custom/c.avfx", F.Avfx()) });
        var plan = PlanAdd(s);
        Assert.Contains("vfx/custom/c.avfx", plan.Carry.Files.Select(f => f.GamePath));
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("neither this mod nor the source"));
    }

    [Fact] // [AC-dance-vfx-carry-4] [EDGE-dance-vfx-carry-22]
    public void PlanAdd_C012Warnings_SkippedStockAndUnshipped()
    {
        Target();
        var (s, _) = Source(new[] { ("C012", "vfx/custom/loud.avfx"), ("C012", "vfx/common/eff/x.avfx"), ("C012", "vfx/custom/gone.avfx") },
            own: new[] { E("vfx/custom/loud.avfx", F.Avfx(sound: "sound/own.scd")) });
        var plan = PlanAdd(s);
        var neither = plan.Warnings.Where(w => w.Contains("neither this mod nor the source mod ships")).ToList();
        Assert.Single(neither);
        Assert.Contains("vfx/custom/gone.avfx", neither[0]);
        Assert.DoesNotContain("loud", neither[0]);
        Assert.DoesNotContain("vfx/common", neither[0]);
        Assert.Contains(plan.Warnings, w => w.Contains("'vfx/custom/loud.avfx' was not copied because it plays its own sound"));
    }

    [Fact] // regression: a sibling dance's carried effect is not active alongside the new dance
    public void PlanAdd_EffectOnlyInSiblingDance_AsyncClipStillDropped()
    {
        Target(Array.Empty<(string, string, byte[]?)>(),
            ("Dances", "Mine", new[] { E("vfx/custom/x.avfx", F.Avfx(), "dances\\mine\\vfx\\custom\\x.avfx") }));
        var (s, _) = Source(new[] { ("C173", "vfx/custom/x.avfx") });
        var plan = PlanAdd(s);
        Assert.Contains(plan.Warnings, w => w.Contains("removed") && w.Contains("vfx/custom/x.avfx"));
        Assert.Empty(plan.Carry.Files);
    }

    [Fact] // regression
    public void PlanAdd_SourceShipsEffectASiblingMapsDifferently_CarriedNoConflict()
    {
        Target(Array.Empty<(string, string, byte[]?)>(),
            ("Dances", "Mine", new[] { E("vfx/custom/x.avfx", F.Avfx(raw: new[] { "vfx/custom/other.atex" }), "dances\\mine\\x.avfx") }));
        var (s, _) = Source(new[] { ("C173", "vfx/custom/x.avfx") }, own: new[] { E("vfx/custom/x.avfx", F.Avfx()) });
        var plan = PlanAdd(s);
        Assert.Contains("vfx/custom/x.avfx", plan.Carry.Files.Select(f => f.GamePath));
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("from ones already in this mod") || w.Contains("removed"));
    }

    [Fact] // regression: the skip reason must not point at a sibling's copy
    public void PlanAdd_LoudEffectASiblingAlsoMaps_SkippedWithoutOtherCopyWording()
    {
        Target(Array.Empty<(string, string, byte[]?)>(),
            ("Dances", "Mine", new[] { E("vfx/custom/x.avfx", F.Avfx(), "dances\\mine\\x.avfx") }));
        var (s, _) = Source(new[] { ("C173", "vfx/custom/x.avfx") }, own: new[] { E("vfx/custom/x.avfx", F.Avfx(sound: "sound/s.scd")) });
        var plan = PlanAdd(s);
        Assert.Empty(plan.Carry.Files);
        Assert.Contains(plan.Warnings, w => w.Contains("'vfx/custom/x.avfx'") && w.Contains("the dance plays without it"));
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("other copy"));
        Assert.DoesNotContain("vfx/custom/x.avfx", DanceRepair.SuppliedPaths(Dst, "Dances")!);
    }

    [Fact] // regression
    public void Discover_DependencyOnlyInSibling_NotTreatedAsSupplied()
    {
        Target(Array.Empty<(string, string, byte[]?)>(),
            ("Dances", "Mine", new[] { E("vfx/custom/x.avfx", F.Avfx(sound: "sound/s.scd"), "dances\\mine\\x.avfx") }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/x.avfx" })) });
        var mine = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
        Assert.Contains("vfx/custom/a.avfx", Carried(mine));
        Assert.Contains("vfx/custom/x.avfx", mine.UnshippedDependencies);
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap).SkippedRoots);
    }

    [Fact] // regression
    public void SuppliedPaths_ExceptGroup_DropsSiblingsKeepsDefaultAndOtherGroups()
    {
        Target(new[] { E("vfx/custom/always.avfx") },
            ("Dances", "Mine", new[] { E("vfx/custom/sib.avfx") }),
            ("Venue", "On", new[] { E("vfx/custom/venue.avfx") }));
        var all = DanceRepair.SuppliedPaths(Dst)!;
        var mine = DanceRepair.SuppliedPaths(Dst, "Dances")!;
        Assert.Contains("vfx/custom/sib.avfx", all);
        Assert.DoesNotContain("vfx/custom/sib.avfx", mine);
        Assert.Contains("vfx/custom/always.avfx", mine);
        Assert.Contains("vfx/custom/venue.avfx", mine);
    }

    // ---- Discover / Place ----

    [Fact] // [AC-dance-vfx-carry-2]
    public void Discover_FollowsTexAndNestedAvfx_Transitively()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/custom/t/a.atex" }, raw: new[] { "vfx/custom/b.avfx" })),
            E("vfx/custom/b.avfx", F.Avfx(tex: new[] { "vfx/custom/t/b.atex" }, raw: new[] { "vfx/custom/m.mdl" })),
            E("vfx/custom/t/a.atex"), E("vfx/custom/t/b.atex"), E("vfx/custom/m.mdl"),
        });
        Assert.Equal(new[] { "vfx/custom/a.avfx", "vfx/custom/b.avfx", "vfx/custom/m.mdl", "vfx/custom/t/a.atex", "vfx/custom/t/b.atex" },
            Carried(Discover(s, pap)));
    }

    [Fact] // [AC-dance-vfx-carry-2]
    public void AvfxReferences_ReturnsTexChunkAndRawPathStrings()
    {
        var refs = DanceEffectCarry.AvfxReferences(F.Avfx(tex: new[] { "vfx/x/t.atex" }, raw: new[] { "vfx/x/n.avfx" }));
        Assert.Contains("vfx/x/t.atex", refs);
        Assert.Contains("vfx/x/n.avfx", refs);
    }

    [Fact] // [AC-dance-vfx-carry-3]
    public void Discover_StockRoot_NotCarriedEvenIfSourceShipsIt()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/common/eff/x.avfx") }, own: new[] { E("vfx/common/eff/x.avfx", F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Empty(d.NotShipped);
    }

    [Fact] // [AC-dance-vfx-carry-3] [EDGE-dance-vfx-carry-23]
    public void Discover_DjPaths_NeverCarried()
    {
        Target(defaultData: new[] { E("vfx/dj/b.avfx", F.Avfx()) });
        var (s, pap) = Source(new[] { ("C173", "vfx/dj/a.avfx"), ("C173", "vfx/custom/r.avfx") }, own: new[]
        {
            E("vfx/dj/a.avfx", F.Avfx()), E("vfx/dj/b.avfx", F.Avfx()),
            E("vfx/custom/r.avfx", F.Avfx(raw: new[] { "vfx/dj/b.avfx" })),
        });
        var dj = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vfx/dj/a.avfx", "vfx/dj/b.avfx" };
        Assert.Equal(new[] { "vfx/custom/r.avfx" }, Carried(Discover(s, pap, dj)));
    }

    [Fact] // [AC-dance-vfx-carry-4]
    public void Discover_UnshippedRoot_InNotShipped()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/gone.avfx") });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/gone.avfx" }, d.NotShipped);
        Assert.Empty(d.Files);
    }

    [Fact] // [AC-dance-vfx-carry-5] [EDGE-dance-vfx-carry-24]
    public void Discover_DefaultDataSupplied_NotCarried_WarnsOnlyIfDifferent()
    {
        Target(defaultData: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/zz.avfx" })) });
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Contains(d.Warnings, w => w.Contains("always-on copy"));

        Directory.Delete(_sandbox, true);
        Target(defaultData: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Empty(d.Warnings);
    }

    [Fact] // [EDGE-dance-vfx-carry-24]
    public void Discover_DefaultDataSupplied_DependenciesNotWalked()
    {
        Target(defaultData: new[] { E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/custom/t.atex" })) });
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/custom/t.atex" })), E("vfx/custom/t.atex") });
        Assert.Empty(Discover(s, pap).Files);
    }

    [Fact] // [EDGE-dance-vfx-carry-24]
    public void Discover_DefaultDataFileMissing_CarriedWithWarning()
    {
        Target(defaultData: new[] { ("vfx/custom/a.avfx", "fx\\missing.avfx", (byte[]?)null) });
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, Carried(d));
        Assert.Contains(d.Warnings, w => w.Contains("missing"));
    }

    [Fact] // [AC-dance-vfx-carry-5] [EDGE-dance-vfx-carry-11]
    public void Discover_NonDefaultSupplierDifferentBytes_CarriedWithSelectedCopyWarning()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/q/q.avfx" })) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, Carried(d));
        Assert.Contains(d.Warnings, w => w.Contains("own copy while it is selected"));
    }

    [Fact] // [EDGE-dance-vfx-carry-11]
    public void Discover_NonDefaultSupplierMissingOrOutside_CountsAsConflict()
    {
        Target(Array.Empty<(string, string, byte[]?)>(),
            ("Other", "Opt", new[] { ("vfx/custom/a.avfx", "fx\\nothere.avfx", (byte[]?)null), ("vfx/custom/b.avfx", "..\\Src\\x.avfx", (byte[]?)null) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx"), ("C173", "vfx/custom/b.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx()), E("vfx/custom/b.avfx", F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Equal(2, d.Conflicts.Count);
    }

    [Fact] // [EDGE-dance-vfx-carry-12]
    public void Discover_NonDefaultSupplierIdenticalBytes_CarriedSilently()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/a.avfx", F.Avfx()) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Single(d.Files);
        Assert.Empty(d.Warnings);
    }

    [Fact] // [EDGE-dance-vfx-carry-29]
    public void Discover_SameSizeAtexDifferentContent_NotAConflict()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/t.atex", B("AAAA")) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
            { E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/custom/t.atex" })), E("vfx/custom/t.atex", B("BBBB")) });
        var d = Discover(s, pap);
        Assert.Contains("vfx/custom/t.atex", Carried(d));
        Assert.Empty(d.Conflicts);
    }

    [Fact] // [AC-dance-vfx-carry-8] [EDGE-dance-vfx-carry-5]
    public void Discover_SourceRelativeEscapingRoot_NeverRead()
    {
        Target();
        string outside = Path.Combine(_sandbox, "Penumbra", "outside", "a.avfx");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllBytes(outside, F.Avfx());
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { ("vfx/custom/a.avfx", "..\\outside\\a.avfx", (byte[]?)null) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Contains("vfx/custom/a.avfx", d.NotShipped);
        Assert.Contains(d.Warnings, w => w.Contains("outside its own folder"));
    }

    [Fact] // [EDGE-dance-vfx-carry-6]
    public void Discover_GamePathClimbingOutOrWithColon_SkippedWithWarning()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/../../evil.avfx"), ("C173", "vfx/c:x.avfx") },
            own: new[] { ("vfx/../../evil.avfx", "fx\\e.avfx", (byte[]?)F.Avfx()), ("vfx/c:x.avfx", "fx\\c.avfx", (byte[]?)F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Equal(2, d.Warnings.Count(w => w.Contains("not a safe file name")));
    }

    [Fact] // [EDGE-dance-vfx-carry-7]
    public void Discover_SourceFileMissingOnDisk_NotShipped()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { ("vfx/custom/a.avfx", "fx\\a.avfx", (byte[]?)null) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Contains("vfx/custom/a.avfx", d.NotShipped);
    }

    [Fact] // [EDGE-dance-vfx-carry-8]
    public void Discover_AvfxCycle_EachCarriedOnce()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/b.avfx" })),
            E("vfx/custom/b.avfx", F.Avfx(raw: new[] { "vfx/custom/a.avfx" })),
        });
        Assert.Equal(new[] { "vfx/custom/a.avfx", "vfx/custom/b.avfx" }, Carried(Discover(s, pap)));
    }

    [Fact] // [EDGE-dance-vfx-carry-9]
    public void Discover_CapCountsShippedOnly_TruncatedNodeRejectsReachingRoots()
    {
        // Shipped files fit the cap; unshipped references push the total past it and must not count.
        Target();
        int fits = DanceEffectCarry.MaxFiles - 6;
        var tex = Enumerable.Range(0, fits).Select(i => $"vfx/custom/t/{i}.atex").ToArray();
        var unshipped = Enumerable.Range(0, 20).Select(i => $"vfx/custom/u/{i}.atex");
        var own = new List<(string, string, byte[]?)> { E("vfx/custom/a.avfx", F.Avfx(tex: unshipped.Concat(tex))) };
        own.AddRange(tex.Select(t => E(t)));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: own.ToArray());
        var d = Discover(s, pap);
        Assert.Contains("vfx/custom/a.avfx", Carried(d));
        Assert.DoesNotContain(d.Warnings, w => w.Contains("more than"));

        // Past the cap: the root reaching a truncated node is skipped, a small root is not.
        Directory.Delete(_sandbox, true);
        Target();
        tex = Enumerable.Range(0, DanceEffectCarry.MaxFiles + 5).Select(i => $"vfx/custom/t/{i}.atex").ToArray();
        own = new List<(string, string, byte[]?)>
        {
            E("vfx/custom/small.avfx", F.Avfx(tex: new[] { "vfx/custom/t/0.atex" })),
            E("vfx/custom/big.avfx", F.Avfx(tex: tex)),
        };
        own.AddRange(tex.Select(t => E(t)));
        (s, pap) = Source(new[] { ("C173", "vfx/custom/small.avfx"), ("C173", "vfx/custom/big.avfx") }, own: own.ToArray());
        d = Discover(s, pap);
        Assert.Contains("vfx/custom/big.avfx", d.SkippedRoots);
        Assert.Contains("vfx/custom/small.avfx", Carried(d));
        Assert.Contains(d.Warnings, w => w.Contains($"more than {DanceEffectCarry.MaxFiles}"));
    }

    [Fact] // [EDGE-dance-vfx-carry-31]
    public void Discover_UnshippedAvfxDepSuppliedByTargetOption_CheckedForSound()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/x.avfx", F.Avfx(sound: "sound/bpmloop.scd")) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/x.avfx" })) });
        var d = Discover(s, pap);
        Assert.Contains("vfx/custom/a.avfx", d.SkippedRoots);
        Assert.DoesNotContain("vfx/custom/x.avfx", d.UnshippedDependencies);

        // Listed by the source but missing on disk: the target's copy is still checked.
        Directory.Delete(_sandbox, true);
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/x.avfx", F.Avfx(sound: "sound/bpmloop.scd")) }));
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
            { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/x.avfx" })), ("vfx/custom/x.avfx", "fx\\gone.avfx", (byte[]?)null) });
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap).SkippedRoots);

        // A clean target copy doesn't block it; any sound-requesting supplier does.
        Directory.Delete(_sandbox, true);
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/x.avfx", F.Avfx()) }));
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/x.avfx" })) });
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, Carried(Discover(s, pap)));

        Directory.Delete(_sandbox, true);
        Target(Array.Empty<(string, string, byte[]?)>(),
            ("Other", "Opt", new[] { E("vfx/custom/x.avfx", F.Avfx(), "fx\\clean.avfx") }),
            ("Other", "Opt2", new[] { E("vfx/custom/x.avfx", F.Avfx(sound: "sound/s.scd"), "fx\\loud.avfx") }));
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/x.avfx" })) });
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap).SkippedRoots);
    }

    [Fact] // [EDGE-dance-vfx-carry-6]
    public void Place_TwoSpellingsOfOneFile_NeitherCarried()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx"), ("C173", "vfx/./custom/a.avfx"), ("C173", "vfx/custom/ok.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(), "fx\\1.avfx"), E("vfx/./custom/a.avfx", F.Avfx(), "fx\\2.avfx"), E("vfx/custom/ok.avfx", F.Avfx()) });
        var plan = DanceEffectCarry.Place(Discover(s, pap), Dst, "d");
        Assert.Equal(new[] { "vfx/custom/ok.avfx" }, plan.Files.Select(f => f.GamePath));
        Assert.DoesNotContain("vfx/custom/a.avfx", plan.Spellings);
        Assert.Contains(plan.Warnings, w => w.Contains("spelled two ways"));
    }

    [Fact] // [EDGE-dance-vfx-carry-6]
    public void Discover_DeviceNameSegment_NotCarried()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/aux/a.avfx") }, own: new[] { ("vfx/aux/a.avfx", "fx\\a.avfx", (byte[]?)F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Contains(d.Warnings, w => w.Contains("not a safe file name"));
    }

    [Fact] // [EDGE-dance-vfx-carry-10]
    public void AvfxReferences_UnparseableBytes_RawScanOnly_NoThrow()
    {
        var bytes = new byte[] { 1, 2, 3 }.Concat(B("junk vfx/raw/a.atex\0zz")).ToArray();
        Assert.Contains("vfx/raw/a.atex", DanceEffectCarry.AvfxReferences(bytes));
        Assert.Empty(DanceEffectCarry.AvfxReferences(Array.Empty<byte>()));
    }

    [Fact] // [EDGE-dance-vfx-carry-10]
    public void Discover_UnparseableAvfx_StillCarried()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", B("not an avfx\0")) });
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, Carried(Discover(s, pap)));
    }

    [Fact] // [EDGE-dance-vfx-carry-15] [EDGE-dance-vfx-strip-sound-22]
    public void Discover_SourceIsTarget_NoConflictWarning()
    {
        byte[] pap = F.SyntheticPap(101, ("C173", "vfx/custom/a.avfx"));
        F.WriteMod(Dst, null, ("Dances", "Mine", new[] { (LoopGame, Pap, (byte[]?)pap), E("vfx/custom/a.avfx", F.Avfx()) }));
        var opt = PenumbraOptions.Read(Dst).First();
        var s = new DanceSource { ModRoot = Dst, OptionFiles = opt.Files };
        var d = DanceEffectCarry.Discover(s, new[] { Path.Combine(Dst, Pap) }, Dst, NoDj);
        Assert.Single(d.Files);
        Assert.Empty(d.Warnings);
    }

    [Fact] // [EDGE-dance-vfx-carry-17]
    public void Discover_CaseInsensitiveMatch()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "VFX/Custom/A.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        Assert.Single(Discover(s, pap).Files);
    }

    [Fact] // [EDGE-dance-vfx-carry-18]
    public void Discover_UnshippedDependency_ListedNotBlocking()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/custom/gone.atex" })) });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, Carried(d));
        Assert.Equal(new[] { "vfx/custom/gone.atex" }, d.UnshippedDependencies);
    }

    [Fact] // [EDGE-dance-vfx-carry-20]
    public void Discover_StockDependency_NotCarriedNotListed()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
            { E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/common/texture/x.atex" })), E("vfx/common/texture/x.atex") });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, Carried(d));
        Assert.Empty(d.UnshippedDependencies);
    }

    [Fact] // [EDGE-dance-vfx-carry-1]
    public void Discover_FindsEffectInDefaultData_AndInCombiningContainer()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/d.avfx"), ("C173", "vfx/custom/c.avfx") },
            defaultData: new[] { E("vfx/custom/d.avfx", F.Avfx()) });
        // Add a Combining container to the source's meta.json.
        var meta = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(Src, "meta.json")));
        string rel = "fx\\c.avfx";
        File.WriteAllBytes(Path.Combine(Src, rel), F.Avfx());
        ((Newtonsoft.Json.Linq.JArray)meta["Groups"]!).Add(new Newtonsoft.Json.Linq.JObject
        {
            ["Name"] = "Combo", ["Type"] = "Combining",
            ["Options"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["Name"] = "T" }),
            ["Containers"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject(),
                new Newtonsoft.Json.Linq.JObject { ["Files"] = new Newtonsoft.Json.Linq.JObject { ["vfx/custom/c.avfx"] = rel } }),
        });
        File.WriteAllText(Path.Combine(Src, "meta.json"), meta.ToString());
        Assert.Equal(new[] { "vfx/custom/c.avfx", "vfx/custom/d.avfx" }, Carried(Discover(s, pap)));
    }

    [Fact] // [EDGE-dance-vfx-carry-2]
    public void Discover_PrefersOwnOption_ThenDefaultData_ThenManifestOrder()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx"), ("C173", "vfx/custom/b.avfx"), ("C173", "vfx/custom/c.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(), "own\\a.avfx") },
            defaultData: new[] { E("vfx/custom/a.avfx", F.Avfx(), "def\\a.avfx"), E("vfx/custom/b.avfx", F.Avfx(), "def\\b.avfx") },
            ("G1", "O1", new[] { E("vfx/custom/b.avfx", F.Avfx(), "g1\\b.avfx"), E("vfx/custom/c.avfx", F.Avfx(), "g1\\c.avfx") }),
            ("G2", "O2", new[] { E("vfx/custom/c.avfx", F.Avfx(), "g2\\c.avfx") }));
        var d = Discover(s, pap).Files.ToDictionary(f => f.GamePath, f => f.SourceFull);
        Assert.EndsWith("own\\a.avfx", d["vfx/custom/a.avfx"]);
        Assert.EndsWith("def\\b.avfx", d["vfx/custom/b.avfx"]);
        Assert.EndsWith("g1\\c.avfx", d["vfx/custom/c.avfx"]);
    }

    [Fact] // [EDGE-dance-vfx-carry-4]
    public void Discover_SourceManifestUnreadable_UsesOptionFiles()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        File.WriteAllText(Path.Combine(Src, "meta.json"), "{ broken");
        Assert.Single(Discover(s, pap).Files);
    }

    [Fact] // [EDGE-dance-vfx-carry-32]
    public void Discover_TargetOptionsEmpty_ReturnsNone()
    {
        Directory.CreateDirectory(Dst);
        File.WriteAllText(Path.Combine(Dst, "meta.json"), "{ broken");
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        Assert.Same(EffectDiscovery.None, Discover(s, pap));
    }

    [Fact] // [EDGE-dance-vfx-carry-28]
    public void Discover_TargetSuppliedUnshippedRoot_NotInNotShipped()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/a.avfx", F.Avfx()) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") });
        Assert.Empty(Discover(s, pap).NotShipped);
    }

    // ---- sound ----

    [Fact] // [AC-dance-vfx-carry-10] [AC-dance-vfx-strip-sound-4] [EDGE-dance-vfx-strip-sound-3]
    public void Discover_AvfxWithSdNm_RootSkippedWithSoundWarning()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(sound: "sound/own/song.scd")) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, d.SkippedRoots);
        Assert.Contains(d.Warnings, w => w.Contains("plays its own sound") && w.Contains("plays without it"));
    }

    [Fact] // [AC-dance-vfx-carry-10]
    public void RequestedSounds_FindsEverySdNmPath()
    {
        var bytes = F.Avfx(sound: "sound/a/one.scd").Concat(F.Avfx(sound: "sound/bpmloop.scd")).ToArray();
        Assert.Equal(new[] { "sound/a/one.scd", "sound/bpmloop.scd" }, AvfxSoundPath.RequestedSounds(bytes));
        Assert.Empty(AvfxSoundPath.RequestedSounds(F.Avfx(tex: new[] { "vfx/a.atex" })));
    }

    [Fact] // regression
    public void FindReferences_UnchangedAfterRefactor()
    {
        var bytes = F.Avfx(sound: "sound/bpmloop.scd");
        var refs = AvfxSoundPath.FindReferences(bytes, "sound/bpmloop.scd");
        Assert.Single(refs);
        Assert.Equal("sound/bpmloop.scd", Encoding.ASCII.GetString(bytes, refs[0].PathOffset, refs[0].PathLength));
        Assert.Empty(AvfxSoundPath.FindReferences(bytes, "sound/other.scd"));
        Assert.Empty(AvfxSoundPath.FindReferences(bytes, ""));
    }

    [Fact] // [EDGE-dance-vfx-carry-22]
    public void Discover_NestedAvfxRequestsSound_WholeRootSkipped()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/n.avfx" })),
            E("vfx/custom/n.avfx", F.Avfx(sound: "sound/x.scd")),
        });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Contains("vfx/custom/a.avfx", d.SkippedRoots);
    }

    [Fact] // [EDGE-dance-vfx-carry-22]
    public void Discover_RawScdString_CountsAsSound()
    {
        Assert.True(DanceEffectCarry.RequestsSound(F.Avfx(raw: new[] { "sound/custom/x.scd" })));
        Assert.False(DanceEffectCarry.RequestsSound(F.Avfx(tex: new[] { "vfx/a.atex" })));
    }

    [Fact] // [EDGE-dance-vfx-carry-30]
    public void Discover_TwoRootsShareSoundDependency_BothSkipped()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx"), ("C173", "vfx/custom/b.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/x.avfx" })),
            E("vfx/custom/b.avfx", F.Avfx(raw: new[] { "vfx/custom/x.avfx" })),
            E("vfx/custom/x.avfx", F.Avfx(sound: "sound/s.scd")),
        });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Equal(new[] { "vfx/custom/a.avfx", "vfx/custom/b.avfx" }, d.SkippedRoots.OrderBy(p => p));
    }

    [Fact] // [EDGE-dance-vfx-carry-36]
    public void Discover_SharedNodeReachedByAcceptedRoot_Carried()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx"), ("C173", "vfx/custom/b.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/custom/t.atex" })),
            E("vfx/custom/b.avfx", F.Avfx(tex: new[] { "vfx/custom/t.atex" }, sound: "sound/s.scd")),
            E("vfx/custom/t.atex"),
        });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/a.avfx", "vfx/custom/t.atex" }, Carried(d));
        Assert.Equal(new[] { "vfx/custom/b.avfx" }, d.SkippedRoots);
    }

    [Fact] // [EDGE-dance-vfx-carry-31]
    public void Discover_NonCarriedDjOrDefaultDataAvfxRequestingSound_RejectsRoot()
    {
        // Target's always-on copy requests a sound.
        Target(defaultData: new[] { E("vfx/custom/def.avfx", F.Avfx(sound: "sound/bpmloop.scd")) });
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/def.avfx" })) });
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap).SkippedRoots);

        // DJ path the target can't produce.
        Directory.Delete(_sandbox, true);
        Target();
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/dj/x.avfx" })) });
        var dj = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vfx/dj/x.avfx" };
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap, dj).SkippedRoots);

        // Stock is exempt.
        Directory.Delete(_sandbox, true);
        Target();
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/common/eff/x.avfx" })) });
        Assert.Equal(new[] { "vfx/custom/a.avfx" }, Carried(Discover(s, pap)));
    }

    [Fact] // [EDGE-dance-vfx-carry-33]
    public void Discover_SkippedRootSuppliedElsewhere_UsesOtherCopyWording()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "Opt", new[] { E("vfx/custom/a.avfx", F.Avfx()) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(sound: "sound/s.scd")) });
        var d = Discover(s, pap);
        Assert.Contains(d.Warnings, w => w.Contains("this mod's other copy is used"));
        Assert.DoesNotContain(d.Warnings, w => w.Contains("removed") || w.Contains("plays without it"));
    }

    [Fact] // [EDGE-dance-vfx-carry-25]
    public void Discover_OversizeAvfx_RootSkippedWithWarning()
    {
        Target();
        var big = new byte[DanceEffectCarry.MaxAvfxBytes + 1];
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", big) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Contains(d.Warnings, w => w.Contains("larger than"));
    }

    // ---- Place / WithCarried / cache ----

    [Fact] // [AC-dance-vfx-carry-7]
    public void Place_AllTargetsUnderDanceFolder()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.Avfx(tex: new[] { "vfx/custom/t.atex" })), E("vfx/custom/t.atex") });
        var plan = DanceEffectCarry.Place(Discover(s, pap), Dst, "dances\\x");
        Assert.All(plan.Files, f => Assert.StartsWith("dances\\x\\vfx\\custom\\", f.TargetRelative));
    }

    [Fact] // [EDGE-dance-vfx-carry-26]
    public void Place_DifferentDanceFolders_SameDiscovery()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var d = Discover(s, pap);
        Assert.Equal("dances\\one\\vfx\\custom\\a.avfx", DanceEffectCarry.Place(d, Dst, "dances\\one").Files[0].TargetRelative);
        Assert.Equal("dances\\two\\vfx\\custom\\a.avfx", DanceEffectCarry.Place(d, Dst, "dances\\two").Files[0].TargetRelative);
    }

    [Fact] // [EDGE-dance-vfx-carry-3]
    public void WithCarried_NullStaysNull()
    {
        Assert.Null(DanceEffectCarry.WithCarried(null, EffectCarryPlan.None));
    }

    [Fact] // [EDGE-dance-vfx-carry-27]
    public void WithCarried_AddsRawAndNormalisedSpellings_OrdinalIgnoreCase()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "/VFX\\custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var plan = DanceEffectCarry.Place(Discover(s, pap), Dst, "d");
        var set = DanceEffectCarry.WithCarried(new HashSet<string> { "x" }, plan)!;
        Assert.Contains("/VFX\\custom/a.avfx", set);
        Assert.Contains("vfx/custom/a.avfx", set);
        Assert.Contains("VFX/CUSTOM/A.AVFX", set);
        Assert.Contains("x", set);
    }

    [Fact] // [EDGE-dance-vfx-carry-26]
    public void EffectCarryCache_SameKeyComputesOnce_NewKeyRecomputes()
    {
        var cache = new EffectCarryCache();
        int calls = 0;
        EffectDiscovery Make() { calls++; return new EffectDiscovery(); }
        var first = cache.GetOrAdd("k", Make);
        Assert.Same(first, cache.GetOrAdd("k", Make));
        Assert.Equal(1, calls);
        cache.GetOrAdd("k2", Make);
        Assert.Equal(2, calls);
    }

    [Fact] // [EDGE-dance-vfx-carry-26]
    public void CacheKey_ChangesWithDanceGroupSourcePapsAndManifestStamp()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") });
        string k = DanceEffectCarry.CacheKey(Src, new[] { pap }, null, Dst, NoDj);
        Assert.Equal(k, DanceEffectCarry.CacheKey(Src, new[] { pap }, null, Dst, NoDj));
        Assert.NotEqual(k, DanceEffectCarry.CacheKey(Src, new[] { pap }, "Dances", Dst, NoDj));
        Assert.NotEqual(k, DanceEffectCarry.CacheKey(Src, new[] { pap, pap + "2" }, null, Dst, NoDj));
        File.SetLastWriteTimeUtc(Path.Combine(Dst, "meta.json"), DateTime.UtcNow.AddMinutes(5));
        Assert.NotEqual(k, DanceEffectCarry.CacheKey(Src, new[] { pap }, null, Dst, NoDj));
    }

    [Fact] // [EDGE-dance-vfx-carry-26]
    public void CacheKey_ChangesWithSourceOption()
    {
        Directory.CreateDirectory(Src);
        var a = new Dictionary<string, string> { ["vfx/a.avfx"] = "one\\a.avfx" };
        var b = new Dictionary<string, string> { ["vfx/a.avfx"] = "two\\a.avfx" };
        Assert.NotEqual(DanceEffectCarry.CacheKey(Src, new[] { "p" }, null, Dst, NoDj, a),
            DanceEffectCarry.CacheKey(Src, new[] { "p" }, null, Dst, NoDj, b));
    }

    [Fact] // [EDGE-dance-vfx-carry-26]
    public void CacheKey_ChangesWithDjPaths()
    {
        Directory.CreateDirectory(Src);
        string k = DanceEffectCarry.CacheKey(Src, new[] { "p" }, null, Dst, NoDj);
        Assert.NotEqual(k, DanceEffectCarry.CacheKey(Src, new[] { "p" }, null, Dst,
            new HashSet<string> { "vfx/dj/a.avfx" }));
    }

    // ---- CopyCarriedEffects ----

    private (EffectCarryPlan Plan, string DanceFolderFull, string Backup) CopyFixture(byte[]? avfx = null)
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", avfx ?? F.Avfx()) });
        var plan = DanceEffectCarry.Place(Discover(s, pap), Dst, "dances\\new");
        return (plan, Path.Combine(Dst, "dances", "new"), Path.Combine(_sandbox, "backup"));
    }

    [Fact] // [AC-dance-vfx-carry-1] [AC-dance-vfx-strip-sound-7]
    public void CopyCarriedEffects_WritesSourceBytesInsideDanceFolder()
    {
        var (plan, folder, backup) = CopyFixture();
        int next = DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 3);
        Assert.Equal(4, next);
        Assert.Equal(File.ReadAllBytes(plan.Files[0].SourceFull), File.ReadAllBytes(Path.Combine(folder, "vfx", "custom", "a.avfx")));
    }

    [Fact] // [AC-dance-vfx-carry-7]
    public void CopyCarriedEffects_WritesBackupCopyOfEachFile()
    {
        var (plan, folder, backup) = CopyFixture();
        DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0);
        Assert.Equal(File.ReadAllBytes(plan.Files[0].SourceFull), File.ReadAllBytes(Path.Combine(backup, "00.a.avfx")));
    }

    [Fact] // [AC-dance-vfx-carry-8]
    public void CopyCarriedEffects_RefusesTargetOutsideDanceFolder()
    {
        var (plan, folder, backup) = CopyFixture();
        var bad = new EffectCarryPlan { SourceModRoot = plan.SourceModRoot,
            Files = new[] { plan.Files[0] with { TargetRelative = "elsewhere\\a.avfx" } } };
        Assert.Throws<InvalidOperationException>(() => DanceModWrites.CopyCarriedEffects(bad, Dst, folder, backup, 0));
        Assert.False(File.Exists(Path.Combine(Dst, "elsewhere", "a.avfx")));
    }

    [Fact] // [AC-dance-vfx-carry-8]
    public void CopyCarriedEffects_RefusesSourceOutsideSourceRoot()
    {
        var (plan, folder, backup) = CopyFixture();
        string outside = Path.Combine(_sandbox, "o.avfx");
        File.WriteAllBytes(outside, F.Avfx());
        var bad = new EffectCarryPlan { SourceModRoot = plan.SourceModRoot,
            Files = new[] { plan.Files[0] with { SourceFull = outside } } };
        Assert.Throws<InvalidOperationException>(() => DanceModWrites.CopyCarriedEffects(bad, Dst, folder, backup, 0));
    }

    [Fact] // [EDGE-dance-vfx-carry-16]
    public void CopyCarriedEffects_MissingSourceOrExistingTarget_Throws()
    {
        var (plan, folder, backup) = CopyFixture();
        string target = Path.Combine(folder, "vfx", "custom", "a.avfx");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "already");
        Assert.Throws<InvalidOperationException>(() => DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0));
        File.Delete(target);
        File.Delete(plan.Files[0].SourceFull);
        Assert.ThrowsAny<IOException>(() => DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0));
    }

    [Fact] // [EDGE-dance-vfx-carry-34] [AC-dance-vfx-strip-sound-8] [EDGE-dance-vfx-strip-sound-13]
    public void CopyCarriedEffects_AvfxNowRequestsSound_Throws()
    {
        var (plan, folder, backup) = CopyFixture();
        File.WriteAllBytes(plan.Files[0].SourceFull, F.Avfx(sound: "sound/x.scd"));
        Assert.Throws<InvalidOperationException>(() => DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0));
        Assert.False(File.Exists(Path.Combine(folder, "vfx", "custom", "a.avfx")));
    }

    // ---- carried with sounds stripped ----

    private const string Flame = "vfx/ocn/flamedance.avfx";

    [Fact] // [AC-dance-vfx-strip-sound-1]
    public void PlanAdd_LoudStrippableC173_CarriedAndClipKept()
    {
        Target();
        var (s, _) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        var plan = PlanAdd(s);
        Assert.Contains(Flame, plan.Files.Keys);
        Assert.True(Assert.Single(plan.Carry.Files).SoundStripped);
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("removed") || w.Contains("plays its own sound"));
        Assert.Empty(plan.Carry.SkippedRoots);
    }

    [Fact] // [AC-dance-vfx-strip-sound-1]
    public void Discover_LoudStrippableRoot_CarriedNotSkipped()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        var d = Discover(s, pap);
        Assert.Equal(new[] { Flame }, Carried(d));
        Assert.Empty(d.SkippedRoots);
        Assert.True(d.Files[0].SoundStripped);
    }

    [Fact] // [AC-dance-vfx-strip-sound-3] [EDGE-dance-vfx-strip-sound-11]
    public void Discover_StrippedFile_BytesIsStrippedLength()
    {
        Target();
        byte[] loud = F.LoudAvfx();
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, loud) });
        var d = Discover(s, pap);
        long expected = AvfxSoundStrip.Strip(loud)!.Length;
        Assert.True(expected < loud.Length);
        Assert.Equal(expected, d.Files[0].Bytes);
        Assert.Equal(expected, DanceEffectCarry.Place(d, Dst, "d").Bytes);
    }

    [Fact] // [AC-dance-vfx-strip-sound-3]
    public void Place_StrippedFile_WarnsCopiedWithoutSound()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        var plan = DanceEffectCarry.Place(Discover(s, pap), Dst, "d");
        Assert.Contains(plan.Warnings, w => w == $"'{Flame}' is copied without its own sound.");
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-15]
    public void Place_StrippedWarning_OneVsManyWording()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/a/one.avfx"), ("C173", "vfx/a/two.avfx") },
            own: new[] { E("vfx/a/one.avfx", F.LoudAvfx()), E("vfx/a/two.avfx", F.LoudAvfx("sound/x/two.scd")) });
        var warnings = DanceEffectCarry.Place(Discover(s, pap), Dst, "d").Warnings;
        var w = Assert.Single(warnings, x => x.Contains("without their own sounds") || x.Contains("without its own sound"));
        Assert.StartsWith("2 effect files are copied without their own sounds", w);
        Assert.Contains("(for example ", w);
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-15]
    public void Place_StrippedFileDroppedForTwoSpellings_NotReportedAsCopied()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx"), ("C173", "vfx/./custom/a.avfx") },
            own: new[] { E("vfx/custom/a.avfx", F.LoudAvfx(), "fx\\1.avfx"), E("vfx/./custom/a.avfx", F.LoudAvfx(), "fx\\2.avfx") });
        var plan = DanceEffectCarry.Place(Discover(s, pap), Dst, "d");
        Assert.Empty(plan.Files);
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("without its own sound") || w.Contains("without their own sounds"));
    }

    [Fact] // [AC-dance-vfx-strip-sound-4] [EDGE-dance-vfx-strip-sound-2]
    public void Discover_SdNmWithoutSdNo_SkippedWithSoundWarning()
    {
        Target();
        byte[] bad = F.Avfx(emitters: new[] { F.Emitter("sound/x.scd", soundNo: null) });
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, bad) });
        var d = Discover(s, pap);
        Assert.Equal(new[] { Flame }, d.SkippedRoots);
        Assert.Contains(d.Warnings, w => w.Contains("plays its own sound") && w.Contains("plays without it"));
    }

    [Fact] // [AC-dance-vfx-strip-sound-5] [EDGE-dance-vfx-strip-sound-8]
    public void Discover_TargetSuppliedStrippableLoudAvfx_StillRejectsRoot_NotRewritten()
    {
        byte[] loud = F.LoudAvfx();
        var dep = new[] { "vfx/custom/dep.avfx" };

        // DefaultData.
        Target(new[] { E("vfx/custom/dep.avfx", loud) });
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: dep)) });
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap).SkippedRoots);
        Assert.Equal(loud, File.ReadAllBytes(Path.Combine(Dst, "fx", "vfx", "custom", "dep.avfx")));

        // DJ path.
        Directory.Delete(_sandbox, true);
        Target(new[] { E("vfx/dj/x.avfx", loud) });
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/dj/x.avfx" })) });
        var dj = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vfx/dj/x.avfx" };
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap, dj).SkippedRoots);

        // Another option, for a path the source doesn't ship.
        Directory.Delete(_sandbox, true);
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E("vfx/custom/dep.avfx", loud) }));
        (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx(raw: dep)) });
        Assert.Contains("vfx/custom/a.avfx", Discover(s, pap).SkippedRoots);
        Assert.Equal(loud, File.ReadAllBytes(Path.Combine(Dst, "fx", "vfx", "custom", "dep.avfx")));
    }

    [Fact] // [AC-dance-vfx-strip-sound-6] [EDGE-dance-vfx-strip-sound-9]
    public void Discover_ConflictUsesStrippedBytes()
    {
        byte[] loud = F.LoudAvfx();
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E(Flame, AvfxSoundStrip.Strip(loud)) }));
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, loud) });
        var d = Discover(s, pap);
        Assert.Equal(new[] { Flame }, Carried(d));
        Assert.Empty(d.Conflicts);

        Directory.Delete(_sandbox, true);
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E(Flame, F.Avfx(tex: new[] { "vfx/t/other.atex" })) }));
        (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, loud) });
        d = Discover(s, pap);
        Assert.Equal(new[] { Flame }, d.Conflicts);
        Assert.Contains(d.Warnings, w => w.Contains("from ones already in this mod"));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-10]
    public void Discover_DefaultDataEqualsStripped_NoDiffersWarning()
    {
        byte[] loud = F.LoudAvfx();
        Target(new[] { E(Flame, AvfxSoundStrip.Strip(loud)) });
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, loud) });
        var d = Discover(s, pap);
        Assert.Empty(d.Files);
        Assert.Empty(d.SkippedRoots);
        Assert.DoesNotContain(d.Warnings, w => w.Contains("always-on copy"));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-10]
    public void Discover_DefaultDataIdenticalLoudBytes_NoDiffersWarning()
    {
        byte[] loud = F.LoudAvfx();
        Target(new[] { E(Flame, loud) });
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, loud) });
        Assert.DoesNotContain(Discover(s, pap).Warnings, w => w.Contains("always-on copy"));
    }

    [Fact] // regression: singular verb
    public void Discover_OneConflict_SingularWording()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E(Flame, F.Avfx(tex: new[] { "vfx/t/o.atex" })) }));
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.Avfx()) });
        Assert.Contains(Discover(s, pap).Warnings, w => w.StartsWith("1 effect file this dance brings differs from"));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-6]
    public void Discover_NestedStrippableLoudDependency_BothCarried_DependencyStripped()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/b.avfx" })), E("vfx/custom/b.avfx", F.LoudAvfx()),
        });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/a.avfx", "vfx/custom/b.avfx" }, Carried(d));
        Assert.True(d.Files.Single(f => f.GamePath == "vfx/custom/b.avfx").SoundStripped);
        Assert.False(d.Files.Single(f => f.GamePath == "vfx/custom/a.avfx").SoundStripped);
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-7]
    public void Discover_StrippedScdNotCarriedNorListedUnshipped()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", Flame) },
            own: new[] { E(Flame, F.LoudAvfx()), E("sound/ocn/firedance.scd") });
        var d = Discover(s, pap);
        Assert.Equal(new[] { Flame }, Carried(d));
        Assert.DoesNotContain("sound/ocn/firedance.scd", d.UnshippedDependencies);
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-17]
    public void Discover_TwoRootsShareStrippableLoudDependency_BothCarried()
    {
        Target();
        var dep = new[] { "vfx/custom/b.avfx" };
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx"), ("C173", "vfx/custom/c.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(raw: dep)), E("vfx/custom/c.avfx", F.Avfx(raw: dep)), E("vfx/custom/b.avfx", F.LoudAvfx()),
        });
        var d = Discover(s, pap);
        Assert.Equal(new[] { "vfx/custom/a.avfx", "vfx/custom/b.avfx", "vfx/custom/c.avfx" }, Carried(d));
        Assert.Single(d.Files, f => f.SoundStripped);
    }

    [Fact] // [AC-dance-vfx-strip-sound-9] [EDGE-dance-vfx-strip-sound-18]
    public void Discover_OtherOptionLoudCopy_CarriedWithWarning_CleanAndLoudSource()
    {
        foreach (bool loudSource in new[] { false, true })
        {
            if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, true);
            Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E(Flame, F.LoudAvfx("sound/venue/x.scd")) }));
            var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, loudSource ? F.LoudAvfx() : F.Avfx()) });
            var d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
            Assert.Equal(new[] { Flame }, Carried(d));
            Assert.Equal(loudSource, d.Files[0].SoundStripped);
            Assert.Empty(d.SkippedRoots);
            Assert.Contains(d.Warnings, w => w == $"'{Flame}' also has a copy in another option of this mod that plays its own " +
                "sound; while both are on, whichever option takes priority is the one that plays.");
            Assert.Empty(d.Conflicts);
            Assert.DoesNotContain(d.Warnings, w => w.Contains("from ones already in this mod"));
        }
    }

    [Fact] // [AC-dance-vfx-strip-sound-9] [EDGE-dance-vfx-strip-sound-18]
    public void PlanAdd_OtherOptionLoudCopy_CarriedWithWarning()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E(Flame, F.LoudAvfx("sound/venue/x.scd")) }));
        var (s, _) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        var plan = PlanAdd(s);
        Assert.Contains(Flame, plan.Carry.Files.Select(f => f.GamePath));
        Assert.Contains(plan.Warnings, w => w.Contains("also has a copy in another option"));
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("removed") || w.Contains("was not copied"));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-18]
    public void Discover_OtherOptionLoudCopyOfDependency_CarriedWithWarning()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E("vfx/custom/b.avfx", F.LoudAvfx()) }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[]
        {
            E("vfx/custom/a.avfx", F.Avfx(raw: new[] { "vfx/custom/b.avfx" })), E("vfx/custom/b.avfx", F.Avfx()),
        });
        var d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
        Assert.Equal(new[] { "vfx/custom/a.avfx", "vfx/custom/b.avfx" }, Carried(d));
        var w = Assert.Single(d.Warnings, x => x.Contains("also has a copy in another option"));
        Assert.StartsWith("'vfx/custom/b.avfx'", w);
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-18]
    public void Discover_OtherOptionLoudCopies_GroupedWarning()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[]
        {
            E("vfx/a/one.avfx", F.LoudAvfx()), E("vfx/a/two.avfx", F.LoudAvfx()),
        }));
        var (s, pap) = Source(new[] { ("C173", "vfx/a/one.avfx"), ("C173", "vfx/a/two.avfx") },
            own: new[] { E("vfx/a/one.avfx", F.Avfx()), E("vfx/a/two.avfx", F.Avfx(tex: new[] { "vfx/t/x.atex" })) });
        var d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
        var w = Assert.Single(d.Warnings, x => x.Contains("also have a copy in another option") || x.Contains("also has a copy"));
        Assert.StartsWith("2 effect files also have a copy in another option", w);
        Assert.Contains("(for example ", w);
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-19]
    public void Discover_OtherOptionSupplierMissingOrOutside_NotSoundChecked_ConflictAsBefore()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { (Flame, "fx\\gone.avfx", (byte[]?)null) }));
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        var d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
        Assert.Equal(new[] { Flame }, Carried(d));
        Assert.Equal(new[] { Flame }, d.Conflicts);
        Assert.DoesNotContain(d.Warnings, w => w.Contains("also has a copy"));

        Directory.Delete(_sandbox, true);
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { (Flame, "..\\outside.avfx", (byte[]?)null) }));
        File.WriteAllBytes(Path.Combine(Dst, "..", "outside.avfx"), F.LoudAvfx());
        (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
        Assert.Equal(new[] { Flame }, d.Conflicts);
        Assert.DoesNotContain(d.Warnings, w => w.Contains("also has a copy"));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-20]
    public void Discover_OtherOptionSupplierOversizeOrUnreadable_CarriedNoSoundWarning()
    {
        var big = new byte[DanceEffectCarry.MaxAvfxBytes + 1];
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E(Flame, big) }));
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        var d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
        Assert.Equal(new[] { Flame }, Carried(d));
        Assert.DoesNotContain(d.Warnings, w => w.Contains("also has a copy"));
        Assert.Equal(new[] { Flame }, d.Conflicts);

        Directory.Delete(_sandbox, true);
        Target(Array.Empty<(string, string, byte[]?)>(), ("Venue", "On", new[] { E(Flame, F.LoudAvfx("sound/v/x.scd")) }));
        (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        using (new FileStream(Path.Combine(Dst, "fx", "vfx", "ocn", "flamedance.avfx"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
            Assert.Equal(new[] { Flame }, Carried(d));
            Assert.DoesNotContain(d.Warnings, w => w.Contains("also has a copy"));
            Assert.Equal(new[] { Flame }, d.Conflicts);
        }
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-21]
    public void Discover_LoudCopyOnlyInSibling_SourceCarriedStripped()
    {
        Target(Array.Empty<(string, string, byte[]?)>(), ("Dances", "Mine", new[] { E(Flame, F.LoudAvfx(), "dances\\mine\\f.avfx") }));
        var (s, pap) = Source(new[] { ("C173", Flame) }, own: new[] { E(Flame, F.LoudAvfx()) });
        var d = DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, "Dances");
        Assert.Equal(new[] { Flame }, Carried(d));
        Assert.True(d.Files[0].SoundStripped);
        Assert.DoesNotContain(d.Warnings, w => w.Contains("also has a copy") || w.Contains("from ones already in this mod"));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-22]
    public void Discover_SourceIsTarget_FourOutcomes()
    {
        byte[] pap = F.SyntheticPap(101, ("C173", Flame));
        EffectDiscovery Run(params (string, string, (string, string, byte[]?)[])[] extra)
        {
            if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, true);
            var dance = ("Dances", "Mine", new[] { (LoopGame, Pap, (byte[]?)pap) });
            F.WriteMod(Dst, extra.Where(e => e.Item1 == "").SelectMany(e => e.Item3).ToArray(),
                extra.Where(e => e.Item1 != "" && e.Item2 != "Mine").Append(dance with
                {
                    Item3 = dance.Item3.Concat(extra.Where(e => e.Item2 == "Mine").SelectMany(e => e.Item3)).ToArray(),
                }).ToArray());
            var opt = PenumbraOptions.Read(Dst).First(o => o.Name == "Mine");
            var s = new DanceSource { ModRoot = Dst, OptionFiles = opt.Files };
            return DanceEffectCarry.Discover(s, new[] { Path.Combine(Dst, Pap) }, Dst, NoDj, "Dances");
        }

        // (ii) loud own file in another group's option: carried stripped, other-copy warning, no conflict.
        var d = Run(("Venue", "On", new[] { E(Flame, F.LoudAvfx()) }));
        Assert.True(Assert.Single(d.Files).SoundStripped);
        Assert.Contains(d.Warnings, w => w.Contains("also has a copy in another option"));
        Assert.Empty(d.Conflicts);

        // (iii) loud own file only in the dance's own (sibling) option: carried stripped, no warning about it.
        d = Run(("Dances", "Mine", new[] { E(Flame, F.LoudAvfx()) }));
        Assert.True(Assert.Single(d.Files).SoundStripped);
        Assert.DoesNotContain(d.Warnings, w => w.Contains("also has a copy") || w.Contains("from ones already in this mod"));

        // (iv) loud own file in DefaultData: not carried; the always-on copy is what plays.
        d = Run(("", "", new[] { E(Flame, F.LoudAvfx()) }));
        Assert.Empty(d.Files);
        Assert.Empty(d.SkippedRoots);
        Assert.DoesNotContain(d.Warnings, w => w.Contains("without its own sound") || w.Contains("always-on copy"));
    }

    [Fact] // [AC-dance-vfx-strip-sound-2]
    public void CopyCarriedEffects_LoudSource_WritesStrippedBytes_SourceUntouched_BackupMatches()
    {
        byte[] loud = F.LoudAvfx();
        var (plan, folder, backup) = CopyFixture(loud);
        Assert.True(plan.Files[0].SoundStripped);
        DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0);
        byte[] written = File.ReadAllBytes(Path.Combine(folder, "vfx", "custom", "a.avfx"));
        Assert.Equal(AvfxSoundStrip.Strip(loud), written);
        Assert.False(DanceEffectCarry.RequestsSound(written));
        Assert.Equal(loud, File.ReadAllBytes(plan.Files[0].SourceFull));
        Assert.Equal(written, File.ReadAllBytes(Path.Combine(backup, "00.a.avfx")));
    }

    [Fact] // [AC-dance-vfx-strip-sound-8] [EDGE-dance-vfx-strip-sound-12]
    public void CopyCarriedEffects_SourceBecameStrippableLoud_WritesStripped()
    {
        var (plan, folder, backup) = CopyFixture();
        byte[] loud = F.LoudAvfx();
        File.WriteAllBytes(plan.Files[0].SourceFull, loud);
        DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0);
        Assert.Equal(AvfxSoundStrip.Strip(loud), File.ReadAllBytes(Path.Combine(folder, "vfx", "custom", "a.avfx")));
    }

    [Fact] // [AC-dance-vfx-strip-sound-8] [EDGE-dance-vfx-strip-sound-24]
    public void CopyCarriedEffects_AvfxNowOversize_Throws()
    {
        var (plan, folder, backup) = CopyFixture();
        File.WriteAllBytes(plan.Files[0].SourceFull, new byte[DanceEffectCarry.MaxAvfxBytes + 1]);
        Assert.Throws<InvalidOperationException>(() => DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0));
        Assert.False(File.Exists(Path.Combine(folder, "vfx", "custom", "a.avfx")));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-14]
    public void CopyCarriedEffects_CleanAvfxWithTrailingBytes_ByteIdentical()
    {
        byte[] clean = F.Avfx(emitters: new[] { F.Emitter(soundNo: -1) }).Concat(new byte[] { 9, 8, 7 }).ToArray();
        var (plan, folder, backup) = CopyFixture(clean);
        DanceModWrites.CopyCarriedEffects(plan, Dst, folder, backup, 0);
        Assert.Equal(clean, File.ReadAllBytes(Path.Combine(folder, "vfx", "custom", "a.avfx")));
    }

    [Fact] // [AC-dance-vfx-strip-sound-8]
    public void CopyCarriedEffects_Wiring_UsesCarriedAvfxBytes()
    {
        string copy = Method(SrcText("Utils/DanceModWrites.cs"), "internal static int CopyCarriedEffects(");
        Assert.Contains("DanceEffectCarry.CarriedAvfxBytes(", copy);
        Assert.Contains("MaxAvfxBytes", copy);
        Assert.DoesNotContain("DanceEffectCarry.RequestsSound(", copy);
    }

    // ---- scan / read ----

    [Fact] // [AC-dance-vfx-carry-8] [EDGE-dance-vfx-carry-21]
    public void DancesIn_SkipsLoopPapOutsideSourceMod()
    {
        string outside = Path.Combine(_sandbox, "Penumbra", "outside.pap");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllBytes(outside, F.SyntheticPap(101));
        F.WriteMod(Src, null,
            ("Dance", "Evil", new[] { (LoopGame, "..\\outside.pap", (byte[]?)null) }),
            ("Dance", "Good", new[] { (LoopGame.Replace("c0101", "c0201"), "ok\\a.pap", (byte[]?)F.SyntheticPap(201)) }));
        var dances = DanceSourceScan.DancesIn(Src);
        Assert.Single(dances);
        Assert.All(dances, d => Assert.All(d.LoopByRace.Values, v => Assert.StartsWith(Path.GetFullPath(Src), v)));
        Assert.Equal(Path.GetFullPath(Src), dances[0].ModRoot);
        Assert.True(dances[0].OptionFiles.Count > 0);
    }

    [Fact] // [AC-dance-vfx-carry-9]
    public void ReadDances_FolderRelative_IgnoresCarriedEffectValues()
    {
        F.WriteMod(Dst, null, ("Dances", "One", new[]
        {
            (LoopGame, "dances\\one\\chara\\human\\c0101\\animation\\a0001\\bt_common\\emote\\dance_loop.pap", (byte[]?)B("p")),
            ("vfx/custom/a.avfx", "dances\\one\\vfx\\custom\\a.avfx", (byte[]?)B("v")),
        }));
        var group = new DanceGroupRef { ModRoot = Dst, ModName = "Dst", Format = ModFormat.V4, Name = "Dances", Index = 0 };
        var dances = DanceMod.ReadDances(group);
        Assert.Equal("dances\\one", dances[0].FolderRelative);
        Assert.Equal("dances", DanceMod.DanceFolderRoot(dances));
    }

    [Fact] // regression
    public void DancePap_OwnEffectPaths_MatchesInspectEffectsUsed()
    {
        byte[] pap = F.SyntheticPap(101, ("C012", "vfx/a.avfx"), ("C173", "vfx/b.avfx"), ("C173", "vfx/a.avfx"));
        var layout = TmbBinary.Walk(PapFile.Parse(pap).GetTimeline());
        var plan = DancePap.Inspect(pap, new TmbTrackBundle(), new HashSet<string>());
        Assert.Equal(plan.EffectsUsed, DancePap.OwnEffectPaths(layout));
    }

    // ---- wiring (source text) ----

    private static string SrcText(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel));

    private static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        int open = src.IndexOf('{', i), depth = 0;
        for (int j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src[i..(j + 1)];
        }
        return src[i..];
    }

    private static int At(string s, string needle)
    {
        int i = s.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + needle);
        return i;
    }

    private static string AddMethod() => Method(SrcText("Utils/DanceModWrites.cs"), "public static DanceWriteResult Add(");
    private static string PlanAddMethod() => Method(SrcText("Utils/DanceModWrites.cs"), "public static AddDancePlan PlanAdd(");

    [Fact] // [AC-dance-vfx-carry-1]
    public void Add_Wiring_PreparesAgainstCarriedSupplies_AndCopiesBeforeManifest()
    {
        string add = AddMethod();
        Assert.Contains("DanceEffectCarry.WithCarried(DanceRepair.SuppliedPaths(modRoot, group.Name), plan.Carry)", add);
        Assert.True(At(add, "CopyCarriedEffects(") < At(add, "DanceGroupIO.Mutate("));
        Assert.True(At(add, "try") < At(add, "CopyCarriedEffects("));
    }

    [Fact] // [AC-dance-vfx-carry-7]
    public void Add_Wiring_RollbackDeletesDanceFolderAfterCopyFailure()
    {
        string add = AddMethod();
        int copy = At(add, "CopyCarriedEffects(");
        int catchAt = add.IndexOf("catch (Exception ex)", copy, StringComparison.Ordinal);
        Assert.True(catchAt > copy);
        Assert.Contains("Directory.Delete(danceFolder, true)", add[catchAt..]);
        Assert.Contains("plan.Carry.Files.All(", add[..copy]);
    }

    [Fact] // [AC-dance-vfx-carry-4]
    public void PlanAdd_Wiring_DropWarningSaysSourceModDoesNotShipIt()
    {
        string plan = PlanAddMethod();
        Assert.Contains("neither this mod nor the source mod ships the effect file", plan);
        Assert.Contains("!skipped.Contains(DanceEffectCarry.Normalize(dropped))", plan);
        Assert.DoesNotContain("Copy them across", plan);
    }

    [Fact] // [EDGE-dance-vfx-carry-3]
    public void PlanAdd_Wiring_NoCarryWhenTargetSuppliesUnknown()
    {
        string plan = PlanAddMethod();
        Assert.Contains("var carry = EffectCarryPlan.None;", plan);
        Assert.True(At(plan, "if (supplied != null)") < At(plan, "DanceEffectCarry.Discover("));
    }

    [Fact] // [EDGE-dance-vfx-carry-18]
    public void PlanAdd_Wiring_LogsUnshippedDependenciesInsideFactory()
    {
        string plan = PlanAddMethod();
        string factory = Method(plan, "EffectDiscovery Discover()");
        Assert.Contains("UnshippedDependencies", factory);
        Assert.Contains("Logger.LogInfo", factory);
    }

    [Fact] // [EDGE-dance-vfx-carry-26]
    public void PlanAdd_Wiring_DiscoverReceivesSourcePapsInsideFactory()
    {
        string plan = PlanAddMethod();
        Assert.DoesNotContain("OwnEffectPaths(", plan);
        Assert.Contains("carryCache?.GetOrAdd(", plan);
        Assert.Contains("DanceEffectCarry.Discover(source, sourcePaps,", Method(plan, "EffectDiscovery Discover()"));
    }

    [Fact] // [AC-dance-vfx-carry-6]
    public void DancesDialog_Wiring_PreviewShowsCarriedEffectsLine()
    {
        string dialog = SrcText("ui/DancesDialog.xaml.cs");
        string preview = Method(dialog, "private void ShowAddPlan(");
        Assert.Contains("_addPlan.Carry.Files.Count > 0", preview);
        Assert.Contains("AppStrings.AddDanceEffects(", preview);
        Assert.Contains("AppStrings.DanceEffectsTooBig(", preview); // [AC-ple-issue-batch-16]
        Assert.Contains("_carryCache", Method(dialog, "private async Task BuildAddPlanAsync("));
    }

    [Fact] // [AC-dance-vfx-carry-6]
    public void AddDanceEffects_ResourcePresentInEveryLocale()
    {
        var dirs = Directory.GetDirectories(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings"));
        Assert.Equal(7, dirs.Length);
        foreach (string d in dirs)
        {
            var names = XDocument.Load(Path.Combine(d, "Resources.resw")).Root!.Elements("data")
                .Select(e => (string?)e.Attribute("name")).ToHashSet();
            Assert.Contains("Dances_AddEffects", names);
            Assert.Contains("Dances_AddEffectsOne", names);
        }
    }

    [Theory] // [AC-ple-issue-batch-16] [EDGE-ple-issue-batch-31]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void TotalLimit_Boundary(int over, bool carried)
    {
        byte[] avfx = F.Avfx(tex: new[] { "vfx/custom/t.atex" });
        var tex = new byte[DanceEffectCarry.MaxTotalBytes - avfx.Length + over];
        // The target has another copy of the texture, which would be a conflict if it were carried.
        Target(Array.Empty<(string, string, byte[]?)>(), ("Other", "On", new[] { E("vfx/custom/t.atex") }));
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", avfx), E("vfx/custom/t.atex", tex) });
        var d = Discover(s, pap);
        Assert.Equal(carried ? 2 : 0, d.Files.Count);
        Assert.Equal(carried ? 0 : DanceEffectCarry.MaxTotalBytes + 1, d.OverLimitBytes);
        Assert.Equal(carried ? 1 : 0, d.Conflicts.Count);
        Assert.Equal(carried ? Array.Empty<string>() : new[] { "vfx/custom/a.avfx" }, d.SkippedRoots);
        Assert.Equal(d.OverLimitBytes, DanceEffectCarry.Place(d, Dst, "dances\\x").OverLimitBytes);
    }

    [Fact] // [AC-ple-issue-batch-17]
    public void Discover_StopsOnCancel_CacheKeepsNothing()
    {
        Target();
        var (s, pap) = Source(new[] { ("C173", "vfx/custom/a.avfx") }, own: new[] { E("vfx/custom/a.avfx", F.Avfx()) });
        var cache = new EffectCarryCache();
        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => cache.GetOrAdd("k", () => DanceEffectCarry.Discover(s, new[] { pap }, Dst, NoDj, null, cancelled)));
        Assert.Single(cache.GetOrAdd("k", () => Discover(s, pap)).Files);
    }

    [Fact] // [EDGE-ple-issue-batch-32] [EDGE-ple-issue-batch-38]
    public void CarryCache_TwoThreads_OneDiscovery()
    {
        var cache = new EffectCarryCache();
        int made = 0;
        Parallel.For(0, 4, _ => cache.GetOrAdd("k", () => { Interlocked.Increment(ref made); Thread.Sleep(50); return new EffectDiscovery(); }));
        Assert.Equal(1, made);
    }

    [Fact] // [AC-ple-issue-batch-17] [EDGE-ple-issue-batch-32] [EDGE-ple-issue-batch-33] [EDGE-ple-issue-batch-38]
    public void DancesDialog_Wiring_BackgroundPreview_NewestWins_AddWaits()
    {
        string dialog = SrcText("ui/DancesDialog.xaml.cs").Replace("\r\n", "\n");
        string refresh = Method(dialog, "private void RefreshAddPreview(");
        Assert.DoesNotContain("PlanAdd(", refresh);
        Assert.True(At(refresh, "if (_planCts == null || _planFor != wanted)") < At(refresh, "_planCts = new CancellationTokenSource();")); // a name edit keeps the running check
        string build = Method(dialog, "private async Task BuildAddPlanAsync(");
        Assert.True(At(build, "await previous;") < At(build, "if (version != _planVersion) return;"));
        Assert.Contains("await Task.Run(() => DanceModWrites.PlanAdd(", build);
        Assert.Contains("if (version == _planVersion && !ct.IsCancellationRequested) ShowAddPlan(plan);", build);
        Assert.Contains("AddPreviewText.Text = AppStrings.DanceCannotAdd", build);
        string add = Method(dialog, "private async Task AddSelectedDanceAsync(");
        Assert.True(At(add, "while (!_planTask.IsCompleted) await _planTask;") < At(add, "_addPlan == null"));
        Assert.Contains("_planFor != asked) return;", add);
        Assert.Contains("SelectedSource() == null ? \"no dance is selected\" : AddPreviewText.Text", add);
        Assert.Contains("if (_sourcesLoaded) { RefreshAddPreview(); return; }", Method(dialog, "private void AddDanceButton_Click("));
        Assert.Contains("Closed += (_, _) => CancelPlan();", dialog);
    }
}
