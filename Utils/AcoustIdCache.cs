using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>
    /// Look up artists: AcoustID's answer per song file, keyed by the file's SHA-256, so a re-run sends nothing for songs
    /// already asked about. An empty answer is asked again after 30 days. Saves are at least 10 s apart during a run.
    /// </summary>
    internal sealed class AcoustIdCache
    {
        public const int Version = 1;
        public static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(10), EmptyExpiry = TimeSpan.FromDays(30);

        private static readonly Lazy<AcoustIdCache> s_default = new(() => new AcoustIdCache(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Pickles Playlist Editor", "acoustid_lookups_v1.json")));
        public static AcoustIdCache Default => s_default.Value;

        private sealed record Entry(DateTime At, IReadOnlyList<AcoustIdRecording> Recs);

        private readonly string _path;
        private readonly Func<DateTime> _clock;
        private readonly object _lock = new(), _writeLock = new();
        private readonly Dictionary<string, Entry> _map = new(StringComparer.Ordinal);
        private bool _loaded, _readFailed;
        private long _changes, _savedChanges;
        private DateTime _lastFlush = DateTime.MinValue;

        public AcoustIdCache(string path, Func<DateTime>? clock = null)
        {
            _path = path;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        internal int FileWrites { get; private set; }

        /// <summary>The cached recordings, or null when never asked or an empty answer is due again.</summary>
        public IReadOnlyList<AcoustIdRecording>? TryGet(string hash)
        {
            lock (_lock)
            {
                EnsureLoaded();
                if (!_map.TryGetValue(hash, out var e)) return null;
                return e.Recs.Count == 0 && (_clock().Date - e.At > EmptyExpiry || e.At > _clock().Date) ? null : e.Recs; // a future date is a clock slip
            }
        }

        public void Set(string hash, IReadOnlyList<AcoustIdRecording> recs)
        {
            lock (_lock)
            {
                EnsureLoaded();
                _map[hash] = new Entry(_clock().Date, recs.ToList());
                _changes++;
            }
        }

        public void FlushIfDue()
        {
            DateTime last;
            lock (_lock) last = _lastFlush;
            if (_clock() - last >= FlushEvery) Flush();
        }

        /// <summary>Writes the file when anything changed (temp file, then move). A failure is logged, never thrown.</summary>
        public void Flush()
        {
            lock (_writeLock)
            {
                string json;
                long changes;
                lock (_lock)
                {
                    _lastFlush = _clock();
                    if (_changes == _savedChanges || _readFailed) return;
                    changes = _changes;
                    try { json = Encode(); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
                    {
                        Logger.LogWarn("Look up artists: lookup cache not saved: {Error}", ex.Message);
                        return;
                    }
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                    string tmp = _path + ".tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, _path, overwrite: true);
                    FileWrites++;
                    lock (_lock) _savedChanges = Math.Max(_savedChanges, changes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.LogWarn("Look up artists: lookup cache not saved: {Error}", ex.Message);
                }
            }
        }

        // Caller holds _lock. An unreadable file is kept beside; one that can't be read at all is never overwritten.
        private void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(_path)) return;
                var parsed = Parse(File.ReadAllText(_path), out int? fileVersion);
                if (parsed != null)
                {
                    foreach (var (k, v) in parsed) _map[k] = v;
                    return;
                }
                string dest = _path + (fileVersion is int n && n != Version ? $".v{n}.bak" : ".bad");
                if (File.Exists(dest)) dest = _path + $".{DateTime.Now:yyyyMMdd_HHmmss_fff}" + Path.GetExtension(dest);
                File.Move(_path, dest);
                Logger.LogWarn("Look up artists: {File} could not be read; kept as {Dest} and starting empty", Path.GetFileName(_path), Path.GetFileName(dest));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _readFailed = true;
                Logger.LogWarn("Look up artists: lookup cache could not be read: {Error}", ex.Message);
            }
        }

        private static Dictionary<string, Entry>? Parse(string json, out int? fileVersion)
        {
            fileVersion = null;
            try
            {
                if (JsonNode.Parse(json) is not JsonObject obj) return null;
                fileVersion = obj["version"]?.GetValue<int>();
                if (fileVersion != Version || obj["songs"] is not JsonObject songs) return null;
                var result = new Dictionary<string, Entry>(StringComparer.Ordinal);
                foreach (var (hash, node) in songs)
                    if (Decode(node) is { } e) result[hash] = e;
                return result;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException) { return null; }
        }

        private static Entry? Decode(JsonNode? node)
        {
            if (node is not JsonObject o || o["recs"] is not JsonArray recs || o["at"] is not JsonValue atNode || !atNode.TryGetValue(out string? atText)
                || !DateTime.TryParseExact(atText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return null;
            var list = new List<AcoustIdRecording>();
            foreach (var r in recs)
            {
                if (r is not JsonObject ro || ro["s"] is not JsonValue s || !s.TryGetValue(out double score) || !double.IsFinite(score)
                    || ro["t"] is not JsonValue t || !t.TryGetValue(out string? title) || title == null
                    || ro["a"] is not JsonValue a || !a.TryGetValue(out string? artist) || artist == null) return null;
                list.Add(new AcoustIdRecording(score, title, artist));
            }
            return new Entry(at, list);
        }

        private string Encode()
        {
            var songs = new JsonObject();
            foreach (var (hash, e) in _map)
            {
                var recs = new JsonArray();
                foreach (var r in e.Recs) recs.Add(new JsonObject { ["s"] = r.Score, ["t"] = r.Title, ["a"] = r.Artist });
                songs[hash] = new JsonObject { ["at"] = e.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["recs"] = recs };
            }
            return new JsonObject { ["version"] = Version, ["songs"] = songs }.ToJsonString();
        }
    }
}
