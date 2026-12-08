using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>The user's Downloads folder (where browser exports land), or null if it can't be found.</summary>
    internal static class DownloadsFolder
    {
        private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        public static string? Resolve()
        {
            try
            {
                if (SHGetKnownFolderPath(FolderIdDownloads, 0, IntPtr.Zero, out var ptr) == 0)
                {
                    try
                    {
                        string? path = Marshal.PtrToStringUni(ptr);
                        if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) return path;
                    }
                    finally { Marshal.FreeCoTaskMem(ptr); }
                }
            }
            catch (Exception) { }

            try
            {
                string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (Directory.Exists(fallback)) return fallback;
            }
            catch (Exception) { }
            return null;
        }
    }
}
