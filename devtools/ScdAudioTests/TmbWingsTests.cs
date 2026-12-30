using Pickles_Playlist_Editor.Utils.Tmb;
using Xunit;
using W = ScdAudioTests.DanceWingFixtures;

namespace ScdAudioTests;

// Recognising and removing the wing event older DJ packs put in each dance.
public sealed class TmbWingsTests
{
    [Theory] // [EDGE-dance-shared-wings-8] [EDGE-dance-shared-wings-9]
    [InlineData("vfx/pickles18.avfx", true)]
    [InlineData("VFX\\Pickles18.AVFX", true)]
    [InlineData("/vfx/pickles18.avfx", true)]
    [InlineData("vfx/custom/pickles18.avfx", false)]
    [InlineData("vfx/pickles180.avfx", false)]
    [InlineData("xvfx/pickles18.avfx", false)]
    [InlineData("vfx/pickles18.avfx2", false)]
    [InlineData("", false)]
    public void IsWingPath_ExactPathOnly(string path, bool expected) => Assert.Equal(expected, TmbWings.IsWingPath(path));

    [Theory] // [EDGE-dance-shared-wings-8]
    [InlineData("vfx/pickles18.avfx")]
    [InlineData("VFX\\pickles18.avfx")]
    public void Strip_LegacyBlock_LeavesTheRest(string spelling)
    {
        byte[] old = W.Tmb(W.OldBlock(spelling).Prepend(W.Anim).ToArray());
        byte[] result = TmbWings.Strip(old, W.DjSet(), out bool doubled);
        Assert.False(doubled);
        Assert.Equal(W.Clean(), result);
        Assert.Same(result, TmbWings.Strip(result, W.DjSet(), out _)); // a second pass changes nothing
    }

    public static TheoryData<string> Ambiguous => new() { "own track", "async", "two events", "outside the block" };

    [Theory, MemberData(nameof(Ambiguous))] // [EDGE-dance-shared-wings-11] [EDGE-dance-shared-wings-12] [EDGE-dance-shared-wings-13]
    public void Examine_Ambiguous_UnrecognisedAndStripThrows(string kind)
    {
        var tracks = kind switch
        {
            "own track" => W.Block.Prepend(new WingItem[] { W.Wing }),
            "async" => new[] { W.Block[0], new WingItem[] { W.Dj[3], new("C173", W.Wing), W.Dj[4] } },
            "two events" => new[] { W.Block[0], new WingItem[] { W.Dj[3], W.Wing, W.Wing } },
            _ => W.Block.Prepend(new WingItem[] { W.Wing, "vfx/guitar.avfx" }),
        };
        byte[] tmb = W.Tmb(tracks.Prepend(W.Anim).ToArray());
        var finding = TmbWings.Examine(TmbBinary.Walk(tmb), W.DjSet());
        Assert.Equal(WingTrigger.Unrecognised, finding.Kind);
        Assert.NotEmpty(finding.Problem);
        Assert.Throws<TmbFormatException>(() => TmbWings.Strip(tmb, W.DjSet(), out _));
    }

    [Fact] // [EDGE-dance-shared-wings-14]
    public void Strip_DoubledBlock_RemovesWingAndFlagsDoubled()
    {
        byte[] tmb = W.Tmb(W.OldBlock().Concat(W.Block).Prepend(W.Anim).ToArray());
        byte[] result = TmbWings.Strip(tmb, W.DjSet(), out bool doubled);
        Assert.True(doubled);
        Assert.Equal(0, W.Count(result, W.Wing));
        Assert.All(W.Dj, p => Assert.Equal(2, W.Count(result, p)));
    }

    [Fact] // [EDGE-dance-shared-wings-26]
    public void Strip_SurvivingEntriesUnchanged()
    {
        WingItem[][] Tracks(WingItem[][] block) => block.Prepend(new WingItem[] { new("C042"), new("C012", "vfx/guitar.avfx", 7), new("C010", "face_smile") })
            .Prepend(W.Anim).ToArray();
        byte[] old = W.Tmb(Tracks(W.OldBlock()));
        Assert.Equal(old, TmbSplice.Rebuild(old)); // the fixture is a file this app can rebuild exactly
        Assert.Equal(W.Tmb(Tracks(W.Block)), TmbWings.Strip(old, W.DjSet(), out _));
    }

    [Fact] // [EDGE-dance-shared-wings-31]
    public void Strip_NonAsciiString_Refused()
    {
        byte[] tmb = W.Tmb(W.OldBlock().Prepend(new WingItem[] { "vfx/caf\u00e9.avfx" }).ToArray());
        Assert.Throws<TmbFormatException>(() => TmbWings.Strip(tmb, W.DjSet(), out _));
    }
}
