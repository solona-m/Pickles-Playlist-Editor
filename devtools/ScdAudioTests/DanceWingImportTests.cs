using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Tmb;
using Xunit;
using F = ScdAudioTests.DanceFixtures;
using W = ScdAudioTests.DanceWingFixtures;

namespace ScdAudioTests;

// Adding a dance to a mod whose wings come from the shared timeline.
public sealed class DanceWingImportTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(Path.GetTempPath(), "dwi-" + Guid.NewGuid().ToString("N"));
    private string Src => Path.Combine(_sandbox, "Src");
    private string Dst => Path.Combine(_sandbox, "Dwi" + Path.GetFileName(_sandbox)[4..12]);
    private string Backup => Path.Combine(_sandbox, "backup");

    public void Dispose()
    {
        try { Directory.Delete(_sandbox, true); } catch { }
        try { Directory.Delete(PenumbraMeta.SnapshotDirFor(Path.GetFileName(Dst)), true); } catch { }
    }

    private static readonly (string Magic, string Path)[] None = Array.Empty<(string, string)>();
    private static byte[] Ordinary(params WingItem[] own) => W.Tmb(new[] { W.Anim, own.Length == 0 ? new WingItem[] { new("C010", "face") } : own });

    private static (string, (string, string, byte[]?)[]) Dance(string name, byte[] timeline) =>
        (name, new[] { (W.Loop("c0101"), $"dances\\{name}\\dance_male_loop.pap", (byte[]?)W.Pap(timeline)) });

    private JObject Target(Action<JObject>? edit = null) => W.WriteMod(Dst, edit, Dance("one", W.Clean()), Dance("two", W.Clean()));

    private DanceSource Source(byte[] loop, byte[]? start = null, params (string Game, byte[] Bytes)[] files)
    {
        Directory.CreateDirectory(Src);
        string Write(string name, byte[] bytes) { string p = Path.Combine(Src, name); File.WriteAllBytes(p, bytes); return p; }
        string l = Write("loop.pap", loop);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [W.Loop("c0101")] = "loop.pap", [W.Loop("c0801")] = "loop.pap" };
        for (int i = 0; i < files.Length; i++) { Write($"f{i}", files[i].Bytes); map[files[i].Game] = $"f{i}"; }
        File.WriteAllText(Path.Combine(Src, "meta.json"), new JObject
        {
            ["FileVersion"] = 4, ["Name"] = "Src", ["DefaultData"] = new JObject { ["Files"] = JObject.FromObject(map),
                ["FileSwaps"] = new JObject { [DanceWings.SharedTimeline] = "chara/x.tmb", [W.Wing] = "vfx/y.avfx" } },
        }.ToString());
        return new DanceSource
        {
            Label = "New", Slot = "dance_male", ModRoot = Path.GetFullPath(Src), OptionFiles = map,
            LoopByRace = new Dictionary<string, string> { ["c0101"] = l, ["c0801"] = l },
            StartByRace = start == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["c0101"] = Write("start.pap", start) },
        };
    }

    private (AddDancePlan Plan, TmbTrackBundle Bundle, HashSet<string> Dj) Plan(DanceSource source, bool start = false)
    {
        var group = W.GroupRef(Dst);
        var root = PenumbraMeta.Read(Dst);
        var dances = DanceMod.ReadDances(group, root);
        var (bundle, dj, _) = DanceMod.LoadSharedBundle(dances, Dst);
        return (DanceModWrites.PlanAdd(group, dances, source, new[] { "c0101", "c0801" }, "New One", start, bundle!, dj,
            wings: DanceWings.Detect(group, root)), bundle!, dj);
    }

    private DanceWriteResult Add((AddDancePlan Plan, TmbTrackBundle Bundle, HashSet<string> Dj) p) =>
        DanceModWrites.Add(W.GroupRef(Dst), p.Plan, p.Bundle, p.Dj, () => PenumbraApi.ApiResult.Success, Backup);

    [Fact] // [AC-dance-shared-wings-1] [EDGE-dance-shared-wings-17]
    public void Add_SharedTarget_WritesWingFreeLoopWithAllDjEffects()
    {
        var before = Target();
        var source = Source(W.Pap(Ordinary("vfx/custom/guitar.avfx")), files: ("vfx/custom/guitar.avfx", F.Avfx()));
        string sourceBefore = W.Snapshot(Src);
        var plan = Plan(source);
        Assert.Empty(plan.Plan.Errors);
        var result = Add(plan);
        Assert.True(result.Succeeded, result.Error);

        var after = PenumbraMeta.Read(Dst)!;
        var options = (JArray)after["Groups"]![0]!["Options"]!;
        var added = (JObject)options[2];
        var files = ((JObject)added["Files"]!).Properties().ToDictionary(p => p.Name, p => p.Value.ToString());
        Assert.Equal(new[] { W.Loop("c0101"), W.Loop("c0801"), "vfx/custom/guitar.avfx" }.Order(), files.Keys.Order());
        Assert.Null(added["FileSwaps"]);
        byte[] timeline = W.TimelineOf(Path.Combine(Dst, files[W.Loop("c0801")]));
        Assert.Equal(0, W.Count(timeline, W.Wing));
        Assert.All(W.Dj.Append("vfx/custom/guitar.avfx"), p => Assert.Equal(1, W.Count(timeline, p)));

        added.Remove();
        Assert.True(JToken.DeepEquals(before, after));
        Assert.Equal(sourceBefore, W.Snapshot(Src));
    }

    [Theory] // [AC-dance-shared-wings-2] [EDGE-dance-shared-wings-6]
    [InlineData(3, 1)]
    [InlineData(2, 2)]
    [InlineData(1, 5)]
    public void LoadSharedBundle_MixedDonors_WingFreeAndComplete(int clean, int old)
    {
        W.WriteMod(Dst, null, Enumerable.Range(0, old).Select(i => Dance("old" + i, W.Old()))
            .Concat(Enumerable.Range(0, clean).Select(i => Dance("new" + i, W.Clean()))).ToArray());
        var (bundle, dj, problem) = DanceMod.LoadSharedBundle(DanceMod.ReadDances(W.GroupRef(Dst)), Dst);
        Assert.Equal(W.Dj.Order(), bundle!.EffectPaths.Order());
        Assert.True(dj.SetEquals(W.Dj));
        Assert.Empty(problem);
    }

    private static byte[] Doubled() => TmbWings.Strip(W.Tmb(W.OldBlock().Concat(W.Block).Prepend(W.Anim).ToArray()), W.DjSet(), out _);

    [Theory] // [EDGE-dance-shared-wings-7]
    [InlineData(3, 0)]
    [InlineData(0, 3)]
    [InlineData(1, 2)]
    public void LoadSharedBundle_NoUsableDonor_KeepsEffectSetAndSaysWhy(int old, int doubled)
    {
        W.WriteMod(Dst, null, Enumerable.Range(0, old).Select(i => Dance("old" + i, W.Old()))
            .Concat(Enumerable.Range(0, doubled).Select(i => Dance("twice" + i, Doubled()))).ToArray());
        var (bundle, dj, problem) = DanceMod.LoadSharedBundle(DanceMod.ReadDances(W.GroupRef(Dst)), Dst);
        Assert.Null(bundle);
        Assert.True(dj.SetEquals(W.Dj));
        Assert.Equal(old > 0, problem.Contains("old built-in wings"));
        Assert.NotEmpty(problem);
    }

    [Fact] // [EDGE-dance-shared-wings-32]
    public void LoadSharedBundle_CleanPlusRepairedDoubled_ReturnsCleanBlock()
    {
        W.WriteMod(Dst, null, Dance("twice", Doubled()), Dance("clean", W.Clean()));
        var (bundle, _, _) = DanceMod.LoadSharedBundle(DanceMod.ReadDances(W.GroupRef(Dst)), Dst);
        Assert.Equal(2, bundle!.TrackCount);
        Assert.Equal(2 + W.Dj.Length, bundle.EntryCount);
    }

    [Theory] // [AC-dance-shared-wings-3] [EDGE-dance-shared-wings-10]
    [InlineData("full with wings")]
    [InlineData("partial with wings")]
    [InlineData("without wings")]
    public void PlanAdd_OldDjDance_Declined(string kind)
    {
        Target();
        var block = kind switch
        {
            "full with wings" => W.OldBlock(),
            "partial with wings" => new[] { new WingItem[] { W.Dj[4], W.Wing, W.Dj[5] } },
            _ => W.Block,
        };
        string before = W.Snapshot(Dst);
        var plan = Plan(Source(W.Pap(W.Tmb(block.Prepend(W.Anim).ToArray()))));
        Assert.Contains("Add the original dance", Assert.Single(plan.Plan.Errors));
        Assert.False(Add(plan).Succeeded);
        Assert.Equal(before, W.Snapshot(Dst));
    }

    [Fact] // [AC-dance-shared-wings-4]
    public void PlanAdd_UnrelatedWingPathEffect_DeclinedForReview()
    {
        Target();
        var plan = Plan(Source(W.Pap(Ordinary(W.Wing, "vfx/custom/guitar.avfx")), files: (W.Wing, F.Avfx())));
        Assert.Contains("by hand", Assert.Single(plan.Plan.Errors));
        Assert.DoesNotContain(W.Wing, plan.Plan.Files.Keys);
    }

    [Theory] // [AC-dance-shared-wings-4] [EDGE-dance-shared-wings-15]
    [InlineData(true)]
    [InlineData(false)]
    public void PlanAdd_StartWithWingsOrUnreadable_Declined_UntickedPasses(bool readable)
    {
        Target();
        var source = Source(W.Pap(Ordinary()), readable ? W.Pap(Ordinary(W.Wing)) : new byte[] { 1, 2, 3 });
        Assert.Contains("Untick the intro", Assert.Single(Plan(source, start: true).Plan.Errors));
        Assert.Empty(Plan(source).Plan.Errors);
    }

    [Fact] // [EDGE-dance-shared-wings-15]
    public void Add_CleanStart_IsInstalled()
    {
        Target();
        var plan = Plan(Source(W.Pap(Ordinary()), W.Pap(Ordinary())), start: true);
        var result = Add(plan);
        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(W.Start("c0101"), plan.Plan.Files.Keys);
    }

    [Fact] // [EDGE-dance-shared-wings-15] [EDGE-dance-shared-wings-18]
    public void Add_StartGainedWingsSincePlan_WritesNothing()
    {
        Target();
        var plan = Plan(Source(W.Pap(Ordinary()), W.Pap(Ordinary())), start: true);
        File.WriteAllBytes(Path.Combine(Src, "start.pap"), W.Pap(Ordinary(W.Wing)));
        byte[] meta = File.ReadAllBytes(Path.Combine(Dst, "meta.json"));
        var result = Add(plan);
        Assert.False(result.Succeeded);
        Assert.Contains("intro animation", result.Error);
        Assert.Equal(meta, File.ReadAllBytes(Path.Combine(Dst, "meta.json")));
        Assert.False(Directory.Exists(Path.Combine(Dst, plan.Plan.DanceFolder)));
    }

    [Theory] // [EDGE-dance-shared-wings-16]
    [InlineData("root")]
    [InlineData("dependency")]
    [InlineData("shared timeline")]
    public void Discover_ReservedPaths_NeverCarried(string kind)
    {
        Target();
        var fires = kind switch { "root" => new WingItem("C012", W.Wing), "dependency" => new("C012", "vfx/custom/g.avfx"), _ => new("C173", DanceWings.SharedTimeline) };
        var source = Source(W.Pap(Ordinary(fires)), null, (W.Wing, F.Avfx()), (DanceWings.SharedTimeline, new byte[] { 1 }),
            ("vfx/custom/g.avfx", F.Avfx(raw: new[] { W.Wing })));
        var keys = Plan(source).Plan.Files.Keys.ToList();
        Assert.DoesNotContain(W.Wing, keys);
        Assert.DoesNotContain(DanceWings.SharedTimeline, keys);
        Assert.Equal(kind == "dependency", keys.Contains("vfx/custom/g.avfx"));
    }

    [Theory] // [AC-dance-shared-wings-10] [EDGE-dance-shared-wings-5] [EDGE-dance-shared-wings-18]
    [InlineData(true)]
    [InlineData(false)]
    public void Add_SupportChangedOrManifestUnreadable_WritesNothing(bool readable)
    {
        Target();
        var plan = Plan(Source(W.Pap(Ordinary())));
        if (readable) Target(m => { foreach (var fit in W.Fits(m)) fit.Remove(); });
        else File.WriteAllText(Path.Combine(Dst, "meta.json"), "{ nope");
        string before = W.Snapshot(Dst);
        var result = Add(plan);
        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Error!);
        Assert.Equal(before, W.Snapshot(Dst));
        Assert.False(Directory.Exists(Backup));
    }

    [Fact] // [AC-dance-shared-wings-5]
    public void PlanAdd_IncompleteTarget_WarnsAndStaysWingFree()
    {
        Target(m => W.Fits(m)[0].Remove());
        var plan = Plan(Source(W.Pap(Ordinary())));
        Assert.Contains(plan.Plan.Warnings, w => w.Contains("1 of 8"));
        Assert.True(plan.Plan.Wings.KeepOut);
        Assert.DoesNotContain(W.Wing, plan.Bundle.EffectPaths);
        Assert.True(Add(plan).Succeeded);
    }

    [Fact] // [AC-dance-shared-wings-6]
    public void LegacyTarget_PrepareKeepsOldWings()
    {
        W.WriteMod(Dst, m => { foreach (var fit in W.Fits(m)) fit.Remove(); }, Dance("one", W.Old()), Dance("two", W.Old()));
        var (bundle, dj) = DanceMod.LoadBundle(DanceMod.ReadDances(W.GroupRef(Dst)), Dst);
        byte[] source = W.Pap(Ordinary());
        byte[] prepared = DancePap.Prepare(source, bundle, dj, keepWingsOut: false);
        Assert.Equal(DancePap.Prepare(source, bundle, dj), prepared);
        Assert.Equal(1, W.Count(PapFile.Parse(prepared).GetTimeline(), W.Wing));
        Assert.Throws<PapFormatException>(() => DancePap.Prepare(source, bundle, dj, keepWingsOut: true)); // Verify catches a bad bundle
    }
}
