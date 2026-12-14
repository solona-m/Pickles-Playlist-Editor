using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Pickles_Playlist_Editor.Utils
{
    internal sealed record CueQueueItem(string ModDirectory, string GroupName, string OptionName);

    internal sealed record CueSavedQueue(string Name, DateTime? SavedUtc, IReadOnlyList<CueQueueItem> Items);

    internal sealed class CueQueueFileException : Exception
    {
        public CueQueueFileException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// Reads the saved queues from Cue-cumber's (Pickles Playback's) Dalamud settings file. Read as plain JSON:
    /// its "$type" keys are data here, never types to create. The file's contents are never logged.
    /// </summary>
    internal static class CueQueueFile
    {
        internal const long MaxBytes = 64L * 1024 * 1024;

        internal static string DefaultPath => Path.Combine(PenumbraInstall.DalamudRoot, "pluginConfigs", "PicklesPlayback.json");

        public static IReadOnlyList<CueSavedQueue> Read(string path, long maxBytes = MaxBytes)
        {
            string json;
            try
            {
                // The plugin may be writing it right now.
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > maxBytes) throw new CueQueueFileException($"The file is larger than {maxBytes / (1024 * 1024)} MB.");
                using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                json = reader.ReadToEnd();
            }
            catch (CueQueueFileException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                throw new CueQueueFileException(ex.Message, ex);
            }
            return Parse(json);
        }

        /// <summary>Newest first; a queue with no readable date sorts last. Blank names and incomplete items are left out, as Cue-cumber does.</summary>
        public static IReadOnlyList<CueSavedQueue> Parse(string json)
        {
            JToken root;
            try { root = JToken.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Ignore }); }
            catch (JsonException ex) { throw new CueQueueFileException("The file isn't valid JSON: " + ex.Message, ex); }
            if (root is not JObject obj) throw new CueQueueFileException("The file isn't a settings object.");
            if (obj["SavedQueues"] is not JArray queues) return Array.Empty<CueSavedQueue>();

            var result = new List<CueSavedQueue>();
            foreach (var q in queues.OfType<JObject>())
            {
                string name = Text(q["Name"]);
                if (string.IsNullOrWhiteSpace(name)) continue;
                var items = new List<CueQueueItem>();
                if (q["Items"] is JArray arr)
                    foreach (var i in arr.OfType<JObject>())
                    {
                        var item = new CueQueueItem(Text(i["ModDirectory"]), Text(i["GroupName"]), Text(i["OptionName"]));
                        if (item.ModDirectory.Length > 0 && item.GroupName.Length > 0 && item.OptionName.Length > 0) items.Add(item);
                    }
                result.Add(new CueSavedQueue(name, Date(q["SavedUtc"]), items));
            }
            return result.OrderByDescending(q => q.SavedUtc.HasValue).ThenByDescending(q => q.SavedUtc).ToList();
        }

        private static string Text(JToken? t) => t is JValue { Type: JTokenType.String } v ? (string?)v.Value ?? "" : "";

        // A date without a zone is taken as UTC, as Cue-cumber writes it.
        private static DateTime AsUtc(DateTime d) => d.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : d.ToUniversalTime();

        private static DateTime? Date(JToken? t) => t?.Type switch
        {
            JTokenType.Date => AsUtc((DateTime)t),
            JTokenType.String when DateTime.TryParse((string?)t, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) => d,
            _ => null,
        };
    }
}
