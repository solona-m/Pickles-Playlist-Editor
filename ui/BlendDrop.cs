using Windows.ApplicationModel.DataTransfer;

namespace Pickles_Playlist_Editor
{
    // When the Blend pane takes a drag, and when the tree may move files after one.
    internal static class BlendDrop
    {
        // Only a drag from this window's tree, with songs to add, while no blend runs.
        internal static bool Accepts(bool treeDrag, bool blendRunning, int songCount) => treeDrag && !blendRunning && songCount > 0;

        // The tree moves files only for its own Move drop, never for one the pane claimed.
        internal static bool IsTreeMove(DataPackageOperation result, bool droppedOnBlend) => result == DataPackageOperation.Move && !droppedOnBlend;
    }
}
