using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    internal sealed record TagRenameResult(int Renamed, int Planned, int NoTitle, int Unchanged, int NameTaken, int ChangedMeanwhile,
        bool WroteTags = false, int Written = 0, int AlreadyTagged = 0, int CantHold = 0, int LayoutChanged = 0, int FileChangedMeanwhile = 0,
        string? BackupFolder = null, IReadOnlyList<string>? Errors = null, bool Stopped = false);

    /// <summary>The Rename from tags confirm and summary text.</summary>
    internal static class TagRenameText
    {
        public const int MaxExamples = 5, MaxErrors = 10;

        public static string Confirm(TagRenamePlan plan, string backupRoot, Func<string, string> get)
        {
            var lines = new List<string> { string.Format(get("RenameFromTags_Confirm"), plan.Order.Count, plan.Total) };
            foreach (var (e, name) in plan.Order.Take(MaxExamples)) lines.Add(string.Format(get("RenameFromTags_Example"), e.Name, name));
            lines.Add("");
            lines.Add(get("RenameFromTags_QueuesWarning"));
            lines.Add(string.Format(get("RenameFromTags_FilesWarning"), backupRoot));
            return string.Join("\n", lines);
        }

        public static string Summary(TagRenameResult r, Func<string, string> get)
        {
            var lines = new List<string> { string.Format(get("RenameFromTags_Renamed"), r.Renamed, r.Planned) };
            void Add(string key, int n) { if (n > 0) lines.Add(string.Format(get(key), n)); }
            Add("RenameFromTags_NoTitle", r.NoTitle);
            Add("RenameFromTags_Unchanged", r.Unchanged);
            Add("RenameFromTags_NameTaken", r.NameTaken);
            Add("RenameFromTags_ChangedMeanwhile", r.ChangedMeanwhile);
            AppendTail(lines, r, get);
            return string.Join("\n", lines);
        }

        /// <summary>The write counts, backups, stopped and errors lines, shared with Look up artists.</summary>
        public static void AppendTail(List<string> lines, TagRenameResult r, Func<string, string> get)
        {
            void Add(string key, int n) { if (n > 0) lines.Add(string.Format(get(key), n)); }
            if (r.WroteTags)
            {
                Add("RenameFromTags_Written", r.Written);
                Add("RenameFromTags_AlreadyTagged", r.AlreadyTagged);
                Add("RenameFromTags_CantHold", r.CantHold);
                Add("RenameFromTags_LayoutChanged", r.LayoutChanged);
                Add("RenameFromTags_FileChangedMeanwhile", r.FileChangedMeanwhile);
                if (r.Written > 0 && r.BackupFolder != null)
                {
                    lines.Add(string.Format(get("RenameFromTags_Backups"), r.BackupFolder));
                    lines.Add(get("RenameFromTags_Restore"));
                }
            }
            if (r.Stopped) lines.Add(get("RenameFromTags_Stopped"));
            if (r.Errors is { Count: > 0 } errors)
            {
                lines.Add("");
                lines.AddRange(errors.Take(MaxErrors));
                if (errors.Count > MaxErrors) lines.Add(string.Format(get("Dlg_AndMore"), errors.Count - MaxErrors));
            }
        }
    }
}
