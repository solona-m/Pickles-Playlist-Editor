using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    internal enum KeyRelation { Unknown, Compatible, Clash }

    /// <summary>What Auto knows about one handover before analysis: cached keys and tempos, pane options, the pair's flavour.</summary>
    internal readonly record struct AutoContext(KeyRelation Key, bool WideTempo, bool DrumsFirst, bool BassSwap, int Flavour);

    /// <summary>
    /// The DJ rules behind Auto: bass swaps on the halfway line, drums lead at ¼ with Drums first, vocals never fade,
    /// nothing echoes on a key clash, and a wide tempo gap echoes the vocals and melody out. Flavour varies the rest per pair.
    /// </summary>
    internal static class StemAuto
    {
        internal const double WideTempoDiff = 0.08;

        /// <summary>The one builder for the UI and the job; a is the outgoing song's cached stats.</summary>
        public static AutoContext For(BlendSource from, BlendSource to, (int? Bpm, string? Camelot) a,
            (int? Bpm, string? Camelot) b, BlendOptions o)
            => new(Keys(a.Camelot, b.Camelot), Wide(a.Bpm, b.Bpm), o.DrumsFirst, o.BassSwap, Flavour(BlendJob.PairKey(from, to)));

        /// <summary>The planner's clash rule; a missing code is Unknown.</summary>
        public static KeyRelation Keys(string? camelotFrom, string? camelotTo)
        {
            if (camelotFrom == null || camelotTo == null) return KeyRelation.Unknown;
            return Camelot.Compatible(camelotFrom).Contains(camelotTo) ? KeyRelation.Compatible : KeyRelation.Clash;
        }

        public static bool Wide(int? bpmFrom, int? bpmTo)
        {
            if (bpmFrom is not > 0 || bpmTo is not > 0) return false;
            return Math.Abs(BlendPlanner.FoldTempo(bpmFrom.Value, bpmTo.Value).Ratio - 1) > WideTempoDiff + 1e-9;
        }

        public static int Flavour((string From, string To) pair)
            => (int)(Fnv1a((ModPath.Key(pair.From) + "\n" + ModPath.Key(pair.To)).ToUpperInvariant()) >> 31);

        /// <summary>FNV-1a 32 over UTF-16 code units (the byte form for ASCII); stable across processes.</summary>
        internal static uint Fnv1a(string s)
        {
            uint h = 0x811C9DC5;
            foreach (char ch in s) { h ^= ch; h *= 0x01000193; }
            return h;
        }

        /// <summary>Four concrete moves; never Auto. Clash is checked first, then a wide tempo gap, then the flavour.</summary>
        public static StemMoves Pick(AutoContext c)
        {
            bool clash = c.Key == KeyRelation.Clash, wide = !clash && c.WideTempo;
            var drums = c.DrumsFirst ? StemMove.CutAtQuarter : StemMove.Fade;
            var bass = c.BassSwap ? StemMove.CutAtHalf : StemMove.Fade;
            var vocals = clash ? StemMove.CutAtHalf
                : wide ? StemMove.EchoAtHalf
                : c.Flavour == 0 ? StemMove.CutAtHalf : StemMove.EchoAtThreeQuarters;
            var other = clash ? StemMove.CutAtHalf
                : wide ? StemMove.EchoAtHalf
                : c.Flavour == 0 ? StemMove.Fade : StemMove.CutAtThreeQuarters;
            return new StemMoves(drums, bass, vocals, other);
        }
    }
}
