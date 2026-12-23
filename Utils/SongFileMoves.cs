using System;
using System.IO;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>Announces every move of a song's .scd (full paths), so what refers to the file can follow it.</summary>
    internal static class SongFileMoves
    {
        public static event Action<string, string>? Moved;

        /// <summary>Never throws: callers have already moved the file and must reach their own bookkeeping.</summary>
        public static void Report(string oldFull, string newFull)
        {
            try { Moved?.Invoke(oldFull, newFull); }
            catch (Exception ex) { Logger.LogWarn("Following the moved '{File}' failed: {Error}", Path.GetFileName(newFull), ex.GetType().Name); }
        }
    }
}
