using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace ScdAudioTests;

public class CueQueueImportTests
{
    private sealed class FakeIo
    {
        public readonly List<string> Copies = new(), Deleted = new();
        public int Saves;
        public string? FailCopyFor;
        public Exception? CopyError;
        public bool FailSave;
        public CueImportIo Io => new(
            src => "new\\" + Path.GetFileName(src),
            (src, dst) => { if (src == FailCopyFor) throw CopyError ?? new IOException("disk full"); Copies.Add(dst); },
            dst => Deleted.Add(dst),
            () => { Saves++; if (FailSave) throw new PlaylistSaveException("T"); });
    }

    private static Playlist Target() => new() { Name = "T", Options = new List<Option> { new() { Name = "Off" } } };

    private static CueResolution Found(params Option[] songs) =>
        new(songs.Select(s => (new Playlist { Name = "P" }, s)).ToList(), new List<CueMiss>());

    [Fact] // [AC-cue-queue-blend-it-2]
    public void Run_CopiesInQueueOrder_OneSave()
    {
        var a = CueQueueResolverTests.Song("B song", "p\\b.scd");
        var b = CueQueueResolverTests.Song("A song", "p\\a.scd");
        var t = Target();
        var io = new FakeIo();
        var r = CueQueueImport.Run(t, Found(a, b), io.Io, null, CancellationToken.None);
        Assert.Equal(new[] { "Off", "B song", "A song" }, t.Options.Select(o => o.Name));
        Assert.Equal(new[] { "new\\b.scd", "new\\a.scd" }, io.Copies);
        Assert.Equal(1, io.Saves);
        Assert.Equal(2, r.Added);
        Assert.Equal(new[] { ("p\\b.scd", "new\\b.scd"), ("p\\a.scd", "new\\a.scd") }, r.Copied);
    }

    [Fact] // [AC-cue-queue-blend-it-4] [EDGE-cue-queue-blend-it-11]
    public void Name_DefaultAndValidate()
    {
        Assert.Equal("Dec 7th, 2026", CueQueueImport.DefaultName("Dec 7th, 2026", new[] { "Other" }));
        Assert.Equal("a b", CueQueueImport.DefaultName("a:b", Array.Empty<string>()));
        Assert.Equal("Queue", CueQueueImport.DefaultName(" ?* ", Array.Empty<string>()));
        Assert.Equal("Set 3", CueQueueImport.DefaultName("Set", new[] { "set", "SET 2" }));

        Assert.Equal(CueNameError.Empty, CueQueueImport.Validate("  ", Array.Empty<string>()));
        Assert.Equal(CueNameError.Invalid, CueQueueImport.Validate("a|b", Array.Empty<string>()));
        Assert.Equal(CueNameError.Taken, CueQueueImport.Validate(" next 1 ", new[] { "Next 1" }));
        Assert.Equal(CueNameError.None, CueQueueImport.Validate("Next 2", new[] { "Next 1" }));
    }

    [Fact] // [AC-cue-queue-blend-it-5] [EDGE-cue-queue-blend-it-17]
    public void CloneForCopy_NewIdAllKeysRepointed()
    {
        var src = new Option
        {
            Id = Guid.NewGuid(), Name = "S", Description = "d",
            Files = new Dictionary<string, string> { ["sound/bpmloop.scd"] = "p\\s.scd", ["sound/other.scd"] = "p/s.scd", ["chara/x.tex"] = "p\\x.tex" },
            FileSwaps = new Dictionary<string, string> { ["a"] = "b" },
            Manipulations = new JArray(new JObject { ["Type"] = "Imc" }),
        };
        var c = CueQueueImport.CloneForCopy(src, "p\\s.scd", "new\\s.scd");
        Assert.NotEqual(src.Id, c.Id);
        Assert.NotEqual(Guid.Empty, c.Id);
        Assert.Equal("S", c.Name);
        Assert.Equal("new\\s.scd", c.Files["sound/bpmloop.scd"]);
        Assert.Equal("new\\s.scd", c.Files["sound/other.scd"]);
        Assert.Equal("p\\x.tex", c.Files["chara/x.tex"]);
        Assert.Equal("b", c.FileSwaps["a"]);
        Assert.NotSame(src.Manipulations, c.Manipulations);
        c.FileSwaps["a"] = "z";
        ((JObject)c.Manipulations[0])["Type"] = "Changed";
        Assert.Equal("p\\s.scd", src.Files["sound/bpmloop.scd"]);
        Assert.Equal("b", src.FileSwaps["a"]);
        Assert.Equal("Imc", (string?)src.Manipulations[0]["Type"]);
    }

    [Fact] // [EDGE-cue-queue-blend-it-13]
    public void Run_CopyFailure_SkipsAndContinues()
    {
        var a = CueQueueResolverTests.Song("A", "p\\a.scd");
        var b = CueQueueResolverTests.Song("B", "p\\b.scd");
        var t = Target();
        var io = new FakeIo { FailCopyFor = "p\\a.scd" };
        var r = CueQueueImport.Run(t, Found(a, b), io.Io, null, CancellationToken.None);
        Assert.Equal(new[] { "Off", "B" }, t.Options.Select(o => o.Name));
        Assert.Equal(new[] { "new\\a.scd" }, io.Deleted); // the partial file
        Assert.Equal(CueMissReason.CopyFailed, r.Missed.Single().Reason);
        Assert.Equal("disk full", r.Missed.Single().Detail);
        Assert.Equal(1, io.Saves);
        Assert.Equal(new[] { ("p\\b.scd", "new\\b.scd") }, r.Copied);
    }

    [Fact] // [EDGE-cue-queue-blend-it-13]
    public void Run_NoDestination_SkipsWithoutDelete_ReportsProgress()
    {
        var t = Target();
        var io = new FakeIo();
        var noDst = new CueImportIo(src => src == "a.scd" ? throw new InvalidOperationException("outside") : io.Io.NewRelFor(src), io.Io.Copy, io.Io.DeleteCopy, io.Io.Save);
        var progress = new List<int>();
        var r = CueQueueImport.Run(t, Found(CueQueueResolverTests.Song("A", "a.scd"), CueQueueResolverTests.Song("B", "b.scd")), noDst, progress.Add, CancellationToken.None);
        Assert.Equal(new[] { "Off", "B" }, t.Options.Select(o => o.Name));
        Assert.Empty(io.Deleted);
        Assert.Equal(CueMissReason.CopyFailed, r.Missed.Single().Reason);
        Assert.Equal(new[] { 50, 100 }, progress);
    }

    [Fact] // [EDGE-cue-queue-blend-it-14]
    public void Run_SaveFailure_DeletesCopiesAndRemovesClones()
    {
        var t = Target();
        var io = new FakeIo { FailSave = true };
        Assert.Throws<PlaylistSaveException>(() => CueQueueImport.Run(t, Found(CueQueueResolverTests.Song("A", "a.scd"), CueQueueResolverTests.Song("B", "b.scd")), io.Io, null, CancellationToken.None));
        Assert.Equal(new[] { "Off" }, t.Options.Select(o => o.Name));
        Assert.Equal(new[] { "new\\a.scd", "new\\b.scd" }, io.Deleted);
    }

    [Fact] // [EDGE-cue-queue-blend-it-37]
    public void Run_CancelRollsBack()
    {
        var t = Target();
        var io = new FakeIo();
        using var cts = new CancellationTokenSource();
        int calls = 0;
        var cancelling = new CueImportIo(io.Io.NewRelFor, (s, d) => { io.Io.Copy(s, d); if (++calls == 1) cts.Cancel(); }, io.Io.DeleteCopy, io.Io.Save);
        Assert.ThrowsAny<OperationCanceledException>(() => CueQueueImport.Run(t, Found(CueQueueResolverTests.Song("A", "a.scd"), CueQueueResolverTests.Song("B", "b.scd")), cancelling, null, cts.Token));
        Assert.Equal(new[] { "Off" }, t.Options.Select(o => o.Name));
        Assert.Equal(new[] { "new\\a.scd" }, io.Deleted);
        Assert.Equal(0, io.Saves);

        var t2 = Target();
        var io2 = new FakeIo { FailCopyFor = "b.scd", CopyError = new PenumbraMetaException("mod changed") };
        Assert.Throws<PenumbraMetaException>(() => CueQueueImport.Run(t2, Found(CueQueueResolverTests.Song("A", "a.scd"), CueQueueResolverTests.Song("B", "b.scd")), io2.Io, null, CancellationToken.None));
        Assert.Equal(new[] { "Off" }, t2.Options.Select(o => o.Name));
        Assert.Equal(new[] { "new\\b.scd", "new\\a.scd" }, io2.Deleted);
    }

    [Fact] // [EDGE-cue-queue-blend-it-13]
    public void Run_NothingCopied_NoSave()
    {
        var t = Target();
        var io = new FakeIo { FailCopyFor = "a.scd" };
        var r = CueQueueImport.Run(t, Found(CueQueueResolverTests.Song("A", "a.scd")), io.Io, null, CancellationToken.None);
        Assert.Equal(0, r.Added);
        Assert.Equal(0, io.Saves);
        Assert.Equal(CueMissReason.CopyFailed, r.Missed.Single().Reason);
    }

    [Fact] // [EDGE-cue-queue-blend-it-13]
    public void Run_DestinationAlreadyThere_NotDeleted()
    {
        var io = new FakeIo { FailCopyFor = "a.scd", CopyError = new IOException("exists", unchecked((int)0x80070050)) };
        CueQueueImport.Run(Target(), Found(CueQueueResolverTests.Song("A", "a.scd"), CueQueueResolverTests.Song("B", "b.scd")), io.Io, null, CancellationToken.None);
        Assert.Empty(io.Deleted);
    }

    [Fact] // [AC-cue-queue-blend-it-4]
    public void Name_LengthCapped()
    {
        string longName = new string('a', 300);
        Assert.Equal(CueNameError.TooLong, CueQueueImport.Validate(longName, Array.Empty<string>()));
        string d = CueQueueImport.DefaultName(longName, new[] { longName[..116] });
        Assert.InRange(d.Length, 1, CueQueueImport.MaxNameLength);
        Assert.Equal(CueNameError.None, CueQueueImport.Validate(d, Array.Empty<string>()));
    }

    [Theory] // [AC-cue-queue-blend-it-4]
    [InlineData(120, false)]
    [InlineData(121, true)]
    public void Validate_LengthBoundary(int length, bool tooLong)
    {
        var expected = tooLong ? CueNameError.TooLong : CueNameError.None;
        Assert.Equal(expected, CueQueueImport.Validate(new string('a', length), Array.Empty<string>()));
        Assert.Equal(expected, CueQueueImport.Validate("  " + new string('a', length) + "  ", Array.Empty<string>())); // trimmed first
    }

    [Theory] // [AC-cue-queue-blend-it-4]
    [InlineData(116, 116)]
    [InlineData(117, 116)]
    public void DefaultName_LengthBoundary(int length, int expected) =>
        Assert.Equal(expected, CueQueueImport.DefaultName(new string('a', length), Array.Empty<string>()).Length);

    [Fact] // [AC-cue-queue-blend-it-4]
    public void DefaultName_NeverSplitsASurrogatePair()
    {
        string name = new string('a', 115) + "😀" + "tail"; // the emoji sits at 115-116, across the cut at 116
        string d = CueQueueImport.DefaultName(name, Array.Empty<string>());
        Assert.Equal(new string('a', 115), d);
        Assert.False(char.IsHighSurrogate(d[^1]));
    }
}
