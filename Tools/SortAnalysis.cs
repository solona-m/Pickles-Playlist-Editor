using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    internal enum SortStat { Bpm, Key }

    /// <summary>What a BPM or key sort must analyse first, off the UI thread, so the sort itself reads only the caches.</summary>
    internal static class SortAnalysis
    {
        // The wait is modal and Cancel lets the current song finish, so a hang is cut short and ends the run.
        public static StatsDetectLimits Limits { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), 1);

        public static bool IsCached(SortStat stat, string rel) => stat == SortStat.Bpm
            ? BPMDetector.TryGetCachedBpm(rel).HasValue
            : KeyDetector.TryGetCachedKey(rel) != null; // "" = analysed, no key

        /// <summary>Analyses only the stat the sort needs; false when nothing was cached (unreadable audio).</summary>
        public static bool Analyse(SortStat stat, string rel)
        {
            if (stat == SortStat.Bpm) BPMDetector.GetBPMFromSCD(rel);
            else KeyDetector.GetKeyFromSCD(rel);
            return IsCached(stat, rel);
        }

        /// <summary>The user is waiting, so the loop's background mode is left for the detection.</summary>
        public static Func<string, bool> ForegroundPriority(Func<string, bool> detect) =>
            rel => { using (ThreadPriorityScope.SuspendBackground()) return detect(rel); };

        public static Func<string, bool> Detector(SortStat stat) => ForegroundPriority(rel => Analyse(stat, rel));

        /// <summary>Distinct exact rels in first-seen order, skipping the pinned "Off", empty rels and those <paramref name="skip"/> accepts.</summary>
        public static List<string> UncachedRels(IEnumerable<Playlist> playlists, Func<Option, string> relOf, Func<string, bool> skip)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var pl in playlists)
            {
                foreach (var o in pl?.Options == null ? new List<Option>() : Playlist.SplitOff(pl.Options).songs)
                {
                    if (o?.Name == null) continue;
                    string rel = relOf(o);
                    if (string.IsNullOrEmpty(rel) || !seen.Add(rel)) continue;
                    if (!skip(rel)) result.Add(rel);
                }
            }
            return result;
        }

        /// <summary>The songs that were tried and failed: drops the tail a timeout stop left unattempted.</summary>
        public static List<string> TriedFailures(IReadOnlyList<string> failed, int skipped) =>
            failed.Take(Math.Max(0, failed.Count - Math.Max(0, skipped))).ToList();
    }

    /// <summary>Rels a sort couldn't read or that timed out this session; later sorts skip them. UI thread only.</summary>
    internal sealed class SortFailureMemory
    {
        private string? _modKey;
        private readonly HashSet<(SortStat, string)> _rels = new();

        private void Scope(string modKey)
        {
            if (string.Equals(_modKey, modKey, StringComparison.Ordinal)) return;
            _modKey = modKey;
            _rels.Clear(); // rels are mod-relative
        }

        public bool Contains(string modKey, SortStat stat, string rel)
        {
            Scope(modKey);
            return _rels.Contains((stat, rel));
        }

        /// <returns>The rels not already remembered.</returns>
        public IReadOnlyList<string> Remember(string modKey, SortStat stat, IEnumerable<string> rels)
        {
            Scope(modKey);
            return rels.Where(r => _rels.Add((stat, r))).ToList();
        }
    }
}
