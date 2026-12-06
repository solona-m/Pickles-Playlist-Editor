using System;

namespace Pickles_Playlist_Editor
{
    internal static class SearchFocus
    {
        /// <summary>True when <paramref name="node"/> is <paramref name="container"/> or sits inside it.</summary>
        internal static bool IsWithin<T>(T? node, T container, Func<T, T?> parent) where T : class
        {
            for (var n = node; n != null; n = parent(n))
                if (ReferenceEquals(n, container)) return true;
            return false;
        }
    }
}
