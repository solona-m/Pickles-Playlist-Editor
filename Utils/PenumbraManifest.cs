using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>One option's file mapping to add or remove.</summary>
    internal sealed record KeyEdit(Guid? GroupId, string GroupName, string Option, string GamePath, string Value, bool Add);

    internal sealed class ManifestRefusedException(string message) : Exception(message);

    /// <summary>
    /// File-mapping edits to a v4 inline manifest in one <see cref="PenumbraMeta.Mutate"/>: one lock,
    /// one snapshot, one parse, one write.
    /// </summary>
    internal static class PenumbraManifest
    {
        private static readonly Regex AtlasKey = new(@"^vfx/ppe_v6_atlas/[0-9a-f]{8}_([0-9]{1,6})_(laptop|screen)\.atex$",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// Applies the edits; returns the keys changed. Empty edits never touch the file. A v3 layout
        /// or an addition to a missing group or option throws <see cref="ManifestRefusedException"/>;
        /// a removal whose group, option or current value no longer matches is skipped.
        /// </summary>
        public static int ApplyKeyEdits(string modRoot, string modName, IReadOnlyList<KeyEdit> edits)
        {
            if (edits.Count == 0) return 0;

            int changed = 0;
            try
            {
                PenumbraMeta.Mutate(modRoot, modName, root =>
                {
                    foreach (var edit in edits)
                    {
                        var files = FilesOf(root, edit);
                        if (files == null)
                        {
                            if (edit.Add) throw new ManifestRefusedException($"The option {edit.GroupName} / {edit.Option} is gone.");
                            continue;
                        }
                        if (edit.Add)
                        {
                            files[edit.GamePath] = edit.Value;
                            changed++;
                        }
                        else if (files[edit.GamePath] is JValue current && string.Equals((string?)current, edit.Value, StringComparison.Ordinal))
                        {
                            files.Remove(edit.GamePath);
                            changed++;
                        }
                    }
                });
            }
            catch (PenumbraMetaException ex)
            {
                // Mutate refuses a v3 layout (or an unreadable manifest) before the edit runs.
                throw new ManifestRefusedException(ex.Message);
            }
            return changed;
        }

        /// <summary>Generations named by atlas keys anywhere in the manifest, any token.</summary>
        public static IReadOnlyList<int> AtlasGenerationsInManifest(string modRoot)
        {
            var root = PenumbraMeta.Read(modRoot);
            var result = new SortedSet<int>();
            foreach (var group in (root?["Groups"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                foreach (var option in (group["Options"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    foreach (var file in (option["Files"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                        if (AtlasKey.Match(file.Name) is { Success: true } m) result.Add(int.Parse(m.Groups[1].Value));
            return result.ToList();
        }

        private static JObject? FilesOf(JObject root, KeyEdit edit)
        {
            JObject? group = null;
            if (edit.GroupId is { } id && PenumbraMeta.TryGetGroupById(root, id, out var byId, out _)) group = byId;
            group ??= PenumbraMeta.FindGroupByName(root, edit.GroupName);
            var option = (group?["Options"] as JArray)?.OfType<JObject>()
                .FirstOrDefault(o => string.Equals((string?)o["Name"], edit.Option, StringComparison.Ordinal));
            if (option == null) return null;
            if (option["Files"] is JObject files) return files;
            if (!edit.Add) return null;
            option["Files"] = files = new JObject();
            return files;
        }
    }
}
