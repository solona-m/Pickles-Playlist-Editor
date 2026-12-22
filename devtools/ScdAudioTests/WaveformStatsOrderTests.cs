using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

public sealed class WaveformStatsOrderTests
{
    private static readonly HashSet<string> EnvOnly = new() { "a", "c" };
    private static bool HasAll(string rel) => EnvOnly.Contains(rel);

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-34]
    public void IncompleteFirst_Stable()
    {
        Assert.Equal(new[] { "b", "d", "a", "c" }, StatsPlan.IncompleteFirst(new[] { "a", "b", "c", "d" }, HasAll));
        Assert.Empty(StatsPlan.IncompleteFirst(Array.Empty<string>(), HasAll));
        Assert.Equal(new[] { "a", "c" }, StatsPlan.IncompleteFirst(new[] { "a", "c" }, HasAll));
        Assert.Equal(new[] { "d", "b" }, StatsPlan.IncompleteFirst(new[] { "d", "b" }, HasAll));
    }

    [Fact] // [AC-song-waveform-6] [EDGE-song-waveform-34]
    public void StatsFailures_DropsEnvelopeOnly()
    {
        var (f1, s1) = StatsPlan.StatsFailures(new[] { "b", "a", "c" }, 2, HasAll);
        Assert.Equal(new[] { "b" }, f1);
        Assert.Equal(0, s1);
        var (f2, s2) = StatsPlan.StatsFailures(new[] { "b", "d" }, 1, HasAll);
        Assert.Equal(new[] { "b", "d" }, f2);
        Assert.Equal(1, s2);
        Assert.Equal(new[] { "b" }, EnergyLibrary.TriedFailures(f2, s2));
    }
}
