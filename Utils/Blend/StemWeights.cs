using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>One song's gains for drums, bass, vocals and everything else ("other", the residual).</summary>
    internal readonly record struct StemGains(float D, float B, float V, float O)
    {
        public bool Uniform => D == O && B == O && V == O;
    }

    /// <summary>
    /// The stems schedule of a beat-matched transition. Drums first: B's drums come in under A, A's drums leave across
    /// the swap beat as B's rest enters, A's rest is gone by 3/4. Classic: equal-power fades. Either way the basslines
    /// swap on the bass beat, A's vocals leave by the swap (or bass, or middle) beat and B's enter at 3/4, so two vocals
    /// never overlap. At frame 0 A is all 1 and B all 0; at the end A is all 0 and B all 1.
    /// A non-Auto <see cref="TransitionPlan.Moves"/> stem replaces its curve with an equal-power fade or a bar-line cut.
    /// </summary>
    internal sealed class StemWeights
    {
        private readonly long _end, _s0, _s1, _q, _b0, _b1, _vA0, _vA1, _vB0, _vB1;
        private readonly bool _drumsFirst, _bassSwap;
        private readonly StemMoves _moves;
        private readonly (long Lo, long Hi)[] _cuts = new (long, long)[4];

        internal const int CutRampDivisor = 64;

        /// <summary>Echo stems and their cut beats; their gains are the cut's, the renderer adds the tail.</summary>
        public IReadOnlyList<(Stem Stem, int Beat)> Echoes { get; } = Array.Empty<(Stem, int)>();

        /// <summary>A cut's or echo's beat on the transition grid (a bar line in [0, bars·4]); -1 for Auto and Fade.</summary>
        internal static int CutBeat(StemMove m, int bars)
        {
            int p = StemMoveInfo.Point(m);
            if (p < 0) return -1;
            double f = p / 4.0;
            return Math.Clamp(4 * (int)Math.Round(bars * f, MidpointRounding.AwayFromZero), 0, Math.Max(0, bars * 4));
        }

        public StemWeights(TransitionPlan t)
        {
            var off = t.BeatOutOffsets;
            int n = t.Bars * 4;
            long At(int k) => off[Math.Clamp(k, 0, n)];
            _end = t.OutFrames;
            _q = At(n * 3 / 4);
            _drumsFirst = t.DrumSwapBeat is int;
            if (t.DrumSwapBeat is int sw) { _s0 = At(sw); _s1 = At(sw + 1); }
            _bassSwap = t.BassSwapBeat is int;
            if (t.BassSwapBeat is int bs) { _b0 = At(bs); _b1 = At(bs + 1); }
            int va = Math.Min(t.DrumSwapBeat ?? t.BassSwapBeat ?? n / 2, n * 3 / 4);
            _vA0 = At(va - 4);
            _vA1 = At(va);
            _vB0 = _q;
            _vB1 = At(n * 3 / 4 + 4);
            _moves = t.Rendered; // Auto stems take the job's pick; an unresolved plan keeps the curves below
            foreach (var (stem, move) in _moves.Custom)
            {
                int c = CutBeat(move, t.Bars);
                if (c < 0) continue;
                // the de-click ramp ends on the bar line, 1/64 of the beat it lands in
                long beat = c < n ? At(c + 1) - At(c) : At(n) - At(n - 1);
                long r = Math.Max(1, beat / CutRampDivisor);
                long hi = Math.Clamp(At(c), Math.Min(r, _end), _end);
                _cuts[(int)stem] = (Math.Max(0, hi - r), hi);
            }
            var echoes = _moves.Custom.Where(c => StemMoveInfo.Kind(c.Move) == StemMoveKind.Echo).Select(c => (c.Stem, CutBeat(c.Move, t.Bars))).ToList();
            if (echoes.Count > 0) Echoes = echoes;
        }

        public (StemGains A, StemGains B) At(long i)
        {
            var (a, b) = Auto(i);
            return _moves.IsAuto ? (a, b) : ApplyMoves(i, a, b);
        }

        private (StemGains A, StemGains B) ApplyMoves(long i, StemGains a, StemGains b)
        {
            foreach (var (stem, move) in _moves.Custom)
            {
                float ga, gb;
                if (move == StemMove.Fade)
                {
                    // the classic expressions, so an all-Fade transition stays Uniform
                    double x = _end > 0 ? i / (double)_end : 1;
                    ga = x >= 1 ? 0f : (float)Math.Cos(Math.PI / 2 * x);
                    gb = x >= 1 ? 1f : (float)Math.Sin(Math.PI / 2 * x);
                }
                else
                {
                    var (lo, hi) = _cuts[(int)stem];
                    ga = Down(i, lo, hi);
                    gb = Up(i, lo, hi);
                }
                a = Set(a, stem, ga);
                b = Set(b, stem, gb);
            }
            return (a, b);
        }

        private static StemGains Set(StemGains g, Stem s, float v) => s switch
        {
            Stem.Drums => g with { D = v },
            Stem.Bass => g with { B = v },
            Stem.Vocals => g with { V = v },
            _ => g with { O = v },
        };

        private (StemGains A, StemGains B) Auto(long i)
        {
            if (_drumsFirst)
            {
                float ad = Down(i, _s0, _s1), bd = i < _s0 ? (float)Math.Sin(Math.PI / 2 * i / _s0) : 1f;
                float ao = Down(i, _s0, _q), bo = Up(i, _s0, _s1);
                float ab = _bassSwap ? Down(i, _b0, _b1) : ao, bb = _bassSwap ? Up(i, _b0, _b1) : bo;
                return (new StemGains(ad, ab, Down(i, _vA0, _vA1), ao), new StemGains(bd, bb, Up(i, _vB0, _vB1), bo));
            }
            double x = _end > 0 ? i / (double)_end : 1;
            float a = x >= 1 ? 0f : (float)Math.Cos(Math.PI / 2 * x), b = x >= 1 ? 1f : (float)Math.Sin(Math.PI / 2 * x);
            return (new StemGains(a, _bassSwap ? a * Down(i, _b0, _b1) : a, a * Down(i, _vA0, _vA1), a),
                new StemGains(b, _bassSwap ? b * Up(i, _b0, _b1) : b, b * Up(i, _vB0, _vB1), b));
        }

        // 1 before lo, quarter-cosine to 0 at hi, 0 after; Up is its quarter-sine mirror.
        private static float Down(long i, long lo, long hi) =>
            i < lo ? 1f : i >= hi ? 0f : (float)Math.Cos(Math.PI / 2 * (i - lo) / (hi - lo));

        private static float Up(long i, long lo, long hi) =>
            i < lo ? 0f : i >= hi ? 1f : (float)Math.Sin(Math.PI / 2 * (i - lo) / (hi - lo));
    }
}
