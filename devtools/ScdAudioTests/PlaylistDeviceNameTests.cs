using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

// Playlist folders named after DOS devices (#29). Writes only inside a per-test %TEMP%\<guid> sandbox.
public sealed class PlaylistDeviceNameTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly string _mod;

    public PlaylistDeviceNameTests()
    {
        _mod = Path.Combine(_sandbox, "Penumbra", "Mod");
        Directory.CreateDirectory(_mod);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, true); } catch { }
    }

    private static Option Song(string name, string rel)
    {
        var o = new Option { Name = name };
        o.Files["sound/bpmloop.scd"] = rel;
        return o;
    }

    private static Playlist Pl(string name, params Option[] songs) => new() { Name = name, Options = songs.ToList() };

    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found: " + signature);
        int open = src.IndexOf('{', i), depth = 0;
        for (int j = open; j < src.Length; j++)
        {
            if (src[j] == '{') depth++;
            else if (src[j] == '}' && --depth == 0) return src[i..(j + 1)];
        }
        return src[i..];
    }

    private static string Dir(string name) => new Playlist { Name = name }.GetScdDirectoryForNewFiles();

    private void AssertRealFolderInsideMod(string dir)
    {
        string? full = ModPath.ResolveInside(_mod, dir);
        Assert.Equal(Path.Combine(_mod, dir), full);
        Directory.CreateDirectory(full!);
        string song = Path.Combine(full!, "song.scd");
        File.WriteAllText(song, "x");
        Assert.True(File.Exists(song));
        Assert.Contains(Path.GetFileName(full!), Directory.GetDirectories(_mod).Select(Path.GetFileName));
    }

    [Theory] // [AC-gh-18-29-17-known-issues-5] [EDGE-gh-18-29-17-known-issues-13] [EDGE-gh-18-29-17-known-issues-16]
    [InlineData("nul")]
    [InlineData("NUL")]
    [InlineData("Nul")]
    [InlineData("con")]
    [InlineData("prn")]
    [InlineData("aux")]
    [InlineData("com1")]
    [InlineData("cOm1")]
    [InlineData("COM9")]
    [InlineData("lpt1")]
    [InlineData("LPT9")]
    [InlineData("com0")]
    [InlineData("lpt0")]
    [InlineData("conin$")]
    [InlineData("CONOUT$")]
    [InlineData("com¹")]
    [InlineData("lpt³")]
    public void DeviceNamedPlaylist_GetsRealFolderInsideMod(string name)
    {
        string dir = Dir(name);
        Assert.Equal(name + "_", dir);
        AssertRealFolderInsideMod(dir);
    }

    [Theory] // [AC-gh-18-29-17-known-issues-5] [EDGE-gh-18-29-17-known-issues-14]
    [InlineData("nul.mix", "nul_.mix")]
    [InlineData("con.tar.gz", "con_.tar.gz")]
    [InlineData("AUX.x", "AUX_.x")]
    public void DeviceNameWithExtension_SuffixAfterStem(string name, string expected)
    {
        Assert.Equal(expected, Dir(name));
        AssertRealFolderInsideMod(expected);
    }

    [Theory] // [AC-gh-18-29-17-known-issues-5] [EDGE-gh-18-29-17-known-issues-15]
    [InlineData("nul.", "nul_")]
    [InlineData("nul ", "nul_")]
    [InlineData("nul..", "nul_")]
    [InlineData("nul .x", "nul_ .x")]
    public void DeviceNameTrailingDotSpace(string name, string expected)
    {
        Assert.Equal(expected, Dir(name));
        Assert.Equal(Path.Combine(_mod, expected), ModPath.ResolveInside(_mod, expected));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-5]
    public void CreateAddFilesDrag_UseDefaultDirectoryName()
    {
        string pl = Src("Playlist.cs");
        Assert.Contains("ObservedScdDirectory(group) ?? GetDefaultPlaylistDirectoryName(playlistName);", pl);
        Assert.Contains("internal string GetScdDirectoryForNewFiles() => GetDefaultPlaylistDirectoryName(Name);", pl);
        Assert.Contains("AvoidDeviceName(dir)", Method(pl, "private static string GetDefaultPlaylistDirectoryName(string playlistName)"));
        Assert.Contains("target.GetScdDirectoryForNewFiles()", Src("ui/MainWindow.DragDrop.cs"));
        // Only the folder name changes: containment and song-stem sanitising stay as they were.
        string modPath = Src("Utils/ModPath.cs");
        Assert.DoesNotContain("IsReservedDeviceName", Method(modPath, "public static string? CanonicalRelative(string? relative)"));
        Assert.DoesNotContain("IsReservedDeviceName", Method(modPath, "public static string? ResolveInside(string? modRoot, string? relative)"));
        Assert.DoesNotContain("IsReservedDeviceName", Method(pl, "private static string SanitizeFileName(string input)"));
    }

    [Fact] // [AC-gh-18-29-17-known-issues-5]
    public void DeviceHelper_OnlyUsedByAvoidDeviceName()
    {
        string root = RuntimeTargetTests.RepoRoot();
        var users = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(r => !System.Text.RegularExpressions.Regex.IsMatch(r, @"(^|/)(bin|obj|devtools)/") && r != "Utils/ModPath.cs")
            .Where(r => File.ReadAllText(Path.Combine(root, r)).Contains("IsReservedDeviceName("))
            .ToList();
        Assert.Equal(new[] { "Playlist.cs" }, users);
        // The one call is AvoidDeviceName's (expression-bodied, so read up to its end).
        string pl = Src("Playlist.cs");
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(pl, @"IsReservedDeviceName\(").Count);
        int avoid = pl.IndexOf("internal static string AvoidDeviceName(string dir) =>", StringComparison.Ordinal);
        Assert.True(avoid >= 0);
        Assert.Contains("ModPath.IsReservedDeviceName(dir)", pl[avoid..pl.IndexOf(';', avoid)]);
    }

    [Fact] // [AC-gh-18-29-17-known-issues-6]
    public void RenameToDeviceName_TargetsSuffixedFolder()
    {
        Assert.Equal(Path.Combine(_mod, "nul_"), ModPath.ResolveInside(_mod, Dir("nul")));
        string src = Src("Playlist.cs");
        int newDir = src.IndexOf("string newScdDir = GetDefaultPlaylistDirectoryName(newName);", StringComparison.Ordinal);
        int warn = src.IndexOf("is outside the mod folder, so its audio stays put.", StringComparison.Ordinal);
        Assert.True(newDir >= 0 && warn > newDir);
    }

    [Theory] // [AC-gh-18-29-17-known-issues-7] [EDGE-gh-18-29-17-known-issues-17]
    [InlineData("null")]
    [InlineData("console")]
    [InlineData("COM10")]
    [InlineData("LPT")]
    [InlineData("com")]
    [InlineData("nul_")]
    [InlineData("my nul")]
    [InlineData("aux-mix")]
    [InlineData(".nul")]
    [InlineData(" nul")]
    public void NearMissNames_Unchanged(string name)
    {
        Assert.Equal(name, Dir(name));
        Assert.False(ModPath.IsReservedDeviceName(name));
        AssertRealFolderInsideMod(name); // a real folder, not a device, on this Windows
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-18]
    public void SuffixCollision_SharesFolder()
    {
        Assert.Equal("nul_", Dir("nul"));
        Assert.Equal("nul_", Dir("nul_"));
    }

    [Fact] // [EDGE-gh-18-29-17-known-issues-19]
    public void ExistingDeviceFolder_ObservedStillUsedForImport()
    {
        var pl = Pl("CON", Song("a", "CON\\a.scd"));
        Assert.Equal("CON", pl.GetObservedScdDirectory());
        Assert.Equal("CON_", pl.GetScdDirectoryForNewFiles());
    }

    [Theory] // [AC-ple-issue-batch-4] [EDGE-ple-issue-batch-6] [EDGE-ple-issue-batch-8]
    [InlineData("nul", "nul_")]
    [InlineData("AUX", "AUX_")]
    [InlineData("nul.mix", "nul_.mix")]
    [InlineData("nul_", "nul_")]
    [InlineData("Song", "Song")]
    public void AvoidDeviceName_SongAndExtension(string name, string expected) => Assert.Equal(expected, Playlist.AvoidDeviceName(name));

    [Theory] // [AC-ple-issue-batch-4] [EDGE-ple-issue-batch-7]
    [InlineData("nul.mp3", "nul_")]
    [InlineData("aux.ogg", "aux_")]
    [InlineData("Song.ogg", "Song")]
    public void SongStem_DeviceName_Suffixed(string file, string expected) => Assert.Equal(expected, Playlist.ImportScdStem(file));

    [Fact] // [AC-ple-issue-batch-4]
    public void Cleanup_SafeName_AvoidsDeviceNames()
    {
        string pl = Src("Playlist.cs");
        int name = pl.IndexOf("var safeName = SanitizeFileName(OptionStatsNaming.BaseName(song.Name));", StringComparison.Ordinal);
        Assert.True(name >= 0 && pl.IndexOf("safeName = AvoidDeviceName(safeName);", name, StringComparison.Ordinal) > name);
    }
}
