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
        private readonly long[] _dqIndex;     // monotonic deque of (index, need) for the sliding minimum, as a ring
        private readonly double[] _dqValue;
        private int _dqHead, _dqCount;
        private long _n;
        private double _boxSum, _gain = 1;

        public PeakLimiter(int rate, float ceilingDb = -1f, double lookaheadMs = 5, double releaseMs = 60)
        {
            _ceiling = (float)Math.Pow(10, ceilingDb / 20);
            _l = Math.Max(1, (int)(rate * lookaheadMs / 1000));
            _release = 1 - Math.Exp(-1.0 / (rate * releaseMs / 1000));
            _delay = new float[_l * 2];
            _need = new double[_l];
            _min = new double[_l];
            Array.Fill(_min, 1.0);
            _dqIndex = new long[_l + 2];
            _dqValue = new double[_l + 2];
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
                int cap = _dqIndex.Length;
                while (_dqCount > 0 && _dqValue[(_dqHead + _dqCount - 1) % cap] >= need) _dqCount--;
                int tail = (_dqHead + _dqCount) % cap;
                _dqIndex[tail] = _n; _dqValue[tail] = need; _dqCount++;
                while (_dqIndex[_dqHead] < _n - _l) { _dqHead = (_dqHead + 1) % cap; _dqCount--; }
                double m = _dqValue[_dqHead];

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
