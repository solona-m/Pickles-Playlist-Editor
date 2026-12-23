using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils.Blend;
using Pickles_Playlist_Editor.Utils.Tex;
using Xunit;

namespace ScdAudioTests;

/// <summary>Songs named "Off" are songs; only the audio-less placeholder is pinned (#37).</summary>
public class PlaylistOffSongTests
{
    private static Option O(string name, string? rel = null)
    {
        var o = new Option { Name = name };
        if (rel != null) o.Files["sound/bpmloop.scd"] = rel;
        return o;
    }

    [Theory] // [AC-ple-issue-batch-3] [EDGE-ple-issue-batch-35]
    [InlineData(true)]
    [InlineData(false)]
    public void SplitOff_PinsThePlaceholder_KeepsTheSong(bool placeholderFirst)
    {
        Option pin = O("Off"), song = O("OFF", "off.scd"), a = O("A", "a.scd");
        var options = placeholderFirst ? new List<Option> { pin, a, song } : new List<Option> { song, a, pin };
        var (off, songs) = Playlist.SplitOff(options);
        Assert.Same(pin, off);
        Assert.Equal(options.Where(o => o != pin), songs);
        Assert.Equal(songs, Playlist.MergeSongs(options));
        var rels = SortAnalysis.UncachedRels(new[] { new Playlist { Name = "p", Options = options } }, o => Playlist.GetScdPath(o) ?? "", _ => false);
        Assert.Contains("off.scd", rels);
    }

    [Fact] // [AC-ple-issue-batch-3] [EDGE-ple-issue-batch-5]
    public void MergeSongs_CarriesAnOffWithAudio_EvenWhenPinned()
    {
        Option only = O("Off", "off.scd"), a = O("A", "a.scd");
        var options = new List<Option> { only, a };
        Assert.Same(only, Playlist.SplitOff(options).off);
        Assert.Equal(options, Playlist.MergeSongs(options));
        Assert.Equal(new[] { a }, Playlist.MergeSongs(new List<Option> { O("Off"), a }));
        string root = RuntimeTargetTests.RepoRoot();
        Assert.Contains("PlanMerge(Options, sources)", File.ReadAllText(Path.Combine(root, "Playlist.cs")));
        Assert.Contains("Playlist.PlanMerge(_target.Options, sources)", File.ReadAllText(Path.Combine(root, "ui/MergePlaylistsDialog.xaml.cs")));
    }

    [Fact] // [AC-ple-issue-batch-3] [EDGE-ple-issue-batch-5] [EDGE-ple-issue-batch-40]
    public void PlanMerge_NeverDiscardsAnOffWithAudio_DropsOtherDuplicates()
    {
        Option silent = O("Off", "silent.scd"), real = O("OFF", "real.scd"), other = O("off", "other.scd"), stats = O("off (128 BPM) [Am] (00:03:41)", "stats.scd"), a2 = O("a", "a2.scd"), b = O("B", "b.scd");
        var one = new Playlist { Name = "1", Options = new() { silent, real, stats, a2, b } };
        var two = new Playlist { Name = "2", Options = new() { O("Off"), other, O("b", "b2.scd") } };
        var (moving, discarded) = Playlist.PlanMerge(new() { O("Off"), O("A", "a.scd") }, new[] { one, two });
        Assert.Equal(new[] { silent, real, stats, b, other }, moving.Select(m => m.song));
        Assert.Equal(new[] { "a", "b" }, discarded.Select(s => s.Name)); // these keep their old path, so a queued one shows as missing
    }

    [Fact] // [AC-ple-issue-batch-3] [EDGE-ple-issue-batch-5]
    public void PlanMerge_KeepsUnnamedSongs_DropsSparePlaceholders()
    {
        Option x = O("", "x.scd"), y = O("   ", "y.scd"), z = O(" (128 BPM)", "z.scd");
        var source = new Playlist { Name = "1", Options = new() { O("Off"), O("off"), x, y, z } };
        var (moving, discarded) = Playlist.PlanMerge(new() { O("Off") }, new[] { source });
        Assert.Equal(new[] { x, y, z }, moving.Select(m => m.song));
        Assert.Empty(discarded);
    }

    [Fact] // [EDGE-ple-issue-batch-4]
    public void NoOff_NullNames_NothingLost()
    {
        var options = new List<Option> { O("A"), new() { Name = null! }, O("B") };
        var (off, songs) = Playlist.SplitOff(options);
        Assert.Null(off);
        Assert.Equal(options, songs);
    }
}

public class IssueBatchTests
{
    private static KeyValuePair<string, string> F(string k, string v) => new(k, v);

    [Fact] // [AC-ple-issue-batch-1] [EDGE-ple-issue-batch-1]
    public void TitleAndAlbum_SemicolonKept_ArtistSplit()
    {
        var tags = SourceTagReader.FromFields(new[] { F("title", "Song; Part 2"), F("album", "Love; Love"), F("artist", "A; B; a") });
        Assert.Equal("Song; Part 2", tags.Title);
        Assert.Equal("Love; Love", tags.Album);
        Assert.Equal("A, B", tags.Artist);
        var twice = SourceTagReader.FromFields(new[] { F("title", "Love;Love"), F("album", "Best Of;best of"), F("artist", "X") });
        Assert.Equal(("Love", "Best Of"), (twice.Title, twice.Album)); // a repeated tag, joined by ffmpeg
        var one = SourceTagReader.FromFields(new[] { F("title", "Song; Part 2"), F("artist", "X") });
        Assert.Equal("Song; Part 2 - X", Playlist.ImportOptionName(null, true, one, null, "file", []));
    }

    [Theory] // [AC-ple-issue-batch-2] [EDGE-ple-issue-batch-2]
    [InlineData(1, 2048)]
    [InlineData(2048, 1)]
    [InlineData(1, 1)]
    [InlineData(1024, 512)]
    public void Fill_ExtremeShapes_ExactSize_Quick(int width, int height)
    {
        var watch = Stopwatch.StartNew();
        var image = ImageOps.FitTo(new BgraImage(width, height), 1024, 512, FitMode.Fill);
        Assert.Equal((1024, 512), (image.Width, image.Height));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{watch.Elapsed}");
    }

    [Fact] // [EDGE-ple-issue-batch-3]
    public void FitLetterboxes_StretchCovers()
    {
        var white = new BgraImage(10, 10);
        Array.Fill(white.Pixels, (byte)255);
        var fit = ImageOps.FitTo(white, 40, 20, FitMode.Fit);
        var stretch = ImageOps.FitTo(white, 40, 20, FitMode.Stretch);
        int Px(BgraImage i, int x) => i.Pixels[(10 * i.Width + x) * 4];
        Assert.True(Px(fit, 0) < 10 && Px(fit, 20) > 245);
        Assert.True(Px(stretch, 0) > 245 && Px(stretch, 39) > 245);
    }

    private const int Rate = 44100, Margin = 661, Fade = 1323;

    // Half a second of 220 Hz pad with optional clicks; "raw" is the same sound `shift` frames later.
    private static (float[] S, float[] R) Beat(int shift, bool clicks, double padAmp, double sawHz = 0)
    {
        int n = Rate / 2;
        double V(double t)
        {
            double v = sawHz == 0 ? padAmp * Math.Sin(2 * Math.PI * 220 * t / Rate) : 0;
            for (int h = 1; sawHz > 0 && h * sawHz < 12000; h++) v += padAmp * 0.6 / h * Math.Sin(2 * Math.PI * h * sawHz * t / Rate);
            if (clicks)
                foreach (double at in new[] { 0.0, n / 2.0, n })
                    if (t >= at && t < at + 900) v += 0.8 * Math.Exp(-(t - at) / 200) * Math.Sin(2 * Math.PI * 3000 * (t - at) / Rate);
            return v;
        }
        var s = new float[(n + Margin) * 2];
        var r = new float[(n + 2 * Margin) * 2];
        for (int i = 0; i < s.Length / 2; i++) s[i * 2] = s[i * 2 + 1] = (float)V(i);
        for (int i = 0; i < r.Length / 2; i++) r[i * 2] = r[i * 2 + 1] = (float)V(i - Margin - shift);
        return (s, r);
    }

    [Theory] // [AC-ple-issue-batch-14]
    [InlineData(0)]
    [InlineData(300)]
    [InlineData(-450)]
    public void SpliceLag_PadHeavyBeat_FollowsTheAttacks(int shift)
    {
        var (s, r) = Beat(shift, clicks: true, padAmp: 0.4);
        int splice = Rate / 8;
        Assert.InRange(SpliceAlign.SpliceLag(s, r, splice, Fade, Margin, Rate) - shift, -3, 3);
    }

    [Theory] // [AC-ple-issue-batch-14] a buzzing tone ripples as hard as the clicks rise
    [InlineData(82.4, 0)]
    [InlineData(110, 0)]
    [InlineData(196, 0)]
    [InlineData(311.1, 0)]
    [InlineData(82.4, 300)]
    [InlineData(110, 300)]
    [InlineData(311.1, 300)]
    [InlineData(82.4, -450)]
    [InlineData(110, -450)]
    [InlineData(311.1, -450)]
    public void SpliceLag_RichTone_FollowsTheAttacks(double hz, int shift)
    {
        var (s, r) = Beat(shift, clicks: true, padAmp: 0.4, sawHz: hz);
        Assert.InRange(SpliceAlign.SpliceLag(s, r, Rate / 8, Fade, Margin, Rate) - shift, -3, 3);
    }

    [Fact] // [EDGE-ple-issue-batch-26]
    public void SpliceLag_NoAttacks_KeepsTheBestCorrelation()
    {
        var (s, r) = Beat(40, clicks: false, padAmp: 0.4);
        // Any whole number of pad periods from the true shift is as good.
        const double period = Rate / 220.0;
        double off = (SpliceAlign.SpliceLag(s, r, Rate / 8, Fade, Margin, Rate) - 40) / period;
        Assert.InRange(off - Math.Round(off), -0.01, 0.01);
        Assert.Equal(0, SpliceAlign.SpliceLag(new float[s.Length], new float[r.Length], Rate / 8, Fade, Margin, Rate));
    }
}

public class IssueBatchWiringTests
{
    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

    [Fact] // [AC-ple-issue-batch-6] [EDGE-ple-issue-batch-9] [EDGE-ple-issue-batch-10]
    public void LoadPlaylists_KeepsTheSearch_ReadsItOnTheUiThread()
    {
        string load = YtDlpLimitsTests.Method(Src("ui/MainWindowCore.cs"), "public void LoadPlaylists()");
        YtDlpLimitsTests.InOrder(load, "HasThreadAccess", "TryEnqueue", "LoadPlaylists(SearchText)");
        Assert.Contains("LoadPlaylists(\"\")", string.Concat(Directory.GetFiles(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui"), "MainWindow*.cs").Select(File.ReadAllText)).Replace("string.Empty", "\"\""));
    }

    [Fact] // [AC-ple-issue-batch-5] [EDGE-ple-issue-batch-8]
    public void Export_FolderAndFile_AvoidDeviceNames()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        Assert.Contains("Playlist.AvoidDeviceName(SanitizeFileName(playlist.Name))", menu);
        Assert.Contains("Playlist.AvoidDeviceName(SanitizeFileName(OptionStatsNaming.BaseName(option.Name)))", menu);
    }

    [Fact] // [AC-ple-issue-batch-13] [EDGE-ple-issue-batch-25] [EDGE-ple-issue-batch-37]
    public void EveryScdMove_IsReported_ToTheUiThread()
    {
        foreach (var (file, count) in new[] { ("Library.cs", 1), ("Playlist.cs", 3), ("ui/MainWindow.DragDrop.cs", 2) })
        {
            string src = Src(file);
            int pairs = Regex.Matches(src, @"EnergyDetector\.UpdateCacheForSCD\((\w+), (\w+)\);\s*(?:Utils\.)?SongFileMoves\.Report\(\1, \2\);").Count;
            // The playlist's own helper reports contained paths, so a leading slash in the JSON keeps the mod folder.
            if (file == "Playlist.cs" && src.Contains("SongFileMoves.Report(ModPath.ResolveInside(modRoot, oldRel) ?? oldFull, ModPath.ResolveInside(modRoot, newRel) ?? newFull);")) pairs++;
            Assert.Equal(count, pairs);
            Assert.Equal(count, Regex.Matches(src, @"EnergyDetector\.UpdateCacheForSCD\(").Count);
        }
        Assert.Contains("SongFileMoves.Moved += (from, to) => _uiDispatcherQueue.TryEnqueue(() => _blendQueue.Remap(from, to));", Src("ui/MainWindow.BlendQueue.cs"));
        Assert.Contains("Shortened = analysed.Where(x => x.A.Shortened)", Src("Utils/Blend/BlendJob.cs"));
        Assert.Contains("Path.GetFileName(newFull)", Src("Utils/SongFileMoves.cs"));
    }

    [Fact] // [EDGE-ple-issue-batch-34]
    public void NewStrings_InAllSevenLocales()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["Sort_Cancelled"] = [], ["Blend_SkipTooShort"] = [], ["Blend_LongPause"] = ["{0}"], ["Dances_CheckingEffects"] = [], ["Dances_EffectsTooBig"] = ["{0:0.#}", "{1}"],
        };
        var dirs = Directory.GetDirectories(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings"));
        Assert.Equal(7, dirs.Length);
        foreach (string d in dirs)
        {
            var data = XDocument.Load(Path.Combine(d, "Resources.resw")).Root!.Elements("data").ToDictionary(e => (string)e.Attribute("name")!, e => (string)e.Element("value")!);
            foreach (var (key, holes) in expected)
            {
                Assert.Equal(holes, Regex.Matches(data[key], @"\{[^}]*\}").Select(m => m.Value).OrderBy(x => x));
                Assert.DoesNotMatch(@"\bAI\b", data[key]);
            }
        }
        Assert.Contains("BlendSkipReason.TooShort => AppStrings.Blend_SkipTooShort", Src("ui/MainWindow.Blend.cs"));
    }
}
