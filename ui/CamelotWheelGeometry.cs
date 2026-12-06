using Pickles_Playlist_Editor.Utils;
using System;

namespace Pickles_Playlist_Editor
{
    /// <summary>Pure layout for the Camelot wheel: outer ring B (major), inner ring A (minor), 12 at the top.</summary>
    internal static class CamelotWheelGeometry
    {
        internal const double Size = 180, InnerFraction = 0.36, MidFraction = 0.68;

        /// <summary>Degrees clockwise from 12 o'clock: 12 -> 0, 3 -> 90.</summary>
        internal static double CenterAngle(int number) => (number % 12) * 30.0;

        /// <summary>The code under (x, y) in a size-by-size wheel, or null off the rings.</summary>
        internal static string? HitTest(double x, double y, double size)
        {
            double r0 = size / 2, dx = x - r0, dy = y - r0;
            double r = Math.Sqrt(dx * dx + dy * dy);
            if (r > r0 || r < InnerFraction * r0) return null;

            double angle = Math.Atan2(dx, -dy) * 180 / Math.PI; // clockwise from up
            if (angle < 0) angle += 360;
            int number = (int)Math.Floor((angle + 15) / 30) % 12;
            if (number == 0) number = 12;
            return Camelot.CodeOf(number, minor: r < MidFraction * r0);
        }

        private static (double X, double Y) Polar(double size, double radius, double degrees)
        {
            double rad = degrees * Math.PI / 180, c = size / 2;
            return (c + radius * Math.Sin(rad), c - radius * Math.Cos(rad));
        }

        /// <summary>The four corners of a segment's annular sector, clockwise outer edge first.</summary>
        internal static ((double X, double Y) OuterStart, (double X, double Y) OuterEnd, (double X, double Y) InnerStart, (double X, double Y) InnerEnd)
            Segment(int number, bool minor, double size)
        {
            double r0 = size / 2, a = CenterAngle(number);
            double outer = minor ? MidFraction * r0 : r0;
            double inner = minor ? InnerFraction * r0 : MidFraction * r0;
            return (Polar(size, outer, a - 15), Polar(size, outer, a + 15), Polar(size, inner, a + 15), Polar(size, inner, a - 15));
        }

        internal static (double X, double Y) LabelPosition(int number, bool minor, double size)
        {
            double r0 = size / 2;
            double radius = minor ? (InnerFraction + MidFraction) / 2 * r0 : (MidFraction + 1) / 2 * r0;
            return Polar(size, radius, CenterAngle(number));
        }

        /// <summary>No selection: everything full. With one: selected full and stroked, the rest dimmed with light labels.</summary>
        internal static (double FillOpacity, bool DarkLabel, bool Stroke) SegmentStyle(bool anySelected, bool selected)
            => !anySelected ? (1, true, false) : selected ? (1, true, true) : (0.3, false, false);
    }
}
