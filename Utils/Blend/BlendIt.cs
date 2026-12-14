using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>"Blend it": a playlist's songs in consecutive groups, one mix per group.</summary>
    internal static class BlendIt
    {
        internal const int DefaultGroupSize = 3, MinGroupSize = 2, MaxGroupSize = 10;

        /// <summary>Consecutive groups of size, in order. A lone leftover song joins the last group; fewer than 2 songs make no group.</summary>
        public static IReadOnlyList<IReadOnlyList<T>> Groups<T>(IReadOnlyList<T> songs, int size)
        {
            size = Math.Clamp(size, MinGroupSize, MaxGroupSize);
            var groups = new List<List<T>>();
            if (songs.Count < 2) return groups;
            for (int i = 0; i < songs.Count; i += size) groups.Add(songs.Skip(i).Take(size).ToList());
            if (groups.Count > 1 && groups[^1].Count == 1)
            {
                groups[^2].Add(groups[^1][0]);
                groups.RemoveAt(groups.Count - 1);
            }
            return groups;
        }

        public static int MixCount(int songs, int size) => Groups(Enumerable.Range(0, songs).ToList(), size).Count;

        /// <summary>The first max chars, never splitting a surrogate pair.</summary>
        internal static string Cut(string s, int max)
        {
            if (s.Length <= max) return s;
            int cut = char.IsHighSurrogate(s[max - 1]) ? max - 1 : max;
            return s[..cut].TrimEnd();
        }

        /// <summary>"&lt;source&gt; Blends", then " 2", " 3"… while taken (case-insensitive).</summary>
        public static string TargetName(string source, IEnumerable<string> taken)
        {
            var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            string stem = Cut(source, BlendPreview.MaxNameLength - 11); // room for " Blends 999"
            string name = $"{stem} Blends";
            if (!set.Contains(name)) return name;
            for (int i = 2; ; i++)
                if (!set.Contains($"{name} {i}")) return $"{name} {i}";
        }

        /// <summary>The group's mix name, unique against the target's songs and the names this run already used.</summary>
        public static string NextMixName(IReadOnlyList<string> songNames, IEnumerable<string> taken) => BlendPreview.DefaultName(songNames, taken);
    }

    internal sealed record BlendItGroupResult(int Index, IReadOnlyList<BlendSource> Songs, string? SavedName, Exception? Error);

    /// <summary>Cancelled: by Cancel or close. Stopped: a failure every later group would hit too.</summary>
    internal sealed record BlendItResult(IReadOnlyList<BlendItGroupResult> Groups, bool Cancelled, bool Stopped)
    {
        public int Saved => Groups.Count(g => g.SavedName != null);
    }

    internal static class BlendItRunner
    {
        /// <summary>
        /// One blendAndSave per group, in order (it returns the saved name). A failed group is recorded and the run goes on,
        /// except a cancel or a failure in StopsRun. preCheck may fail a group before any work.
        /// </summary>
        public static async Task<BlendItResult> RunAsync(IReadOnlyList<IReadOnlyList<BlendSource>> groups,
            Func<int, IReadOnlyList<BlendSource>, CancellationToken, Task<string>> blendAndSave, CancellationToken ct,
            Func<IReadOnlyList<BlendSource>, Exception?>? preCheck = null)
        {
            var results = new List<BlendItGroupResult>();
            for (int i = 0; i < groups.Count; i++)
            {
                if (ct.IsCancellationRequested) return new BlendItResult(results, true, false);
                try
                {
                    if (preCheck?.Invoke(groups[i]) is { } early) { results.Add(new(i, groups[i], null, early)); continue; }
                    string name = await blendAndSave(i, groups[i], ct);
                    results.Add(new(i, groups[i], name, null));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new BlendItResult(results, true, false); }
                catch (Exception ex)
                {
                    results.Add(new(i, groups[i], null, ex));
                    if (StopsRun(ex)) return new BlendItResult(results, false, true);
                }
            }
            return new BlendItResult(results, false, false);
        }

        public static bool StopsRun(Exception ex) => ex is BlendNoDiskSpaceException or PenumbraMetaException or PlaylistSaveException;
    }
}
