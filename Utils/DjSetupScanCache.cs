using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    internal sealed record HitStamp(string RelPath, long Ticks, long Size);

    /// <summary>What the DJ setup check learned about one mod folder, valid while its stamps match.</summary>
    internal sealed class DjModEntry
    {
        public string Folder { get; set; } = string.Empty;
        public string MetaStamp { get; set; } = string.Empty;

        /// <summary>For DJ mods: every effect and animation file's count, newest write and size.</summary>
        public string ContentStamp { get; set; } = string.Empty;
        public bool IsDj { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public int ScdKeyCount { get; set; }

        /// <summary>Whether the .avfx were read; RequestedScd and HitStamps only mean something when set.</summary>
        public bool Scanned { get; set; }
        public Dictionary<string, int> RequestedScd { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<HitStamp> HitStamps { get; set; } = new();

        public HashSet<string> TmbPapScanned { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> TmbPapHits { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public DjModEntry Clone() => new()
        {
            Folder = Folder, MetaStamp = MetaStamp, ContentStamp = ContentStamp, IsDj = IsDj, DisplayName = DisplayName, Version = Version,
            ScdKeyCount = ScdKeyCount, Scanned = Scanned,
            RequestedScd = new(RequestedScd, StringComparer.OrdinalIgnoreCase),
            HitStamps = HitStamps.ToList(),
            TmbPapScanned = new(TmbPapScanned, StringComparer.OrdinalIgnoreCase),
            TmbPapHits = new(TmbPapHits, StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>
    /// Per-mod scan results for the DJ setup check, on disk, so a startup only re-reads mods that changed.
    /// A forget bumps a generation (as <see cref="ScanGate"/> does), so a scan that started before it can't
    /// write the forgotten folder back. Never throws for IO.
    /// </summary>
    internal sealed class DjSetupScanCache
    {
        private readonly string _path;
        private readonly object _lock = new();
        private Dictionary<string, DjModEntry>? _entries;
        private int _generation;
        private int _forgotAllAt = -1;
        private readonly Dictionary<string, int> _forgotAt = new(StringComparer.OrdinalIgnoreCase);

        public DjSetupScanCache(string path) => _path = path;

        public static DjSetupScanCache Default { get; } = new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PicklesPlaylistEditor", "dj-setup-scan.json"));

        public int BeginScan()
        {
            lock (_lock) return _generation;
        }

        public bool TryGet(string folder, out DjModEntry entry)
        {
            lock (_lock)
            {
                if (Load().TryGetValue(Key(folder), out var found))
                {
                    entry = found.Clone();
                    return true;
                }
            }
            entry = null!;
            return false;
        }

        /// <summary>Stores the entries, except folders forgotten after <paramref name="startGeneration"/>.</summary>
        public void Put(int startGeneration, IEnumerable<DjModEntry> entries)
        {
            lock (_lock)
            {
                if (_forgotAllAt > startGeneration) return;
                var map = Load();
                bool any = false;
                foreach (var e in entries)
                {
                    string key = Key(e.Folder);
                    if (_forgotAt.TryGetValue(key, out int at) && at > startGeneration) continue;
                    map[key] = e.Clone();
                    any = true;
                }
                if (!any) return;
                foreach (string gone in map.Keys.Where(k => !Directory.Exists(k)).ToList())
                    map.Remove(gone);
                Save(map);
            }
        }

        public void Forget(string? folder = null)
        {
            if (folder != null)
            {
                Forget(new[] { folder });
                return;
            }
            lock (_lock)
            {
                _generation++;
                _forgotAllAt = _generation;
                var map = Load();
                map.Clear();
                Save(map);
            }
        }

        /// <summary>Forgets several folders with one save.</summary>
        public void Forget(IEnumerable<string> folders)
        {
            var list = folders.ToList();
            if (list.Count == 0) return;
            lock (_lock)
            {
                _generation++;
                var map = Load();
                foreach (string folder in list)
                {
                    _forgotAt[Key(folder)] = _generation;
                    map.Remove(Key(folder));
                }
                Save(map);
            }
        }

        // Never trims spaces or dots: Windows allows them at the end of a folder name.
        private static string Key(string folder) => folder.TrimEnd('\\', '/');

        private Dictionary<string, DjModEntry> Load()
        {
            if (_entries != null) return _entries;
            _entries = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(_path))
                {
                    var list = JsonConvert.DeserializeObject<List<DjModEntry>>(File.ReadAllText(_path)) ?? new();
                    foreach (var e in list.Where(Valid))
                        _entries[Key(e!.Folder)] = e;
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarn("DJ setup scan cache unreadable, starting empty: {Error}", ex.Message);
                _entries.Clear();
            }
            return _entries;
        }

        // A hand-edited or damaged entry is dropped, so that mod is simply read again.
        private static bool Valid(DjModEntry? e) =>
            e != null && !string.IsNullOrWhiteSpace(e.Folder) && e.MetaStamp != null && e.ContentStamp != null
            && e.DisplayName != null && e.Version != null && e.RequestedScd != null && e.TmbPapScanned != null
            && e.TmbPapHits != null && e.HitStamps != null && e.HitStamps.All(h => h != null && h.RelPath != null)
            && e.RequestedScd.Keys.All(k => k != null) && e.TmbPapScanned.All(k => k != null);

        private void Save(Dictionary<string, DjModEntry> map)
        {
            string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(tmp, JsonConvert.SerializeObject(map.Values.ToList()));
                File.Move(tmp, _path, overwrite: true);
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Could not save the DJ setup scan cache: {Error}", ex.Message);
                try { File.Delete(tmp); } catch { }
            }
        }
    }
}
