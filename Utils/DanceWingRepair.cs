using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils.Tmb;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>
    /// A dance that still carries its old wings. <paramref name="Files"/> are the mod-relative animations to
    /// change; a <paramref name="Problem"/> means the dance is left alone and names the file that is why.
    /// </summary>
    internal sealed record WingDance(Guid? OptionId, int Index, string Name, IReadOnlyList<string> Files,
        bool Doubled = false, string? Problem = null);

    internal sealed record WingRepairResult(IReadOnlyList<WingDance> Repaired, IReadOnlyList<WingDance> Blocked,
        string? BackupFolder, IReadOnlyList<string> Warnings);

    /// <summary>
    /// Takes the old wing event out of dances added before the mod moved its wings to a shared timeline.
    /// Only ever run when asked, and only on the bytes of the animations: the manifest is never written.
    /// </summary>
    internal static class DanceWingRepair
    {
        private static readonly Regex StepDancePath = new(
            @"^chara/human/c\d{4}/animation/a\d{4}/bt_common/emote/dance_male_(loop|start)\.pap$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The dances in this group with old wings, repairable or not. Writes nothing.</summary>
        public static List<WingDance> Scan(DanceGroupRef group, ISet<string> djStrings) =>
            Examine(group, PenumbraMeta.Read(group.ModRoot), djStrings);

        private static List<WingDance> Examine(DanceGroupRef group, JObject? root, ISet<string> djStrings)
        {
            if (root == null) throw new PenumbraMetaException($"The manifest of {group.ModName} could not be read. Nothing was changed.");

            var uses = new Dictionary<string, List<(ModOption Option, string GamePath)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var option in PenumbraOptions.Read(root))
                foreach (var (gamePath, relative) in option.Files)
                {
                    if (!relative.EndsWith(".pap", StringComparison.OrdinalIgnoreCase)) continue;
                    if (ModPath.FullUnder(group.ModRoot, relative) is not { } full) continue;
                    if (!uses.TryGetValue(full, out var list)) uses[full] = list = new();
                    list.Add((option, gamePath));
                }

            return DanceMod.ReadDances(group, root).Select(d => ExamineDance(group, d, uses, djStrings))
                .OfType<WingDance>().ToList();
        }

        /// <summary>
        /// Null unless one of the dance's animations certainly fires the wings. After that, anything wrong with
        /// any of them blocks the whole dance: half a repaired dance shows different wings on different bodies.
        /// </summary>
        private static WingDance? ExamineDance(DanceGroupRef group, DanceEntry dance,
            Dictionary<string, List<(ModOption Option, string GamePath)>> uses, ISet<string> djStrings)
        {
            var change = new List<string>();
            string? problem = null;
            bool doubled = false, firesWings = false;

            foreach (string relative in dance.Files.Where(f => StepDancePath.IsMatch(f.Key)).Select(f => f.Value)
                         .DistinctBy(r => ModPath.FullUnder(group.ModRoot, r) ?? r, StringComparer.OrdinalIgnoreCase))
            {
                string? full = ModPath.ResolveInside(group.ModRoot, relative);
                if (full == null) { problem ??= $"'{relative}' is outside the mod's folder"; continue; }
                if (!File.Exists(full)) { problem ??= $"'{relative}' is missing"; continue; }

                try
                {
                    byte[] timeline = PapFile.ReadTimeline(full);
                    if (!TmbWings.FiresWings(TmbBinary.Walk(timeline))) continue;
                    firesWings = true;
                    TmbWings.Strip(timeline, djStrings, out bool twice);
                    doubled |= twice;
                }
                catch (Exception ex) when (IsFileFault(ex)) { problem ??= $"'{relative}': {ex.Message}"; continue; }

                if (uses.TryGetValue(full, out var users) && users.Any(u => !IsThis(u.Option, group, dance) || !StepDancePath.IsMatch(
                        PenumbraMeta.NormalizeScdKey(u.GamePath))))
                    problem ??= $"'{relative}' is also used by something else in the mod";
                change.Add(relative);
            }

            return firesWings ? new WingDance(dance.OptionId, dance.Index, dance.Name, change, doubled, problem) : null;
        }

        private static bool IsThis(ModOption option, DanceGroupRef group, DanceEntry dance) =>
            !option.IsDefaultData && !option.IsCombination && option.Index == dance.Index && option.Id == dance.OptionId
            && string.Equals(option.GroupName, group.Name, StringComparison.Ordinal);

        private static bool IsFileFault(Exception ex) => ex is PapFormatException or TmbFormatException or IOException
            or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException;

        /// <summary>
        /// Repairs the given dances, each one completely or not at all. Everything is checked again first,
        /// since the mod may have changed while the user was deciding.
        /// </summary>
        public static WingRepairResult Apply(DanceGroupRef group, IReadOnlyList<WingDance> dances, ISet<string> djStrings,
            Func<PenumbraApi.ApiResult>? reload = null, string? backupFolder = null)
        {
            string backup = backupFolder ?? DanceModWrites.BackupFolder(group.ModName);
            var repaired = new List<WingDance>();
            var blocked = new List<WingDance>();
            var warnings = new List<string>();
            int backedUp = 0;

            lock (DanceModWrites.AnimationGate)
            {
                var root = PenumbraMeta.Read(group.ModRoot);
                bool shared = DanceWings.Detect(group, root).Mode == WingMode.Shared;
                var current = shared ? Examine(group, root, djStrings) : new List<WingDance>();

                foreach (var dance in dances)
                {
                    var now = current.FirstOrDefault(d => d.OptionId == dance.OptionId && d.Name == dance.Name
                        && (d.OptionId != null || d.Index == dance.Index));
                    string? problem = !shared ? "the mod's wings changed since the check"
                        : now == null || !now.Files.SequenceEqual(dance.Files, StringComparer.OrdinalIgnoreCase)
                            ? now?.Problem ?? $"'{dance.Files.FirstOrDefault()}' changed since the check"
                            : now.Problem ?? RepairDance(group, now, djStrings, backup, ref backedUp);

                    if (problem == null) repaired.Add(now!);
                    else blocked.Add(dance with { Problem = problem });
                }
            }

            foreach (var dance in repaired)
            {
                Logger.LogInfo("Took the old wings out of dance '{Dance}' in {Mod} ({Files})", dance.Name, group.ModName, string.Join(", ", dance.Files));
                if (dance.Doubled)
                    warnings.Add($"The old wings were removed from '{dance.Name}', but its other DJ effects are still doubled. " +
                        "To fix that, add the original dance, from before it was set up for a DJ mod.");
            }
            foreach (var dance in blocked)
                Logger.LogWarn("Dance '{Dance}' in {Mod} keeps its old wings: {Problem}", dance.Name, group.ModName, dance.Problem ?? "");
            if (repaired.Count > 0) warnings.AddRange(DanceModWrites.Settle(group, null, null, reload));

            return new WingRepairResult(repaired, blocked, backedUp > 0 ? backup : null, warnings);
        }

        /// <summary>Null when every file was replaced, else why none was.</summary>
        private static string? RepairDance(DanceGroupRef group, WingDance dance, ISet<string> djStrings, string backup, ref int backedUp)
        {
            var staged = new List<(string Relative, string Full, byte[] Original, byte[] Result)>();
            string at = string.Empty;
            try
            {
                foreach (string relative in dance.Files)
                {
                    at = relative;
                    string full = ModPath.ResolveInside(group.ModRoot, relative) ?? throw new IOException("outside the mod's folder");
                    byte[] original = File.ReadAllBytes(full);
                    var pap = PapFile.Parse(original);
                    staged.Add((relative, full, original, pap.WithTimeline(TmbWings.Strip(pap.GetTimeline(), djStrings, out _))));
                }

                Directory.CreateDirectory(backup);
                foreach (var file in staged)
                {
                    at = file.Relative;
                    using var copy = new FileStream(Path.Combine(backup, $"{backedUp:D2}-wings-{DanceModWrites.FlatName(file.Relative)}"),
                        FileMode.CreateNew, FileAccess.Write);
                    copy.Write(file.Original);
                    backedUp++;
                }

                foreach (var file in staged)
                {
                    at = file.Relative;
                    if (!File.ReadAllBytes(file.Full).AsSpan().SequenceEqual(file.Original)) throw new IOException("it changed during the repair");
                }
            }
            catch (Exception ex) when (IsFileFault(ex)) { return $"'{at}': {ex.Message}"; }

            try
            {
                foreach (var file in staged)
                {
                    at = file.Relative;
                    PenumbraMeta.AtomicWrite(file.Full, file.Result);
                }
                return null;
            }
            catch (Exception ex)
            {
                string problem = $"'{at}': {ex.Message}";
                foreach (var file in staged)
                {
                    try
                    {
                        if (!File.ReadAllBytes(file.Full).AsSpan().SequenceEqual(file.Original)) PenumbraMeta.AtomicWrite(file.Full, file.Original);
                    }
                    catch (Exception restore)
                    {
                        Logger.LogError("Restoring {File} failed: {Error}", file.Full, restore);
                        problem += $" '{file.Relative}' could not be put back; its original is in {backup}.";
                    }
                }
                return problem;
            }
        }
    }
}
