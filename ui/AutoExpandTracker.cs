using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor
{
    /// <summary>Playlists a search opened by itself, so an Add-to-blend filter without expand can close just those.</summary>
    internal sealed class AutoExpandTracker
    {
        private readonly HashSet<string> _opened = new(StringComparer.Ordinal);

        internal IReadOnlyCollection<string> Names => _opened;

        /// <summary>A filter opened this playlist from closed.</summary>
        internal void Opened(string name) => _opened.Add(name);

        /// <summary>The user owns it now (collapsed it, added from it, or re-created it); a later close leaves it alone.</summary>
        internal void Release(string name) => _opened.Remove(name);

        internal void Clear() => _opened.Clear();

        /// <summary>Closes every tracked playlist in states, then forgets them.</summary>
        internal void CollapseInto(Dictionary<string, bool> states)
        {
            foreach (var name in _opened) states[name] = false;
            _opened.Clear();
        }
    }
}
