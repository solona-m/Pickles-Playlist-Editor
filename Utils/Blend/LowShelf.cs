using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// RBJ low shelf (S = 1) for the bass swap. Direct Form I, so coefficient changes keep the state;
    /// coefficients follow a linear dB ramp, recomputed every 32 frames. Settled at 0 dB it bypasses exactly.
    /// </summary>
    internal sealed class LowShelf
    {
        private const int UpdateFrames = 32;
        private readonly int _rate;
        private readonly double _cos, _sin;
        private readonly int _settleFrames;
        private double b0 = 1, b1, b2, a1, a2;
        private readonly double[] _x1 = new double[2], _x2 = new double[2], _y1 = new double[2], _y2 = new double[2];
        private double _db, _targetDb, _stepDb;
        private int _rampLeft, _sinceUpdate, _settledFor;

        public LowShelf(int rate, float fc = 200f)
        {
            _rate = rate;
            double w0 = 2 * Math.PI * fc / rate;
            _cos = Math.Cos(w0);
            _sin = Math.Sin(w0);
            _settleFrames = rate / 20;
            IsBypassed = true;
        }

        internal bool IsBypassed { get; private set; }

        internal double GainDb => _db;

        /// <summary>Moves the shelf gain linearly to <paramref name="db"/> over <paramref name="frames"/> frames (0 = at once).</summary>
        public void RampTo(float db, int frames)
        {
            _targetDb = db;
            if (frames <= 0) { _db = db; _rampLeft = 0; Design(_db); }
            else { _rampLeft = frames; _stepDb = (db - _db) / frames; }
            if (IsBypassed && (_db != 0 || _rampLeft > 0))
            {
                // Equal x and y histories keep the first filtered output continuous with the bypassed one.
                for (int c = 0; c < 2; c++) { _y1[c] = _x1[c]; _y2[c] = _x2[c]; }
                IsBypassed = false;
                Design(_db);
            }
            _settledFor = 0;
            _sinceUpdate = 0;
        }

        public void Process(Span<float> stereo)
        {
            for (int i = 0; i + 1 < stereo.Length; i += 2)
            {
                if (IsBypassed)
                {
                    for (int c = 0; c < 2; c++) { _x2[c] = _x1[c]; _x1[c] = stereo[i + c]; }
                    continue;
                }
                if (_rampLeft > 0)
                {
                    _db += _stepDb;
                    if (--_rampLeft == 0) _db = _targetDb;
                    if (++_sinceUpdate >= UpdateFrames || _rampLeft == 0) { _sinceUpdate = 0; Design(_db); }
                }
                for (int c = 0; c < 2; c++)
                {
                    double x = stereo[i + c];
                    double y = b0 * x + b1 * _x1[c] + b2 * _x2[c] - a1 * _y1[c] - a2 * _y2[c];
                    _x2[c] = _x1[c]; _x1[c] = x; _y2[c] = _y1[c]; _y1[c] = y;
                    stereo[i + c] = (float)y;
                }
                if (_rampLeft == 0 && _db == 0 && ++_settledFor >= _settleFrames) IsBypassed = true;
            }
        }

        private void Design(double db)
        {
            double a = Math.Pow(10, db / 40);
            double alpha = _sin / 2 * Math.Sqrt(2);
            double sa = 2 * Math.Sqrt(a) * alpha;
            double a0 = (a + 1) + (a - 1) * _cos + sa;
            b0 = a * ((a + 1) - (a - 1) * _cos + sa) / a0;
            b1 = 2 * a * ((a - 1) - (a + 1) * _cos) / a0;
            b2 = a * ((a + 1) - (a - 1) * _cos - sa) / a0;
            a1 = -2 * ((a - 1) + (a + 1) * _cos) / a0;
            a2 = ((a + 1) + (a - 1) * _cos - sa) / a0;
        }
    }
}
