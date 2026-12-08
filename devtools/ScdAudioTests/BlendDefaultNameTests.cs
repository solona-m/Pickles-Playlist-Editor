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

    // One song whose full name is exactly the limit.
    private static readonly string AtLimit = new string('a', 38) + " - " + new string('t', BlendPreview.MaxNameLength - 41);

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

    private static readonly string[] FiveArtists = Enumerable.Range(0, 5).Select(i => $"Artist{i:D2}abcdefgh - Title{i:D2}zyxwvuts")
        .Append("artist00ABCDEFGH - Other").ToArray();

    [Fact] // [AC-blend-default-name-5]
    public void DefaultName_FullNameAtCap_KeepsTitles()
    {
        int max = BlendPreview.MaxNameLength;
        string full = Name("aaaaaaaaaa - xxxxxxxxxx", "bbbbbbbbbb - " + new string('y', max - 39));
        Assert.Equal(max, full.Length);
        Assert.Contains(" - xxxxxxxxxx x y", full);
        Assert.Equal("aaaaaaaaaa x bbbbbbbbbb", Name("aaaaaaaaaa - xxxxxxxxxx", "bbbbbbbbbb - " + new string('y', max - 38)));
    }

    [Fact] // [AC-blend-default-name-5] [EDGE-blend-default-name-14] [EDGE-blend-default-name-7]
    public void DefaultName_TooLong_DropsTitles()
    {
        Assert.True(BlendAutoName.Compose(FiveArtists.Select(s => BlendAutoName.Parse(s)!.Value).ToList()).Length > BlendPreview.MaxNameLength);
        string name = Name(FiveArtists);
        Assert.Equal(string.Join(" x ", Enumerable.Range(0, 5).Select(i => $"Artist{i:D2}abcdefgh")), name);
        Assert.DoesNotContain(" - ", name);
        Assert.DoesNotContain("…", name);

        // The artists alone at exactly the cap: all kept, no "…".
        int n = (BlendPreview.MaxNameLength - 3) / 2;
        string a = new('a', n), b = new('b', BlendPreview.MaxNameLength - 3 - n);
        Assert.Equal($"{a} x {b}", Name($"{a} - Title one", $"{b} - Title two"));
    }

    [Fact] // [AC-blend-default-name-2] [EDGE-blend-default-name-32] [EDGE-blend-default-name-37]
    public void DefaultName_TitleTokens_Dedupe()
    {
        int max = BlendPreview.MaxNameLength;
        Assert.Equal("Intro x B", Name("Intro", "intro - " + new string('S', max), "B - S2"));

        int n = (max - 3) / 2; // two fit, three don't
        string a = new('a', n), b = new('b', n), A = new('A', n);
        Assert.True(3 * n + 6 > max);
        Assert.Equal($"{a} x {b}", Name(a, b, A));
    }

    [Fact] // [AC-blend-default-name-5]
    public void DefaultName_TooManyTokens_LeadingThenMore()
    {
        var songs = Enumerable.Range(0, 10).Select(i => $"Artist{i:D2}abcdefgh - Title{i:D2}zyxwvuts").ToArray(); // 16-character artists
        Assert.True(10 * 16 + 9 * 3 > BlendPreview.MaxNameLength);
        string name = Name(songs);
        Assert.True(name.Length <= BlendPreview.MaxNameLength, name);
        Assert.EndsWith(" x …", name);
        Assert.StartsWith("Artist00abcdefgh", name);
        Assert.DoesNotContain(" - ", name);
        int k = (BlendPreview.MaxNameLength - 1) / 19; // 16 + " x " each, plus " x …"
        Assert.Equal(string.Join(" x ", Enumerable.Range(0, k).Select(i => $"Artist{i:D2}abcdefgh")) + " x …", name);

        // The leading artists plus " x …" at exactly the cap.
        int n = (BlendPreview.MaxNameLength - 7) / 2;
        string a = new('a', n), b = new('b', BlendPreview.MaxNameLength - 7 - n);
        string exact = Name($"{a} - T", $"{b} - T", "ccccc - T");
        Assert.Equal($"{a} x {b} x …", exact);
        Assert.Equal(BlendPreview.MaxNameLength, exact.Length);
    }

    [Fact] // [AC-blend-default-name-5] [EDGE-blend-default-name-30]
    public void DefaultName_ThousandSongs_ResultOnly()
    {
        var songs = Enumerable.Range(0, 1000).Select(i => $"Artist {i} - Title {i}").ToArray();
        string name = Name(songs);
        Assert.True(name.Length <= BlendPreview.MaxNameLength, name);
        Assert.EndsWith(" x …", name);
        Assert.StartsWith("Artist 0 x Artist 1", name);
        Assert.DoesNotContain(" - ", name);
        AssertValid(name, System.Array.Empty<string>());
    }

    [Fact] // [AC-blend-default-name-5] [EDGE-blend-default-name-33]
    public void DefaultName_OneSongLongTitle_ArtistOnly()
    {
        Assert.Equal("A", Name("A - " + new string('t', BlendPreview.MaxNameLength)));
    }

    [Fact] // [AC-blend-default-name-5] [EDGE-blend-default-name-15]
    public void DefaultName_OneLongSong_CutWithEllipsis()
    {
        int max = BlendPreview.MaxNameLength;
        foreach (string song in new[] { new string('t', max + 40), new string('a', max + 10) + " - S" })
        {
            string name = Name(song);
            Assert.Equal(max, name.Length);
            Assert.EndsWith("…", name);
            Assert.NotEqual(' ', name[^2]);
            Assert.NotEqual('.', name[^2]);
        }

        // An emoji straddling the cut is never split.
        string cut = Name(new string('t', max - 2) + "\U0001F600" + new string('t', 20)); // the pair sits at max-2, max-1
        Assert.True(cut.Length <= max);
        Assert.EndsWith("…", cut);
        for (int i = 0; i < cut.Length; i++)
            if (char.IsHighSurrogate(cut[i])) Assert.True(i + 1 < cut.Length && char.IsLowSurrogate(cut[i + 1]), $"lone surrogate at {i}");
            else if (char.IsLowSurrogate(cut[i])) Assert.True(i > 0 && char.IsHighSurrogate(cut[i - 1]), $"lone surrogate at {i}");

        // A cut just after a dash leaves no dangling dash.
        Assert.DoesNotContain(" -…", Name(new string('a', max - 3) + " -" + new string('x', 20) + " - S"));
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
        { new[] { "\U0001F600 - \U0001F601", "B - " + new string('\u00e9', BlendPreview.MaxNameLength + 10) }, new string[0] },
        { new[] { "[E7]", "(128 BPM)", "A - S [8A Am]" }, new string[0] },
        { new[] { "Off" }, new string[0] },
        { new[] { "Off" }, new[] { "Off 2", "off 3 (120 BPM)" } },
        { new[] { "A - ...", "..." }, new string[0] },
        { new[] { AtLimit }, new[] { AtLimit } },
        { new[] { "A - S." }, new[] { "A - S", "A - S 2" } },
        { new[] { "??? - S - T", "B - " + new string('t', BlendPreview.MaxNameLength) }, new string[0] },
    };

    [Theory] // [AC-blend-default-name-6] [EDGE-blend-default-name-27] [EDGE-blend-default-name-38]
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
        Assert.Equal("Default 2", Name("Default (128 BPM)", "???")); // QA: Default is a placeholder name too
        Assert.Equal(BlendNameError.Taken, BlendPreview.Validate("default", System.Array.Empty<string>()));
    }

    [Fact] // QA: a saved mix that later gains stats still counts as taken
    public void DefaultName_TakenAfterStats_StillSuffixed()
    {
        var songs = new[] { "DJ A - " + new string('t', 70), "Artist [JP] - " + new string('t', 70) };
        Assert.Equal("DJ A x Artist [JP]", Name(songs));
        Assert.Equal("DJ A x Artist [JP] 2", Taken(songs, "DJ A x Artist [JP] (128 BPM) [8A Am] (00:07:00)"));
        Assert.Equal(BlendNameError.Taken, BlendPreview.Validate("DJ A x Artist [JP]", new[] { "DJ A x Artist [JP] (128 BPM) [8A Am] (00:07:00)" }));
    }

    [Fact] // [AC-blend-default-name-7] [EDGE-blend-default-name-19]
    public void DefaultName_TakenNearLimit_StaysWithinCap()
    {
        string song = AtLimit;
        Assert.Equal(BlendPreview.MaxNameLength, Name(song).Length);
        var names = new[] { Name(song) };
        string name = BlendPreview.DefaultName(new[] { song }, names);
        Assert.Equal(new string('a', 38) + " 2", name); // no room for " 2": the title goes
        AssertValid(name, names);
    }

    [Fact] // [AC-blend-default-name-7] [EDGE-blend-default-name-34]
    public void DefaultName_ArtistsOnlyTaken_Suffix()
    {
        string first = Name(FiveArtists);
        string name = BlendPreview.DefaultName(FiveArtists, new[] { first });
        Assert.Equal(first + " 2", name);
        AssertValid(name, new[] { first });
    }

    [Fact] // [AC-blend-default-name-8] [EDGE-blend-default-name-25]
    public void DefaultName_AfterSave_SuffixOnlyWhenDefaultWasSaved()
    {
        var songs = new[] { "A - S1", "B - S2" };
        Assert.Equal("A x B - S1 x S2 2", Taken(songs, "A x B - S1 x S2"));
        Assert.Equal("A x B - S1 x S2", Taken(songs, "Friday mix"));
    }
}
