using System;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Separates a span of a source into a <see cref="StemFile"/>.</summary>
    internal interface IStemSeparator : IDisposable
    {
        /// <summary>Model runs needed for a span of <paramref name="frames"/> plan-rate frames.</summary>
        int Segments(long frames, int planRate);

        void Separate(string sourcePath, int planRate, long from, long to, string outFile, Action<int> segmentDone, CancellationToken ct);
    }

    /// <summary>Time left from the segments done so far; null until the first one.</summary>
    internal static class StemEta
    {
        public static TimeSpan? Remaining(int done, int total, TimeSpan elapsed) =>
            done <= 0 ? null : TimeSpan.FromTicks(elapsed.Ticks / done * Math.Max(0, total - done));
    }
}
