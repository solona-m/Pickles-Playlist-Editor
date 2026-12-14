using PersistentCollection;
using Pickles_Playlist_Editor.Tools;
using System;
using System.IO;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>Energy features per SCD, cached in Documents (normalised keys, written only through StatsCacheWrites).</summary>
    internal static class EnergyDetector
    {
        // Opened on first use, so the pure helpers below never touch the user's Documents.
        private static readonly Lazy<PersistentDictionary<string, string>?> s_lazy = new(() =>
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Pickles Playlist Editor");
            try { Directory.CreateDirectory(dir); } catch { }
            return EnergyCacheFile.OpenOrRecreate(Path.Combine(dir, "energy_cache.dat"));
        });

        private static PersistentDictionary<string, string>? s_cache => s_lazy.Value;

        /// <summary>Cached result if done; otherwise analyses, checks the token, then stores. Failures throw and store nothing.</summary>
        internal static EnergyCached GetOrAnalyse(string key, Func<string, EnergyCached> lookup, Func<EnergyFeatures?> analyse,
            Action<string, string> store, CancellationToken ct)
        {
            var cached = lookup(key);
            if (cached.IsDone) return cached;
            var result = analyse();
            ct.ThrowIfCancellationRequested(); // a timed-out or closing run must not store what it read
            store(key, result is { } f ? f.Format() : EnergyFeatures.SilentText);
            return EnergyCached.Of(result);
        }

        private static string FullPath(string rel) => Path.Combine(Settings.PenumbraLocation, Settings.ModName, rel);

        /// <summary>Measures a song (rel to the mod) unless cached. OCE is rethrown; other failures give NotCached.</summary>
        internal static EnergyCached GetFromSCD(string rel, CancellationToken ct)
        {
            string path;
            try { path = FullPath(rel); }
            catch { return EnergyCached.NotCached; }
            try
            {
                return GetOrAnalyse(AiScoreCache.Key(path), Lookup,
                    () => ScdOggExtractor.WithExtractedOgg(path, p => EnergyOggAnalysis.Analyze(p, ct)),
                    (k, v) => StatsCacheWrites.Write(() => { if (s_cache is { } energyCache) energyCache[k] = v; }), ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // The file name and error type only: the message can hold the full path, and so the Windows user name.
                Logger.LogWarn("Energy analysis failed for {File}: {Error}", Path.GetFileName(rel), ex.GetType().Name);
                return EnergyCached.NotCached;
            }
        }

        private static EnergyCached Lookup(string key)
        {
            try { return s_cache is { } c && c.TryGetValue(key, out var v) ? EnergyFeatures.Parse(v) : EnergyCached.NotCached; }
            catch { return EnergyCached.NotCached; }
        }

        internal static EnergyCached TryGetCached(string rel)
        {
            try { return TryGetCachedAt(FullPath(rel)); }
            catch { return EnergyCached.NotCached; }
        }

        /// <summary>Cache-only, by full path: no Settings reads, for per-song loops.</summary>
        internal static EnergyCached TryGetCachedAt(string fullPath) => Lookup(AiScoreCache.Key(fullPath));

        /// <summary>Moves an entry between normalised keys; a move to the same key changes nothing.</summary>
        internal static bool Move(string oldFull, string newFull, Func<string, string?> get, Action<string, string> set, Action<string> remove)
        {
            string from = AiScoreCache.Key(oldFull), to = AiScoreCache.Key(newFull);
            if (from == to) return false;
            if (get(from) is not { } v) return false;
            set(to, v);
            remove(from);
            return true;
        }

        internal static void UpdateCacheForSCD(string oldFullPath, string newFullPath)
        {
            if (s_cache is not { } energyCache) return;
            try { StatsCacheWrites.Write(() => Move(oldFullPath, newFullPath, k => energyCache.TryGetValue(k, out var v) ? v : null, (k, v) => energyCache[k] = v, k => energyCache.Remove(k))); }
            catch { } // a lost entry is only a re-analysis
        }

        /// <summary>Copies the energy to a copied file; a source with no entry clears the destination's.</summary>
        internal static void CopyCacheForSCD(string fromFullPath, string toFullPath)
        {
            if (s_cache is not { } energyCache) return;
            string from = AiScoreCache.Key(fromFullPath), to = AiScoreCache.Key(toFullPath);
            if (from == to) return;
            try
            {
                StatsCacheWrites.Write(() =>
                {
                    if (energyCache.TryGetValue(from, out var v)) energyCache[to] = v;
                    else energyCache.Remove(to);
                });
            }
            catch { } // a lost entry is only a re-analysis
        }

        /// <summary>The audio at this path changed or is gone: measure it again next time.</summary>
        internal static void Forget(string fullPath)
        {
            if (s_cache is not { } energyCache) return;
            try { string key = AiScoreCache.Key(fullPath); StatsCacheWrites.Write(() => energyCache.Remove(key)); }
            catch { }
        }
    }
}
