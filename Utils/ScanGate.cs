namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>
    /// Caches one background scan per key and throws away a result whose key was invalidated while it
    /// ran, so an operation finishing mid-scan can't leave a stale list cached.
    /// </summary>
    // UI-thread only: not thread-safe.
    internal sealed class ScanGate
    {
        private int _generation;
        private string? _completedKey;
        private bool _rescanWanted;

        public bool Running { get; private set; }

        /// <summary>False when a scan is already running (a rescan is then wanted) or the key is cached.</summary>
        public bool TryStart(string key, out int generation)
        {
            generation = _generation;
            if (Running)
            {
                _rescanWanted = true;
                return false;
            }
            if (key == _completedKey)
                return false;

            Running = true;
            return true;
        }

        /// <summary>True when the result is current and now cached; false means discard it.</summary>
        public bool Complete(int generation, string key)
        {
            Running = false;
            if (generation != _generation)
                return false;
            _completedKey = key;
            return true;
        }

        public void Invalidate()
        {
            _generation++;
            _completedKey = null;
        }

        public bool TakeRescanWanted()
        {
            bool wanted = _rescanWanted;
            _rescanWanted = false;
            return wanted;
        }
    }
}
