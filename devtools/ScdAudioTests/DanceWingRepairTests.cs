using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using Xunit;
using W = ScdAudioTests.DanceWingFixtures;

namespace ScdAudioTests;

// Taking the old wings out of dances already in the mod, on request.
public sealed class DanceWingRepairTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(Path.GetTempPath(), "dwr-" + Guid.NewGuid().ToString("N"));
    private string Mod => Path.Combine(_sandbox, "Mod");
    private string Backup => Path.Combine(_sandbox, "backup");

    public void Dispose() { try { Directory.Delete(_sandbox, true); } catch { } }

    private static byte[] OldPap => W.Pap(W.Old());
    private static (string, (string, string, byte[]?)[]) Good => ("Good", new[] { (W.Loop("c0101"), "good\\l.pap", (byte[]?)OldPap) });

    private List<WingDance> Scan() => DanceWingRepair.Scan(W.GroupRef(Mod), W.DjSet());
    private int _reloads;
    private WingRepairResult Apply(IReadOnlyList<WingDance> dances) =>
        DanceWingRepair.Apply(W.GroupRef(Mod), dances, W.DjSet(), () => { _reloads++; return PenumbraApi.ApiResult.Success; }, Backup);

    private string Full(string rel) => Path.Combine(Mod, rel);
    private int Wings(string rel) => W.Count(W.TimelineOf(Full(rel)), W.Wing);

    [Fact] // [AC-dance-shared-wings-7] [EDGE-dance-shared-wings-28]
    public void Scan_ListsOnlyConfirmedDances_ChangesNothing()
    {
        W.WriteMod(Mod, null, Good,
            ("Clean", new[] { (W.Loop("c0101"), "clean\\l.pap", (byte[]?)W.Pap(W.Clean())) }),
            ("Odd", new[] { (W.Loop("c0101"), "odd\\l.pap", (byte[]?)new byte[] { 1, 2 }) }),
            ("Gone", new[] { (W.Loop("c0101"), "gone\\l.pap", (byte[]?)null) }));
        string before = W.Snapshot(_sandbox);
        var found = Assert.Single(Scan());
        Assert.Equal("Good", found.Name);
        Assert.Null(found.Problem);
        Assert.Equal(before, W.Snapshot(_sandbox));
    }

    [Fact] // [AC-dance-shared-wings-8] [EDGE-dance-shared-wings-19]
    public void Apply_RemovesOnlyWing_BacksUp_SecondPassFindsNothing()
    {
        W.WriteMod(Mod, null, ("Eight", new[]
        {
            (W.Loop("c0101"), "chara\\dance8.pap", (byte[]?)OldPap), (W.Loop("c0801"), "chara/dance8.pap", null),
            (W.Loop("c1101"), "chara\\lala.pap", (byte[]?)OldPap), (W.Start("c0101"), "chara\\start.pap", (byte[]?)W.Pap(W.Clean())),
        }));
        byte[] meta = File.ReadAllBytes(Full("meta.json")), start = File.ReadAllBytes(Full("chara\\start.pap"));

        var result = Apply(Scan());
        Assert.Empty(result.Blocked);
        Assert.Empty(result.Warnings);
        Assert.Equal(new[] { "chara\\dance8.pap", "chara\\lala.pap" }, Assert.Single(result.Repaired).Files);
        Assert.Equal(1, _reloads);

        Assert.Equal(W.Pap(W.Clean()), File.ReadAllBytes(Full("chara\\dance8.pap"))); // the animation and every other event
        Assert.Equal(W.Pap(W.Clean()), File.ReadAllBytes(Full("chara\\lala.pap")));
        Assert.Equal(meta, File.ReadAllBytes(Full("meta.json")));
        Assert.Equal(start, File.ReadAllBytes(Full("chara\\start.pap")));
        Assert.Equal(Backup, result.BackupFolder);
        Assert.Equal(2, Directory.GetFiles(Backup).Length);
        Assert.All(Directory.GetFiles(Backup), f => Assert.Equal(OldPap, File.ReadAllBytes(f)));
        Assert.Empty(Scan());
    }

    [Fact] // [AC-dance-shared-wings-8] [EDGE-dance-shared-wings-14]
    public void Apply_DoubledDance_RepairedWithWarning()
    {
        W.WriteMod(Mod, null, ("Twice", new[] { (W.Loop("c0101"), "t.pap", (byte[]?)W.Pap(W.Tmb(W.OldBlock().Concat(W.Block).Prepend(W.Anim).ToArray()))) }));
        var result = Apply(Scan());
        Assert.Single(result.Repaired);
        Assert.Contains("still doubled", Assert.Single(result.Warnings));
        Assert.Equal(0, Wings("t.pap"));
    }

    [Theory] // [AC-dance-shared-wings-9] [EDGE-dance-shared-wings-20] [EDGE-dance-shared-wings-21] [EDGE-dance-shared-wings-22]
    [InlineData("other option", "bad\\l.pap")]
    [InlineData("default data", "bad\\l.pap")]
    [InlineData("container", "bad\\l.pap")]
    [InlineData("other slot", "bad\\l.pap")]
    [InlineData("other extension", "bad\\l.bin")]
    [InlineData("missing", "bad\\2.pap")]
    [InlineData("unreadable", "bad\\2.pap")]
    [InlineData("outside", "..\\2.pap")]
    [InlineData("guard", "bad\\2.pap")]
    [InlineData("unrecognised", "bad\\2.pap")]
    public void Apply_OneBadFile_WholeDanceUntouched_OtherRepaired(string kind, string named)
    {
        byte[] orphaned = W.Old().Concat(new byte[29]).ToArray(); // pool bytes no entry claims
        BitConverter.GetBytes(orphaned.Length).CopyTo(orphaned, 4);
        var files = new List<(string, string, byte[]?)> { (W.Loop("c0101"), "bad\\l.pap", OldPap) };
        switch (kind)
        {
            case "other extension": files[0] = (W.Loop("c0101"), named, OldPap); break;
            case "other slot": files.Add(("chara/human/c0101/animation/a0001/bt_common/emote/dance01_loop.pap", "bad\\l.pap", null)); break;
            case "missing": files.Add((W.Loop("c0801"), named, null)); break;
            case "unreadable": files.Add((W.Loop("c0801"), named, new byte[] { 1 })); break;
            case "outside": files.Add((W.Loop("c0801"), named, null)); break;
            case "guard": files.Add((W.Loop("c0801"), named, W.Pap(orphaned))); break;
            case "unrecognised": files.Add((W.Loop("c0801"), named, W.Pap(W.Tmb(W.Anim, new WingItem[] { W.Wing })))); break;
        }
        W.WriteMod(Mod, m =>
        {
            var use = new JObject { [W.Loop("c0201")] = kind == "other extension" ? "bad/L.bin" : "bad/L.pap" };
            var groups = (JArray)m["Groups"]!;
            if (kind == "default data") m["DefaultData"]!["Files"]![W.Loop("c0201")] = "bad/L.pap";
            else if (kind is "other option" or "other extension") groups.Add(new JObject { ["Name"] = "V5 Dances", ["Options"] = new JArray(new JObject { ["Name"] = "x", ["Files"] = use }) });
            else if (kind == "container") groups.Add(new JObject { ["Name"] = "c", ["Options"] = new JArray(new JObject { ["Name"] = "t" }), ["Containers"] = new JArray(new JObject(), new JObject { ["Files"] = use }) });
        }, ("Bad", files.ToArray()), Good);

        var result = Apply(Scan());
        Assert.Equal("Good", Assert.Single(result.Repaired).Name);
        var blocked = Assert.Single(result.Blocked);
        Assert.Equal("Bad", blocked.Name);
        Assert.Contains($"'{named}'", blocked.Problem);
        Assert.Equal(OldPap, File.ReadAllBytes(Full(kind == "other extension" ? named : "bad\\l.pap")));
        Assert.Equal(0, Wings("good\\l.pap"));
    }

    [Fact] // [EDGE-dance-shared-wings-23]
    public void Apply_SecondWriteFails_FirstRestored()
    {
        W.WriteMod(Mod, null, ("Two", new[] { (W.Loop("c0101"), "1.pap", (byte[]?)OldPap), (W.Loop("c0801"), "2.pap", (byte[]?)OldPap) }));
        var found = Scan();
        WingRepairResult result;
        using (new FileStream(Full("2.pap"), FileMode.Open, FileAccess.Read, FileShare.Read)) result = Apply(found); // readable, not replaceable
        Assert.Empty(result.Repaired);
        Assert.Contains("'2.pap'", Assert.Single(result.Blocked).Problem);
        Assert.Equal(OldPap, File.ReadAllBytes(Full("1.pap")));
        Assert.Equal(OldPap, File.ReadAllBytes(Full("2.pap")));
        Assert.Equal(0, _reloads);
    }

    [Theory] // [EDGE-dance-shared-wings-18] [EDGE-dance-shared-wings-24]
    [InlineData("file")]
    [InlineData("option")]
    [InlineData("support")]
    public void Apply_ChangedSinceScan_Blocked(string kind)
    {
        var meta = W.WriteMod(Mod, null, Good);
        var found = Scan();
        if (kind == "file") File.WriteAllBytes(Full("good\\l.pap"), W.Pap(W.Clean()));
        else
        {
            if (kind == "option") ((JArray)meta["Groups"]![0]!["Options"]!).Clear();
            else foreach (var fit in W.Fits(meta)) fit.Remove();
            File.WriteAllText(Full("meta.json"), meta.ToString());
        }
        string before = W.Snapshot(Mod);
        var result = Apply(found);
        Assert.Empty(result.Repaired);
        Assert.NotNull(Assert.Single(result.Blocked).Problem);
        Assert.Equal(before, W.Snapshot(Mod));
        Assert.Null(result.BackupFolder);
    }
}
