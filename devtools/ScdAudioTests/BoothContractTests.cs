using Pickles_Playlist_Editor.Utils;
using Xunit;
using static ScdAudioTests.BoothSyntheticMod;

namespace ScdAudioTests;

/// <summary>
/// What Cue-cumber relies on when it moves a booth picture onto a new DJ mod release (its docs/adr/0004): the exact bytes
/// this app writes, and that this app goes on from the clean copy and record Cue-cumber leaves. The contract files are
/// committed to both repos. If this app's booth edits or state.json change on purpose, run these tests once with
/// BOOTH_CONTRACT_WRITE=1, copy Fixtures/Booth to Cue-cumber's PicklesPlayback.Tests/Fixtures/Booth, and update its BoothEdits.
/// </summary>
[Collection("booth effects")]
public sealed class BoothContractTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Booth");

    /// <summary>Every contract file: stock, animated (laptop, then screen) and hidden, for both releases, and the records of the old one.</summary>
    private static Dictionary<string, byte[]> Generate()
    {
        var files = new Dictionary<string, byte[]>();
        foreach (var (release, isNew) in new[] { ("old", false), ("new", true) })
        {
            foreach (string rel in Booths) files[$"{release}/stock/{Name(rel)}"] = Stock(rel, isNew);
            using (var mod = new BoothSyntheticMod(isNew))
            {
                Ok(mod.AnimateLaptop());
                Ok(mod.AnimateScreen());
                foreach (string rel in Booths) files[$"{release}/animated/{Name(rel)}"] = mod.Read(rel);
                if (!isNew) files["animated-state.json"] = File.ReadAllBytes(mod.StatePath);
            }
            using (var mod = new BoothSyntheticMod(isNew))
            {
                Ok(mod.SetLaptop(LaptopLayerMode.Hidden));
                foreach (string rel in new[] { Display, Both }) files[$"{release}/hidden/{Name(rel)}"] = mod.Read(rel);
                if (!isNew) files["hidden-state.json"] = File.ReadAllBytes(mod.StatePath);
            }
        }
        return files;
    }

    private static string Name(string rel) => Path.GetFileName(rel);

    private static void Ok(BoothResult r)
    {
        Assert.Null(r.Refusal);
        Assert.Empty(r.Failures);
        Assert.True(r.Written > 0);
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures, name));

    [Fact] // [AC-booth-realign-1]
    public void CommittedContractFilesMatchThisEditor()
    {
        var made = Generate();
        if (Environment.GetEnvironmentVariable("BOOTH_CONTRACT_WRITE") == "1")
            foreach (var (name, bytes) in made)
            {
                string to = Path.Combine(AppContext.BaseDirectory, "BoothContractOut", name);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.WriteAllBytes(to, bytes);
            }
        Assert.All(made, f =>
        {
            if (f.Key.EndsWith(".json")) Assert.Equal(Text(f.Value), Text(Fixture(f.Key)));
            else Assert.True(f.Value.AsSpan().SequenceEqual(Fixture(f.Key)), f.Key);
        });
        Assert.Equal(made.Count, Directory.GetFiles(Fixtures, "*", SearchOption.AllDirectories).Length);
        static string Text(byte[] b) => System.Text.Encoding.UTF8.GetString(b).ReplaceLineEndings("\n");
    }

    /// <summary>An old booth with a picture, handed over as Cue-cumber does; <paramref name="swapped"/>: its files are in too.</summary>
    private static BoothSyntheticMod HandedOver(bool hidden, bool swapped)
    {
        var mod = new BoothSyntheticMod(newRelease: false);
        if (hidden) Ok(mod.SetLaptop(LaptopLayerMode.Hidden));
        else { Ok(mod.AnimateLaptop()); Ok(mod.AnimateScreen()); }
        foreach (string rel in hidden ? new[] { Display, Both } : Booths)
        {
            byte[] made = Fixture($"new/{(hidden ? "hidden" : "animated")}/{Name(rel)}");
            bool laptop = rel != Desk, screen = rel != Display;
            mod.HandOver(rel, Stock(rel, true), made, laptop ? hidden ? "Hidden" : "Animated" : "None", laptop && !hidden ? 1 : null, screen && !hidden ? 2 : null);
            if (swapped) mod.Write(rel, made);
        }
        return mod;
    }

    [Fact] // [AC-booth-realign-8]
    public void Swapped_StatusShowsAndClearRestoresTarget()
    {
        using (var mod = HandedOver(hidden: false, swapped: true))
        {
            Assert.Equal((2, 2, 0), (mod.Status.LaptopAnimated, mod.Status.ScreenAnimated, mod.Status.Hidden));
            Ok(mod.ClearScreen());
            Assert.Equal(Stock(Desk, true), mod.Read(Desk));
            Ok(mod.SetLaptop(LaptopLayerMode.None));
            Assert.All(Booths, rel => Assert.Equal(Stock(rel, true), mod.Read(rel)));
            Assert.False(Directory.Exists(mod.PathOf(DjBoothEffects.AtlasFolder)));   // its pictures are tidied away
        }
        using (var mod = HandedOver(hidden: true, swapped: true))
        {
            Assert.Equal(2, mod.Status.Hidden);
            Ok(mod.SetLaptop(LaptopLayerMode.None));
            Assert.All(new[] { Display, Both }, rel => Assert.Equal(Stock(rel, true), mod.Read(rel)));
        }
    }

    [Fact] // [AC-booth-realign-9]
    public void Swapped_ReapplyBuildsOnTarget()
    {
        using var mod = HandedOver(hidden: false, swapped: true);
        Ok(mod.AnimateScreen(3));
        Assert.Equal(2, mod.Status.ScreenAnimated);
        using var fresh = new BoothSyntheticMod(newRelease: true);
        Ok(fresh.AnimateLaptop());
        Ok(fresh.AnimateScreen());
        Ok(fresh.AnimateScreen(3));
        Assert.All(Booths, rel => Assert.Equal(fresh.Read(rel), mod.Read(rel)));
        Assert.Equal(Sha(Stock(Desk, true)), (string)mod.Entry(Desk)["OriginalSha"]!);
    }

    [Fact] // [AC-booth-realign-5]
    public void RolledBack_BehavesAsBeforeTheRepair()
    {
        using var mod = new BoothSyntheticMod(newRelease: false);
        Ok(mod.AnimateLaptop());
        Ok(mod.AnimateScreen());
        byte[] state = File.ReadAllBytes(mod.StatePath);
        mod.HandOver(Desk, Stock(Desk, true), Fixture("new/animated/desk.avfx"), "None", null, 2);
        File.WriteAllBytes(mod.StatePath, state);   // the update was undone: the record is back, the clean copy is left over
        Assert.Equal(2, mod.Status.ScreenAnimated);
        Ok(mod.ClearScreen());
        Assert.Equal(Stock(Desk, false), mod.Read(Desk));
    }

    [Fact] // [EDGE-booth-realign-32]
    public void CrashedBetweenWrites_ClearAndReapplyUseTarget()
    {
        using (var mod = HandedOver(hidden: false, swapped: false))
        {
            Assert.Equal((0, 0), (mod.Status.LaptopAnimated, mod.Status.ScreenAnimated));   // not counted until the files are in
            Ok(mod.AnimateScreen(3));
            Assert.Equal(2, mod.Status.ScreenAnimated);
            Assert.Equal(Sha(Stock(Desk, true)), (string)mod.Entry(Desk)["OriginalSha"]!);
        }
        using (var mod = HandedOver(hidden: false, swapped: false))
        {
            Ok(mod.ClearScreen());
            Assert.Equal(Stock(Desk, true), mod.Read(Desk));
        }
    }

    [Fact] // [AC-booth-realign-9]
    public void InterruptedReapplyThenRepair_KeepsTheAtlasInUse()
    {
        using var mod = new BoothSyntheticMod(newRelease: false);
        Ok(mod.AnimateScreen());
        void WhileDeskIsLocked(Action run)
        {
            using var hold = new FileStream(mod.PathOf(Desk), FileMode.Open, FileAccess.Read, FileShare.Read);
            run();
        }
        WhileDeskIsLocked(() => Assert.NotEmpty(mod.AnimateScreen(3).Failures));   // the desk still plays picture 1
        Assert.True(File.Exists(mod.Atlas(1, "screen")));

        byte[] made = Pickles_Playlist_Editor.Utils.Avfx.AvfxScreenAtlas.Animate(Stock(Desk, true),
            new HashSet<string> { "vfx/dj_display/custom_screen.atex" }, ScreenLayer(1), Pickles_Playlist_Editor.Utils.Avfx.V6UvMap.Pinned, out _)!;
        mod.HandOver(Desk, Stock(Desk, true), made, "None", null, 1);   // the picture the file really plays
        mod.Write(Desk, made);
        WhileDeskIsLocked(() => mod.AnimateScreen(4));
        Assert.True(File.Exists(mod.Atlas(1, "screen")));   // still in use, so never tidied away
        Ok(mod.AnimateScreen(5));
        Assert.False(File.Exists(mod.Atlas(1, "screen")));
        Assert.Equal(Sha(Stock(Desk, true)), (string)mod.Entry(Desk)["OriginalSha"]!);
    }

    private static Pickles_Playlist_Editor.Utils.Avfx.AtlasLayer ScreenLayer(int generation) => new(
        $"vfx/ppe_v6_atlas/0badf00d_{generation}_screen.atex", Pickles_Playlist_Editor.Utils.Tex.AtlasGrids.For(Pickles_Playlist_Editor.Utils.Tex.AtlasGrids.Screen, 2)!,
        new Pickles_Playlist_Editor.Utils.Tex.FrameTimeline(new[] { 0, 3 }, 6));
}
