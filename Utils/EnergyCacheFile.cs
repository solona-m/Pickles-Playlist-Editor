using PersistentCollection;
using System.IO;

namespace Pickles_Playlist_Editor.Utils
{
    internal static class EnergyCacheFile
    {
        /// <summary>Opens the cache at <paramref name="path"/>; a corrupt or incompatible file is deleted and recreated.</summary>
        public static PersistentDictionary<string, string>? OpenOrRecreate(string path)
        {
            try { return new PersistentDictionary<string, string>(path); }
            catch
            {
                try { File.Delete(path); } catch { }
                try { return new PersistentDictionary<string, string>(path); } catch { return null; }
            }
        }
    }
}
