using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// A song as 4 channels for one stretcher: [full L, full R, drums L, drums R], drums scaled by <see cref="PScale"/>
    /// so the full signal drives the stretcher's splice choice. The split runs on an absolute hop grid with warm-up,
    /// so the drums for a frame never depend on where reading began. Doesn't own the inner source.
    /// </summary>
    internal sealed class PercussiveSource : IStretchSource
    {
        internal const float PScale = 1f / 256;
        private const int Hop = Hpss.Hop;

        private readonly AudioSource _inner;
        private readonly Hpss _hpss = new();
        private readonly float[] _hopIn = new float[Hop * 2];
        private readonly float[] _hopOut = new float[Hop * 2];
        private float[] _x = Array.Empty<float>();
        private float[] _p = Array.Empty<float>(); // drum frames from _pBase
        private long _pBase;
        private int _pCount;
        private long _nextPush, _nextPop;          // absolute hop indexes
        private long _expect = long.MinValue;

        public PercussiveSource(AudioSource inner) => _inner = inner;

        public int Channels => 4;
        public long Position => _inner.Position;
        public bool Ended => _inner.Ended;

        public int ReadAt(long fromFrame, Span<float> frames)
        {
            int n = frames.Length / 4;
            if (_x.Length < n * 2) _x = new float[n * 2];
            var x = _x.AsSpan(0, n * 2);
            int real = _inner.ReadAt(fromFrame, x);

            if (fromFrame != _expect) Restart(fromFrame);
            _expect = fromFrame + n;
            Drop(fromFrame);
            while (_pBase + _pCount < fromFrame + n) Step(fromFrame);

            for (int i = 0; i < n; i++)
            {
                long f = fromFrame + i;
                frames[i * 4] = x[i * 2];
                frames[i * 4 + 1] = x[i * 2 + 1];
                bool outside = f < 0 || (_inner.Ended && f >= _inner.Position);
                int pi = (int)(f - _pBase);
                frames[i * 4 + 2] = outside ? 0f : _p[pi * 2] * PScale;
                frames[i * 4 + 3] = outside ? 0f : _p[pi * 2 + 1] * PScale;
            }
            return real;
        }

        private void Restart(long fromFrame)
        {
            _hpss.Reset();
            _nextPush = _nextPop = Math.DivRem(fromFrame - Hpss.WarmupFrames, Hop, out long rem) - (rem < 0 ? 1 : 0);
            _pCount = 0;
            _pBase = _nextPop * Hop;
        }

        // Pushes one hop; keeps the popped drum hop's frames at or after fromFrame.
        private void Step(long fromFrame)
        {
            _inner.ReadAt(_nextPush * Hop, _hopIn);
            _hpss.Push(_hopIn);
            _nextPush++;
            if (!_hpss.TryPop(_hopOut)) return;
            long start = _nextPop * Hop;
            _nextPop++;
            if (_pCount == 0) _pBase = start;
            if (_p.Length < (_pCount + Hop) * 2) Array.Resize(ref _p, (_pCount + Hop) * 2 + Hop * 4);
            _hopOut.AsSpan().CopyTo(_p.AsSpan(_pCount * 2));
            _pCount += Hop;
            Drop(fromFrame);
        }

        private void Drop(long fromFrame)
        {
            int drop = (int)Math.Clamp(fromFrame - _pBase, 0, _pCount);
            if (drop == 0) return;
            _p.AsSpan(drop * 2, (_pCount - drop) * 2).CopyTo(_p);
            _pCount -= drop;
            _pBase += drop;
        }
    }
}
