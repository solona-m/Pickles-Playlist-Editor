using Pickles_Playlist_Editor;
using Windows.ApplicationModel.DataTransfer;
using Xunit;

namespace ScdAudioTests;

// Headless: when the Blend pane takes a drag, and when the tree may move files after one.
public class BlendDropTests
{
    [Theory] // [AC-blend-drag-1] [AC-blend-drag-7] [EDGE-blend-drag-6] [EDGE-blend-drag-12]
    [InlineData(true, false, 1, true)]
    [InlineData(true, false, 5, true)]
    [InlineData(true, false, 0, false)]
    [InlineData(true, true, 3, false)]
    [InlineData(true, true, 0, false)]
    public void Accepts_TruthTable(bool tree, bool running, int count, bool expected) =>
        Assert.Equal(expected, BlendDrop.Accepts(tree, running, count));

    [Theory] // [AC-blend-drag-5] [AC-blend-drag-6] [EDGE-blend-drag-3] [EDGE-blend-drag-4]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 99)]
    public void Accepts_NonTreeDrag_AlwaysFalse(bool running, int count) =>
        Assert.False(BlendDrop.Accepts(false, running, count));

    [Theory] // [AC-blend-drag-3] [AC-blend-drag-4] [EDGE-blend-drag-1] [EDGE-blend-drag-13] [EDGE-blend-drag-14]
    [InlineData(DataPackageOperation.Move, false, true)]
    [InlineData(DataPackageOperation.Move, true, false)]
    [InlineData(DataPackageOperation.Copy, false, false)]
    [InlineData(DataPackageOperation.Copy, true, false)]
    [InlineData(DataPackageOperation.None, false, false)]
    [InlineData(DataPackageOperation.None, true, false)]
    [InlineData(DataPackageOperation.Link, false, false)]
    [InlineData(DataPackageOperation.Move | DataPackageOperation.Copy, false, false)]
    public void IsTreeMove_OnlyMoveNotClaimedByPane(DataPackageOperation result, bool pane, bool expected) =>
        Assert.Equal(expected, BlendDrop.IsTreeMove(result, pane));
}
