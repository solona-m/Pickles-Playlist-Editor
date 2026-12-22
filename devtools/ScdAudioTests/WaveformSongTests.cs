using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class WaveformSongTests
{
    private static Option Opt(string name, params (string Key, string Value)[] files)
    {
        var o = new Option { Name = name };
        foreach (var (k, v) in files) o.Files[k] = v;
        return o;
    }

    [Fact] // [AC-song-waveform-4] [EDGE-song-waveform-19]
    public void ContractRel_Rules()
    {
        Assert.Equal("b.scd", WaveformSong.ContractRel(Opt("s", ("sound/aa.scd", "a.scd"), ("sound/bpmloop.scd", "b.scd"))));
        Assert.Equal("b.scd", WaveformSong.ContractRel(Opt("s", ("sound/aa.scd", "a.scd"), ("Sound/BPMLoop.SCD", "b.scd"))));
        Assert.Equal("upper", WaveformSong.ContractRel(Opt("s", ("sound/bpmloop.scd", "lower"), ("Sound/BpmLoop.scd", "upper")))); // ordinal on the key
        Assert.Equal("aa", WaveformSong.ContractRel(Opt("s", ("sound/zz.scd", "zz"), ("Sound/AA.scd", "aa"), ("sound/m.scd", "m"))));
        Assert.Equal("upper", WaveformSong.ContractRel(Opt("s", ("sound/x.scd", "lower"), ("SOUND/X.SCD", "upper"))));
        Assert.Equal("s", WaveformSong.ContractRel(Opt("s", ("a/a.txt", "t"), ("a/b.tex", "x"), ("a/c.pap", "p"), ("z/s.scd", "s"))));
        Assert.Null(WaveformSong.ContractRel(Opt("s", ("sound/bpmloop.scd", " "))));
        Assert.Null(WaveformSong.ContractRel(Opt("s", ("sound/bpmloop.scd", " "), ("sound/aa.scd", "a.scd")))); // whitespace is non-empty: takes part, names no file
        Assert.Equal("x.scd", WaveformSong.ContractRel(Opt("s", ("Sound/BpmLoop.scd", ""), ("sound/bpmloop.scd", "x.scd")))); // empty values don't count
        Assert.Equal("b", WaveformSong.ContractRel(Opt("s", ("sound/bpmloop.scd", ""), ("sound/aa.scd", ""), ("sound/bb.scd", "b"))));
        Assert.Null(WaveformSong.ContractRel(Opt("s", ("a/a.txt", "t"))));
        Assert.Null(WaveformSong.ContractRel(Opt("s")));
    }

    [Fact] // [AC-song-waveform-4] [EDGE-song-waveform-19]
    public void Rels_BaselineDiffers_TwoRels_SameFile_OneRel()
    {
        var two = Opt("s", ("sound/custom.scd", "a/x.scd"), ("sound/bpmloop.scd", "a/y.scd"));
        Assert.Equal(new[] { "a/x.scd", "a/y.scd" }, WaveformSong.Rels(two, "a/x.scd"));
        var one = Opt("s", ("sound/custom.scd", "a/X.scd"), ("sound/bpmloop.scd", "a\\x.scd"));
        Assert.Equal(new[] { "a/X.scd" }, WaveformSong.Rels(one, "a/X.scd"));
    }

    [Fact] // [AC-song-waveform-4] [EDGE-song-waveform-20]
    public void Build_UnionPerStatsRel_SkipsOffDefault()
    {
        var a = Opt("A", ("sound/custom.scd", "s.scd"), ("sound/bpmloop.scd", "c1.scd"));
        var b = Opt("B", ("sound/custom.scd", "s.scd"), ("sound/bpmloop.scd", "c2.scd"));
        var off = Opt("Off", ("sound/bpmloop.scd", "off.scd"));
        var def = Opt("default", ("sound/bpmloop.scd", "def.scd"));
        var unnamed = new Option { Name = null! };
        unnamed.Files["sound/bpmloop.scd"] = "un.scd";
        var t = WaveformSong.Build("root", new Option?[] { a, b, off, def, unnamed, null },
            o => o.Files.TryGetValue("sound/custom.scd", out var v) ? v : o.Files["sound/bpmloop.scd"]);
        Assert.Equal("root", t.ModRoot);
        Assert.Equal(new[] { "s.scd" }, t.RelsByStatsRel.Keys);
        Assert.Equal(new[] { "s.scd", "c1.scd", "c2.scd" }, t.For("s.scd"));
        Assert.Equal(new[] { "x.scd" }, t.For("x.scd"));
    }
}
