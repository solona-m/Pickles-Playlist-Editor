using System.Diagnostics;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Xunit;
using Xunit.Abstractions;

namespace ScdAudioTests;

/// <summary>File-mapping edits to a Penumbra manifest in one locked, snapshotted write.</summary>
public sealed class PenumbraManifestTests : IDisposable
{
    private const string RealV645 = @"E:\Penumbradt\DJ Pickles Base DJ Mod for All V6.45";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PenumbraManifestTests", Guid.NewGuid().ToString("N"));
    private readonly string _modName;
    private readonly ITestOutputHelper _out;

    private static readonly Guid ScreenGroup = Guid.Parse("11111111-2222-3333-4444-555555555555");

    public PenumbraManifestTests(ITestOutputHelper output)
    {
        _out = output;
        _modName = "ppe-manifest-test-" + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
        try { Directory.Delete(Path.Combine(Playlist.BackupDir, "meta", PenumbraMeta.SnapshotFolderNameForMod(_modName)), true); } catch { }
    }

    private string Meta => Path.Combine(_root, "meta.json");

    private void WriteMod(int fileVersion = PenumbraMeta.FileVersion)
    {
        File.WriteAllText(Meta, new JObject
        {
            ["FileVersion"] = fileVersion, ["Name"] = "test", ["Identifier"] = "test-id",
            ["DefaultData"] = new JObject { ["Files"] = new JObject() },
            ["Groups"] = new JArray
            {
                new JObject
                {
                    ["Name"] = "v6 Custom Screen", ["Id"] = ScreenGroup.ToString(), ["Type"] = "Single",
                    ["Options"] = new JArray
                    {
                        new JObject { ["Name"] = "Off", ["Files"] = new JObject { ["vfx/dj_display/custom_screen.atex"] = @"venue lasers\screen_off.atex" } },
                        new JObject { ["Name"] = "On", ["Files"] = new JObject { ["vfx/dj_display/custom_screen.atex"] = @"venue lasers\custom_screen.atex" } },
                    },
                },
            },
        }.ToString());
    }

    private const string Key = "vfx/ppe_v6_atlas/0badf00d_3_screen.atex";

    [Fact] // [AC-v6-screen-atlas-4] [AC-v6-screen-atlas-7] [EDGE-v6-screen-atlas-15] [EDGE-v6-screen-atlas-32]
    public void ApplyKeyEdits_AddsAndRemoves()
    {
        WriteMod();
        int added = PenumbraManifest.ApplyKeyEdits(_root, _modName, new[]
        {
            new KeyEdit(ScreenGroup, "v6 Custom Screen", "On", Key, @"ppe-v6-atlas\0badf00d_3_screen.atex", true),
            new KeyEdit(null, "v6 Custom Screen", "Off", Key, @"venue lasers\screen_off.atex", true),
        });
        Assert.Equal(2, added);
        Assert.Equal(new[] { 3 }, PenumbraManifest.AtlasGenerationsInManifest(_root));

        // A removal whose value changed by hand is skipped; a removal from a gone option is skipped.
        var json = JObject.Parse(File.ReadAllText(Meta));
        json["Groups"]![0]!["Options"]![0]!["Files"]![Key] = "hand edit";
        File.WriteAllText(Meta, json.ToString());
        int removed = PenumbraManifest.ApplyKeyEdits(_root, _modName, new[]
        {
            new KeyEdit(ScreenGroup, "v6 Custom Screen", "On", Key, @"ppe-v6-atlas\0badf00d_3_screen.atex", false),
            new KeyEdit(null, "v6 Custom Screen", "Off", Key, @"venue lasers\screen_off.atex", false),
            new KeyEdit(null, "Gone group", "On", Key, "x", false),
        });
        Assert.Equal(1, removed);
        var after = JObject.Parse(File.ReadAllText(Meta));
        Assert.Null(after["Groups"]![0]!["Options"]![1]!["Files"]![Key]);
        Assert.Equal("hand edit", (string?)after["Groups"]![0]!["Options"]![0]!["Files"]![Key]);

        Assert.Throws<ManifestRefusedException>(() => PenumbraManifest.ApplyKeyEdits(_root, _modName,
            new[] { new KeyEdit(null, "Gone group", "On", Key, "x", true) }));
    }

    [Fact] // [EDGE-v6-screen-atlas-15]
    public void AtlasGenerations_AnyTokenAndOptionsWithoutFiles()
    {
        WriteMod();
        var json = JObject.Parse(File.ReadAllText(Meta));
        var options = (JArray)json["Groups"]![0]!["Options"]!;
        options[0]!["Files"]!["vfx/ppe_v6_atlas/0badf00d_7_laptop.atex"] = "a";
        options[1]!["Files"]!["vfx/ppe_v6_atlas/1234abcd_12_screen.atex"] = "b";
        options[1]!["Files"]!["vfx/ppe_v6_atlas/1234abcd_x_screen.atex"] = "not a generation";
        options.Add(new JObject { ["Name"] = "Bare" });
        File.WriteAllText(Meta, json.ToString());
        Assert.Equal(new[] { 7, 12 }, PenumbraManifest.AtlasGenerationsInManifest(_root));

        // A removal from an option with no Files leaves the option alone.
        PenumbraManifest.ApplyKeyEdits(_root, _modName, new[] { new KeyEdit(ScreenGroup, "v6 Custom Screen", "Bare", Key, "x", false) });
        Assert.Null(JObject.Parse(File.ReadAllText(Meta))["Groups"]![0]!["Options"]![2]!["Files"]);
    }

    [Fact] // [EDGE-v6-screen-atlas-31]
    public void ApplyKeyEdits_V3Refuses()
    {
        WriteMod(fileVersion: 1);
        string before = File.ReadAllText(Meta);
        Assert.Throws<ManifestRefusedException>(() => PenumbraManifest.ApplyKeyEdits(_root, _modName,
            new[] { new KeyEdit(ScreenGroup, "v6 Custom Screen", "On", Key, "x", true) }));
        Assert.Equal(before, File.ReadAllText(Meta));
    }

    [Fact]
    public void ApplyKeyEdits_EmptyWritesNothing()
    {
        WriteMod();
        var stamp = File.GetLastWriteTimeUtc(Meta);
        Assert.Equal(0, PenumbraManifest.ApplyKeyEdits(_root, _modName, Array.Empty<KeyEdit>()));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Meta));
    }

    [SkippableFact] // [AC-v6-screen-atlas-1]
    public void RealV645_ManifestEditCost()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        File.Copy(Path.Combine(RealV645, "meta.json"), Meta);
        var root = JObject.Parse(File.ReadAllText(Meta));
        var groups = root["Groups"]!.OfType<JObject>().ToList();

        var watch = Stopwatch.StartNew();
        PenumbraMeta.Read(_root);
        double oneParse = watch.Elapsed.TotalMilliseconds;

        var targets = groups.Where(g => g["Options"]!.OfType<JObject>().Any(o =>
            o["Files"]?["vfx/dj_display/black_laptop.atex"] != null || o["Files"]?["vfx/dj_display/custom_screen.atex"] != null)).ToList();
        var edits = targets.SelectMany(g => g["Options"]!.OfType<JObject>().Select(o =>
            new KeyEdit(Guid.TryParse((string?)g["Id"], out var id) ? id : null, (string)g["Name"]!, (string)o["Name"]!, Key, "x", true))).ToList();

        var stamp = File.GetLastWriteTimeUtc(Meta);
        watch.Restart();
        int changed = PenumbraManifest.ApplyKeyEdits(_root, _modName, edits);
        double apply = watch.Elapsed.TotalMilliseconds;

        _out.WriteLine($"{groups.Count} groups; one parse {oneParse:0} ms; per-group reparse estimate {oneParse * groups.Count / 1000:0.0} s; " +
            $"ApplyKeyEdits over {targets.Count} groups ({changed} keys) {apply:0} ms.");
        Assert.Equal(edits.Count, changed);
        Assert.True(targets.Count is >= 2 and <= 3, $"{targets.Count} target groups");
        Assert.NotEqual(stamp, File.GetLastWriteTimeUtc(Meta));
        Assert.True(apply < oneParse * 10 + 2000, $"ApplyKeyEdits took {apply:0} ms");
    }

    [SkippableFact] // [AC-v6-screen-atlas-7]
    public void RealV645_ManifestKeys_RoundTrip()
    {
        Skip.IfNot(Directory.Exists(RealV645), "the V6.45 mod is not installed here");
        File.Copy(Path.Combine(RealV645, "meta.json"), Meta);
        var original = JObject.Parse(File.ReadAllText(Meta));
        PenumbraMeta.Mutate(_root, _modName, _ => { });
        byte[] b0 = File.ReadAllBytes(Meta);

        var edits = original["Groups"]!.OfType<JObject>().SelectMany(g => g["Options"]!.OfType<JObject>()
            .Where(o => o["Files"]?["vfx/dj_display/black_laptop.atex"] != null || o["Files"]?["vfx/dj_display/custom_screen.atex"] != null)
            .SelectMany(o => new[]
            {
                new KeyEdit(null, (string)g["Name"]!, (string)o["Name"]!, "vfx/ppe_v6_atlas/0badf00d_1_screen.atex", @"ppe-v6-atlas\0badf00d_1_screen.atex", true),
                new KeyEdit(null, (string)g["Name"]!, (string)o["Name"]!, "vfx/ppe_v6_atlas/0badf00d_1_laptop.atex", @"ppe-v6-atlas\0badf00d_1_laptop.atex", true),
            })).ToList();
        Assert.Equal(edits.Count, PenumbraManifest.ApplyKeyEdits(_root, _modName, edits));
        Assert.NotEqual(b0, File.ReadAllBytes(Meta));

        PenumbraManifest.ApplyKeyEdits(_root, _modName, edits.Select(e => e with { Add = false }).ToList());

        Assert.Equal(b0, File.ReadAllBytes(Meta));
        Assert.True(JToken.DeepEquals(original, JObject.Parse(File.ReadAllText(Meta))));
    }
}
