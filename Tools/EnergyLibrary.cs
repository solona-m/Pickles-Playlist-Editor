using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>The library's energy ranking and whether enough of it is measured to write tags.</summary>
    internal sealed record EnergyLibraryState(int Total, int Cached, int Excluded, EnergyRanking Ranking)
    {
        public int Needed => (int)Math.Ceiling(EnergyRanking.MinCoverage * Math.Max(0, Total - Excluded));
        public bool CanTag => Ranking.Count >= EnergyRanking.MinLibrary && Cached >= Needed;
        public bool TooSmall => Ranking.Count < EnergyRanking.MinLibrary;
        public int? ScoreOf(string id) => CanTag ? Ranking.ScoreOf(id) : null;
    }

    internal static class EnergyLibrary
    {
        /// <summary>
        /// Ids are normalised full paths (AiScoreCache.Key), counted once each. Silent counts as cached; a tried
        /// failure is left out of the total only while its energy is still not cached.
        /// </summary>
        public static EnergyLibraryState Build(IEnumerable<string> ids, Func<string, EnergyCached> cachedAt,
            Func<string, int?> bpmAt, IReadOnlySet<string>? triedFailures = null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var samples = new List<EnergySample>();
            int total = 0, cached = 0, excluded = 0;
            foreach (var id in ids)
            {
                if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                total++;
                var c = cachedAt(id);
                if (c.IsDone) cached++;
                else if (triedFailures?.Contains(id) == true) excluded++;
                if (c.State == EnergyCacheState.Features) samples.Add(new EnergySample(id, c.Features, bpmAt(id)));
            }
            return new EnergyLibraryState(total, cached, excluded, EnergyRanking.Build(samples));
        }

        /// <summary>Each song's (id, full path), with the baseline key read once rather than per song.</summary>
        public static List<(string Id, string Full)> Songs(IEnumerable<Option?> options, string modRoot, string baselineKey)
        {
            var result = new List<(string, string)>();
            foreach (var o in options)
            {
                // Off and Default are never analysed (StatsPlan skips them), so they never count.
                if (o?.Name is not { } n) continue; // StatsPlan skips unnamed options too
                if ((n.Equals("Off", StringComparison.OrdinalIgnoreCase) || n.Equals("Default", StringComparison.OrdinalIgnoreCase))) continue;
                string? rel = RelOf(o, baselineKey);
                if (string.IsNullOrEmpty(rel)) continue;
                string full = Path.Combine(modRoot, rel);
                result.Add((AiScoreCache.Key(full), full));
            }
            return result;
        }

        /// <summary>
        /// The failures the run actually tried. A run that stops early appends the songs it never reached (the last
        /// <paramref name="skipped"/>); those still count in the total, so they can't lower the coverage bar.
        /// </summary>
        public static IReadOnlyList<string> TriedFailures(IReadOnlyList<string> failed, int skipped) =>
            failed.Take(Math.Max(0, failed.Count - Math.Max(0, skipped))).ToList();

        // Playlist.GetScdKey without its two registry reads.
        internal static string? RelOf(Option? o, string baselineKey)
        {
            if (o?.Files == null || o.Files.Count == 0) return null;
            if (o.Files.TryGetValue(baselineKey, out var b)) return b;
            if (o.Files.TryGetValue("sound/bpmloop.scd", out var d)) return d;
            var k = o.Files.Keys.FirstOrDefault(k => k.EndsWith(".scd", StringComparison.OrdinalIgnoreCase));
            return k == null ? null : o.Files[k];
        }

        /// <summary>The whole library from the caches, for the stats pass and the name refresh.</summary>
        public static EnergyLibraryState FromCaches(IEnumerable<Option?> options, string modRoot, string baselineKey,
            IReadOnlySet<string>? triedFailures = null)
        {
            var songs = Songs(options, modRoot, baselineKey);
            var fullOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, full) in songs) fullOf.TryAdd(id, full);
            return Build(fullOf.Keys, EnergyDetector.TryGetCachedAt, id => BPMDetector.TryGetCachedBpmAt(fullOf[id]), triedFailures);
        }
    }

    /// <summary>
    /// One import batch: the library as it was plus each imported song. Tags are written once, at the end,
    /// so every song in the batch is ranked against the same library whatever order they came in.
    /// </summary>
    internal sealed class EnergyImportContext
    {
        private readonly Dictionary<string, EnergyCached> _cached = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int?> _bpm = new(StringComparer.Ordinal);
        private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
        private readonly List<(Option Option, string Id)> _added = new();

        public static EnergyImportContext FromLibrary(IEnumerable<string> ids, Func<string, EnergyCached> cachedAt, Func<string, int?> bpmAt)
        {
            var ctx = new EnergyImportContext();
            foreach (var id in ids)
            {
                if (string.IsNullOrEmpty(id) || ctx._cached.ContainsKey(id)) continue;
                ctx._cached[id] = cachedAt(id);
                ctx._bpm[id] = bpmAt(id);
            }
            return ctx;
        }

        /// <summary>The library of the current mod from the caches; an empty context when it can't be read.</summary>
        public static EnergyImportContext ForCurrentMod(IEnumerable<Option?> options)
        {
            try
            {
                string modRoot = Path.Combine(Settings.PenumbraLocation, Settings.ModName);
                var songs = EnergyLibrary.Songs(options, modRoot, Settings.BaselineScdKey);
                var fullOf = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (id, full) in songs) fullOf.TryAdd(id, full);
                return FromLibrary(fullOf.Keys, EnergyDetector.TryGetCachedAt, id => BPMDetector.TryGetCachedBpmAt(fullOf[id]));
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Energy: library not read for this import, so no tags this batch: {Error}", ex.Message);
                return new EnergyImportContext { _broken = true };
            }
        }

        private bool _broken;

        public void Add(Option option, string id, EnergyCached result, int? bpm)
        {
            _cached[id] = result;
            _bpm[id] = bpm;
            _failed.Remove(id);
            _added.Add((option, id));
        }

        public void Failed(Option option, string id)
        {
            if (!_cached.ContainsKey(id)) _cached[id] = EnergyCached.NotCached;
            if (!_cached[id].IsDone) _failed.Add(id);
        }

        public EnergyLibraryState State() =>
            EnergyLibrary.Build(_cached.Keys, id => _cached[id], id => _bpm.TryGetValue(id, out var b) ? b : null, _failed);

        /// <summary>Adds a tag to each imported song that has none; returns how many names changed.</summary>
        public int ApplyTags(OptionStatsNaming.Parts parts)
        {
            if (_broken || _added.Count == 0 || !parts.Energy) return 0;
            var state = State();
            if (!state.CanTag) return 0;
            int n = 0;
            foreach (var (option, id) in _added)
                if (OptionStatsNaming.AddEnergyIfMissing(option, state.ScoreOf(id), parts)) n++;
            return n;
        }
    }
}
