using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using Xunit;
using W = ScdAudioTests.DanceWingFixtures;

namespace ScdAudioTests;

// Telling a mod whose wings come from the shared timeline from every other one.
public sealed class DanceWingSupportTests : IDisposable
{
    private readonly string _mod = Path.Combine(Path.GetTempPath(), "dws-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_mod, true); } catch { } }

    private WingSupport Detect(Action<JObject>? edit = null) => DanceWings.Detect(W.GroupRef(_mod), W.WriteMod(_mod, edit));

    [Fact] // [EDGE-dance-shared-wings-1]
    public void Detect_WingsOffDefault_Shared() => Assert.Equal(new WingSupport(WingMode.Shared), Detect());

    private static void Remove(JObject meta, Guid group) => W.GroupOf(meta, group).Remove();

    [Theory] // [EDGE-dance-shared-wings-2] [EDGE-dance-shared-wings-3] [EDGE-dance-shared-wings-29]
    [InlineData("depth and wings only", false)]
    [InlineData("another identifier", false)]
    [InlineData("no identifier", false)]
    [InlineData("sliders without a mapping", true)]
    [InlineData("fits without Not Off", true)]
    public void Detect_NotSupported_None(string kind, bool warns)
    {
        var support = Detect(meta =>
        {
            if (kind == "another identifier") { meta["Identifier"] = Guid.NewGuid().ToString(); return; }
            if (kind == "no identifier") { meta.Remove("Identifier"); return; }
            foreach (var fit in W.Fits(meta))
                if (kind == "fits without Not Off") ((JArray)fit["Condition"]!["Conditions"]!).RemoveAt(0);
                else fit.Remove();
            if (kind == "depth and wings only") { Remove(meta, DanceWings.HeightGroup); Remove(meta, DanceWings.ScaleGroup); }
        });
        Assert.Equal(WingMode.None, support.Mode);
        Assert.False(support.KeepOut);
        Assert.Equal(warns, support.Problem.Length > 0);
    }

    [Fact] // [EDGE-dance-shared-wings-3]
    public void Detect_V3_None() => Assert.Equal(WingSupport.None, DanceWings.Detect(new DanceGroupRef { Format = ModFormat.V3 }, null));

    [Theory] // [AC-dance-shared-wings-5] [EDGE-dance-shared-wings-4]
    [InlineData("combination", "1 of 8")]
    [InlineData("height", "wing height")]
    [InlineData("depth", "wing depth")]
    [InlineData("scale", "wing scale")]
    [InlineData("wings", "V6 Wings")]
    [InlineData("off", "Off choice")]
    [InlineData("designs", "no wing designs")]
    [InlineData("fit file", "fit\\135.tmb")]
    [InlineData("outside", "..\\out.tmb")]
    public void Detect_MissingPart_IncompleteNamesIt(string part, string named)
    {
        var meta = W.WriteMod(_mod, m =>
        {
            switch (part)
            {
                case "combination": W.Fits(m)[0].Remove(); break;
                case "height": Remove(m, DanceWings.HeightGroup); break;
                case "depth": Remove(m, DanceWings.DepthGroup); break;
                case "scale": Remove(m, DanceWings.ScaleGroup); break;
                case "wings": Remove(m, DanceWings.WingsGroup); break;
                case "off": W.GroupOf(m, DanceWings.WingsGroup)["Options"]![0]!.Remove(); break;
                case "designs": W.GroupOf(m, DanceWings.WingsGroup)["Options"]![1]!.Remove(); break;
                case "outside": W.Fits(m)[0]["Options"]![0]!["Files"]![DanceWings.SharedTimeline] = "..\\out.tmb"; break;
            }
        });
        if (part == "fit file") File.Delete(Path.Combine(_mod, "fit", "135.tmb"));
        var support = DanceWings.Detect(W.GroupRef(_mod), meta);
        Assert.Equal(WingMode.Incomplete, support.Mode);
        Assert.True(support.KeepOut);
        Assert.Contains(named, support.Problem);
    }

    [Fact] // [EDGE-dance-shared-wings-5]
    public void Detect_NullManifest_Throws() =>
        Assert.Throws<PenumbraMetaException>(() => DanceWings.Detect(W.GroupRef(_mod), null));

    [Fact] // [AC-dance-shared-wings-6]
    public void ParsedManifest_ReadsTheSameAsTheFolder()
    {
        var meta = W.WriteMod(_mod, null, ("A", new[] { (W.Loop("c0101"), "d\\a.pap", (byte[]?)W.Pap(W.Clean())) }));
        Assert.Equal(PenumbraOptions.Read(_mod).Select(o => o.ToString()), PenumbraOptions.Read(meta).Select(o => o.ToString()));
        Assert.Equal(DanceMod.ReadDances(W.GroupRef(_mod)).Select(d => d.ToString()), DanceMod.ReadDances(W.GroupRef(_mod), meta).Select(d => d.ToString()));
        Assert.Empty(DanceMod.ReadDances(W.GroupRef(_mod), null));
    }
}
