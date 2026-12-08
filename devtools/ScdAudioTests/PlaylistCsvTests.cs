using System.Text;
using System.Xml.Linq;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public class PlaylistCsvTests : IDisposable
{
    private static string RepoRoot() => RuntimeTargetTests.RepoRoot();
    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "playlist-csv", name);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pickles-csv-test-" + Guid.NewGuid().ToString("N"));
    public PlaylistCsvTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static ImportTrackList Ok(CsvImportResult r)
    {
        Assert.Equal(CsvImportError.None, r.Error);
        return r.List!;
    }

    [Fact] // [AC-spotify-import-6] [EDGE-spotify-import-13] [EDGE-spotify-import-18]
    public void ParseFile_Exportify()
    {
        var list = Ok(PlaylistCsvParser.ParseFile(FixturePath("exportify.csv")));
        Assert.Equal("exportify", list.Title);
        Assert.True(list.IsList);
        Assert.Null(list.TruncatedAt);
        Assert.Equal(5, list.Tracks.Count);
        Assert.Equal("Hungry Like the Wolf - 2009 Remaster", list.Tracks[0].Title);
        Assert.Equal("Duran Duran", list.Tracks[0].Artist);
        Assert.Equal(220.626, list.Tracks[0].DurationSeconds!.Value, 3);
        Assert.Equal("Hello, Goodbye", list.Tracks[1].Title);
        Assert.Equal("She Said \"Yes\"", list.Tracks[2].Title);
        Assert.Equal("Earth, Wind & Fire", list.Tracks[2].Artist);
        Assert.Equal(195.5, list.Tracks[2].DurationSeconds!.Value, 3);
        Assert.Equal("Line One\r\nLine Two", list.Tracks[3].Title);
        Assert.Equal("No Length Here", list.Tracks[4].Title);
        Assert.Null(list.Tracks[4].DurationSeconds);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, list.Tracks.Select(t => t.Index));
    }

    [Fact] // [AC-spotify-import-7] [EDGE-spotify-import-15] [EDGE-spotify-import-16]
    public void ParseFile_Aliases()
    {
        var list = Ok(PlaylistCsvParser.ParseFile(FixturePath("aliases.csv")));
        Assert.Equal(new[] { "First Song", "Second, Song", "Third" }, list.Tracks.Select(t => t.Title));
        Assert.Equal(new[] { "Band A", "Band B", "Band C" }, list.Tracks.Select(t => t.Artist));
        Assert.Equal(new double?[] { 225, 225, 3723 }, list.Tracks.Select(t => t.DurationSeconds));
    }

    [Fact] // [EDGE-spotify-import-15]
    public void Alias_TrackDurationMs_And_Priority()
    {
        var list = Ok(PlaylistCsvParser.Parse("Name,Track Name,Artist,Track Duration (ms)\nWrong,Right,A,200000\n", "p"));
        Assert.Equal("Right", list.Tracks[0].Title);
        Assert.Equal(200, list.Tracks[0].DurationSeconds);
        // "Album Artist Name(s)" is not an artist alias.
        var noArtist = Ok(PlaylistCsvParser.Parse("Track Name,Album Artist Name(s),Duration (ms)\nX,Y,1000\n", "p"));
        Assert.Null(noArtist.Tracks[0].Artist);
    }

    [Fact] // [AC-spotify-import-7] [EDGE-spotify-import-14]
    public void ParseFile_Semicolon()
    {
        var list = Ok(PlaylistCsvParser.ParseFile(FixturePath("semicolon.csv")));
        Assert.Equal(new[] { "Uno", "Dos; Tres" }, list.Tracks.Select(t => t.Title));
        Assert.Equal(210.5, list.Tracks[1].DurationSeconds!.Value, 3);
    }

    [Fact] // [AC-spotify-import-7] [EDGE-spotify-import-14]
    public void Parse_Tab()
    {
        var list = Ok(PlaylistCsvParser.Parse("Title\tArtist\tDuration\nA, B\tC\t3:00\n", "p"));
        Assert.Equal("A, B", list.Tracks[0].Title);
        Assert.Equal(180, list.Tracks[0].DurationSeconds);
    }

    [Fact] // [EDGE-spotify-import-14]
    public void Parse_DelimiterFromHeaderAfterBlankLines()
    {
        var list = Ok(PlaylistCsvParser.Parse("\r\n  \r\nTrack Name;Duration (ms)\r\nA, B;1000\r\n", "p"));
        Assert.Equal("A, B", list.Tracks[0].Title);
        Assert.Equal(1, list.Tracks[0].DurationSeconds);
    }

    [Fact] // [AC-spotify-import-7] [EDGE-spotify-import-14]
    public void Parse_QuotedSemicolonInCommaHeader()
    {
        var list = Ok(PlaylistCsvParser.Parse("\"Note; x\",Track Name,Duration (ms)\nn,Song,1000\n", "p"));
        Assert.Equal("Song", list.Tracks[0].Title);
    }

    [Fact] // [AC-spotify-import-7] [EDGE-spotify-import-15]
    public void Missing_Columns()
    {
        Assert.Equal(CsvImportError.NoTitleColumn, PlaylistCsvParser.ParseFile(FixturePath("no-title.csv")).Error);
        Assert.Equal(CsvImportError.NoDurationColumn, PlaylistCsvParser.ParseFile(FixturePath("no-duration.csv")).Error);
        var noArtist = Ok(PlaylistCsvParser.Parse("Title,Duration\nSong,3:00\n", "p"));
        Assert.Null(noArtist.Tracks[0].Artist);

        var en = XDocument.Load(Path.Combine(RepoRoot(), "Strings", "en-US", "Resources.resw")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
        foreach (var e in new[] { CsvImportError.NoTitleColumn, CsvImportError.NoDurationColumn, CsvImportError.NoTracks, CsvImportError.Unreadable })
            Assert.True(en.ContainsKey(PlaylistCsvParser.MessageKey(e)), e.ToString());
        Assert.Equal("Dlg_TrackListEmpty", PlaylistCsvParser.MessageKey(CsvImportError.NoTracks));
        foreach (var h in new[] { "Track Name", "Title", "Name" }) Assert.Contains(h, en["Csv_NoTitleColumn"]);
        foreach (var h in new[] { "Duration (ms)", "Track Duration (ms)", "Duration" }) Assert.Contains(h, en["Csv_NoDurationColumn"]);
    }

    [Fact] // [AC-spotify-import-7] [EDGE-spotify-import-30]
    public void Decode_Cp1252_Utf8NoBom_Utf16Bom()
    {
        var list = Ok(PlaylistCsvParser.ParseFile(FixturePath("cp1252.csv")));
        Assert.Equal("Beyoncé", list.Tracks[0].Artist);
        Assert.Equal("Café del Mar", list.Tracks[1].Title);

        Assert.Equal("Café", PlaylistCsvParser.DecodeBytes(Encoding.UTF8.GetBytes("Café")));
        Assert.Equal("Café", PlaylistCsvParser.DecodeBytes(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Café")).ToArray()));
        Assert.Equal("Café", PlaylistCsvParser.DecodeBytes(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("Café")).ToArray()));
    }

    [Fact] // [EDGE-spotify-import-42]
    public void AllRowsWithoutDuration_KeptAsNoDetails()
    {
        var list = Ok(PlaylistCsvParser.Parse("Track Name,Duration (ms)\nA,\nB,abc\n", "p"));
        Assert.Equal(2, list.Tracks.Count);
        Assert.All(list.Tracks, t => Assert.Null(t.DurationSeconds));
    }

    [Theory] // [EDGE-spotify-import-13]
    [InlineData("a,b\r\nc,d\r\n")]
    [InlineData("a,b\nc,d\n")]
    [InlineData("a,b\rc,d\r")]
    [InlineData("﻿a,b\nc,d\n\n\n")]
    [InlineData(" a , b \n c ,d")]
    public void ReadRows_LineEndingsAndLiteralBom(string text)
    {
        var rows = PlaylistCsvParser.ReadRows(text);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "a", "b" }, rows[0]);
        Assert.Equal(new[] { "c", "d" }, rows[1]);
    }

    [Theory] // [EDGE-spotify-import-16]
    [InlineData("237117", true, 237.117)]
    [InlineData("237117.0", true, 237.117)]
    [InlineData("3:45", false, 225.0)]
    [InlineData("1:02:03", false, 3723.0)]
    [InlineData("225", false, 225.0)]
    [InlineData("237117", false, 237.117)]
    [InlineData("", true, null)]
    [InlineData("abc", false, null)]
    [InlineData("-5", false, null)]
    [InlineData("0", true, null)]
    [InlineData("3:7x", false, null)]
    [InlineData(null, false, null)]
    public void ParseDuration_Formats(string? value, bool ms, double? expected)
    {
        var d = PlaylistCsvParser.ParseDuration(value, ms);
        if (expected == null) Assert.Null(d);
        else Assert.Equal(expected.Value, d!.Value, 3);
    }

    [Fact] // [EDGE-spotify-import-17]
    public void ReadRows_RaggedAndUnterminated()
    {
        var list = Ok(PlaylistCsvParser.Parse("Track Name,Artist,Duration (ms)\nShort\nLong,A,1000,extra,more\n", "p"));
        Assert.Equal(2, list.Tracks.Count);
        Assert.Null(list.Tracks[0].Artist);
        Assert.Equal("A", list.Tracks[1].Artist);

        var rows = PlaylistCsvParser.ReadRows("a,\"unterminated\nstill going");
        Assert.Single(rows);
        Assert.Equal("unterminated\nstill going", rows[0][1]);
    }

    [Theory] // [EDGE-spotify-import-18]
    [InlineData("Artist Name(s)", "A\\, B,C", "A, B")]
    [InlineData("Artist Name(s)", "A, B", "A")]
    [InlineData("Artist", "A;B", "A")]
    [InlineData("Artist", "Earth, Wind & Fire", "Earth, Wind & Fire")]
    [InlineData("Artist Name", "Tyler, The Creator", "Tyler, The Creator")]
    [InlineData("Artist", "", null)]
    public void Artist_SplitAndUnescape(string header, string cell, string? expected)
    {
        string csv = "Track Name\t" + header + "\tDuration (ms)\nS\t" + cell + "\t1000\n";
        Assert.Equal(expected, Ok(PlaylistCsvParser.Parse(csv, "p")).Tracks[0].Artist);
    }

    [Fact] // [EDGE-spotify-import-14]
    public void Parse_ExcelSepLine()
    {
        var list = Ok(PlaylistCsvParser.Parse("sep=;\r\nTrack Name;Artist;Duration\r\nA, B;C;3:00\r\n", "p"));
        Assert.Equal("A, B", list.Tracks[0].Title);
        Assert.Equal("C", list.Tracks[0].Artist);
    }

    [Fact] // [EDGE-spotify-import-11]
    public void HeaderOnlyOrBlankRows_NoTracks()
    {
        Assert.Equal(CsvImportError.NoTracks, PlaylistCsvParser.Parse("Track Name,Duration (ms)\n", "p").Error);
        Assert.Equal(CsvImportError.NoTracks, PlaylistCsvParser.Parse("Track Name,Duration (ms)\n\n,\n  \n", "p").Error);
        Assert.Equal(CsvImportError.NoTitleColumn, PlaylistCsvParser.Parse("", "p").Error);
    }

    [Fact] // [EDGE-spotify-import-27]
    public void ParseFile_MissingOrLocked_Unreadable()
    {
        Assert.Equal(CsvImportError.Unreadable, PlaylistCsvParser.ParseFile(Path.Combine(_dir, "nope.csv")).Error);
        string locked = Path.Combine(_dir, "locked.csv");
        File.WriteAllText(locked, "Track Name,Duration (ms)\nA,1000\n");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(CsvImportError.Unreadable, PlaylistCsvParser.ParseFile(locked).Error);
    }
}
