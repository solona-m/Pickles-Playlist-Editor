using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Tmb;
using Xunit;
using W = ScdAudioTests.DanceWingFixtures;

namespace ScdAudioTests;

/// <summary>
/// Against the published DJ Pickles releases, read only. Skipped unless these name a folder:
/// PICKLES_MANIFESTS (1..7/meta.json, V6.54 to V6.588), PICKLES_V6587_PAPS (the 83 dances V6.588 changed, by
/// mod path) and PICKLES_V6588_DIR (an installed, unmodified V6.588).
/// </summary>
public sealed class DanceWingsRealDataTests
{
    private static string Folder(string variable)
    {
        string? dir = Environment.GetEnvironmentVariable(variable);
        Skip.If(string.IsNullOrEmpty(dir) || !Directory.Exists(dir), variable + " is not set");
        return dir!;
    }

    private static string Pack => Folder("PICKLES_V6588_DIR");
    private static readonly Lazy<(DanceGroupRef Group, Newtonsoft.Json.Linq.JObject Root, List<DanceEntry> Dances)> Mod = new(() =>
    {
        var group = new DanceGroupRef { ModRoot = Pack, ModName = "V6.588", Format = ModFormat.V4, Name = "V5 Dances" };
        var root = PenumbraMeta.Read(Pack)!;
        return (group, root, DanceMod.ReadDances(group, root));
    });

    private static (TmbTrackBundle Bundle, HashSet<string> Dj) Current()
    {
        var (bundle, dj, _) = DanceMod.LoadSharedBundle(Mod.Value.Dances, Pack);
        return (bundle!, dj);
    }

    [SkippableFact] // [AC-dance-shared-wings-6] [EDGE-dance-shared-wings-2]
    public void Real_Manifests1To6_None()
    {
        string manifests = Folder("PICKLES_MANIFESTS");
        for (int i = 1; i <= 6; i++)
        {
            string dir = Path.Combine(manifests, i.ToString());
            Assert.Equal(WingSupport.None, DanceWings.Detect(new DanceGroupRef { ModRoot = dir, ModName = "r" + i, Format = ModFormat.V4 }, PenumbraMeta.Read(dir)));
        }
    }

    [SkippableFact] // [AC-dance-shared-wings-1]
    public void Real_V6588_Shared_BundleIs4Tracks33Paths()
    {
        _ = Pack;
        Assert.Equal(new WingSupport(WingMode.Shared), DanceWings.Detect(Mod.Value.Group, Mod.Value.Root));
        var (bundle, _) = Current();
        Assert.Equal((4, 33), (bundle.TrackCount, bundle.EffectPaths.Count));
        Assert.DoesNotContain(bundle.EffectPaths, TmbWings.IsWingPath);
        Assert.Contains(W.Scroller, bundle.EffectPaths);
    }

    [SkippableFact] // [EDGE-dance-shared-wings-28]
    public void Real_V6588_ScanFindsNothing()
    {
        _ = Pack;
        Assert.Empty(DanceWingRepair.Scan(Mod.Value.Group, Current().Dj));
    }

    [SkippableFact] // [AC-dance-shared-wings-8] [EDGE-dance-shared-wings-22]
    public void Real_V6587Paps_StripMatchesV6588()
    {
        string old = Folder("PICKLES_V6587_PAPS");
        _ = Pack;
        var dj = Current().Dj;
        int same = 0, resolved = 0;
        var refused = new List<string>();
        var files = Directory.GetFiles(old, "*.pap", SearchOption.AllDirectories);
        foreach (string file in files)
        {
            var pap = PapFile.Parse(File.ReadAllBytes(file));
            var finding = TmbWings.Examine(TmbBinary.Walk(pap.GetTimeline()), dj);
            Assert.Equal(WingTrigger.LegacyDjBlock, finding.Kind);
            Assert.False(finding.Doubled);
            byte[] result;
            try { result = pap.WithTimeline(TmbWings.Strip(pap.GetTimeline(), dj, out _)); }
            catch (TmbFormatException) { refused.Add(Path.GetRelativePath(old, file).Replace('\\', '/')); continue; }
            byte[] current = File.ReadAllBytes(Path.Combine(Pack, Path.GetRelativePath(old, file)));
            Assert.Equal(TmbBinary.ResolveAll(TmbBinary.Walk(PapFile.Parse(current).GetTimeline())),
                TmbBinary.ResolveAll(TmbBinary.Walk(PapFile.Parse(result).GetTimeline())));
            resolved++;
            if (current.AsSpan().SequenceEqual(result)) same++;
        }
        Assert.Equal((83, 81, 79), (files.Length, resolved, same));
        Assert.Equal(new[] { "dances/tmp- bpm breakdown/chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap",
            "venue fit/88731681c0b889ee00c6aa23.pap" }, refused.Order(StringComparer.Ordinal));
    }

    private static TmbTrackBundle BundleWith(params byte[][] timelines)
    {
        string dir = Path.Combine(Path.GetTempPath(), "dwreal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var files = new Dictionary<string, string>();
            for (int i = 0; i < timelines.Length; i++)
            {
                files["g" + i] = $"{i}_loop.pap";
                File.WriteAllBytes(Path.Combine(dir, $"{i}_loop.pap"), W.Pap(timelines[i]));
            }
            return DanceMod.LoadSharedBundle(new[] { new DanceEntry { Files = files } }, dir).Bundle!;
        }
        finally { Directory.Delete(dir, true); }
    }

    private static byte[] CurrentTimeline => PapFile.ReadTimeline(Path.Combine(Pack, "chara", "dance8.pap"));

    [SkippableFact] // [AC-dance-shared-wings-2] [EDGE-dance-shared-wings-6]
    public void Real_MixedDonors_SameSetAndBundle()
    {
        string old = Folder("PICKLES_V6587_PAPS");
        var bundle = BundleWith(Directory.GetFiles(old, "*.pap", SearchOption.AllDirectories).Select(PapFile.ReadTimeline).Append(CurrentTimeline).ToArray());
        Assert.Equal((4, 33), (bundle.TrackCount, bundle.EffectPaths.Count));
    }

    [SkippableFact] // [EDGE-dance-shared-wings-14] [EDGE-dance-shared-wings-32]
    public void Real_DoubledDance_WingRemovedFlaggedAndNotADonor()
    {
        byte[] old8 = PapFile.ReadTimeline(Path.Combine(Folder("PICKLES_V6587_PAPS"), "chara", "dance8.pap"));
        _ = Pack;
        var (block, dj) = Current();
        byte[] repaired = TmbWings.Strip(TmbSplice.AppendTracks(old8, block), dj, out bool doubled);
        Assert.True(doubled);
        Assert.Equal((0, 2), (W.Count(repaired, W.Wing), W.Count(repaired, W.Scroller)));
        var bundle = BundleWith(repaired, CurrentTimeline);
        Assert.Equal((4, 33), (bundle.TrackCount, bundle.EffectPaths.Count));
    }
}
