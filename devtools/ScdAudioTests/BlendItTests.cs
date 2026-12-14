using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScdAudioTests;

public class BlendItTests
{
    private static List<BlendSource> Songs(int n) => Enumerable.Range(1, n).Select(i => new BlendSource($"Artist{i} - Song{i}", "P", $"p\\{i}.scd")).ToList();

    [Theory] // [AC-cue-queue-blend-it-7] [EDGE-cue-queue-blend-it-20] [EDGE-cue-queue-blend-it-21]
    [InlineData(9, 3, "3,3,3")]
    [InlineData(10, 3, "3,3,4")]
    [InlineData(11, 3, "3,3,3,2")]
    [InlineData(2, 3, "2")]
    [InlineData(3, 3, "3")]
    [InlineData(4, 3, "4")]
    [InlineData(7, 2, "2,2,3")]
    [InlineData(1, 3, "")]
    [InlineData(0, 3, "")]
    [InlineData(6, 0, "2,2,2")]  // size clamped to 2
    [InlineData(5, 1, "2,3")]
    [InlineData(12, 11, "10,2")] // size clamped to 10
    public void Groups_ConsecutiveWithLeftoverRule(int songs, int size, string expected)
    {
        var list = Enumerable.Range(1, songs).ToList();
        var groups = BlendIt.Groups(list, size);
        Assert.Equal(expected, string.Join(",", groups.Select(g => g.Count)));
        if (songs >= 2) Assert.Equal(list, groups.SelectMany(g => g)); // order kept, nothing lost
        Assert.Equal(groups.Count, BlendIt.MixCount(songs, size));
        Assert.All(groups, g => Assert.InRange(g.Count, 2, 11));
    }

    [Fact] // [AC-cue-queue-blend-it-7] [EDGE-cue-queue-blend-it-28]
    public void TargetName_Numbered()
    {
        Assert.Equal("P Blends", BlendIt.TargetName("P", new[] { "P", "Blends" }));
        Assert.Equal("P Blends 2", BlendIt.TargetName("P", new[] { "p blends" }));
        Assert.Equal("P Blends 4", BlendIt.TargetName("P", new[] { "P Blends", "P Blends 2", "P BLENDS 3" }));
    }

    [Fact] // [AC-cue-queue-blend-it-7] [EDGE-cue-queue-blend-it-29]
    public void MixNames_DistinctAcrossGroups()
    {
        var taken = new List<string>();
        for (int i = 0; i < 3; i++) taken.Add(BlendIt.NextMixName(new[] { "", "" }, taken));
        Assert.Equal(new[] { "Blend 1", "Blend 2", "Blend 3" }, taken);

        var named = new List<string>();
        for (int i = 0; i < 2; i++) named.Add(BlendIt.NextMixName(new[] { "A - X", "B - Y" }, named));
        Assert.Equal(2, named.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact] // [AC-cue-queue-blend-it-8] [EDGE-cue-queue-blend-it-31]
    public void GroupSize_ParseAndClamp()
    {
        Assert.Equal(3, Settings.ParseBlendItGroupSize(null));
        Assert.Equal(3, Settings.ParseBlendItGroupSize("5"));
        Assert.Equal(3, Settings.ParseBlendItGroupSize(1));
        Assert.Equal(2, Settings.ParseBlendItGroupSize(2));
        Assert.Equal(10, Settings.ParseBlendItGroupSize(10));
        Assert.Equal(3, Settings.ParseBlendItGroupSize(11));
        Assert.Equal(6, Settings.ParseBlendItGroupSize(6L));
        Assert.Equal(3, Settings.ParseBlendItGroupSize(-4));
    }

    [Fact] // [AC-cue-queue-blend-it-9] [EDGE-cue-queue-blend-it-23]
    public async Task Runner_ContinuesAfterGroupFailure()
    {
        var groups = BlendIt.Groups(Songs(12), 3);
        var r = await BlendItRunner.RunAsync(groups, (k, g, ct) => k switch
        {
            1 => throw new BlendTooLongException(TimeSpan.FromHours(2)),
            2 => throw new BlendNotEnoughSongsException(Array.Empty<(string, BlendSkipReason, string)>()),
            _ => Task.FromResult($"Mix {k}"),
        }, CancellationToken.None);
        Assert.False(r.Cancelled);
        Assert.False(r.Stopped);
        Assert.Equal(new[] { "Mix 0", null, null, "Mix 3" }, r.Groups.Select(g => g.SavedName));
        Assert.IsType<BlendTooLongException>(r.Groups[1].Error);
        Assert.IsType<BlendNotEnoughSongsException>(r.Groups[2].Error);
        Assert.Equal(2, r.Saved);
    }

    [Fact] // [AC-cue-queue-blend-it-9] [EDGE-cue-queue-blend-it-25]
    public async Task Runner_CancelKeepsSaved()
    {
        using var cts = new CancellationTokenSource();
        var called = new List<int>();
        var r = await BlendItRunner.RunAsync(BlendIt.Groups(Songs(12), 3), async (k, g, ct) =>
        {
            called.Add(k);
            if (k == 2) { cts.Cancel(); ct.ThrowIfCancellationRequested(); }
            await Task.Yield();
            return $"Mix {k}";
        }, cts.Token);
        Assert.True(r.Cancelled);
        Assert.Equal(2, r.Saved);
        Assert.Equal(new[] { 0, 1, 2 }, called);
    }

    [Fact] // [AC-cue-queue-blend-it-9] [EDGE-cue-queue-blend-it-24]
    public async Task Runner_StopsOnFatal()
    {
        foreach (var fatal in new Exception[] { new BlendNoDiskSpaceException(1), new PenumbraMetaException("changed"), new PlaylistSaveException("T") })
        {
            var called = new List<int>();
            var r = await BlendItRunner.RunAsync(BlendIt.Groups(Songs(9), 3), (k, g, ct) =>
            {
                called.Add(k);
                return k == 1 ? throw fatal : Task.FromResult("ok");
            }, CancellationToken.None);
            Assert.True(r.Stopped);
            Assert.Equal(new[] { 0, 1 }, called);
            Assert.Same(fatal, r.Groups[1].Error);
        }
        Assert.False(BlendItRunner.StopsRun(new BlendTooLongException(TimeSpan.FromHours(2))));
        Assert.False(BlendItRunner.StopsRun(new BlendTrackTooShortException("x")));
        Assert.False(BlendItRunner.StopsRun(new InvalidOperationException("taken")));
        Assert.False(BlendItRunner.StopsRun(new System.IO.IOException("x")));
    }

    [Fact] // [AC-cue-queue-blend-it-10] [EDGE-cue-queue-blend-it-30]
    public async Task Runner_NothingSaved()
    {
        var r = await BlendItRunner.RunAsync(BlendIt.Groups(Songs(6), 3), (k, g, ct) => throw new BlendTrackTooShortException("x"), CancellationToken.None);
        Assert.Equal(0, r.Saved);
        Assert.Equal(2, r.Groups.Count);
    }

    [Fact] // [AC-cue-queue-blend-it-10] [EDGE-cue-queue-blend-it-41]
    public async Task Runner_FirstSaveFailsNonFatal_SecondSaves()
    {
        var r = await BlendItRunner.RunAsync(BlendIt.Groups(Songs(6), 3), (k, g, ct) =>
            k == 0 ? throw new InvalidOperationException("taken meanwhile") : Task.FromResult("Mix"), CancellationToken.None);
        Assert.Equal(1, r.Saved);
        Assert.False(r.Stopped);
    }

    [Fact] // [EDGE-cue-queue-blend-it-39]
    public async Task Runner_PreCheckSkipsTooLong()
    {
        var called = new List<int>();
        var r = await BlendItRunner.RunAsync(BlendIt.Groups(Songs(6), 3), (k, g, ct) => { called.Add(k); return Task.FromResult("Mix"); },
            CancellationToken.None, g => g[0].ScdRel == "p\\1.scd" ? new BlendTooLongException(TimeSpan.FromHours(2)) : null);
        Assert.Equal(new[] { 1 }, called);
        Assert.IsType<BlendTooLongException>(r.Groups[0].Error);
        Assert.Equal(1, r.Saved);
    }

    [Fact] // [AC-cue-queue-blend-it-6]
    public void TargetName_LengthCapped()
    {
        string src = new string('s', 200);
        Assert.InRange(BlendIt.TargetName(src, Array.Empty<string>()).Length, 1, BlendPreview.MaxNameLength);
        Assert.EndsWith(" Blends 2", BlendIt.TargetName(src, new[] { BlendIt.TargetName(src, Array.Empty<string>()) }));
    }

    [Fact] // [AC-cue-queue-blend-it-9] [EDGE-cue-queue-blend-it-23]
    public async Task Runner_StrayCancelIsAFailedGroup()
    {
        var r = await BlendItRunner.RunAsync(BlendIt.Groups(Songs(9), 3), (k, g, ct) =>
            k == 0 ? throw new TaskCanceledException("timeout") : Task.FromResult("Mix"), CancellationToken.None);
        Assert.False(r.Cancelled);
        Assert.IsType<TaskCanceledException>(r.Groups[0].Error);
        Assert.Equal(2, r.Saved);
    }

    [Fact] // [EDGE-cue-queue-blend-it-39]
    public async Task Runner_PreCheckThrowing_IsAFailedGroup()
    {
        var r = await BlendItRunner.RunAsync(BlendIt.Groups(Songs(6), 3), (k, g, ct) => Task.FromResult("Mix"),
            CancellationToken.None, g => g[0].ScdRel == "p\\1.scd" ? throw new IOException("cache") : null);
        Assert.IsType<IOException>(r.Groups[0].Error);
        Assert.Equal(1, r.Saved);
    }

    [Theory] // [AC-cue-queue-blend-it-6]
    [InlineData(109, 109)]
    [InlineData(110, 109)]
    public void TargetName_LengthBoundary(int length, int stem) =>
        Assert.Equal(stem + " Blends".Length, BlendIt.TargetName(new string('s', length), Array.Empty<string>()).Length);

    [Fact] // [AC-cue-queue-blend-it-6]
    public void TargetName_NeverSplitsASurrogatePair()
    {
        string t = BlendIt.TargetName(new string('s', 108) + "😀x", Array.Empty<string>());
        Assert.Equal(new string('s', 108) + " Blends", t);
    }
}
