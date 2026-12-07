using System;
using Windows.System;

namespace Pickles_Playlist_Editor
{
    internal enum ThumbPick { Lower, Upper, Undecided }

    /// <summary>Pure maths for the two-thumb range slider.</summary>
    internal static class RangeSliderMath
    {
        internal static double OffsetOf(int value, int min, int max, double trackPx)
        {
            if (trackPx <= 0 || max <= min) return 0;
            return (Math.Clamp(value, min, max) - min) * trackPx / (max - min);
        }

        internal static int ValueAt(double offsetPx, int min, int max, double trackPx)
        {
            if (trackPx <= 0 || max <= min) return min;
            return Math.Clamp((int)Math.Round(min + offsetPx / trackPx * (max - min)), min, max);
        }

        /// <summary>The thumb a press moves: the nearer one; coincident thumbs at an end give the one that can move.</summary>
        internal static ThumbPick PickThumb(double pointerValue, int lower, int upper, int min, int max)
        {
            double toLower = Math.Abs(pointerValue - lower), toUpper = Math.Abs(pointerValue - upper);
            if (toLower < toUpper) return ThumbPick.Lower;
            if (toUpper < toLower) return ThumbPick.Upper;
            if (upper >= max) return ThumbPick.Lower;
            if (lower <= min) return ThumbPick.Upper;
            if (pointerValue < lower) return ThumbPick.Lower;
            if (pointerValue > upper) return ThumbPick.Upper;
            return ThumbPick.Undecided;
        }

        internal static ThumbPick ResolveByDirection(double deltaPx)
            => deltaPx < 0 ? ThumbPick.Lower : deltaPx > 0 ? ThumbPick.Upper : ThumbPick.Undecided;

        /// <summary>Which thumb draws on top, so coincident thumbs at an end can still be grabbed.</summary>
        internal static ThumbPick TopThumb(int lower, int upper, int min, int max)
            => upper >= max ? ThumbPick.Lower : ThumbPick.Upper; // at the floor, or mid-range, max is on top

        /// <summary>The value a key moves a thumb to, clamped to its bounds; null for keys it ignores.</summary>
        internal static int? KeyTarget(VirtualKey key, int value, int lowBound, int highBound)
        {
            int? target = key switch
            {
                VirtualKey.Left or VirtualKey.Down => value - 1,
                VirtualKey.Right or VirtualKey.Up => value + 1,
                VirtualKey.PageDown => value - 10,
                VirtualKey.PageUp => value + 10,
                VirtualKey.Home => lowBound,
                VirtualKey.End => highBound,
                _ => null,
            };
            return target is int t ? Math.Clamp(t, lowBound, highBound) : null;
        }
    }
}
