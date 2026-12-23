using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

public sealed class EnergyNamingTests
{
    private static readonly OptionStatsNaming.Parts All = new(true, true, true, true);
    private static readonly OptionStatsNaming.Parts NoEnergy = All with { Energy = false };
    private static readonly TimeSpan Len = new(0, 3, 45);

    private static string Rebuild(string name, int? energy, OptionStatsNaming.Parts parts, int? bpm = 128, string? key = "Am")
    {
        var o = new Option { Name = name };
        OptionStatsNaming.UpdateName(o, bpm, key, Len, energy, parts);
        return o.Name;
    }

    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

    [Fact] // [AC-energy-score-1] [AC-energy-score-6]
    public void EnergyPart_Position_AllPartSubsets()
    {
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song", 7, All));
        Assert.Equal("Song [E7]", Rebuild("Song", 7, new(false, false, false, false)));
        Assert.Equal("Song [E7] (00:03:45)", Rebuild("Song", 7, new(false, false, false, true)));
        Assert.Equal("Song [E10] [8A]", Rebuild("Song", 10, new(false, false, true, false)));
        Assert.Equal("Song (128 BPM) [8A Am] (00:03:45)", Rebuild("Song", null, All));
        Assert.Equal("", OptionStatsNaming.EnergyPart(0, All));
        Assert.Equal("", OptionStatsNaming.EnergyPart(11, All));
        // Stats still parse the same: StatsNameParts peels BPM, key and length first.
        var p = StatsNameParts.Parse("Song [E7] (128 BPM) [8A Am] (00:03:45)");
        Assert.Equal("Song", p.Base);
        Assert.Equal(" [E7]", p.EnergyText);
        Assert.Equal(" (128 BPM)", p.BpmText);
        Assert.Equal(" [8A Am]", p.KeyText);
        Assert.Equal(" (00:03:45)", p.LengthText);
        Assert.Equal("Song [E7]", OptionStatsNaming.StripSuffix("Song [E7] (128 BPM) [8A Am] (00:03:45)"));
    }

    [Fact] // [AC-energy-score-1]
    public void AddEnergyIfMissing_KeepsStatsVerbatim()
    {
        var o = new Option { Name = "Song (121 BPM) [8A Am] (00:03:00)" };
        Assert.True(OptionStatsNaming.AddEnergyIfMissing(o, 4, All));
        Assert.Equal("Song [E4] (121 BPM) [8A Am] (00:03:00)", o.Name);
        Assert.False(OptionStatsNaming.AddEnergyIfMissing(o, 9, All));
        Assert.Equal("Song [E4] (121 BPM) [8A Am] (00:03:00)", o.Name);
        var plain = new Option { Name = "Plain" };
        Assert.False(OptionStatsNaming.AddEnergyIfMissing(plain, null, All));
        Assert.Equal("Plain", plain.Name);
    }

    [Fact] // [AC-energy-score-2] [EDGE-energy-score-7]
    public void AddOnly_HandTagSurvives()
    {
        // Rebuild (manual Compute Stats) and Additive (automatic run) both keep a hand-set tag.
        Assert.Equal("Song [E2] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [E2] (100 BPM)", 9, All));
        Assert.Equal("Song [E2] (100 BPM) [8A Am] (00:03:45)",
            StatsNameParts.AddMissing(StatsNameParts.Parse("Song [E2] (100 BPM)"), 128, "Am", Len, 9, All));
        // The old overload keeps an existing tag too.
        Assert.Equal("Song [E2] (100 BPM) [8A Am] (00:03:45)",
            StatsNameParts.AddMissing(StatsNameParts.Parse("Song [E2] (100 BPM)"), 128, "Am", Len, All));
        Assert.Equal("Song [E2] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [E2] (100 BPM)", null, All));
    }

    [Fact] // [AC-energy-score-4] [EDGE-energy-score-19]
    public void Rerank_DefinedPosition_ReplacesOnlyEnergy_KeepsHandBpm()
    {
        var (name, kept) = StatsNameParts.ReplaceEnergy(StatsNameParts.Parse("Song [E9] (121 BPM) [8A Am]"), 128, "Am", TimeSpan.FromMinutes(3), 3, All);
        Assert.Equal("Song [E3] (121 BPM) [8A Am] (00:03:00)", name);
        Assert.False(kept);
        // No score: unchanged apart from missing parts.
        var (same, _) = StatsNameParts.ReplaceEnergy(StatsNameParts.Parse("Song [E9] (121 BPM) [8A Am]"), 128, "Am", null, null, All);
        Assert.Equal("Song [E9] (121 BPM) [8A Am]", same);
        var (off, _) = StatsNameParts.ReplaceEnergy(StatsNameParts.Parse("Song [E9] (121 BPM)"), 128, null, null, 3, NoEnergy);
        Assert.Equal("Song [E9] (121 BPM)", off);
    }

    [Fact] // [AC-energy-score-4] [EDGE-energy-score-8]
    public void Rerank_HandPlacedElsewhere_Unchanged_Counted()
    {
        var (name, kept) = StatsNameParts.ReplaceEnergy(StatsNameParts.Parse("[E7] Song [Remix] (128 BPM)"), 128, null, null, 3, All);
        Assert.Equal("[E7] Song [Remix] (128 BPM)", name);
        Assert.True(kept);
        Assert.Equal(OptionStatsNaming.BaseName("[E7] Song [Remix] (128 BPM)"), OptionStatsNaming.BaseName(name));
    }

    [Fact] // [AC-energy-score-4]
    public void Rerank_NoTag_Appended()
    {
        var (name, kept) = StatsNameParts.ReplaceEnergy(StatsNameParts.Parse("Song (128 BPM) [8A Am]"), 128, "Am", null, 6, All);
        Assert.Equal("Song [E6] (128 BPM) [8A Am]", name);
        Assert.False(kept);
        // The base a file name or saved queue uses never changes in any of the three cases.
        Assert.Equal("Song", OptionStatsNaming.BaseName(name));
        Assert.Equal("Song", OptionStatsNaming.BaseName("Song [E9] (121 BPM) [8A Am]"));
    }

    [Fact] // [AC-energy-score-5] [EDGE-energy-score-18]
    public void PartsEnergyOff_NoTagWritten_ExistingKept()
    {
        Assert.Equal("Song (128 BPM) [8A Am] (00:03:45)", Rebuild("Song", 7, NoEnergy));
        Assert.Equal("Song [E2] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [E2]", 7, NoEnergy));
        var o = new Option { Name = "Song" };
        Assert.False(OptionStatsNaming.AddEnergyIfMissing(o, 7, NoEnergy));
        Assert.True(new OptionStatsNaming.Parts(true, true, true, true).Energy); // on by default
    }

    [Fact] // [EDGE-energy-score-8]
    public void TagElsewhere_NoDuplicate_OnAddOnlyPaths()
    {
        Assert.Equal("[E7] Song (128 BPM) [8A Am] (00:03:45)", Rebuild("[E7] Song", 3, All));
        // Rebuild drops a trailing "[Remix]" as it always has; the tag before it stays and no second one is added.
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [E7] [Remix]", 3, All));
        var o = new Option { Name = "Song [e4] [Live]" };
        Assert.False(OptionStatsNaming.AddEnergyIfMissing(o, 9, All));
    }

    [Theory] // [EDGE-energy-score-9]
    [InlineData("Song [E0]")]
    [InlineData("Song [E11]")]
    [InlineData("Song [E07]")]
    [InlineData("Song [E 7]")]
    [InlineData("Song [Energy]")]
    public void MalformedTags_NotEnergy_KeyParsingUnchanged(string name)
    {
        Assert.False(OptionStatsNaming.HasEnergy(name));
        var p = StatsNameParts.Parse(name + " (128 BPM) [8A Am]");
        Assert.Null(p.EnergyText);
        Assert.Equal(" [8A Am]", p.KeyText);
        Assert.Equal(" (128 BPM)", p.BpmText);
        Assert.Equal(name + " [E5] (128 BPM) [8A Am]", StatsNameParts.AddMissing(p, 128, "Am", null, 5, All));
    }

    [Fact] // [EDGE-energy-score-10]
    public void EnergyOnlyName_NotStrippedAsKey()
    {
        Assert.Equal("Song [E7]", OptionStatsNaming.StripSuffix("Song [E7]"));
        Assert.Equal("Song", OptionStatsNaming.StripSuffix("Song [Remix]")); // unchanged behaviour
        Assert.Equal("Song [E7]", OptionStatsNaming.StripSuffix("Song [E7] [8A Am]"));
        var p = StatsNameParts.Parse("Song [E7]");
        Assert.False(p.HasKey);
        Assert.Equal(" [E7]", p.EnergyText);
    }

    [Fact] // [EDGE-energy-score-10]
    public void StripSuffixCallers_Pinned()
    {
        string playlist = Src("Playlist.cs");
        Assert.Contains("var safeName = SanitizeFileName(OptionStatsNaming.BaseName(song.Name));", playlist);
        Assert.Contains("string currentBase = OptionStatsNaming.BaseName(", playlist);
        Assert.Contains("OptionStatsNaming.BaseName(song?.Name ?? string.Empty).Trim();", playlist);
        Assert.Contains("Playlist.AvoidDeviceName(SanitizeFileName(OptionStatsNaming.BaseName(option.Name))), \".ogg\")", Src("ui/MainWindow.ContextMenu.cs"));
        // These two compare against what the stats strip leaves, so they keep StripSuffix.
        Assert.Contains("if (OptionStatsNaming.StripSuffix(option.Name) != option.Name) continue;", Src("ui/MainWindowCore.cs"));
        Assert.Contains("o.Name == OptionStatsNaming.StripSuffix(e.Name)", Src("Tools/StatsRename.cs"));
        foreach (var f in new[] { "Playlist.cs", "ui/MainWindow.ContextMenu.cs", "ui/MainWindowCore.cs", "Tools/StatsRename.cs" })
            Assert.Equal(f switch { "ui/MainWindowCore.cs" or "Tools/StatsRename.cs" => 1, _ => 0 },
                System.Text.RegularExpressions.Regex.Matches(Src(f), @"OptionStatsNaming\.StripSuffix\(").Count);
    }

    [Fact] // [EDGE-energy-score-7] [EDGE-energy-score-8]
    public void TagAfterStats_MovesToPlace_NoDoubledStats()
    {
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song (128 BPM) [E7]", 3, All));
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song (120 BPM) [8A Am] (00:03:00) [E7]", 3, All));
        // Stable on a second pass, and a plain trailing tag is unchanged.
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [E7] (128 BPM) [8A Am] (00:03:45)", 3, All));
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [E7]", 3, All));
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [8A Am] [E7]", 3, All));
        // A plain bracket before the tag is part of the name: kept, and the tag stays where it is.
        Assert.Equal("Song [Remix] [E7] (128 BPM) [8A Am] (00:03:45)", Rebuild("Song [Remix] [E7]", 3, All));

        // File names and merges see the plain base. Additive and Re-rank leave the tag where it was typed, so
        // Cue-cumber's identity base (here "Song (128 BPM)") never changes on the automatic paths.
        Assert.Equal("Song", OptionStatsNaming.BaseName("Song (128 BPM) [8A Am] (00:03:00) [E7]"));
        Assert.Equal("Song [Remix]", OptionStatsNaming.BaseName("Song [Remix] [E7]"));
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:00)", OptionStatsNaming.MoveTypedTag("Song (128 BPM) [8A Am] (00:03:00) [E7]"));
        var typed = new StatsEntry("P", "a.scd", "a.scd", "Song (128 BPM) [E7]", false);
        var stats = new CachedStats(128, "Am", TimeSpan.FromSeconds(180), 3);
        Assert.Equal("Song [E7] (128 BPM) [8A Am] (00:03:00)", StatsRename.ExpectedNames([typed], _ => stats, All, StatsRenameMode.Rebuild)[typed]);
        Assert.Equal("Song (128 BPM) [E7] [8A Am] (00:03:00)", StatsRename.ExpectedNames([typed], _ => stats, All, StatsRenameMode.Additive)[typed]);
        Assert.Equal("Song (128 BPM) [E3] [8A Am] (00:03:00)",
            StatsRename.ExpectedNamesWithCounts([typed], _ => stats, All, StatsRenameMode.RerankEnergy).Names[typed]);
    }

    [Fact] // [EDGE-energy-score-24]
    public void LowercaseTag_CountsAsPresent()
    {
        Assert.True(OptionStatsNaming.HasEnergy("Song [e7]"));
        var p = StatsNameParts.Parse("Song [e7] (128 BPM)");
        Assert.Equal(" [e7]", p.EnergyText);
        Assert.Equal("Song [e7] (128 BPM)", StatsNameParts.AddMissing(p, null, null, null, 3, All));
        Assert.Equal("Song", OptionStatsNaming.BaseName("Song [e7] (128 BPM)"));
    }

    [Fact] // [AC-energy-score-6] [EDGE-energy-score-22]
    public void MergeKey_IgnoresEnergyTag()
    {
        Assert.Equal(Playlist.MergeKey(new Option { Name = "Song (128 BPM)" }), Playlist.MergeKey(new Option { Name = "Song [E7] (128 BPM) [8A Am]" }));
        Assert.Equal("Song", Playlist.MergeKey(new Option { Name = "Song [E7]" }));
    }

    [Fact] // [AC-energy-score-6] [EDGE-energy-score-23]
    public void OrganizeFilename_UsesBaseName()
    {
        Assert.Equal("Song - Artist", OptionStatsNaming.BaseName("Song - Artist [E7] (128 BPM) [8A Am] (00:03:45)"));
        // A file renamed by an older build ("… [E7].scd") reads as the same base, so Organize doesn't churn it.
        Assert.Equal("Song - Artist", OptionStatsNaming.BaseName("Song - Artist [E7]"));
        Assert.Equal("Song", OptionStatsNaming.BaseName("Song [E7] [Remix]")); // StripSuffix takes "[Remix]" as before
    }
}
