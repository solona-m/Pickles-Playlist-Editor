using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ScdAudioTests;

public class CueQueueResolverTests
{
    private const string Mod = "My Mod";

    internal static Option Song(string name, string rel) =>
        new() { Name = name, Files = new Dictionary<string, string> { ["sound/bpmloop.scd"] = rel } };

    private static Playlist List(string name, params Option[] songs) =>
        new() { Name = name, Options = new[] { new Option { Name = "Off" } }.Concat(songs).ToList() };

    private static CueSavedQueue Queue(params (string Group, string Option)[] items) =>
        new("Q", null, items.Select(i => new CueQueueItem(Mod, i.Group, i.Option)).ToList());

    private static CueResolution Resolve(CueSavedQueue q, Func<Option, bool>? hasAudio = null, Func<Playlist, bool>? vfx = null, params Playlist[] lib) =>
        CueQueueResolver.Resolve(q, Mod, lib, hasAudio ?? (_ => true), vfx ?? (_ => false));

    [Fact] // [AC-cue-queue-blend-it-3]
    public void Resolve_ReasonsAndOrder()
    {
        var a = Song("A", "p\\a.scd");
        var b = Song("B", "p\\b.scd");
        var noAudio = Song("C", "p\\c.scd");
        var p = List("P", a, b, noAudio);
        var q = new CueSavedQueue("Q", null, new[]
        {
            new CueQueueItem(Mod, "P", "B"),
            new CueQueueItem("Other", "P", "A"),
            new CueQueueItem(Mod, "P", "Gone"),
            new CueQueueItem(Mod, "P", "C"),
            new CueQueueItem(Mod, "P", "A"),
            new CueQueueItem(Mod, "P", "B"),
        });
        var r = Resolve(q, o => o != noAudio, null, p);
        Assert.Equal(new[] { b, a }, r.Found.Select(f => f.Song));
        Assert.Equal(new[] { CueMissReason.OtherMod, CueMissReason.NotFound, CueMissReason.NoAudio, CueMissReason.Repeat }, r.Missed.Select(m => m.Reason));
        Assert.Equal("Other", r.Missed[0].Detail);
    }

    [Fact] // [EDGE-cue-queue-blend-it-5]
    public void OtherMod_CaseInsensitiveSameMod()
    {
        var a = Song("A", "a.scd");
        var q = new CueSavedQueue("Q", null, new[] { new CueQueueItem("MY MOD", "P", "A"), new CueQueueItem("Not Mine", "P", "A") });
        var r = Resolve(q, null, null, List("P", a));
        Assert.Single(r.Found);
        Assert.Equal(CueMissReason.OtherMod, r.Missed.Single().Reason);
    }

    [Fact] // [EDGE-cue-queue-blend-it-6]
    public void Fallback_GroupMissingOrSongMoved()
    {
        var a = Song("A", "x\\a.scd");
        var r = Resolve(Queue(("Deleted Playlist", "A"), ("p", "A")), null, null, List("Elsewhere", a));
        Assert.Equal(a, r.Found.Single().Song); // the second is a repeat of the same song
        Assert.Equal(CueMissReason.Repeat, r.Missed.Single().Reason);
    }

    [Fact] // [EDGE-cue-queue-blend-it-7]
    public void Match_StatsAndEnergyTags_ExactPreferred()
    {
        var renamed = Song("Enjoy The Silence [E3] (112 BPM) [10A Bm] (00:04:11)", "s.scd");
        var r = Resolve(Queue(("Next 1", "Enjoy The Silence [E1] (112 BPM) [10A Bm] (00:04:11)")), null, null, List("Next 1", renamed));
        Assert.Equal(renamed, r.Found.Single().Song);

        var plain = Song("Song", "1.scd");
        var remix = Song("Song [Remix]", "2.scd");
        var r2 = Resolve(Queue(("P", "Song [Remix]")), null, null, List("P", plain, remix));
        Assert.Equal(remix, r2.Found.Single().Song);

        var bare = Resolve(Queue(("P", "Song")), null, null, List("P", Song("Song (128 BPM)", "3.scd")));
        Assert.Single(bare.Found);
    }

    [Fact] // [EDGE-cue-queue-blend-it-7]
    public void Match_ExactElsewhereBeatsBaseNameInOwnGroup_StatsOnlyNameNotFound()
    {
        var exactElsewhere = Song("Song (120 BPM)", "o.scd");
        var baseInOwn = Song("Song", "p.scd");
        var r = Resolve(Queue(("P", "Song (120 BPM)")), null, null, List("P", baseInOwn), List("Other", exactElsewhere));
        Assert.Equal(exactElsewhere, r.Found.Single().Song);

        var statsOnly = Resolve(Queue(("P", "(120 BPM)")), null, null, List("P", Song("(128 BPM)", "x.scd")));
        Assert.Equal(CueMissReason.NotFound, statsOnly.Missed.Single().Reason);
    }

    [Fact] // [EDGE-cue-queue-blend-it-8]
    public void Candidates_GroupFirst_SkipNoAudio()
    {
        var inOther = Song("A", "o\\a.scd");
        var inOwn = Song("A", "p\\a.scd");
        var r = Resolve(Queue(("P", "A")), null, null, List("Other", inOther), List("P", inOwn));
        Assert.Equal(inOwn, r.Found.Single().Song);

        var r2 = Resolve(Queue(("P", "A")), o => o != inOwn, null, List("Other", inOther), List("P", inOwn));
        Assert.Equal(inOther, r2.Found.Single().Song);

        var r3 = Resolve(Queue(("P", "A")), _ => false, null, List("Other", inOther), List("P", inOwn));
        Assert.Equal(CueMissReason.NoAudio, r3.Missed.Single().Reason);

        var caseOnly = Resolve(Queue(("p", "A")), null, null, List("Other", inOther), List("P", inOwn));
        Assert.Equal(inOwn, caseOnly.Found.Single().Song);
    }

    [Fact] // [EDGE-cue-queue-blend-it-9]
    public void Repeats_SameSongAndSameBaseName()
    {
        var a = Song("A (120 BPM)", "a.scd");
        var a2 = Song("A", "a2.scd");
        var r = Resolve(Queue(("P", "A (120 BPM)"), ("P", "A (120 BPM)"), ("Q", "A")), null, null, List("P", a), List("Q", a2));
        Assert.Single(r.Found);
        Assert.All(r.Missed, m => Assert.Equal(CueMissReason.Repeat, m.Reason));
        Assert.Equal(2, r.Missed.Count);
    }

    [Fact] // [EDGE-cue-queue-blend-it-10]
    public void NeverMatchesPlaceholdersOrVfx()
    {
        var vfx = List("VFX", Song("A", "v.avfx"));
        var r = Resolve(Queue(("P", "Off"), ("P", "Default"), ("VFX", "A")), null, p => p == vfx,
            new Playlist { Name = "P", Options = new List<Option> { Song("Off", "o.scd"), Song("Default", "d.scd") } }, vfx);
        Assert.Empty(r.Found);
        Assert.All(r.Missed, m => Assert.Equal(CueMissReason.NotFound, m.Reason));
    }

    [Fact] // [EDGE-cue-queue-blend-it-7]
    public void Match_BracketedPartIsKept()
    {
        var plain = Song("Song", "p.scd");
        var remix = Song("Song [Remix] (128 BPM) [8A Am] (00:03:00)", "r.scd");
        var r = Resolve(Queue(("P", "Song [Remix]")), null, null, List("P", plain), List("Other", remix));
        Assert.Equal(remix, r.Found.Single().Song);

        var live = Song("Song [Live]", "l.scd");
        var back = Resolve(Queue(("P", "Song [Live] (120 BPM)")), null, null, List("P", plain, live));
        Assert.Equal(live, back.Found.Single().Song);
    }

    [Fact] // [EDGE-cue-queue-blend-it-7]
    public void Match_PlainSongNeverTakesTheRemix()
    {
        var remix = Song("Song [Remix]", "r.scd");
        var plain = Song("Song (120 BPM) [8A Am] (00:03:00)", "p.scd");
        var r = Resolve(Queue(("P", "Song")), null, null, List("P", remix, plain));
        Assert.Equal(plain, r.Found.Single().Song);

        var gone = Resolve(Queue(("P", "Song [Remix]")), null, null, List("P", Song("Song", "s.scd")));
        Assert.Equal(CueMissReason.NotFound, gone.Missed.Single().Reason);
    }

    [Fact] // [EDGE-cue-queue-blend-it-9]
    public void Repeat_RemixIsNotTheSameSong()
    {
        var r = Resolve(Queue(("P", "Song"), ("P", "Song [Remix]")), null, null, List("P", Song("Song", "s.scd"), Song("Song [Remix]", "r.scd")));
        Assert.Equal(2, r.Found.Count);
        Assert.Empty(r.Missed);
    }
}
