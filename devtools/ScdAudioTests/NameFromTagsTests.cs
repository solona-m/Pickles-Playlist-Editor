using System.Text;
using System.Text.RegularExpressions;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using VfxEditor.ScdFormat;
using VfxEditor.ScdFormat.Music.Data;
using Xunit;

namespace ScdAudioTests;

/// <summary>Name from tags: cleaning, naming and the rename plan, without ffmpeg.</summary>
[Collection("ffmpeg")] // LoadDefault copies the shared default.scd
public sealed class NameFromTagsTests
{
    private static SongTags T(string title, string artist = "", string album = "") => new(artist, album, title);

    [Theory] // [AC-name-from-tags-2] [EDGE-name-from-tags-3] [EDGE-name-from-tags-5] [EDGE-name-from-tags-35]
    [InlineData("  Song   Title ", "Song Title")]
    [InlineData("A\u200Bb\u202Ec\uFEFF", "Abc")]
    [InlineData("Line\u0001Two", "Line Two")]
    [InlineData("Cafe\u0301", "Café")]
    [InlineData("ends in \\\\", "ends in")]
    [InlineData("x\\\\ \\\\", "x")]
    [InlineData("👨\u200D👩\u200D👧 and می\u200Cخواهم", "👨\u200D👩\u200D👧 and می\u200Cخواهم")] // joiners are kept
    [InlineData("emoji 😀 ok", "emoji 😀 ok")]
    public void Clean_Normalizes(string raw, string want) => Assert.Equal(want, SongTagNaming.Clean(T(raw)).Title);

    [Fact] // [EDGE-name-from-tags-5]
    public void Clean_DropsUnpairedSurrogates()
    {
        Assert.Equal("badx", SongTagNaming.Clean(T("bad" + '\uD800' + "x")).Title); // built here: test data can't carry a lone surrogate
        Assert.Equal("badx", SongTagNaming.Clean(T("bad" + '\uDC00' + "x")).Title);
    }

    [Fact] // [AC-name-from-tags-2] [EDGE-name-from-tags-3]
    public void Clean_SplitsAndDedupesArtists()
    {
        Assert.Equal("A, B", SongTagNaming.Clean(T("x", "A;B;a")).Artist);
        Assert.Equal("A, B", SongTagNaming.Clean(T("x", " A ; ;B ")).Artist);
    }

    [Theory] // [AC-name-from-tags-2] [EDGE-name-from-tags-4] [EDGE-name-from-tags-36]
    [InlineData(200, 150, 100, 160, 100, 40)]
    [InlineData(20, 150, 300, 20, 100, 180)]
    [InlineData(10, 10, 10, 10, 10, 10)]
    public void ForEmbed_ByteBudget_Priority(int title, int artist, int album, int maxTitle, int maxArtist, int maxAlbum)
    {
        var e = SongTagNaming.ForEmbed(T(new string('t', title), new string('a', artist), new string('b', album)));
        int Bytes(string s) => Encoding.UTF8.GetByteCount(s);
        Assert.True(Bytes(e.Title) <= maxTitle && Bytes(e.Artist) <= maxArtist && Bytes(e.Album) <= maxAlbum, $"{Bytes(e.Title)}/{Bytes(e.Artist)}/{Bytes(e.Album)}");
        Assert.True(Bytes(e.Title) + Bytes(e.Artist) + Bytes(e.Album) <= SongTagNaming.EmbedBudgetBytes);
        Assert.Equal(title > maxTitle, e.Title.EndsWith('…'));
        Assert.Equal(artist > maxArtist, e.Artist.EndsWith('…'));
        Assert.Equal(album > maxAlbum, e.Album.EndsWith('…'));
        if (title <= maxTitle) Assert.Equal(title, e.Title.Length);
    }

    [Fact] // [EDGE-name-from-tags-4]
    public void CutBytes_NeverSplitsASurrogatePair()
    {
        string s = string.Concat(Enumerable.Repeat("😀", 100));
        string cut = SongTagNaming.CutBytes(s, 161);
        Assert.True(Encoding.UTF8.GetByteCount(cut) <= 161);
        Assert.EndsWith("…", cut);
        Assert.DoesNotContain('\uFFFD', Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(cut)));
        Assert.Equal(0, cut.Count(char.IsHighSurrogate) - cut.Count(char.IsLowSurrogate));
    }

    [Theory] // [EDGE-name-from-tags-34] [EDGE-name-from-tags-46]
    [InlineData("Track 03", null)]
    [InlineData("track", null)]
    [InlineData("Track", null)]
    [InlineData("Unknown", null)]
    [InlineData("Unknown Title", null)]
    [InlineData("Untitled", null)]
    [InlineData("  ", null)]
    [InlineData("1999", "1999 - Prince")]
    [InlineData("22", "22 - Prince")]
    [InlineData("?", "? - Prince")]
    [InlineData("Tracks of My Tears", "Tracks of My Tears - Prince")]
    public void Placeholders_NamingOnly(string title, string? want)
    {
        Assert.Equal(want, SongTagNaming.NameFrom(T(title, "Prince")));
        Assert.Equal(title.Trim(), SongTagNaming.ForEmbed(T(title)).Title); // the tag keeps it
    }

    [Theory] // [EDGE-name-from-tags-34]
    [InlineData("Unknown Artist")]
    [InlineData("unknown")]
    [InlineData("")]
    public void PlaceholderArtist_TitleOnly(string artist) => Assert.Equal("Song", SongTagNaming.NameFrom(T("Song", artist)));

    [Fact] // [EDGE-name-from-tags-9]
    public void NameFrom_InnerDashBecomesEnDash()
    {
        Assert.Equal("A – - B", SongTagNaming.NameFrom(T("A -", "B")));
        Assert.Equal("A - – B", SongTagNaming.NameFrom(T("A", "- B")));
        Assert.Equal("Song – Remastered - A – B", SongTagNaming.NameFrom(T("Song - Remastered", "A - B")));
        Assert.Equal("Song - Remastered", SongTagNaming.ForEmbed(T("Song - Remastered")).Title);
    }

    [Fact] // [AC-name-from-tags-3] [EDGE-name-from-tags-53]
    public void NameFrom_PartCappedAt120()
    {
        string name = SongTagNaming.NameFrom(T(new string('t', 300), new string('a', 130)))!;
        var parts = name.Split(" - ");
        Assert.Equal(120, parts[0].Length);
        Assert.EndsWith("…", parts[0]);
        Assert.Equal(120, parts[1].Length);
        Assert.Equal(new string('t', 160 - 3) + "…", SongTagNaming.ForEmbed(T(new string('t', 300))).Title); // the tag has its own budget
    }

    [Theory] // [EDGE-name-from-tags-11]
    [InlineData("Off")]
    [InlineData("default")]
    public void NameFrom_OffDefault_Null(string title) => Assert.Null(SongTagNaming.NameFrom(T(title, "X")));

    private static string Name(SongTags? src, SongTags? scd = null, bool on = true, string? over = null, params string[] existing) =>
        Playlist.ImportOptionName(over, on, src, scd, "file name", existing);

    [Theory] // [AC-name-from-tags-3] [EDGE-name-from-tags-2] [EDGE-name-from-tags-46]
    [InlineData("Song", "Artist", "", "Song - Artist")]
    [InlineData("Song", "", "", "Song")]
    [InlineData("", "Artist", "Album", "file name")]
    [InlineData("\u200B ", "Artist", "", "file name")]
    [InlineData("1999", "Prince", "", "1999 - Prince")]
    public void ImportOptionName_TitleArtist_TitleOnly_Fallback(string title, string artist, string album, string want) =>
        Assert.Equal(want, Name(T(title, artist, album)));

    [Fact] // [AC-name-from-tags-4] [EDGE-name-from-tags-32]
    public void ImportOptionName_SettingOff_FileName() => Assert.Equal("file name", Name(T("Song", "Artist"), on: false));

    [Fact] // [AC-name-from-tags-5] [EDGE-dj-blend-5]
    public void ImportOptionName_OverrideWins() => Assert.Equal("Mix", Name(T("Song", "Artist"), over: "Mix"));

    [Fact] // [AC-name-from-tags-5]
    public void ImportOptionName_ScdTagsWhenNoSource()
    {
        Assert.Equal("Ogg Song - Ogg Artist", Name(null, T("Ogg Song", "Ogg Artist")));
        Assert.Equal("Src - A", Name(T("Src", "A"), T("Ogg Song", "Ogg Artist")));
        Assert.Equal("file name", Name(null, null));
    }

    [Fact] // [EDGE-name-from-tags-10] [EDGE-name-from-tags-43]
    public void ImportOptionName_CollidesWithExistingBase_FileName()
    {
        Assert.Equal("file name", Name(T("t", "a"), existing: "T - A (128 BPM)"));
        Assert.Equal("file name", Name(T("T", "A"), existing: "t - a [E5] (130 BPM)"));
        Assert.Equal("T - A", Name(T("T", "A"), existing: "T - B"));
        Assert.Equal("file name", Name(T("Song [Extended Mix]"), existing: "Song (120 BPM) [8A Am] (00:03:20)")); // compared as the suffix will leave it
    }

    [Fact] // [EDGE-name-from-tags-11]
    public void ImportOptionName_OffTitle_FileName() => Assert.Equal("file name", Name(T("Off", "A")));

    // ── Rename plan ──

    private static Option Song(string name, string rel)
    {
        var o = new Option { Name = name };
        o.Files["sound/bpmloop.scd"] = rel;
        return o;
    }

    private static string RelOf(Option o) => o.Files.Count == 0 ? "" : o.Files.Values.First();

    private static TagRenamePlan PlanFor(Playlist pl, Func<string, SongTags?> tags, Func<string, string>? key = null)
    {
        var entries = StatsPlan.Snapshot(pl.Options.Select(o => (pl, o)), RelOf, _ => false);
        var names = new Dictionary<string, IReadOnlyList<string>> { [pl.Name!] = pl.Options.Select(o => o.Name).ToList() };
        return TagRename.Plan(entries, tags, names, key ?? (r => r.ToLowerInvariant()));
    }

    [Theory] // [AC-name-from-tags-6] [EDGE-name-from-tags-13]
    [InlineData("old (128 BPM) [8A Am] (00:03:21)", "T - A (128 BPM) [8A Am] (00:03:21)")]
    [InlineData("old [E7] (128 BPM) [8A Am] (00:03:21)", "T - A [E7] (128 BPM) [8A Am] (00:03:21)")]
    [InlineData("old (128 BPM) (00:03:21) [E4]", "T - A [E4] (128 BPM) (00:03:21)")]
    [InlineData("old [E3] mid (00:03:21)", "T - A [E3] (00:03:21)")]
    [InlineData("old (128 BPM) mid (00:03:21)", "T - A (00:03:21)")]
    [InlineData("old", "T - A")]
    public void KeepStats_KeepsSuffixes(string current, string want) => Assert.Equal(want, TagRename.KeepStats(current, "T - A"));

    [Fact] // [AC-name-from-tags-6] [EDGE-name-from-tags-17] [EDGE-name-from-tags-18] [EDGE-name-from-tags-11]
    public void Plan_CountsNoTitleUnchanged_SkipsOffDefault()
    {
        var pl = new Playlist
        {
            Name = "P",
            Options = [Song("Off", "p/off.scd"), Song("Default", "p/def.scd"), Song("a (120 BPM)", "p/a.scd"),
                Song("Done - Me (120 BPM)", "p/b.scd"), Song("c", "p/c.scd"), Song("d", "p/d.scd"), new Option { Name = "NoScd" }]
        };
        var tags = new Dictionary<string, SongTags>
        {
            ["p/off.scd"] = T("New"), ["p/def.scd"] = T("New"), ["p/a.scd"] = T("New", "Me"),
            ["p/b.scd"] = T("Done", "Me"), ["p/c.scd"] = T("Off"), ["p/d.scd"] = T("", "Artist only"),
        };
        var plan = PlanFor(pl, r => tags.TryGetValue(r, out var t) ? t : null);
        Assert.Equal(4, plan.Total);
        Assert.Equal(["New - Me (120 BPM)"], plan.Order.Select(o => o.NewName));
        Assert.Equal(1, plan.Unchanged);
        Assert.Equal(2, plan.NoTitle);
        Assert.Equal(0, plan.NameTaken);
    }

    [Fact] // [AC-name-from-tags-7] [EDGE-name-from-tags-12] [EDGE-name-from-tags-43]
    public void Plan_Collisions_OnBaseName()
    {
        var pl = new Playlist
        {
            Name = "P",
            Options = [Song("T - A (128 BPM)", "p/keep.scd"), Song("x", "p/x.scd"), Song("y", "p/y.scd"), Song("z", "p/z.scd"),
                Song("One", "p/one.scd"), Song("Two", "p/two.scd")]
        };
        var tags = new Dictionary<string, SongTags>
        {
            ["p/x.scd"] = T("t", "a"),          // another song already has this base name
            ["p/y.scd"] = T("New", "N"), ["p/z.scd"] = T("NEW", "n"), // the second one this run
            ["p/one.scd"] = T("Two"), ["p/two.scd"] = T("One"),      // a swap
        };
        var plan = PlanFor(pl, r => tags.TryGetValue(r, out var t) ? t : null);
        Assert.Equal(["New - N"], plan.Order.Select(o => o.NewName));
        Assert.Equal(4, plan.NameTaken);
    }

    [Fact] // [AC-name-from-tags-6] [EDGE-name-from-tags-14] [EDGE-name-from-tags-15] [EDGE-name-from-tags-44]
    public void Plan_ThenApplyOne_RenamesOnlyUnchangedSongs()
    {
        var a = Song("a (120 BPM)", "p/a.scd");
        var b = Song("b", "p/b.scd");
        var c = Song("c", "p/c.scd");
        var pl = new Playlist { Name = "P", Options = [a, b, c] };
        var plan = PlanFor(pl, r => T("New " + r[2]));
        Assert.Equal(3, plan.Order.Count);

        b.Name = "renamed meanwhile";
        c.Files["sound/bpmloop.scd"] = "p/moved.scd";
        var (changes, dirty, matched) = StatsRename.ApplyOne(pl, plan.Names, RelOf, false, requireSamePlaylist: true);
        Assert.True(dirty);
        Assert.Equal(1, matched);
        Assert.Equal("New a (120 BPM)", a.Name);
        Assert.Equal("renamed meanwhile", b.Name);
        Assert.Equal("c", c.Name);
        Assert.Single(changes);

        // a name decorated in memory at first load still matches, and makes the playlist dirty
        var d = Song("d", "p/d.scd");
        var pl2 = new Playlist { Name = "Q", Options = [d] };
        var entry = new StatsEntry("Q", "p/d.scd", StatsPlan.RelKeyOf("p/d.scd"), "d (99 BPM)", true);
        var (ch2, dirty2, _) = StatsRename.ApplyOne(pl2, new Dictionary<StatsEntry, string> { [entry] = "D (99 BPM)" }, RelOf, true, true);
        Assert.True(dirty2);
        Assert.Equal("D (99 BPM)", d.Name);
        Assert.Single(ch2);
    }

    [Fact] // [AC-name-from-tags-8]
    public void Plan_ToWrite_DedupedByKey()
    {
        var pl = new Playlist { Name = "P", Options = [Song("a", "p/Song.scd"), Song("b", "p/Song.scd"), Song("c", "p\\song.scd"), Song("d", "p/none.scd")] };
        var plan = PlanFor(pl, r => r.Contains("none") ? T("", "") : T("Song", "Me"), r => r.Replace('\\', '/').ToLowerInvariant());
        var w = Assert.Single(plan.ToWrite);
        Assert.Equal("p/Song.scd", w.Rel);
        Assert.Equal(T("Song", "Me"), w.Embed);
    }

    [Theory] // [AC-name-from-tags-12] [EDGE-name-from-tags-48]
    [InlineData("p/a.scd", true)]
    [InlineData("../evil.scd", false)]
    [InlineData("p/../../evil.scd", false)]
    [InlineData("C:\\Windows\\evil.scd", false)]
    [InlineData("\\\\server\\share\\evil.scd", true)] // read as relative, so it stays inside
    public void BackupPathFor_ConfinedToRunRoot(string rel, bool ok)
    {
        string root = Path.Combine(Path.GetTempPath(), "run-root");
        string? path = TagRename.BackupPathFor(root, rel);
        Assert.Equal(ok, path != null);
        if (path != null) Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, Path.GetFullPath(path));
    }

    // ── Text ──

    private static readonly Dictionary<string, string> s_en = System.Xml.Linq.XDocument
        .Load(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings", "en-US", "Resources.resw")).Root!.Elements("data")
        .ToDictionary(d => (string)d.Attribute("name")!, d => d.Element("value")!.Value);

    internal static string En(string key) => s_en[key];

    [Fact] // [AC-name-from-tags-13]
    public void ConfirmText_ExamplesAndWarnings()
    {
        var pl = new Playlist { Name = "P", Options = Enumerable.Range(1, 7).Select(i => Song("s" + i, $"p/{i}.scd")).ToList() };
        var plan = PlanFor(pl, r => T("Title " + r[2], "Artist"));
        string text = TagRenameText.Confirm(plan, @"C:\backups\run", En);
        var lines = text.Split('\n');
        Assert.Equal(string.Format(En("RenameFromTags_Confirm"), 7, 7), lines[0]);
        Assert.Equal("s1 → Title 1 - Artist", lines[1]);
        Assert.Equal(TagRenameText.MaxExamples, lines.Count(l => l.Contains(" → ")));
        Assert.Contains(En("RenameFromTags_QueuesWarning"), text);
        Assert.Contains(string.Format(En("RenameFromTags_FilesWarning"), @"C:\backups\run"), text);
        Assert.Contains("Cue-cumber", En("RenameFromTags_QueuesWarning"));
    }

    [Fact] // [AC-name-from-tags-8] [AC-name-from-tags-9] [AC-name-from-tags-12] [EDGE-name-from-tags-44]
    public void Summary_Text()
    {
        var r = new TagRenameResult(3, 5, 2, 1, 1, 2, WroteTags: true, Written: 4, AlreadyTagged: 1, CantHold: 2, LayoutChanged: 1,
            FileChangedMeanwhile: 1, BackupFolder: @"C:\b\run", Errors: ["P: disk full"]);
        Assert.Equal(string.Join("\n",
            "3 of 5 songs renamed.",
            "2 had no usable title tag and kept their names.",
            "1 already had their tag name.",
            "1 kept their names: another song in the playlist already has that name.",
            "2 were renamed, moved or deleted while this ran and were left alone.",
            "Tags saved into 4 song files.",
            "1 song files already had these tags.",
            "2 song files are game or older files that can't take tags, and were left as they are.",
            "1 song files could not be rewritten without changing the audio or their other tags, and were left as they are.",
            "1 song files changed while this ran and were left alone.",
            @"The original song files are backed up in C:\b\run",
            En("RenameFromTags_Restore"),
            "",
            "P: disk full"), TagRenameText.Summary(r, En));
        Assert.Contains("before moving or renaming playlists", En("RenameFromTags_Restore"));

        string plain = TagRenameText.Summary(new TagRenameResult(1, 1, 0, 0, 0, 0, Stopped: true), En);
        Assert.Equal("1 of 1 songs renamed.\n" + En("RenameFromTags_Stopped"), plain);
        Assert.DoesNotContain("backed up", TagRenameText.Summary(new TagRenameResult(0, 0, 0, 0, 0, 0, WroteTags: true, BackupFolder: "x"), En));
    }

    [Fact] // [EDGE-name-from-tags-1] [EDGE-name-from-tags-33]
    public void FfMetadataWrite_RoundTripsThroughParseGlobal()
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("TITLE", "a\"b\\c=d;e#f"), new("ARTIST", "-x\" -i \"C:\\x"), new("ALBUM", "line1\nline2"), new("LoopStart", "123"),
        };
        Assert.Equal(fields, FfMetadata.ParseGlobal(FfMetadata.Write(fields)));
        Assert.Equal([new("TITLE", "ends"), new("ARTIST", "X")],
            FfMetadata.ParseGlobal(FfMetadata.Write([new("TITLE", "ends\\\\"), new("ARTIST", "X")])));

        var (input, map, tmp) = FFMpeg.TagInputArgs([new("title", "a\"b"), new("artist", "x")]);
        try
        {
            Assert.NotNull(tmp);
            Assert.Equal($" -f ffmetadata -i \"{tmp}\"", input);
            Assert.Equal(" -map_metadata 1", map);
            byte[] bytes = File.ReadAllBytes(tmp!);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.DoesNotContain("a\"b", input);
        }
        finally { if (tmp != null) File.Delete(tmp); }
    }

    [Fact] // [EDGE-name-from-tags-6]
    public void ConvertToOgg_NoTags_NoTempFile_NoMetaInput()
    {
        Assert.Equal(("", "", (string?)null), FFMpeg.TagInputArgs([]));
        Assert.Equal(("", "", (string?)null), FFMpeg.TagInputArgs([new("genre", "Pop"), new("comment", "made with suno")]));
    }

    [Fact] // [EDGE-name-from-tags-21]
    public void IsPlainOgg_FalseForXorAndLegacy()
    {
        static ScdVorbis Read(short encodeMode, int seekTableSize, int vorbisHeaderSize = 0)
        {
            var (_, old) = AdpcmScdFixture.LoadDefault();
            var entry = new ScdAudioEntry(old, 0, 2, 44100, SscfWaveFormat.Vorbis) { DataLength = 16 };
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, true))
            {
                w.Write(encodeMode); w.Write((short)0); w.Write(0); w.Write(0); w.Write(0.1f); w.Write(seekTableSize);
                w.Write(new byte[0x35C]); // a legacy SCD skips these; a current one reads its header sizes from them
                w.Write("OggS"u8); w.Write(new byte[60]); // one page start, for the legacy seek table
            }
            if (vorbisHeaderSize != 0) { ms.Position = 20; new BinaryWriter(ms).Write(vorbisHeaderSize); }
            ms.Position = 0;
            return new ScdVorbis(new BinaryReader(ms), entry);
        }
        Assert.True(Read(0, 0).IsPlainOgg);
        Assert.False(Read(0x2002, 0).IsPlainOgg);
        Assert.False(Read(0x2003, 0).IsPlainOgg);
        var legacy = Read(0, BitConverter.ToInt32("Xvor"u8));
        Assert.True(legacy.LegacyImported);
        Assert.False(legacy.IsPlainOgg);
        Assert.False(Read(0, 0, vorbisHeaderSize: 4).IsPlainOgg);
    }

    // ── VorbisComments, on hand-built pages (CRCs aren't read) ──

    private static byte[] Packet(string vendor, params string[] entries)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)3); w.Write("vorbis"u8);
        byte[] v = Encoding.UTF8.GetBytes(vendor);
        w.Write(v.Length); w.Write(v);
        w.Write(entries.Length);
        foreach (var e in entries) { byte[] b = Encoding.UTF8.GetBytes(e); w.Write(b.Length); w.Write(b); }
        w.Write((byte)1);
        return ms.ToArray();
    }

    // Laces the packets onto pages of at most maxSegments segments each.
    private static byte[] Pages(uint serial, int maxSegments, params byte[][] packets)
    {
        var laces = new List<(byte Lace, byte[] Data, int Start)>();
        foreach (var pk in packets)
        {
            int at = 0;
            while (true)
            {
                int n = Math.Min(255, pk.Length - at);
                laces.Add(((byte)n, pk, at));
                at += n;
                if (n < 255) break;
            }
        }
        using var ms = new MemoryStream();
        int seq = 0;
        for (int i = 0; i < laces.Count; i += maxSegments)
        {
            var page = laces.Skip(i).Take(maxSegments).ToList();
            ms.Write("OggS"u8); ms.WriteByte(0); ms.WriteByte((byte)(i == 0 ? 2 : 0));
            ms.Write(new byte[8]); ms.Write(BitConverter.GetBytes(serial)); ms.Write(BitConverter.GetBytes(seq++)); ms.Write(new byte[4]);
            ms.WriteByte((byte)page.Count);
            foreach (var l in page) ms.WriteByte(l.Lace);
            foreach (var l in page) ms.Write(l.Data, l.Start, l.Lace);
        }
        return ms.ToArray();
    }

    private static readonly byte[] IdPacket = [1, .. "vorbis"u8, .. new byte[23]];

    [Fact] // [AC-name-from-tags-5] [EDGE-name-from-tags-22]
    public void VorbisComments_ReadsEntries_RepeatsAndEquals()
    {
        byte[] ogg = Pages(7, 255, IdPacket, Packet("v", "ARTIST=A", "artist=B", "TITLE=E=MC2", "noequals", "=empty", "ALBUM="), [5, 0, 0]);
        var c = VorbisComments.Read(ogg)!;
        Assert.Equal(["A", "B"], VorbisComments.Get(c, "Artist"));
        Assert.Equal(["E=MC2"], VorbisComments.Get(c, "title"));
        Assert.Equal([""], VorbisComments.Get(c, "ALBUM"));
        Assert.Equal(4, c.Count); // "noequals" and "=empty" are skipped
    }

    [Fact] // [EDGE-name-from-tags-50]
    public void VorbisComments_PacketAcrossPages()
    {
        string big = new('x', 2000);
        byte[] ogg = Pages(7, 3, IdPacket, Packet("v", "METADATA_BLOCK_PICTURE=" + big, "TITLE=T"), [5, 0, 0]);
        var c = VorbisComments.Read(ogg)!;
        Assert.Equal(big, VorbisComments.Get(c, "METADATA_BLOCK_PICTURE").Single());
        Assert.Equal("T", VorbisComments.Get(c, "TITLE").Single());
    }

    [Fact] // [EDGE-name-from-tags-50]
    public void VorbisComments_NullOrIgnored()
    {
        byte[] ok = Pages(7, 255, IdPacket, Packet("v", "TITLE=T"), [5, 0, 0]);
        Assert.Null(VorbisComments.Read(ok[..(ok.Length / 2)])); // cut off
        Assert.Null(VorbisComments.Read(Pages(7, 255, IdPacket, [5, .. "vorbis"u8, 0, 0], [5]))); // not a comment header
        byte[] other = Pages(9, 255, [9, 9], [9, 9, 9]);
        // a second stream's pages interleaved before ours don't count
        byte[] firstIsOurs = [.. Pages(7, 255, IdPacket), .. other, .. Pages(7, 255, Packet("v", "TITLE=Ours"), [5, 0, 0])];
        Assert.Equal("Ours", VorbisComments.Get(VorbisComments.Read(firstIsOurs)!, "TITLE").Single());
        byte[] hugeCount = Pages(7, 255, IdPacket, [3, .. "vorbis"u8, 1, 0, 0, 0, (byte)'v', 0xFF, 0xFF, 0xFF, 0x7F], [5]);
        Assert.Null(VorbisComments.Read(hugeCount));
    }

    [Fact] // [EDGE-name-from-tags-50]
    public void OggLayout_NullMapping()
    {
        Assert.Null(OggLayout.Read([]));
        Assert.Null(OggLayout.Read(Encoding.ASCII.GetBytes("not an ogg at all, just text")));
        Assert.Null(OggLayout.Read(Encoding.ASCII.GetBytes("OggS")));
    }
}

/// <summary>Name from tags against the bundled ffmpeg: embedding at import, the lossless rewrite and the SCD writer.</summary>
[Collection("ffmpeg")]
public sealed class NameFromTagsFfmpegTests : IDisposable
{
    private readonly AdpcmScdFixture _fx = new();
    public void Dispose() => _fx.Dispose();

    private static SongTags T(string title, string artist = "", string album = "") => new(artist, album, title);

    private static Dictionary<string, List<string>> Comments(string ogg)
    {
        var d = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in VorbisComments.Read(File.ReadAllBytes(ogg))!)
        {
            if (!d.TryGetValue(k, out var l)) d[k] = l = [];
            l.Add(v);
        }
        return d;
    }

    private static byte[] OggOf(string scd)
    {
        using var br = new BinaryReader(File.OpenRead(scd));
        return ((ScdVorbis)new ScdFile(br, false).Audio[0].Data).Data;
    }

    private static ScdAudioEntry EntryOf(string scd)
    {
        using var br = new BinaryReader(File.OpenRead(scd));
        return new ScdFile(br, false).Audio[0];
    }

    private string Converted(string name, string metadata)
    {
        string src = SourceFiles.Make(_fx, name, ".flac", metadata);
        string ogg = _fx.PathFor(name + "-out.ogg");
        FFMpeg.ConvertToOgg(src, ogg, false);
        return ogg;
    }

    private static int TempTagFiles() => Directory.GetFiles(Path.GetTempPath(), "pickles-tags-*.txt").Length;

    [Fact] // [AC-name-from-tags-2] [EDGE-name-from-tags-4]
    public void ConvertToOgg_WorstCaseTags_HeaderGrowsUnder400Bytes()
    {
        string big = string.Concat(Enumerable.Repeat("ü😀x", 200));
        string tagged = Converted("big", $"title={big}\nartist={big}\nalbum={big}");
        string plain = Converted("plain", "");
        int grown = OggLayout.Read(File.ReadAllBytes(tagged))!.Value.HeaderEnd - OggLayout.Read(File.ReadAllBytes(plain))!.Value.HeaderEnd;
        Assert.InRange(grown, 1, 400);
        var c = Comments(tagged);
        int bytes = new[] { "TITLE", "ARTIST", "ALBUM" }.Sum(k => Encoding.UTF8.GetByteCount(c[k].Single()));
        Assert.True(bytes <= SongTagNaming.EmbedBudgetBytes, bytes.ToString());
    }

    [Fact] // [AC-name-from-tags-2] [EDGE-name-from-tags-1]
    public void ConvertToOgg_HostileTagValues_ArriveVerbatim()
    {
        string title = "a\"b\\c=d#e -i \"C:\\x", artist = "-x\" -i \"C:\\x;y=z";
        string ogg = Converted("hostile", $"title={SourceFiles.Esc(title)}\nartist={SourceFiles.Esc(artist)}");
        var c = Comments(ogg);
        Assert.Equal(title, c["TITLE"].Single());
        Assert.Equal("-x\" -i \"C:\\x, y=z", c["ARTIST"].Single()); // ";" splits artists, as at #20

        OggCommentWriter.Rewrite(ogg, T("ends in\\", "Next")); // no ffmetadata on the rewrite: a trailing "\" stays
        c = Comments(ogg);
        Assert.Equal("ends in\\", c["TITLE"].Single());
        Assert.Equal("Next", c["ARTIST"].Single());
    }

    [Fact] // [EDGE-name-from-tags-55]
    public void Import_PlaceholderTitle_EmbeddedButFileNamed()
    {
        string src = SourceFiles.Make(_fx, "ph", ".flac", "title=Track 03\nartist=Someone");
        string ogg = _fx.PathFor("ph-out.ogg");
        FFMpeg.ConvertToOgg(src, ogg, false);
        Assert.Equal("Track 03", Comments(ogg)["TITLE"].Single());
        var tags = SourceTagReader.ForImport(src, SourceTagReader.Read);
        Assert.Equal("ph", Playlist.ImportOptionName(null, true, tags, null, "ph", []));
    }

    [Fact] // [EDGE-name-from-tags-6]
    public void ConvertToOgg_Untagged_NoTempFileLeft()
    {
        int before = TempTagFiles();
        string ogg = Converted("untagged", "genre=Pop");
        Assert.Equal(before, TempTagFiles());
        Assert.DoesNotContain("TITLE", Comments(ogg).Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact] // [EDGE-name-from-tags-30]
    public void ConvertToOgg_UntaggedWav_NoTags()
    {
        string src = SourceFiles.Make(_fx, "render", ".wav");
        string ogg = _fx.PathFor("render-out.ogg");
        FFMpeg.ConvertToOgg(src, ogg, false);
        Assert.Subset(new HashSet<string> { "ENCODER" }, Comments(ogg).Keys.Select(k => k.ToUpperInvariant()).ToHashSet());
    }

    [Fact] // [EDGE-name-from-tags-7]
    public void ConvertToOgg_MetadataReadFails_StillEncodes()
    {
        string f = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "FFMpeg.cs"));
        int at = f.IndexOf("private static IReadOnlyList<KeyValuePair<string, string>> SourceFields(", StringComparison.Ordinal);
        string body = f[at..f.IndexOf("internal static (string Input", at, StringComparison.Ordinal)];
        Assert.Contains("catch (Exception ex)", body);
        Assert.Contains("return [];", body);
        Assert.Contains("LogWarn(", body);
        Assert.Equal(("", "", (string?)null), FFMpeg.TagInputArgs([]));
    }

    [Fact] // [EDGE-name-from-tags-8]
    public void TempTagFiles_DeletedOnFailure()
    {
        string src = SourceFiles.Make(_fx, "fail", ".flac", "title=Song\nartist=Me");
        int before = TempTagFiles();
        Assert.ThrowsAny<Exception>(() => FFMpeg.ConvertToOgg(src, Path.Combine(_fx.Dir, "no-such-dir", "x.ogg"), false));
        Assert.Equal(before, TempTagFiles());

        string bad = _fx.PathFor("garbage.ogg");
        File.WriteAllBytes(bad, Encoding.ASCII.GetBytes("not an ogg"));
        int metas = SourceFiles.TempMetaFiles();
        Assert.ThrowsAny<Exception>(() => OggCommentWriter.Rewrite(bad, T("x")));
        Assert.Equal(before, TempTagFiles());
        Assert.Equal(metas, SourceFiles.TempMetaFiles());
        Assert.Empty(Directory.GetFiles(_fx.Dir, "garbage.tags-*"));
    }

    [Fact] // [AC-name-from-tags-8] [EDGE-name-from-tags-25] [EDGE-name-from-tags-45]
    public void CommentWriter_Lossless_KeepsOtherComments()
    {
        string ogg = TaggedScd.Ogg(_fx, "rw", "-metadata title=Old -metadata comment=Keep -metadata LoopStart=1000 -metadata Album=OldAlbum", 4);
        var before = OggLayout.Read(File.ReadAllBytes(ogg))!.Value;
        OggCommentWriter.Rewrite(ogg, T("New Title", "New Artist"));
        var after = OggLayout.Read(File.ReadAllBytes(ogg))!.Value;
        Assert.True(OggLayout.SameAudio(before.AudioPages, after.AudioPages));
        var c = Comments(ogg);
        Assert.Equal("New Title", c["TITLE"].Single());
        Assert.Equal("New Artist", c["ARTIST"].Single());
        Assert.Equal("OldAlbum", c["ALBUM"].Single());
        Assert.Equal("Keep", c["DESCRIPTION"].Single()); // ffmpeg's encode stores "comment" as DESCRIPTION
        Assert.Equal("1000", c["LOOPSTART"].Single());
        using var r = new NVorbis.VorbisReader(ogg);
        Assert.Single(r.Tags.GetTagMulti("ENCODER")); // kept as it was, not duplicated
    }

    [Fact] // [EDGE-name-from-tags-29]
    public void Normalize_Equalize_CapToStereo_KeepEmbeddedTags()
    {
        string ogg = Converted("keep", "title=Song\nartist=Me\nalbum=Rec");
        FFMpeg.NormalizeVolume(ogg);
        FFMpeg.Equalize(ogg, "bass=g=2");
        FFMpeg.CapToStereo(ogg);
        var c = Comments(ogg);
        Assert.Equal("Song", c["TITLE"].Single());
        Assert.Equal("Me", c["ARTIST"].Single());
        Assert.Equal("Rec", c["ALBUM"].Single());
    }

    // ── ScdTagWriter ──

    private string Scd(string name, string extra = "", double seconds = 4) => TaggedScd.Wrap(_fx, TaggedScd.Ogg(_fx, name, extra, seconds), name);

    private string Backup(string name) => Path.Combine(_fx.Dir, "backups", name, "song.scd");

    [Fact] // [AC-name-from-tags-8] [EDGE-name-from-tags-23]
    public void ScdTagWriter_Written_LoopPointsShifted()
    {
        string scd = Scd("loop");
        // give it loop points inside the audio
        byte[] ogg0 = OggOf(scd);
        var layout0 = OggLayout.Read(ogg0)!.Value;
        int ls = layout0.AudioPages[2].Offset, le = layout0.AudioPages[^2].Offset;
        SetLoop(scd, ls, le);

        byte[] original = File.ReadAllBytes(scd);
        var r = ScdTagWriter.Write(scd, T("Song", "Me", "Rec"), Backup("loop"));
        Assert.Equal(TagWriteOutcome.Written, r.Outcome);
        Assert.Equal(WaveformStore.Sha256Hex(original), r.OldHash);
        Assert.Equal(WaveformStore.Sha256Hex(File.ReadAllBytes(scd)), r.NewHash);
        Assert.Equal(original, File.ReadAllBytes(Backup("loop")));

        byte[] ogg1 = OggOf(scd);
        var layout1 = OggLayout.Read(ogg1)!.Value;
        Assert.True(OggLayout.SameAudio(layout0.AudioPages, layout1.AudioPages));
        var e = EntryOf(scd);
        int shift = layout1.HeaderEnd - layout0.HeaderEnd;
        Assert.Equal(ls + shift, e.LoopStart);
        Assert.Equal(le + shift, e.LoopEnd);
        Assert.Equal(layout1.AudioPages[2].Offset, e.LoopStart);
        Assert.Equal(new SongTags("Me", "Rec", "Song"), SongTagReader.Read(scd));
        Assert.Empty(Directory.GetFiles(_fx.Dir, "*.tmp"));
    }

    private static void SetLoop(string scd, int start, int end)
    {
        ScdFile f;
        using (var br = new BinaryReader(new MemoryStream(File.ReadAllBytes(scd)))) f = new ScdFile(br, false);
        f.Audio[0].LoopStart = start;
        f.Audio[0].LoopEnd = end;
        using var bw = new BinaryWriter(File.Create(scd));
        f.Write(bw);
    }

    [Fact] // [AC-name-from-tags-8] [EDGE-name-from-tags-25]
    public void CommentWriter_KeepsCrLfComment()
    {
        string meta = _fx.PathFor("crlf.ffmeta.txt");
        File.WriteAllText(meta, FfMetadata.Write([new("COMMENT", "x\r\nmade with suno"), new("TITLE", "Old")]), new UTF8Encoding(false));
        string ogg = _fx.PathFor("crlf.ogg");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i anoisesrc=d=2:a=0.3 -i \"{meta}\" -map_metadata 1 -c:a libvorbis \"{ogg}\"");
        static string Comment(string f) => Comments(f)["DESCRIPTION"].Single(); // ffmpeg's encode stores "comment" as DESCRIPTION
        Assert.Equal("x\r\nmade with suno", Comment(ogg));
        OggCommentWriter.Rewrite(ogg, T("New"));
        Assert.Equal("x\r\nmade with suno", Comment(ogg));
    }

    [Fact] // [AC-name-from-tags-5] [EDGE-name-from-tags-22]
    public void ValueWithEquals_ReadWhole_AndSecondWriteIsAlreadyTagged()
    {
        string scd = Scd("equals", "-metadata \"TITLE=E=MC2\" -metadata \"ARTIST=Big Audio Dynamite\"");
        Assert.Equal("E=MC2 - Big Audio Dynamite", SongTagNaming.NameFrom(SongTagReader.Read(scd)));
        var embed = T("a=b", "=x");
        Assert.Equal(TagWriteOutcome.Written, ScdTagWriter.Write(scd, embed, Backup("eq1")).Outcome);
        Assert.Equal(TagWriteOutcome.AlreadyTagged, ScdTagWriter.Write(scd, embed, Backup("eq2")).Outcome);
        Assert.False(File.Exists(Backup("eq2")));
    }

    [Fact] // [AC-name-from-tags-8] [EDGE-name-from-tags-25]
    public void ScdTagWriter_CommentsWouldBeLost_Refused()
    {
        string scd = Scd("lost", "-metadata comment=\"made with suno\" -metadata description=Notes");
        byte[] before = File.ReadAllBytes(scd);
        void Lossy(string ogg, SongTags embed) // a rewrite that drops a comment, as ffmpeg's ffmetadata round trip did
        {
            byte[] b = File.ReadAllBytes(ogg);
            var keep = VorbisComments.Read(b)!.Where(kv => !kv.Value.Contains("suno")).ToList();
            File.WriteAllBytes(ogg, OggCommentWriter.Rewrite(OggCommentWriter.WithComments(b, keep), embed));
        }
        Assert.Equal(TagWriteOutcome.CommentsLost, ScdTagWriter.Write(scd, T("Song"), Backup("lost"), rewrite: Lossy).Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("lost")));
        Assert.Equal("Suno", SongTagReader.Read(scd)!.Value.AiTool);
    }

    [Fact] // [AC-name-from-tags-8]
    public void ScdTagWriter_WrongValuesWritten_Refused()
    {
        string scd = Scd("wrong");
        byte[] before = File.ReadAllBytes(scd);
        var r = ScdTagWriter.Write(scd, T("Song"), Backup("wrong"), rewrite: (o, _) => OggCommentWriter.Rewrite(o, T("Other")));
        Assert.Equal(TagWriteOutcome.CommentsLost, r.Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("wrong")));
    }

    /// <summary>Decodes the whole file with CRC checks fatal: a bad page or checksum fails the test.</summary>
    private static void DecodesClean(string ogg) =>
        AdpcmScdFixture.RunFfmpeg($"-v error -err_detect crccheck+explode -xerror -i \"{ogg}\" -f null -");

    [Theory] // [AC-name-from-tags-8] [EDGE-name-from-tags-23]
    [InlineData("-page_duration 100000")]   // small pages, as other encoders write
    [InlineData("-page_duration 5000000")]  // large pages
    [InlineData("")]                        // ffmpeg's default
    public void ScdTagWriter_AnyPagination_Written(string pageArgs)
    {
        string scd = Scd("pg" + pageArgs.Length, pageArgs + " -metadata title=Old -metadata LoopStart=1000");
        byte[] ogg0 = OggOf(scd);
        var l0 = OggLayout.Read(ogg0)!.Value;
        SetLoop(scd, l0.AudioPages[1].Offset, l0.AudioPages[^1].Offset);
        var r = ScdTagWriter.Write(scd, T("Song", "Me"), Backup("pg" + pageArgs.Length));
        Assert.Equal(TagWriteOutcome.Written, r.Outcome);
        byte[] ogg1 = OggOf(scd);
        var l1 = OggLayout.Read(ogg1)!.Value;
        Assert.True(OggLayout.SameAudio(l0.AudioPages, l1.AudioPages));
        Assert.Equal(l1.AudioPages[1].Offset, EntryOf(scd).LoopStart);
        Assert.Equal(l1.AudioPages[^1].Offset, EntryOf(scd).LoopEnd);
        string written = WriteOgg(scd);
        DecodesClean(written);
        var c = Comments(written);
        Assert.Equal("Song", c["TITLE"].Single());
        Assert.Equal("1000", c["LOOPSTART"].Single());
    }

    [Theory] // [AC-name-from-tags-8] [EDGE-name-from-tags-50]
    [InlineData(0)]   // the comment packet ends on a closing 0 lace
    [InlineData(-1)]  // one byte short of it
    public void CommentWriter_PacketAtLacingBoundary_DecodesClean(int delta)
    {
        string ogg = TaggedScd.Ogg(_fx, "lace" + (delta + 1), "", 2);
        byte[] b = File.ReadAllBytes(ogg);
        var all = VorbisComments.Read(b)!;
        byte[] probe = OggCommentWriter.WithComments(b, [.. all, new("PAD", "")]);
        int packetLen = Comment2Length(probe);
        int pad = 255 * 300 - packetLen + delta; // a multiple of 255, over a page's 255 segments
        byte[] out1 = OggCommentWriter.WithComments(b, [.. all, new("PAD", new string('p', pad))]);
        Assert.Equal(255 * 300 + delta, Comment2Length(out1));
        string path = _fx.PathFor("lace-out" + (delta + 1) + ".ogg");
        File.WriteAllBytes(path, out1);
        DecodesClean(path);
        Assert.Equal(pad, Comments(path)["PAD"].Single().Length);
    }

    // The comment packet's length: what VorbisComments reads back, re-serialized the same way the writer does.
    private static int Comment2Length(byte[] ogg)
    {
        var c = VorbisComments.Read(ogg)!;
        int vendor = BitConverter.ToInt32(SecondPage(ogg), 7);
        return 7 + 4 + vendor + 4 + c.Sum(kv => 4 + Encoding.UTF8.GetByteCount(kv.Key + "=" + kv.Value)) + 1;
    }

    private static byte[] SecondPage(byte[] ogg)
    {
        int first = 27 + ogg[26] + Enumerable.Range(0, ogg[26]).Sum(i => ogg[27 + i]);
        return ogg[(first + 27 + ogg[first + 26])..];
    }

    [Fact] // [AC-name-from-tags-8] [EDGE-name-from-tags-25]
    public void ScdTagWriter_CoverArtAndRepeatsKept_HeaderOverManyPages()
    {
        string picture = Convert.ToBase64String(Enumerable.Range(0, 120_000).Select(i => (byte)(i * 7)).ToArray());
        string scd = Scd("art");
        byte[] withArt = OggCommentWriter.Rewrite(OggOf(scd), T("Old"));
        var all = VorbisComments.Read(withArt)!;
        all.Add(new("METADATA_BLOCK_PICTURE", picture));
        all.Add(new("ARTIST", "Alpha"));
        all.Add(new("ARTIST", "Beta"));
        all.Add(new("COMMENT", "made with suno"));
        string seeded = _fx.PathFor("art-seed.ogg");
        File.WriteAllBytes(seeded, OggCommentWriter.WithComments(withArt, all));
        string seededScd = TaggedScd.Wrap(_fx, seeded, "art-seeded");

        var r = ScdTagWriter.Write(seededScd, T("Song", "", "Rec"), Backup("art"));
        Assert.Equal(TagWriteOutcome.Written, r.Outcome);
        string written = WriteOgg(seededScd);
        DecodesClean(written);
        var c = Comments(written);
        Assert.Equal(picture, c["METADATA_BLOCK_PICTURE"].Single());
        Assert.Equal(["Alpha", "Beta"], c["ARTIST"]);
        Assert.Equal("made with suno", c["COMMENT"].Single());
        Assert.Equal("Song", c["TITLE"].Single());
        Assert.Equal("Rec", c["ALBUM"].Single());
        Assert.Equal("Suno", SongTagReader.Read(seededScd)!.Value.AiTool);
        Assert.Equal(TagWriteOutcome.AlreadyTagged, ScdTagWriter.Write(seededScd, T("Song", "", "Rec"), Backup("art2")).Outcome);
    }

    [Fact] // [EDGE-name-from-tags-47]
    public void ScdTagWriter_KeepsExistingValues_WhenNewEmpty()
    {
        string scd = Scd("keep1999", "-metadata TITLE=1999 -metadata ALBUM=X");
        Assert.Equal(TagWriteOutcome.Written, ScdTagWriter.Write(scd, T("", "Prince"), Backup("keep1999")).Outcome);
        Assert.Equal(new SongTags("Prince", "X", "1999"), SongTagReader.Read(scd));
    }

    [Fact] // [EDGE-name-from-tags-54]
    public void ScdTagWriter_OggImportScd_CleansRawTags()
    {
        string scd = Scd("raw", "-metadata \"ARTIST=  A ;B;a  \" -metadata \"title=  Spaced   Title \"");
        var raw = SongTagReader.Read(scd)!.Value;
        var embed = SongTagNaming.ForEmbed(raw);
        Assert.Equal(TagWriteOutcome.Written, ScdTagWriter.Write(scd, embed, Backup("raw")).Outcome);
        var c = Comments(WriteOgg(scd));
        Assert.Equal("A, B", c["ARTIST"].Single());
        Assert.Equal("Spaced Title", c["TITLE"].Single());
    }

    private string WriteOgg(string scd)
    {
        string p = _fx.PathFor(Path.GetFileNameWithoutExtension(scd) + "-read-" + Guid.NewGuid().ToString("N")[..6] + ".ogg");
        File.WriteAllBytes(p, OggOf(scd));
        return p;
    }

    [Fact] // [EDGE-name-from-tags-22]
    public void ScdTagWriter_AlreadyTagged_NoWriteNoBackup()
    {
        string scd = Scd("same", "-metadata title=Song -metadata artist=Me");
        byte[] before = File.ReadAllBytes(scd);
        Assert.Equal(TagWriteOutcome.AlreadyTagged, ScdTagWriter.Write(scd, T("Song", "Me"), Backup("same")).Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("same")));
        Assert.Equal(TagWriteOutcome.Written, ScdTagWriter.Write(scd, T("Song ", "Me"), Backup("same")).Outcome); // near miss
    }

    [Fact] // [EDGE-name-from-tags-22] [AC-name-from-tags-12]
    public void ScdTagWriter_TwiceSameValues_SecondIsAlreadyTagged()
    {
        string scd = Scd("twice");
        var embed = SongTagNaming.ForEmbed(T("Ünïcode Sóng", "MiXeD Case", "Álbum"));
        Assert.Equal(TagWriteOutcome.Written, ScdTagWriter.Write(scd, embed, Backup("a")).Outcome);
        Assert.True(File.Exists(Backup("a")));
        byte[] after = File.ReadAllBytes(scd);
        Assert.Equal(TagWriteOutcome.AlreadyTagged, ScdTagWriter.Write(scd, embed, Backup("b")).Outcome);
        Assert.False(File.Exists(Backup("b")));
        Assert.Equal(after, File.ReadAllBytes(scd));
    }

    public static TheoryData<string> LayoutBreakers => ["reencode", "body", "granule", "lacing", "garbage"];

    [Theory] // [EDGE-name-from-tags-23] [EDGE-name-from-tags-38] [EDGE-name-from-tags-50]
    [MemberData(nameof(LayoutBreakers))]
    public void ScdTagWriter_LayoutChanged_FileUntouched(string how)
    {
        string scd = Scd("lay-" + how);
        byte[] before = File.ReadAllBytes(scd);
        void Break(string ogg, SongTags embed)
        {
            OggCommentWriter.Rewrite(ogg, embed);
            byte[] b = File.ReadAllBytes(ogg);
            var l = OggLayout.Read(b)!.Value;
            var p = l.AudioPages[1];
            switch (how)
            {
                case "reencode":
                    string tmp = ogg + ".re.ogg";
                    AdpcmScdFixture.RunFfmpeg($"-y -v error -i \"{ogg}\" -c:a libvorbis -q:a 3 \"{tmp}\"");
                    File.Move(tmp, ogg, true);
                    return;
                case "body": b[p.Offset + p.Length - 1] ^= 0xFF; break; // the last body byte; CRC left stale
                case "granule": b[p.Offset + 6] ^= 0x01; break;
                case "lacing": // same total length, other packet boundaries
                    p = l.AudioPages.First(q => Enumerable.Range(0, Math.Max(0, b[q.Offset + 26] - 1)).Any(i => b[q.Offset + 27 + i] != b[q.Offset + 28 + i]));
                    int laces = p.Offset + 27, n = b[p.Offset + 26];
                    int k = Enumerable.Range(0, Math.Max(0, n - 1)).First(i => b[laces + i] != b[laces + i + 1]);
                    (b[laces + k], b[laces + k + 1]) = (b[laces + k + 1], b[laces + k]);
                    break;
                default: b = Encoding.ASCII.GetBytes("garbage"); break;
            }
            File.WriteAllBytes(ogg, b);
        }
        Assert.Equal(TagWriteOutcome.LayoutChanged, ScdTagWriter.Write(scd, T("Song"), Backup("lay-" + how), rewrite: Break).Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("lay-" + how)));
    }

    private byte[] TwoSerials()
    {
        string a = _fx.PathFor("ser0.ogg"), b = _fx.PathFor("ser1000.ogg");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i anoisesrc=d=1:a=0.3:seed=1 -c:a libvorbis -fflags +bitexact \"{a}\"");
        AdpcmScdFixture.RunFfmpeg($"-y -v error -f lavfi -i anoisesrc=d=1:a=0.3:seed=2 -c:a libvorbis -fflags +bitexact -serial_offset 1000 \"{b}\"");
        return [.. File.ReadAllBytes(a), .. File.ReadAllBytes(b)];
    }

    [Fact] // [EDGE-name-from-tags-37] [EDGE-name-from-tags-50]
    public void ScdTagWriter_MultiStream_Refused()
    {
        byte[] chained = TwoSerials();
        var (scdFile, old) = AdpcmScdFixture.LoadDefault();
        var entry = new ScdAudioEntry(old, 0, 1, 48000, SscfWaveFormat.Vorbis);
        entry.Data = new ScdVorbis(chained, entry);
        scdFile.Replace(old, entry);
        string scd = _fx.PathFor("multi.scd");
        using (var bw = new BinaryWriter(File.Create(scd))) scdFile.Write(bw);
        byte[] before = File.ReadAllBytes(scd);
        Assert.Equal(TagWriteOutcome.MultiStream, ScdTagWriter.Write(scd, T("Song"), Backup("multi")).Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("multi")));
    }

    [Fact] // [EDGE-name-from-tags-50]
    public void OggLayout_ChainedSecondBos_CountsTwo()
    {
        byte[] chained = TwoSerials();
        var serials = new HashSet<uint>();
        for (int i = 0; i + 27 < chained.Length; i++)
            if (chained[i] == 'O' && chained[i + 1] == 'g' && chained[i + 2] == 'g' && chained[i + 3] == 'S')
                serials.Add(BitConverter.ToUInt32(chained, i + 14));
        Assert.Equal(new HashSet<uint> { 0, 1000 }, serials);
        Assert.Equal(2, OggLayout.Read(chained)!.Value.StreamCount);
    }

    [Fact] // [EDGE-name-from-tags-21]
    public void ScdTagWriter_Adpcm_NotPlainVorbis()
    {
        string scd = _fx.MakeAdpcmScd();
        byte[] before = File.ReadAllBytes(scd);
        Assert.Equal(TagWriteOutcome.NotPlainVorbis, ScdTagWriter.Write(scd, T("Song"), Backup("adpcm")).Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
    }

    [Fact] // [EDGE-name-from-tags-24]
    public void ScdTagWriter_RewriteThrows_FileUntouched()
    {
        string scd = Scd("throws");
        byte[] before = File.ReadAllBytes(scd);
        Assert.ThrowsAny<Exception>(() => ScdTagWriter.Write(scd, T("Song"), Backup("throws"), rewrite: (_, _) => throw new IOException("ffmpeg died")));
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("throws")));
        Assert.Empty(Directory.GetFiles(_fx.Dir, "*.tmp"));
    }

    [Fact] // [EDGE-name-from-tags-39] [EDGE-name-from-tags-52]
    public void ScdTagWriter_FileChangedMeanwhile_NoBackup()
    {
        string scd = Scd("meanwhile");
        void Touch(string ogg, SongTags embed)
        {
            OggCommentWriter.Rewrite(ogg, embed);
            File.SetLastWriteTimeUtc(scd, DateTime.UtcNow.AddMinutes(5));
        }
        byte[] before = File.ReadAllBytes(scd);
        Assert.Equal(TagWriteOutcome.ChangedMeanwhile, ScdTagWriter.Write(scd, T("Song"), Backup("meanwhile"), rewrite: Touch).Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("meanwhile")));
        Assert.Empty(Directory.GetFiles(_fx.Dir, "*.tmp"));
    }

    [Theory] // [EDGE-name-from-tags-51] [EDGE-name-from-tags-52]
    [InlineData(0)]
    [InlineData(1)]
    public void ScdTagWriter_StillCurrentFalse_ChangedMeanwhile(int falseOnCall)
    {
        string scd = Scd("current" + falseOnCall);
        byte[] before = File.ReadAllBytes(scd);
        int calls = 0;
        var r = ScdTagWriter.Write(scd, T("Song"), Backup("current" + falseOnCall), stillCurrent: () => calls++ != falseOnCall);
        Assert.Equal(TagWriteOutcome.ChangedMeanwhile, r.Outcome);
        Assert.Equal(before, File.ReadAllBytes(scd));
        Assert.False(File.Exists(Backup("current" + falseOnCall)));
        Assert.Empty(Directory.GetFiles(_fx.Dir, "*.tmp"));
    }

    [Theory] // [AC-name-from-tags-12] [EDGE-name-from-tags-40] [EDGE-name-from-tags-49]
    [InlineData("throw-after-temp")]
    [InlineData("too-long")]
    [InlineData("exists")]
    public void ScdTagWriter_BacksUpOriginal_Atomically(string how)
    {
        string scd = Scd("bk-" + how);
        byte[] before = File.ReadAllBytes(scd);
        string backup = how == "too-long" ? Path.Combine(_fx.Dir, new string('x', 33000), "song.scd") : Backup("bk-" + how);
        if (how == "exists") { Directory.CreateDirectory(Path.GetDirectoryName(backup)!); File.WriteAllText(backup, "older backup"); }
        Action<string>? after = how == "throw-after-temp" ? _ => throw new IOException("disk full") : null;
        Assert.ThrowsAny<Exception>(() => ScdTagWriter.Write(scd, T("Song"), backup, afterBackupTempWritten: after));
        Assert.Equal(before, File.ReadAllBytes(scd));
        if (how == "exists") Assert.Equal("older backup", File.ReadAllText(backup));
        else Assert.False(File.Exists(backup));
        Assert.Empty(Directory.GetFiles(_fx.Dir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact] // [AC-name-from-tags-14] [EDGE-name-from-tags-41]
    public void WaveformStore_CarryOver()
    {
        string root = _fx.PathFor("wf");
        var store = new WaveformStore(Path.Combine(root, "env"), null, Path.Combine(root, "tmp"));
        Directory.CreateDirectory(Path.Combine(root, "tmp"));
        string scd = Scd("wave");
        Assert.Equal(WaveformOutcome.Written, store.EnsureFor(scd, CancellationToken.None));
        string oldHash = WaveformStore.Sha256Hex(File.ReadAllBytes(scd));

        var r = ScdTagWriter.Write(scd, T("Song"), Backup("wave"));
        Assert.Equal(TagWriteOutcome.Written, r.Outcome);
        Assert.Equal(oldHash, r.OldHash);
        Assert.True(store.CarryOver(r.OldHash!, r.NewHash!));
        Assert.NotNull(store.TryLoad(scd));
        Assert.False(store.CarryOver(r.OldHash!, r.NewHash!)); // already there
        Assert.False(store.CarryOver(r.OldHash!, r.OldHash!));
        Assert.False(store.CarryOver(new string('0', 64), new string('1', 64))); // nothing to carry
    }

    [Fact] // [EDGE-name-from-tags-31]
    public void ScdImport_ReuseUnaffected()
    {
        string scd = Scd("reuse", "-metadata title=Song", 2);
        var a = ScdFile.Import(scd);
        var b = ScdFile.Import(scd);
        Assert.Equal(((ScdVorbis)a.Audio[0].Data).Data, ((ScdVorbis)b.Audio[0].Data).Data); // .scd re-import is still byte-identical
        Assert.Equal("Song", SongTagReader.Read(scd)!.Value.Title);
    }
}

/// <summary>Name from tags wiring: the import order, the menu, the rename and write phases.</summary>
public sealed class NameFromTagsWiringTests
{
    private static string Src(string rel) => File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), rel));

    private static string Method(string src, string signature)
    {
        int start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int open = src.IndexOf('{', start), depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        return src[start..];
    }

    private static int Count(string s, string what) => Regex.Matches(s, Regex.Escape(what)).Count;

    private static void InOrder(string s, params string[] parts)
    {
        int at = -1;
        foreach (var p in parts)
        {
            int i = s.IndexOf(p, at + 1, StringComparison.Ordinal);
            Assert.True(i > at, $"'{p}' missing or out of order");
            at = i;
        }
    }

    private static string Flow => Src("ui/MainWindow.TagRename.cs");

    [Fact] // [AC-name-from-tags-3]
    public void Wiring_AddFiles_NamesAfterTagReads()
    {
        string add = Method(Src("Playlist.cs"), "static Option AddFiles(");
        InOrder(add, "SongTagReader.FromScdBytes(encoded)", "SourceTagReader.ForImport(", "ImportOptionName(", "Settings.NameSongsFromTags");
        InOrder(add, "ImportOptionName(", "SongTagCache.Default.Store(targetPath", "SongTagCache.Default.StoreSource(targetPath");
    }

    [Fact] // [AC-name-from-tags-4] [EDGE-name-from-tags-32]
    public void Wiring_SettingsDialog_NameFromTags()
    {
        string xaml = Src("ui/SettingsDialog.xaml"), cs = Src("ui/SettingsDialog.xaml.cs");
        Assert.Contains("x:Name=\"NameFromTagsCheckBox\" x:Uid=\"NameFromTagsCheckBox\"", xaml);
        Assert.Contains("NameFromTagsCheckBox.IsChecked = Settings.NameSongsFromTags;", cs);
        string save = cs[cs.IndexOf("Settings.NameSongsFromTags = NameFromTagsCheckBox.IsChecked == true;", StringComparison.Ordinal)..];
        Assert.DoesNotContain("NameFromTags", Regex.Match(cs, @"NamingOptionsChanged\s*=[^;]*;").Value);
        Assert.True(save.Length > 0);
        Assert.Contains("\"NameSongsFromTags\"", Src("Settings.cs"));
    }

    [Fact] // [AC-name-from-tags-6] [AC-name-from-tags-9] [EDGE-name-from-tags-28] [EDGE-name-from-tags-16] [EDGE-name-from-tags-42]
    public void Wiring_RenameFromTags_ApplyPath()
    {
        string f = Flow;
        InOrder(f, "CheckMod(modKey);", "StatsRename.ApplyOne(pl, plan.Names, Playlist.GetScdPath", "requireSamePlaylist: true",
            "using (snapshots.Enter()) pl.Save();", "_backfilledPlaylists.Remove(pl);", "StatsRename.Revert(changes);", "UpdateStatsNodes(pl, changes);");
        Assert.Contains("catch (OperationCanceledException) { stopped = true; }", f);
        Assert.Contains("!t.playlist.IsVFXGroup()", f);
        Assert.Contains("if (_tagRenameRunning) { await ShowDialogAsync(", Src("ui/MainWindow.Backfill.cs")); // the guard works both ways
    }

    [Fact] // [AC-name-from-tags-6] [EDGE-name-from-tags-19] [EDGE-name-from-tags-20]
    public void Wiring_RenameFromTags_Flow()
    {
        string resolve = Method(Flow, "private static Dictionary<string, SongTags?> ResolveTagsForRename(");
        InOrder(resolve, "SongTagCache.FullPathOf(e.Rel, modRoot)", "gens[AiScoreCache.Key(full)] = gen", "SongTagReader.Read(", "StoreIfUnchanged(full,");
        Assert.Contains("long gen = SongTagCache.Default.Generation(full);", resolve);
        Assert.Equal(1, Count(resolve, "Flush()"));
        Assert.DoesNotContain("SongTagCache.Default.Store(", Flow);
        InOrder(Flow, "RenameFromTags_NothingToRename", "TagRenameText.Confirm(", "choice == ContentDialogResult.Secondary");
        // Update Metadata: backfill, then rename from tags, then the lookup, then stats and re-rank.
        InOrder(Method(Src("ui/MainWindow.UpdateMetadata.cs"), "private async void UpdateMetadataMenuItem_Click("),
            "BackfillTagsAsync(targets, quiet: true)", "RenameFromTagsAsync(targets, quiet: true)",
            "LookUpArtistsAsync(targets, quiet: true)", "RunStatsPassAsync(stats, targets)", "rerankEnergy: true");
    }

    [Fact] // [AC-name-from-tags-12] [EDGE-name-from-tags-48] [EDGE-name-from-tags-26]
    public void Wiring_WritePhase_ResolvesRelInsideMod()
    {
        string w = Method(Flow, "private TagWriteCounts WriteTagsIntoSongs(");
        InOrder(w, "ModPath.ResolveInside(modRoot, rel)", "TagRename.BackupPathFor(runRoot, rel)", "RenameFromTags_OutsideMod", "ScdTagWriter.Write(");
        Assert.DoesNotContain("ContainedScdPath(", w);
        Assert.Contains("plan.ToWrite", Flow);
        Assert.Contains("rel => AiScoreCache.Key(SongTagCache.FullPathOf(rel, modRoot))", Flow); // the ToWrite dedupe key
    }

    [Fact] // [EDGE-name-from-tags-51]
    public void Wiring_StillCurrent_ComparesGeneration()
    {
        string w = Method(Flow, "private TagWriteCounts WriteTagsIntoSongs(");
        InOrder(w, "string full = SongTagCache.FullPathOf(rel, modRoot);", "gens.TryGetValue(AiScoreCache.Key(full)", "() => SongTagCache.Default.Generation(full) == gen");
    }

    [Fact] // [AC-name-from-tags-12]
    public void Wiring_BackupFolder()
    {
        InOrder(Flow, "BackupDrive.SongFilesRoot", "PenumbraMeta.SnapshotFolderNameForMod()", "\"yyyyMMdd-HHmmss\"");
        string text = Src("ui/TagRenameText.cs");
        Assert.Contains("RenameFromTags_Backups", text);
        Assert.Contains("RenameFromTags_Restore", text);
        var catalog = Directory.GetFiles(RuntimeTargetTests.RepoRoot(), "BackupCatalog.cs", SearchOption.AllDirectories).Where(p => !p.Contains("devtools"));
        Assert.All(catalog, p => Assert.DoesNotContain("song-files", File.ReadAllText(p)));
    }

    [Fact] // [AC-name-from-tags-14] [EDGE-name-from-tags-41]
    public void Wiring_CarryOver_AfterWritten()
    {
        string w = Method(Flow, "private TagWriteCounts WriteTagsIntoSongs(");
        InOrder(w, "case TagWriteOutcome.Written:", "WaveformStore.Default.CarryOver(r.OldHash!, r.NewHash!)");
    }

    [Fact] // [AC-name-from-tags-8] [EDGE-name-from-tags-27]
    public void Wiring_RenameFromTags_WritePhase()
    {
        InOrder(Flow, "CheckMod(modKey);\n                    written = await Task.Run(() => WriteTagsIntoSongs(".Replace("\n", Environment.NewLine.Length == 2 && Flow.Contains("\r\n") ? "\r\n" : "\n"));
        string w = Method(Flow, "private TagWriteCounts WriteTagsIntoSongs(");
        InOrder(w, "LibraryReadGate.Shared.Enter(_closingCts.Token, \"rewrite\")", "catch (OperationCanceledException) { stopped = true; break; }",
            "case TagWriteOutcome.Written:", "StoreIfUnchanged(full, now, gen)", "finally { LibraryReadGate.Shared.Exit(); }");
        Assert.Equal(1, Count(w, "Flush()"));
    }

    [Fact] // [AC-name-from-tags-10]
    public void BlendName_TitleArtistSongs_TitlesFirst()
    {
        var songs = new[] { "Song One - Artist A (120 BPM)", "Song Two - Artist B" }.Select(n => BlendAutoName.Parse(n)!.Value).ToList();
        Assert.Equal("Song One x Song Two - Artist A x Artist B", BlendAutoName.Compose(songs));
    }

    [Fact] // [AC-name-from-tags-10]
    public void NamingBuilders_Unchanged()
    {
        Assert.Contains("%(title)s", Src("Tools/YtDlpService.cs"));
        Assert.Contains("\"Artist x Artist - Title x Title\"", Src("Utils/Blend/BlendAutoName.cs"));
    }

    private static readonly string[] Keys =
    [
        "NameFromTagsCheckBox.Content", "NameFromTags_Tip", "Menu_RenameFromTags", "Summary_RenameFromTags", "RenameFromTags_Confirm",
        "RenameFromTags_Example", "RenameFromTags_QueuesWarning", "RenameFromTags_FilesWarning", "RenameFromTags_Rename",
        "RenameFromTags_RenameAndSave", "RenameFromTags_NothingToRename", "RenameFromTags_AlreadyRunning", "RenameFromTags_OutsideMod",
        "Prog_RenameFromTagsReading", "Prog_SavingTags", "RenameFromTags_Renamed", "RenameFromTags_NoTitle", "RenameFromTags_Unchanged",
        "RenameFromTags_NameTaken", "RenameFromTags_ChangedMeanwhile", "RenameFromTags_Written", "RenameFromTags_AlreadyTagged",
        "RenameFromTags_CantHold", "RenameFromTags_LayoutChanged", "RenameFromTags_FileChangedMeanwhile", "RenameFromTags_Backups",
        "RenameFromTags_Restore", "RenameFromTags_Stopped",
    ];

    [Fact] // [AC-name-from-tags-11]
    public void NewKeys_InAllSevenLocales_AndReadme()
    {
        var dirs = Directory.GetDirectories(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings"));
        Assert.Equal(7, dirs.Length);
        static List<string> Holes(string s) => Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Distinct().Order().ToList();
        foreach (var d in dirs)
        {
            var doc = System.Xml.Linq.XDocument.Load(Path.Combine(d, "Resources.resw"));
            foreach (var k in Keys)
            {
                string v = doc.Root!.Elements("data").Single(x => (string?)x.Attribute("name") == k).Element("value")!.Value;
                Assert.False(string.IsNullOrWhiteSpace(v), $"{d}: {k}");
                Assert.Equal(Holes(NameFromTagsTests.En(k)), Holes(v));
                Assert.DoesNotMatch(@"\bAI\b", v);
            }
        }
        string readme = Src("README.md");
        foreach (var s in new[] { "Rename from tags", "Title - Artist", "backed up", "before moving or renaming playlists" })
            Assert.Contains(s, readme);
    }
}

