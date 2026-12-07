using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// Lookahead peak limiter, unity gain below the ceiling. Output lags input by <see cref="LatencyFrames"/>:
    /// the gain is the box-averaged forward minimum of the needed gain, so it is at or under it at every peak.
    /// </summary>
    internal sealed class PeakLimiter
    {
        private readonly float _ceiling;
        private readonly int _l;
        private readonly double _release;
        private readonly float[] _delay;      // stereo frames, ring of L
        private readonly double[] _need;      // needed gain per frame, ring of L
        private readonly double[] _min;       // forward minima, ring of L (for the box average)
        private readonly LinkedList<(long Index, double Value)> _deque = new();
        private long _n;
        private double _boxSum, _gain = 1;

        public PeakLimiter(int rate, float ceilingDb = -1f, double lookaheadMs = 5, double releaseMs = 200)
        {
            _ceiling = (float)Math.Pow(10, ceilingDb / 20);
            _l = Math.Max(1, (int)(rate * lookaheadMs / 1000));
            _release = 1 - Math.Exp(-1.0 / (rate * releaseMs / 1000));
            _delay = new float[_l * 2];
            _need = new double[_l];
            _min = new double[_l];
            Array.Fill(_min, 1.0);
            Array.Fill(_need, 1.0);
            _boxSum = _l;
        }

        public int LatencyFrames => _l;

        public float Ceiling => _ceiling;

        /// <summary>In place: each output frame is the input from LatencyFrames earlier, limited.</summary>
        public void Process(Span<float> stereo)
        {
            for (int i = 0; i + 1 < stereo.Length; i += 2)
            {
                float l = stereo[i], r = stereo[i + 1];
                float peak = Math.Max(Math.Abs(l), Math.Abs(r));
                double need = peak > _ceiling ? _ceiling / peak : 1.0;

                // Minimum over the last L+1 needs: every box term then covers the delayed output frame.
                while (_deque.Count > 0 && _deque.Last!.Value.Value >= need) _deque.RemoveLast();
                _deque.AddLast((_n, need));
                while (_deque.First!.Value.Index < _n - _l) _deque.RemoveFirst();
                double m = _deque.First.Value.Value;

                int slot = (int)(_n % _l);
                _boxSum += m - _min[slot];
                _min[slot] = m;
                double s = Math.Min(1.0, _boxSum / _l);

                if (s < _gain) _gain = s;
                else
                {
                    _gain += (s - _gain) * _release;
                    if (1.0 - _gain < 1e-6 && s >= 1.0) _gain = 1.0;
                }

                float dl = _delay[slot * 2], dr = _delay[slot * 2 + 1];
                _delay[slot * 2] = l;
                _delay[slot * 2 + 1] = r;
                if (_gain >= 1.0) { stereo[i] = dl; stereo[i + 1] = dr; }
                else
                {
                    stereo[i] = Math.Clamp((float)(dl * _gain), -_ceiling, _ceiling);
                    stereo[i + 1] = Math.Clamp((float)(dr * _gain), -_ceiling, _ceiling);
                }
                _n++;
            }
        }
    }
}
