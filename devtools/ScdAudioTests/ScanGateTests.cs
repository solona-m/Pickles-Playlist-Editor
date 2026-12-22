using Xunit;
using Pickles_Playlist_Editor.Utils;

namespace ScdAudioTests;

/// <summary>The cache gate the Sound Path dialog's background scans run through.</summary>
public class ScanGateTests
{
    // [AC-vfx-mod-repoint-8]
    [Fact]
    public void TryStart_SameCompletedKey_False_NewKey_True()
    {
        var gate = new ScanGate();
        Assert.True(gate.TryStart("k", out int gen));
        Assert.True(gate.Complete(gen, "k"));
        Assert.False(gate.TryStart("k", out _));
        Assert.True(gate.TryStart("other", out _));
    }

    // [AC-vfx-mod-repoint-8] [EDGE-vfx-mod-repoint-29]
    [Fact]
    public void Invalidate_WhileRunning_CompleteReturnsFalse()
    {
        var gate = new ScanGate();
        Assert.True(gate.TryStart("k", out int gen));
        gate.Invalidate();
        Assert.False(gate.Complete(gen, "k"));
        Assert.False(gate.Running);
        Assert.True(gate.TryStart("k", out int next));
        Assert.NotEqual(gen, next);
    }

    // [EDGE-vfx-mod-repoint-29]
    [Fact]
    public void TryStart_WhileRunning_SetsRescanWanted()
    {
        var gate = new ScanGate();
        Assert.True(gate.TryStart("k", out _));
        Assert.True(gate.Running);
        Assert.False(gate.TryStart("k", out _));
        Assert.True(gate.TakeRescanWanted());
        Assert.False(gate.TakeRescanWanted());
    }

    // [AC-vfx-mod-repoint-8]
    [Fact]
    public void Complete_Current_RecordsKey()
    {
        var gate = new ScanGate();
        gate.TryStart("root|sound/bpmsolona.scd", out int gen);
        Assert.True(gate.Complete(gen, "root|sound/bpmsolona.scd"));
        Assert.False(gate.Running);
        Assert.False(gate.TryStart("root|sound/bpmsolona.scd", out _));
    }
}
