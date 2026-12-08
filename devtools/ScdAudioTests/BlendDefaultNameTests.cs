using System.IO;
using System.Linq;
using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

/// <summary>The default Blend name built from the queued songs ("Artist x Artist - Title x Title").</summary>
public class BlendDefaultNameTests
{
    private static string Name(params string[] songs) => BlendPreview.DefaultName(songs, System.Array.Empty<string>());
    private static string Taken(string[] songs, params string[] names) => BlendPreview.DefaultName(songs, names);

    private static void AssertValid(string name, string[] names)
    {
        Assert.Equal(BlendNameError.None, BlendPreview.Validate(name, names));
        Assert.True(name.Length <= BlendPreview.MaxNameLength, name);
    }

    [Fact] // [AC-blend-default-name-1] [EDGE-blend-default-name-1]
    public void DefaultName_ArtistsThenTitles_QueueOrder()
    {
        Assert.Equal("A x B - S1 x S2", Name("A - S1 [E7] (128 BPM) [8A Am] (00:03:45)", "B - S2"));
        Assert.Equal("B x A - S2 x S1", Name("B - S2", "A - S1"));
    }

    [Theory] // [AC-blend-default-name-1] [EDGE-blend-default-name-2] [EDGE-blend-default-name-3]
    [InlineData("A - S [E7] (Remix)", "A", "S (Remix)")]
    [InlineData("A - S (120 BPM) Live", "A", "S Live")]
    [InlineData("A - S (00:03:45) Edit", "A", "S Edit")]
    [InlineData("A - S [8A Am] Edit", "A", "S Edit")]
    [InlineData("A - S (Remix) [Live] Edit", "A", "S (Remix) [Live] Edit")]
    [InlineData("A   -   S    Two", "A", "S Two")]
    public void Parse_StripsStatsAnywhere_KeepsOtherBrackets(string song, string artist, string title)
    {
        Assert.Equal(new BlendSongName(artist, title), BlendAutoName.Parse(song));
    }

    [Fact] // [EDGE-blend-default-name-28]
    public void Parse_RemovesMidTitleNoteBracket()
    {
        Assert.Equal(new BlendSongName("A", "Plan Part 2"), BlendAutoName.Parse("A - Plan [A] Part 2"));
        Assert.Equal(new BlendSongName("A", "S Edit"), BlendAutoName.Parse("A - S [Am] Edit"));
    }

    [Fact] // [AC-blend-default-name-1]
    public void BlendAutoName_ReusesSharedPatterns()
    {
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "Blend", "BlendAutoName.cs"));
        Assert.DoesNotContain("GeneratedRegex", src);
        Assert.DoesNotContain("Regex.Replace(", src);
        Assert.DoesNotContain("Regex.Match", src);
        // The one local pattern only collapses whitespace; stats patterns come from their owners.
        Assert.DoesNotContain("new Regex(", src);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, "static readonly Regex "));
        Assert.Contains("Regex Spaces = new(@\"\\s+\");", src);
        foreach (var shared in new[] { "StatsNameParts.AnyBpm", "StatsNameParts.AnyLength", "StatsNameParts.AnyBracket", "OptionStatsNaming.EnergyTagAnywhere" })
            Assert.Contains(shared, src);
    }

    [Fact] // [AC-blend-default-name-2] [EDGE-blend-default-name-7]
    public void DefaultName_DuplicateArtistOnce_FirstSpelling()
    {
        Assert.Equal("Daft Punk x B - X x Y x Z", Name("Daft Punk - X", "daft punk - Y", "B - Z"));
    }

    [Fact] // [AC-blend-default-name-2] [EDGE-blend-default-name-4] [EDGE-blend-default-name-9]
    public void DefaultName_NoArtist_TitlesOnly_AndMixed()
    {
        Assert.Equal("Intro x Outro", Name("Intro", "Outro"));
        Assert.Equal("A x B - S1 x S2 x S3", Name("A - S1", "S2", "B - S3"));
    }

    [Fact] // [AC-blend-default-name-2] [EDGE-blend-default-name-5] [EDGE-blend-default-name-6]
    public void Parse_SplitsAtFirstDash_EmptySideIsTitleOnly()
    {
        Assert.Equal(new BlendSongName("A", "S - Extended Mix"), BlendAutoName.Parse("A - S - Extended Mix"));
        Assert.Null(BlendAutoName.Parse("- Title")!.Value.Artist);
        Assert.Null(BlendAutoName.Parse("A -")!.Value.Artist);
        Assert.Null(BlendAutoName.Parse(" - Title")!.Value.Artist);
    }

    [Fact] // [EDGE-blend-default-name-8]
    public void DefaultName_DuplicateTitlesKept()
    {
        Assert.Equal("A x B - S x S", Name("A - S", "B - S"));
    }

    [Fact] // [AC-blend-default-name-3] [EDGE-blend-default-name-12]
    public void DefaultName_EmptyQueue_FallsBackToBlendN()
    {
        Assert.Equal("Blend 2", Taken(System.Array.Empty<string>(), "Blend 1"));
        Assert.Equal("Blend 1", Name());
    }

    [Fact] // [EDGE-blend-default-name-13]
    public void DefaultName_OneSong()
    {
        Assert.Equal("A - S", Name("A - S"));
    }

    [Theory] // [AC-blend-default-name-3] [AC-blend-default-name-4] [EDGE-blend-default-name-20] [EDGE-blend-default-name-21] [EDGE-blend-default-name-22]
    [InlineData("", "X", true)]
    [InlineData("   ", "X", true)]
    [InlineData(null, "X", true)]
    [InlineData("X", "X", true)]
    [InlineData("X remix", "X", false)]
    [InlineData("x", "X", false)]
    [InlineData("X ", "X", false)]
    [InlineData("Typed", null, false)]
    [InlineData("", null, true)]
    public void IsAutoName_Cases(string? current, string? lastAuto, bool expected)
    {
        Assert.Equal(expected, BlendPreview.IsAutoName(current, lastAuto));
    }

    [Fact] // [AC-blend-default-name-5] [EDGE-blend-default-name-14]
    public void DefaultName_ManySongs_FitsWithMore()
    {
        var songs = Enumerable.Range(0, 10).Select(i => $"Artist{i:D2}abcdefgh - Title{i:D2}zyxwvuts").ToArray(); // 15 + 15
        string name = Name(songs);
        Assert.True(name.Length <= 80, name);
        Assert.EndsWith(" x …", name);
        Assert.StartsWith("Artist00abcdefgh", name);
        Assert.Contains(" - Title00zyxwvuts x Title01zyxwvuts", name);

        // Every song fits in exactly 80: no "…".
        string exact = Name(new string('a', 20) + " - " + new string('t', 20), new string('b', 20) + " - " + new string('u', 11)); // 20+3+20+3+20+3+11
        Assert.Equal(80, exact.Length);
        Assert.DoesNotContain("…", exact);
    }

    [Fact] // [AC-blend-default-name-5] [EDGE-blend-default-name-30]
    public void DefaultName_ThousandSongs_ResultOnly()
    {
        var songs = Enumerable.Range(0, 1000).Select(i => $"Artist {i} - Title {i}").ToArray();
        string name = Name(songs);
        Assert.True(name.Length <= 80, name);
        Assert.EndsWith(" x …", name);
        Assert.StartsWith("Artist 0", name);
        AssertValid(name, System.Array.Empty<string>());
    }

    [Fact] // [AC-blend-default-name-5] [EDGE-blend-default-name-15]
    public void DefaultName_OneLongSong_CutWithEllipsis()
    {
        string name = Name("A - " + new string('t', 116));
        Assert.True(name.Length <= 80);
        Assert.EndsWith("…", name);
        Assert.NotEqual(' ', name[^2]);
        Assert.NotEqual('.', name[^2]);

        // An emoji straddling the cut is never split.
        string emoji = "A - " + new string('t', 74) + "\U0001F600" + new string('t', 20); // the pair sits at 78-79
        string cut = Name(emoji);
        Assert.True(cut.Length <= 80);
        Assert.EndsWith("…", cut);
        for (int i = 0; i < cut.Length; i++)
            if (char.IsHighSurrogate(cut[i])) Assert.True(i + 1 < cut.Length && char.IsLowSurrogate(cut[i + 1]), $"lone surrogate at {i}");
            else if (char.IsLowSurrogate(cut[i])) Assert.True(i > 0 && char.IsHighSurrogate(cut[i - 1]), $"lone surrogate at {i}");

        // A cut just after the separator leaves no dangling dash.
        Assert.DoesNotContain(" -…", Name(new string('a', 77) + " - " + new string('t', 40)));
    }

    [Fact] // [AC-blend-default-name-6] [EDGE-blend-default-name-10]
    public void Parse_InvalidChars_ReplacedBySpace()
    {
        Assert.Equal(new BlendSongName("AC DC", "What"), BlendAutoName.Parse("AC/DC - What?"));
        Assert.Equal(new BlendSongName(null, "Song"), BlendAutoName.Parse("??? - Song"));
        Assert.Equal(new BlendSongName(null, "Artist"), BlendAutoName.Parse("Artist - ???"));
        Assert.Equal(new BlendSongName("A", "B C"), BlendAutoName.Parse("A - B\tC\u0001"));
    }

    [Fact] // [AC-blend-default-name-6] [EDGE-blend-default-name-11]
    public void DefaultName_UnreadableSongsSkipped()
    {
        Assert.Equal("A - S", Name("[E7]", "A - S"));
        Assert.Equal("Blend 1", Name("???", ""));
    }

    [Fact] // [AC-blend-default-name-6] [EDGE-blend-default-name-16]
    public void DefaultName_TrailingDotTrimmed()
    {
        Assert.Equal("A - Vol", Name("A - Vol."));
        Assert.Equal("Mr. X - Vol. 2", Name("Mr. X - Vol. 2"));
    }

    [Fact] // [AC-blend-default-name-6] [EDGE-blend-default-name-31]
    public void DefaultName_DotOnlyParts_NoDanglingSeparator()
    {
        Assert.Equal("A", Name("A - ..."));
        Assert.Equal("A - S", Name("A - S", "..."));
    }

    public static TheoryData<string[], string[]> HostileQueues() => new()
    {
        { new[] { "AC/DC - What?", "<|> - *:*" }, new string[0] },
        { Enumerable.Range(0, 50).Select(i => $"Artist {i} - Title {i}").ToArray(), new string[0] },
        { new[] { "A - " + new string('t', 200) }, new string[0] },
        { new[] { "\U0001F600 - \U0001F601", "B - " + new string('\u00e9', 90) }, new string[0] },
        { new[] { "[E7]", "(128 BPM)", "A - S [8A Am]" }, new string[0] },
        { new[] { "Off" }, new string[0] },
        { new[] { "Off" }, new[] { "Off 2", "off 3 (120 BPM)" } },
        { new[] { "A - ...", "..." }, new string[0] },
        { new[] { new string('a', 38) + " - " + new string('t', 39) }, new[] { new string('a', 38) + " - " + new string('t', 39) } },
        { new[] { "A - S." }, new[] { "A - S", "A - S 2" } },
    };

    [Theory] // [AC-blend-default-name-6] [EDGE-blend-default-name-27]
    [MemberData(nameof(HostileQueues))]
    public void DefaultName_AlwaysValid(string[] songs, string[] names)
    {
        AssertValid(BlendPreview.DefaultName(songs, names), names);
    }

    [Fact] // [AC-blend-default-name-7] [EDGE-blend-default-name-17]
    public void DefaultName_Taken_NumberSuffix()
    {
        var songs = new[] { "A - S1", "B - S2" };
        Assert.Equal("A x B - S1 x S2 2", Taken(songs, "a x b - s1 x s2 (128 BPM) [E7]"));
        Assert.Equal("A x B - S1 x S2 3", Taken(songs, "a x b - s1 x s2 (128 BPM) [E7]", "A x B - S1 x S2 2"));
    }

    [Fact] // [AC-blend-default-name-7] [EDGE-blend-default-name-18]
    public void DefaultName_Off_GetsSuffix()
    {
        Assert.Equal("Off 2", Name("Off"));
    }

    [Fact] // [AC-blend-default-name-7] [EDGE-blend-default-name-19]
    public void DefaultName_TakenNearLimit_StaysWithin80()
    {
        string song = new string('a', 38) + " - " + new string('t', 39);
        Assert.Equal(80, Name(song).Length);
        var names = new[] { Name(song) };
        string name = BlendPreview.DefaultName(new[] { song }, names);
        Assert.EndsWith(" 2", name);
        AssertValid(name, names);
    }

    [Fact] // [AC-blend-default-name-8] [EDGE-blend-default-name-25]
    public void DefaultName_AfterSave_SuffixOnlyWhenDefaultWasSaved()
    {
        var songs = new[] { "A - S1", "B - S2" };
        Assert.Equal("A x B - S1 x S2 2", Taken(songs, "A x B - S1 x S2"));
        Assert.Equal("A x B - S1 x S2", Taken(songs, "Friday mix"));
    }
}
