using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class WaveformDisplayStateTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static WaveformEnvelope Env() => new(44100, 44100, new byte[1024], new byte[1024]);

    [Fact] // [AC-song-waveform-9] [EDGE-song-waveform-23]
    public void Recheck_EveryFiveSecondsWhileMissing()
    {
        var s = new WaveformDisplayState();
        long gen = s.Start("a.scd", T0);
        Assert.True(s.TryBeginCheck(T0, out long g, out string p));
        Assert.Equal(gen, g);
        Assert.Equal("a.scd", p);
        Assert.False(s.TryBeginCheck(T0.AddSeconds(10), out _, out _)); // in flight
        Assert.False(s.Complete(g, null, T0.AddSeconds(1)));
        Assert.False(s.TryBeginCheck(T0.AddSeconds(5.9), out _, out _));
        Assert.True(s.TryBeginCheck(T0.AddSeconds(6), out g, out _));
        Assert.True(s.Complete(g, Env(), T0.AddSeconds(6.5)));
        Assert.NotNull(s.Envelope);
        Assert.False(s.TryBeginCheck(T0.AddSeconds(60), out _, out _));
    }

    [Fact] // [AC-song-waveform-10] [EDGE-song-waveform-25]
    public void StaleResultDropped_NewSongCheckStartsAtOnce()
    {
        var s = new WaveformDisplayState();
        long genA = s.Start("a.scd", T0);
        Assert.True(s.TryBeginCheck(T0, out _, out _));
        s.Start("b.scd", T0.AddSeconds(1));
        Assert.True(s.TryBeginCheck(T0.AddSeconds(1), out long genB, out string p));
        Assert.Equal("b.scd", p);
        Assert.False(s.Complete(genA, Env(), T0.AddSeconds(2)));
        Assert.Null(s.Envelope);
        Assert.True(s.InFlight);
        Assert.True(s.Complete(genB, Env(), T0.AddSeconds(2)));

        s.Start("c.scd", T0.AddSeconds(3));
        Assert.True(s.TryBeginCheck(T0.AddSeconds(3), out _, out _));
        Assert.True(s.InFlight);
        s.Clear();
        Assert.False(s.InFlight);
        s.Start("d.scd", T0.AddSeconds(4));
        Assert.True(s.TryBeginCheck(T0.AddSeconds(4), out _, out _));
        s.Clear();
        Assert.Null(s.Path);
        Assert.Null(s.Envelope);
        Assert.False(s.InFlight);
        Assert.False(s.TryBeginCheck(T0.AddSeconds(100), out _, out _));
    }

    [Fact] // [AC-song-waveform-8]
    public void Checked_SetByFirstLook_ResetBySongChange()
    {
        var s = new WaveformDisplayState();
        s.Start("a.scd", T0);
        Assert.False(s.Checked);
        Assert.True(s.TryBeginCheck(T0, out long gen, out _));
        s.Complete(gen, null, T0);
        Assert.True(s.Checked);
        s.Start("b.scd", T0);
        Assert.False(s.Checked);
        Assert.True(s.TryBeginCheck(T0, out long stale, out _));
        s.Start("c.scd", T0);
        s.Complete(stale, null, T0);
        Assert.False(s.Checked); // a stale look doesn't settle the new song
        s.Clear();
        Assert.False(s.Checked);
    }

    [Theory] // [AC-song-waveform-8]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]  // new song pending: keep the strip, blank
    [InlineData(true, false, true, false)]  // looked, none: back to the slider
    [InlineData(false, true, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(false, false, true, false)]
    public void ShowStrip_KeepsHeightWhilePending(bool shownLast, bool hasEnvelope, bool checkedOnce, bool expected) =>
        Assert.Equal(expected, WaveformDisplayState.ShowStrip(shownLast, hasEnvelope, checkedOnce));
}
