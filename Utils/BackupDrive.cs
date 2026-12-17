using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>Where song-file backups go: the local drive with the most free space, at its root.</summary>
    internal static class BackupDrive
    {
        internal const string FolderName = "Pickles Playlist Editor backups";

        internal readonly record struct Candidate(string Root, bool IsFixed, string Format, long FreeBytes);

        /// <summary>Backup folders on local NTFS/ReFS drives, roomiest first (cloud mounts read as FAT32, so they're out).</summary>
        internal static List<string> Ordered(IEnumerable<Candidate> drives) => drives
            .Where(d => d.IsFixed && (d.Format.Equals("NTFS", StringComparison.OrdinalIgnoreCase) || d.Format.Equals("ReFS", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(d => d.FreeBytes)
            .Select(d => Path.Combine(d.Root, FolderName))
            .ToList();

        /// <summary>The first folder that can be created, else the app's own backup folder.</summary>
        internal static string Root(IEnumerable<string> ordered)
        {
            foreach (string dir in ordered)
            {
                try { Directory.CreateDirectory(dir); return dir; }
                catch (Exception ex) { Logger.LogWarn("Backups: can't use {Dir}: {Error}", dir, ex.Message); }
            }
            return Playlist.BackupDir;
        }

        internal static string SongFilesRoot() => Path.Combine(Root(Ordered(Local())), "song-files");

        private static IEnumerable<Candidate> Local()
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed) continue; // never probe network or removable drives: they can stall
                Candidate? c = null;
                try { if (d.IsReady) c = new(d.RootDirectory.FullName, true, d.DriveFormat, d.AvailableFreeSpace); }
                catch (Exception) { } // a drive that vanishes or refuses is simply not a candidate
                if (c is { } ok) yield return ok;
            }
        }
    }
}
