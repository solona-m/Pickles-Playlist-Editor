using System;

namespace Pickles_Playlist_Editor
{
    internal enum PanelCloseDecision { Stay, Close, Defer }

    internal static class SearchFocus
    {
        /// <summary>True when <paramref name="node"/> is <paramref name="container"/> or sits inside it.</summary>
        internal static bool IsWithin<T>(T? node, T container, Func<T, T?> parent) where T : class
        {
            for (var n = node; n != null; n = parent(n))
                if (ReferenceEquals(n, container)) return true;
            return false;
        }

        /// <summary>Visual parent, else logical parent: popup content chains back through its Popup.</summary>
        internal static Func<T, T?> WithLogicalFallback<T>(Func<T, T?> visual, Func<T, T?> logical) where T : class
            => d => visual(d) ?? logical(d);

        /// <summary>Whether focus landing somewhere closes the filter panel. A pointer close waits for the release; a keyboard one never does.</summary>
        internal static PanelCloseDecision Decide(bool hasFocus, bool insideArea, bool insidePopup, bool pointerDown, bool keyboardFocus)
        {
            if (!hasFocus || insideArea || insidePopup) return PanelCloseDecision.Stay;
            return pointerDown && !keyboardFocus ? PanelCloseDecision.Defer : PanelCloseDecision.Close;
        }
    }
}
