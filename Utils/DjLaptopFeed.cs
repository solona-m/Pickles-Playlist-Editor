using System;
using System.Collections.Generic;
using System.IO;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>Hidden: files still hidden by this app after the call. Written: files this call wrote.</summary>
    internal sealed record FeedResult(int Hidden, int Written, IReadOnlyList<(string File, string Error)> Failures);

    /// <summary>
    /// Switches off the animated feed over the V6 laptop screen on the stages and booths that use the
    /// laptop texture the picture went into, and puts it back. The laptop layer of <see cref="DjBoothEffects"/>.
    /// </summary>
    internal static class DjLaptopFeed
    {
        public static string StateFolderFor(string modName) => Path.Combine(
            Playlist.BackupDir, "textures", PenumbraMeta.SnapshotFolderNameForMod(modName), "laptop-feed");

        public static FeedResult Hide(DjTextureTarget v6Laptop) =>
            Result(v6Laptop, DjBoothEffects.SetLaptop(v6Laptop, LaptopLayerMode.Hidden));

        public static FeedResult Restore(DjTextureTarget v6Laptop) =>
            Result(v6Laptop, DjBoothEffects.SetLaptop(v6Laptop, LaptopLayerMode.None));

        /// <summary>Effect files still hidden by this app. Never throws.</summary>
        public static int HiddenCount(DjTextureTarget v6Laptop) => DjBoothEffects.Status(v6Laptop).Hidden;

        /// <summary>Whether any hide is on record for this mod. Never throws.</summary>
        public static bool HasState(string modName) => DjBoothEffects.HasState(modName);

        private static FeedResult Result(DjTextureTarget v6Laptop, BoothResult result) =>
            new(HiddenCount(v6Laptop), result.Written, result.Failures);
    }
}
