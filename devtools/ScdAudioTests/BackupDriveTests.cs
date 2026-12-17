using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

public class BackupDriveTests
{
    private static BackupDrive.Candidate D(string root, long freeGb, string format = "NTFS", bool isFixed = true) =>
        new(root, isFixed, format, freeGb << 30);

    [Fact]
    public void Ordered_RoomiestLocalDriveFirst()
    {
        var order = BackupDrive.Ordered([D(@"C:\", 83), D(@"E:\", 570), D(@"K:\", 176)]);
        Assert.Equal([@"E:\Pickles Playlist Editor backups", @"K:\Pickles Playlist Editor backups", @"C:\Pickles Playlist Editor backups"], order);
    }

    [Fact]
    public void Ordered_SkipsCloudNetworkAndRemovableDrives()
    {
        // Google Drive mounts as a fixed FAT32 drive; network shares and USB sticks aren't local backup space.
        var order = BackupDrive.Ordered([D(@"C:\", 83), D(@"G:\", 900, "FAT32"), D(@"Z:\", 3000, isFixed: false), D(@"F:\", 800, "exFAT")]);
        Assert.Equal([@"C:\Pickles Playlist Editor backups"], order);
    }

    [Fact]
    public void Ordered_ReFSCountsAndFormatIgnoresCase()
    {
        var order = BackupDrive.Ordered([D(@"C:\", 10, "ntfs"), D(@"D:\", 20, "ReFS")]);
        Assert.Equal([@"D:\Pickles Playlist Editor backups", @"C:\Pickles Playlist Editor backups"], order);
    }

    [Fact]
    public void Root_FirstCreatableWins_ElseAppFolder()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "bdt-" + Guid.NewGuid().ToString("N"));
        try
        {
            string blocked = Path.Combine(tmp, "file");
            Directory.CreateDirectory(tmp);
            File.WriteAllText(blocked, ""); // a file where the folder would go: can't create it
            string ok = Path.Combine(tmp, "ok");
            Assert.Equal(ok, BackupDrive.Root([Path.Combine(blocked, "x"), ok]));
            Assert.True(Directory.Exists(ok));
            Assert.Equal(Playlist.BackupDir, BackupDrive.Root([Path.Combine(blocked, "y")]));
            Assert.Equal(Playlist.BackupDir, BackupDrive.Root([]));
        }
        finally { Directory.Delete(tmp, true); }
    }

    [Fact]
    public void Wiring_RenameFromTags_BacksUpToRoomiestDrive()
    {
        string flow = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "MainWindow.TagRename.cs"));
        Assert.Contains("Path.Combine(await Task.Run(BackupDrive.SongFilesRoot), PenumbraMeta.SnapshotFolderNameForMod()", flow); // drives probed off the UI thread
        string local = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "BackupDrive.cs"));
        int guard = local.IndexOf("d.DriveType != DriveType.Fixed", StringComparison.Ordinal), probe = local.IndexOf("d.IsReady", StringComparison.Ordinal);
        Assert.True(guard >= 0 && probe > guard, "non-fixed drives must be skipped before any volume query");
        Assert.DoesNotContain("Playlist.BackupDir, \"song-files\"", flow);
    }
}
