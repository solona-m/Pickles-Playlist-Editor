using System;
using System.IO;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>The blend jobs' temp folders; a startup sweep removes those a crash or kill left behind.</summary>
    internal static class BlendTemp
    {
        public static string Root => Path.Combine(Path.GetTempPath(), "pickles-blend");

        internal static readonly TimeSpan StaleAge = TimeSpan.FromHours(12);

        /// <summary>Deletes job folders whose newest write is older than <paramref name="minAge"/> (another instance's live job is younger). Never throws.</summary>
        public static int PurgeStale(DateTime nowUtc, TimeSpan minAge, string? root = null)
        {
            int deleted = 0;
            try
            {
                root ??= Root;
                if (!Directory.Exists(root)) return 0;
                foreach (var dir in Directory.GetDirectories(root))
                {
                    try
                    {
                        if (nowUtc - NewestWriteUtc(dir) <= minAge) continue;
                        Directory.Delete(dir, true);
                        deleted++;
                    }
                    catch (Exception ex) { Logger.LogWarn("Blend temp: could not remove '{Dir}': {Error}", dir, ex.Message); }
                }
            }
            catch (Exception ex) { Logger.LogWarn("Blend temp sweep failed: {Error}", ex.Message); }
            return deleted;
        }

        private static DateTime NewestWriteUtc(string dir)
        {
            DateTime newest = Directory.GetLastWriteTimeUtc(dir);
            foreach (var entry in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories))
            {
                var t = File.GetLastWriteTimeUtc(entry);
                if (t > newest) newest = t;
            }
            return newest;
        }
    }
}
