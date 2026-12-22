using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

// '/' in a playlist name is allowed; it must still land in one folder / one group file inside the mod.
public sealed class PlaylistSlashNameTests
{
    [Theory]
    [InlineData("AC/DC")]
    [InlineData("Rock/Metal/Punk")]
    [InlineData("/")]
    public void SlashName_IsValid(string name) => Assert.True(Playlist.IsValidName(name));

    [Theory]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a|b")]
    public void OtherFilenameChars_StillInvalid(string name) => Assert.False(Playlist.IsValidName(name));

    [Fact]
    public void SlashName_MapsToSingleFolderInsideMod()
    {
        string dir = new Playlist { Name = "AC/DC" }.GetScdDirectoryForNewFiles();
        Assert.Equal("AC_DC", dir);
        string mod = Path.Combine(Path.GetTempPath(), "mod");
        Assert.Equal(Path.Combine(mod, "AC_DC"), ModPath.ResolveInside(mod, dir));
    }

    [Fact]
    public void SlashName_GroupFileNameHasNoSeparator() =>
        Assert.Equal("ac_dc", V3GroupFileStore.SanitizeGroupFileName("AC/DC"));

    [Fact] // a failed create must take the "Importing songs" overlay down, or the window stays stuck behind it
    public void NewPlaylistDialog_ClearsProgressOnError()
    {
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "NewPlaylistDialog.xaml.cs"));
        int c = src.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        Assert.True(c >= 0);
        int clear = src.IndexOf("ClearProgressDisplay()", c, StringComparison.Ordinal);
        int dialog = src.IndexOf("ShowDialogAsync", c, StringComparison.Ordinal);
        Assert.True(clear > c && clear < dialog);
    }
}
