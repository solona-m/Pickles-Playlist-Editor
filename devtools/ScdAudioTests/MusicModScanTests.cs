using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ScdAudioTests;

// The Settings mod picker's scan and rules, on temp mod folders.
public sealed class MusicModScanTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("musicmods-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static JObject Files(params (string Key, string File)[] files) =>
        new(files.Select(f => new JProperty(f.Key, f.File)));

    private static JObject Option(string name, params (string Key, string File)[] files) =>
        new(new JProperty("Name", name), new JProperty("Files", Files(files)));

    private static JObject Group(string name, params JObject[] options) =>
        new(new JProperty("Name", name), new JProperty("Type", "Single"), new JProperty("Options", new JArray(options)));

    private static JObject[] ScdOptions(int n, string key = "sound/bpmloop.scd") =>
        Enumerable.Range(0, n).Select(i => Option("Song " + i, (key, $"songs\\{i}.scd"))).ToArray();

    // A v4 mod: everything inline in meta.json.
    private string V4(string folder, string? name, params JObject[] groups)
    {
        string dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        var meta = new JObject(new JProperty("FileVersion", 4), new JProperty("Groups", new JArray(groups)));
        if (name != null) meta["Name"] = name;
        File.WriteAllText(Path.Combine(dir, "meta.json"), meta.ToString());
        return dir;
    }

    // A v3 mod: groups in group_*.json, defaults in default_mod.json.
    private string V3(string folder, JObject? defaults, params JObject[] groups)
    {
        string dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "meta.json"), new JObject(new JProperty("FileVersion", 3), new JProperty("Name", folder)).ToString());
        if (defaults != null) File.WriteAllText(Path.Combine(dir, "default_mod.json"), defaults.ToString());
        for (int i = 0; i < groups.Length; i++)
            File.WriteAllText(Path.Combine(dir, $"group_{i + 1:000}_g{i}.json"), groups[i].ToString());
        return dir;
    }

    private static ModOption Opt(params string[] keys) =>
        new() { Name = "o", Files = keys.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => $"f{p.i}.scd") };

    [Fact] // [AC-settings-sections-mod-picker-2]
    public void FindCandidates_RanksBySongCount_ExcludesZero()
    {
        string ten = V4("Ten", "Ten", Group("Songs", ScdOptions(10)));
        string three = V4("Three", "Three", Group("Songs", ScdOptions(3)));
        V4("Zero", "Zero");
        V4("Tex", "Tex", Group("Look", Option("a", ("chara/x.tex", "x.tex"))));

        var found = MusicModScan.FindCandidates(_root);
        Assert.Equal(new[] { 10, 3 }, found.Select(c => c.SongCount));
        Assert.Equal(ten, found[0].FullPath);
        Assert.Equal(three, found[1].FullPath);
    }

    [Fact] // [AC-settings-sections-mod-picker-6]
    public void Inspect_V4_PicksMostCommonScdPath()
    {
        var options = ScdOptions(5).Append(Option("odd", ("sound/other.scd", "o.scd"))).ToArray();
        var c = MusicModScan.Inspect(V4("M", "M", Group("Songs", options)));
        Assert.NotNull(c);
        Assert.Equal(6, c!.SongCount);
        Assert.Equal("sound/bpmloop.scd", c.SoundPath);
    }

    [Fact] // [AC-settings-sections-mod-picker-6] [EDGE-settings-sections-mod-picker-13]
    public void Rank_ReturnsMostUsedVerbatimSpelling()
    {
        var keys = new[] { "sound/Lolo.scd", "sound/Lolo.scd", "sound/Lolo.scd", "sound/lolo.scd", "sound/lolo.scd", "Sound/LOLO.scd",
            "sound/x.scd", "sound/x.scd", "sound/x.scd", "sound/x.scd" };
        var (count, path) = MusicModScan.Rank(keys.Select(k => Opt(k)));
        Assert.Equal(10, count);
        Assert.Equal("sound/Lolo.scd", path, StringComparer.Ordinal);
        Assert.Contains(path, keys);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-1]
    public void FindCandidates_MissingOrNullRoot_ReturnsEmpty()
    {
        Assert.Empty(MusicModScan.FindCandidates(null));
        Assert.Empty(MusicModScan.FindCandidates(""));
        Assert.Empty(MusicModScan.FindCandidates(Path.Combine(_root, "nope")));
        Assert.Empty(MusicModScan.FindCandidates(_root));
    }

    [Fact] // [EDGE-settings-sections-mod-picker-3] [EDGE-settings-sections-mod-picker-33]
    public void FindCandidates_SkipsMalformedManifest()
    {
        string x = Path.Combine(_root, "X");
        Directory.CreateDirectory(x);
        File.WriteAllText(Path.Combine(x, "meta.json"), "{not json");
        File.WriteAllText(Path.Combine(x, "group_001_a.json"), Group("Songs", ScdOptions(4)).ToString());

        string y = V3("Y", null, Group("Good", ScdOptions(2)));
        File.WriteAllText(Path.Combine(y, "group_009_bad.json"), "{broken");
        string z = V4("Z", "Z", Group("Songs", ScdOptions(1)));

        var found = MusicModScan.FindCandidates(_root);
        Assert.DoesNotContain(found, c => c.Folder == "X");
        Assert.Equal(2, found.Single(c => c.FullPath == y).SongCount);
        Assert.Contains(found, c => c.FullPath == z);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-4]
    public void FindCandidates_SkipsFolderWithoutMeta()
    {
        string dir = Path.Combine(_root, "NoMeta");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "group_001_x.json"), Group("Songs", ScdOptions(3)).ToString());
        Assert.Empty(MusicModScan.FindCandidates(_root));
    }

    [Fact] // [EDGE-settings-sections-mod-picker-5]
    public void Inspect_NoScd_ReturnsNull()
    {
        Assert.Null(MusicModScan.Inspect(V4("Tex", "Tex", Group("Look", Option("a", ("chara/x.tex", "x.tex"))))));
        Assert.Null(MusicModScan.Inspect(V4("Empty", "Empty", Group("Nothing", Option("a")))));
    }

    [Fact] // [EDGE-settings-sections-mod-picker-6]
    public void Inspect_V3_ReadsGroupFilesAndDefaultMod_IgnoresStrayJson()
    {
        var defaults = new JObject(new JProperty("Files", Files(("sound/bpmloop.scd", "d.scd"))));
        string dir = V3("Legacy", defaults, Group("Songs", ScdOptions(2)));
        File.WriteAllText(Path.Combine(dir, "notes.json"), Group("Stray", ScdOptions(5)).ToString());
        Assert.Equal(3, MusicModScan.Inspect(dir)!.SongCount);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-7]
    public void Inspect_V4_IgnoresStrayGroupFiles()
    {
        string dir = V4("Modern", "Modern", Group("Songs", ScdOptions(1)));
        File.WriteAllText(Path.Combine(dir, "group_001_x.json"), Group("Stray", ScdOptions(4)).ToString());
        Assert.Equal(1, MusicModScan.Inspect(dir)!.SongCount);
    }

    [Fact] // [AC-settings-sections-mod-picker-2] [EDGE-settings-sections-mod-picker-8]
    public void Inspect_CombiningGroup_CountsDistinctSongsNotContainers()
    {
        // 3 toggles → 8 containers (mask 0 empty), each merging its toggles' files.
        var toggleFiles = new[] { ("sound/x.scd", "a.scd"), ("sound/x.scd", "b.scd"), ("sound/y.scd", "c.scd") };
        var containers = new JArray();
        for (int mask = 0; mask < 8; mask++)
        {
            var files = new JObject();
            for (int bit = 0; bit < 3; bit++)
                if ((mask & (1 << bit)) != 0) files[toggleFiles[bit].Item1] = toggleFiles[bit].Item2;
            containers.Add(new JObject(new JProperty("Files", files)));
        }
        var group = new JObject(new JProperty("Name", "Mix"), new JProperty("Type", "Combining"),
            new JProperty("Options", new JArray(new JObject(new JProperty("Name", "A")), new JObject(new JProperty("Name", "B")), new JObject(new JProperty("Name", "C")))),
            new JProperty("Containers", containers));
        string dir = V4("Combo", "Combo", group, Group("Plain", Option("p", ("chara/x.tex", "x.tex"))));

        var options = PenumbraOptions.Read(dir);
        Assert.Equal(7, options.Count(o => o.GroupName == "Mix" && o.IsCombination)); // the toggles themselves carry no files
        Assert.All(options.Where(o => o.GroupName == "Plain"), o => Assert.False(o.IsCombination));

        var c = MusicModScan.Inspect(dir)!;
        Assert.Equal(3, c.SongCount);
        Assert.Equal("sound/x.scd", c.SoundPath);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-8]
    public void Rank_CombiningDedupe_PathAnyCase_FileExact()
    {
        ModOption C(string key, string file) => new() { GroupName = "Mix", IsCombination = true, Files = new Dictionary<string, string> { [key] = file } };
        var (count, _) = MusicModScan.Rank(new[] { C("sound/x.scd", "a.scd"), C("Sound/X.scd", "a.scd"), C("sound/x.scd", "A.scd") });
        Assert.Equal(2, count);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-9]
    public void FindCandidates_TieOrderedByName()
    {
        V4("f2", "Beta", Group("Songs", ScdOptions(2)));
        V4("f1", "Gamma", Group("Songs", ScdOptions(2)));
        V4("f3", "Alpha", Group("Songs", ScdOptions(2)));
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, MusicModScan.FindCandidates(_root).Select(c => c.Name));
    }

    [Fact] // [EDGE-settings-sections-mod-picker-10]
    public void Rank_TieGoesToOrdinalSmallestPath()
    {
        var (_, path) = MusicModScan.Rank(new[] { Opt("sound/b.scd"), Opt("sound/b.scd"), Opt("sound/a.scd"), Opt("sound/a.scd") });
        Assert.Equal("sound/a.scd", path);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-11]
    public void Rank_NormalizesSlashSpelling()
    {
        var (count, path) = MusicModScan.Rank(new[] { Opt("\\sound\\x.scd"), Opt("/sound/x.scd"), Opt("sound/x.scd") });
        Assert.Equal(3, count);
        Assert.Equal("sound/x.scd", path);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-12]
    public void Rank_OptionWithTwoPaths_CountsOnceButBothPaths()
    {
        var (count, path) = MusicModScan.Rank(new[] { Opt("sound/a.scd", "sound/b.scd"), Opt("sound/b.scd") });
        Assert.Equal(2, count);
        Assert.Equal("sound/b.scd", path);
    }

    [Fact] // [EDGE-settings-sections-mod-picker-24]
    public void FindCandidates_NameAndFolderExposed()
    {
        V4("Copy A", "Same Pack", Group("Songs", ScdOptions(1)));
        V4("Copy B", "Same Pack", Group("Songs", ScdOptions(1)));
        var found = MusicModScan.FindCandidates(_root);
        Assert.All(found, c => Assert.Equal("Same Pack", c.Name));
        Assert.Equal(new[] { "Copy A", "Copy B" }, found.Select(c => c.Folder));
    }

    [Fact] // [EDGE-settings-sections-mod-picker-25]
    public void SameFolder_IgnoresTrailingSlashSlashesAndCase()
    {
        Assert.True(MusicModScan.SameFolder(@"C:\P\Mod\", "c:/p/mod"));
        Assert.False(MusicModScan.SameFolder(@"C:\P\Mod", @"C:\P\Other"));
        Assert.False(MusicModScan.SameFolder(null, @"C:\P\Mod"));
        Assert.False(MusicModScan.SameFolder("", ""));
    }

    [Fact] // [AC-settings-sections-mod-picker-6] [AC-settings-sections-mod-picker-7] [EDGE-settings-sections-mod-picker-18] [EDGE-settings-sections-mod-picker-19] [EDGE-settings-sections-mod-picker-30] [EDGE-settings-sections-mod-picker-31]
    public void SoundPathToSave_OnlyOnRealSwitch()
    {
        Assert.Null(MusicModScan.SoundPathToSave(@"C:\P\A\", @"c:\p\a", "sound/a.scd"));
        Assert.Equal("sound/b.scd", MusicModScan.SoundPathToSave(@"C:\P\B", @"C:\P\A", "sound/b.scd"));
        Assert.Null(MusicModScan.SoundPathToSave(@"C:\P\B", @"C:\P\A", ""));
        Assert.Null(MusicModScan.SoundPathToSave(@"C:\P\B", @"C:\P\A", null));
        Assert.Equal("sound/b.scd", MusicModScan.SoundPathToSave(@"C:\P\B", null, "sound/b.scd"));
        Assert.Equal("sound/a.scd", MusicModScan.SoundPathToSave(@"C:\P\A", @"C:\P\B", "sound/a.scd")); // back from B to A
    }

    [Fact] // [AC-settings-sections-mod-picker-5] [EDGE-settings-sections-mod-picker-16] [EDGE-settings-sections-mod-picker-29] [EDGE-settings-sections-mod-picker-30] [EDGE-settings-sections-mod-picker-34]
    public void FirstRunPreselect_Rules()
    {
        var list = new List<MusicModCandidate> { new("Top", "Top", @"C:\P\Top", 9, "sound/x.scd"), new("B", "B", @"C:\P\B", 1, "sound/y.scd") };
        Assert.Equal(@"C:\P\Top", MusicModScan.FirstRunPreselect(null, "", "", false, list));
        Assert.Equal(@"C:\P\Top", MusicModScan.FirstRunPreselect("", @"C:\P\gone", @"C:\P\gone", false, list));
        Assert.Null(MusicModScan.FirstRunPreselect(null, @"C:\P\Guess", @"C:\P\Guess", true, list));
        Assert.Null(MusicModScan.FirstRunPreselect("Saved", @"C:\P\gone", @"C:\P\gone", false, list));
        Assert.Null(MusicModScan.FirstRunPreselect(null, @"C:\P\typed", "", false, list));
        Assert.Null(MusicModScan.FirstRunPreselect(null, "", "", false, new List<MusicModCandidate>()));
    }
}
