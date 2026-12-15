using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

public class BlendPreviewTests
{
    [Fact] // [AC-dj-blend-2]
    public void BlendPreview_DefaultName_FirstFree_BaseName()
    {
        Assert.Equal("Blend 1", BlendPreview.DefaultName(Array.Empty<string>()));
        Assert.Equal("Blend 3", BlendPreview.DefaultName(new[] { "Blend 1", "blend 2 (128 BPM) [E7]" }));
    }

    [Theory] // [AC-dj-blend-2] [EDGE-dj-blend-3]
    [InlineData("", "Empty")]
    [InlineData("   ", "Empty")]
    [InlineData(" (128 BPM)", "Empty")]
    [InlineData(" [E7]", "Empty")]
    [InlineData("a/b", "Invalid")]
    [InlineData("a:b", "Invalid")]
    [InlineData("Mix.", "TrailingDot")]
    [InlineData("Mix ", "TrailingDot")]
    [InlineData("Friday mix", "None")]
    public void BlendPreview_Validate_Cases(string name, string expected)
    {
        Assert.Equal(expected, BlendPreview.Validate(name, Array.Empty<string>()).ToString());
    }

    [Theory] // QA: the import strips stats parts and tags, so they can't make a used name new
    [InlineData("Blend 1 (128 BPM)")]
    [InlineData("Blend 1 [E7]")]
    [InlineData("Blend 1 [8A]")]
    [InlineData("blend 1 (5 BPM)")]
    public void BlendPreview_Validate_TakenIgnoresStatsParts(string name)
    {
        Assert.Equal(BlendNameError.Taken, BlendPreview.Validate(name, new[] { "Blend 1 (128 BPM) [8A] (00:10:00)" }));
    }

    [Theory] // QA: "Off" is the group's own option, even before Blends exists
    [InlineData("Off")]
    [InlineData("off")]
    public void BlendPreview_Validate_OffIsTaken(string name)
    {
        Assert.Equal(BlendNameError.Taken, BlendPreview.Validate(name, Array.Empty<string>()));
    }

    [Fact] // [AC-blend-default-name-9] [EDGE-blend-default-name-35]
    public void BlendPreview_MaxNameLength_Is120()
    {
        Assert.Equal(120, BlendPreview.MaxNameLength);
    }

    [Fact] // [EDGE-dj-blend-3] [AC-blend-default-name-9] [EDGE-blend-default-name-35]
    public void BlendPreview_Validate_Length()
    {
        Assert.Equal(BlendNameError.None, BlendPreview.Validate(new string('a', BlendPreview.MaxNameLength), Array.Empty<string>()));
        Assert.Equal(BlendNameError.TooLong, BlendPreview.Validate(new string('a', BlendPreview.MaxNameLength + 1), Array.Empty<string>()));
    }

    [Fact] // [EDGE-dj-blend-4]
    public void BlendPreview_Validate_Taken_IgnoresStatsEnergyCase()
    {
        var names = new[] { "Friday Mix (128 BPM) (00:05:00) [E7]" };
        Assert.Equal(BlendNameError.Taken, BlendPreview.Validate("friday mix", names));
        Assert.Equal(BlendNameError.None, BlendPreview.Validate("Friday Mix 2", names));
    }

    [Fact] // [AC-dj-blend-3] [AC-blend-drag-17] [EDGE-blend-drag-39]
    public void BlendPreview_EstimateLength()
    {
        var d = new TimeSpan?[] { TimeSpan.FromSeconds(65), TimeSpan.FromSeconds(65) };
        // 2 × (65 − 5 s padding) − 16 bars at 120 BPM (32 s)
        Assert.Equal(TimeSpan.FromSeconds(88), BlendPreview.EstimateLength(d, new int?[] { 120, 120 }, new BlendOptions()));
        Assert.Equal(TimeSpan.FromSeconds(112), BlendPreview.EstimateLength(d, new int?[] { 120, 120 }, new BlendOptions(BeatMatch: false)));
        // too far apart: a cut on the beat shares only the 8 ms ramp
        Assert.Equal(119.992, BlendPreview.EstimateLength(d, new int?[] { 100, 128 }, new BlendOptions())!.Value.TotalSeconds, 3);
        Assert.Equal(120 - 16 * 4 * 60 / 124.0, BlendPreview.EstimateLength(d, new int?[] { 124, 110 }, new BlendOptions())!.Value.TotalSeconds, 3);
        Assert.Equal(TimeSpan.FromSeconds(112), BlendPreview.EstimateLength(d, new int?[] { null, 120 }, new BlendOptions()));
        Assert.Null(BlendPreview.EstimateLength(new TimeSpan?[] { TimeSpan.FromSeconds(65), null }, new int?[] { 120, 120 }, new BlendOptions()));
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "BlendPreview.cs"));
        Assert.Contains("WithinBeatMatch(", src);
        Assert.Contains("BlendPlanner.CutRampSec", src);
    }

    [Fact] // [AC-dj-blend-3] [EDGE-dj-blend-29]
    public void BlendPreview_OverOneHour_Flagged()
    {
        var d = new TimeSpan?[] { TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(40) };
        var e = BlendPreview.EstimateLength(d, new int?[] { 120, 120 }, new BlendOptions());
        Assert.True(BlendPreview.IsTooLong(e));
        Assert.False(BlendPreview.IsTooLong(TimeSpan.FromMinutes(59)));
        Assert.False(BlendPreview.IsTooLong(null));
    }

    [Fact] // [AC-blend-drums-first-8] [EDGE-blend-drums-first-24]
    public void BlendPreview_Estimate_IgnoresDrumsFirst()
    {
        var d = new TimeSpan?[] { TimeSpan.FromSeconds(65), TimeSpan.FromSeconds(65) };
        foreach (var bpms in new[] { new int?[] { 120, 120 }, new int?[] { 100, 128 }, new int?[] { 124, 110 }, new int?[] { null, 120 } })
            foreach (var o in new[] { new BlendOptions(), new BlendOptions(BeatMatch: false), new BlendOptions(Bars: 32, BassSwap: false) })
                Assert.Equal(BlendPreview.EstimateLength(d, bpms, o), BlendPreview.EstimateLength(d, bpms, o with { DrumsFirst = true }));
    }

    [Fact] // [AC-blend-stem-moves-7] [AC-blend-stem-moves-12] [EDGE-blend-stem-moves-27]
    public void EstimateLength_PairBars()
    {
        var two = new TimeSpan?[] { TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(200) };
        var three = new TimeSpan?[] { TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(200) };
        var o = new BlendOptions(Bars: 32);
        Assert.Equal(BlendPreview.EstimateLength(two, new int?[] { 120, 120 }, o), BlendPreview.EstimateLength(two, new int?[] { 120, 120 }, o, null));
        // 2 × 195 s − 64 bars at 120 BPM (128 s)
        Assert.Equal(TimeSpan.FromSeconds(262), BlendPreview.EstimateLength(two, new int?[] { 120, 120 }, o, new int?[] { 64 }));
        // the first pair uses the pane's 32 bars (64 s), the second its own 16 (32 s)
        Assert.Equal(TimeSpan.FromSeconds(3 * 195 - 64 - 32), BlendPreview.EstimateLength(three, new int?[] { 120, 120, 120 }, o, new int?[] { null, 16 }));
        // unknown BPM keeps the 8 s fallback whatever the length
        Assert.Equal(TimeSpan.FromSeconds(390 - 8), BlendPreview.EstimateLength(two, new int?[] { null, 120 }, o, new int?[] { 64 }));
        // no key caps: a 64-bar choice the planner would cap to 8 still counts 64 here (accepted)
        Assert.Equal(TimeSpan.FromSeconds(262), BlendPreview.EstimateLength(two, new int?[] { 120, 120 }, o, new int?[] { 64 }));
    }
}
