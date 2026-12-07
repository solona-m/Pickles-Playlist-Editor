using SoundTouch;
using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// Pitch-preserving tempo change of one source over a span, fed ahead from a forward-only <see cref="AudioSource"/>.
    /// SoundTouch settings are fixed so its latency doesn't move with tempo; the start is compensated, and per-beat
    /// factors are nudged (at most ±0.5 %) to keep the consumed source on the plan. Pads only past the source's end.
    /// </summary>
    internal sealed class TempoStretcher
    {
        internal const int SequenceMs = 40, SeekWindowMs = 15, OverlapMs = 8;
        internal const double PrerollSec = 0.25, MaxNudge = 0.005;
        private const int FeedFrames = 1024;

        private readonly SoundTouchProcessor _st = new();
        private readonly int _rate;
        private AudioSource? _src;
        private long _cursor;              // next source frame to feed
        private float[] _queue = new float[1 << 16];
        private int _queued;               // frames received but not yet handed out
        private readonly float[] _feed = new float[FeedFrames * 2];
        private bool _flushed;
        private double _factor = 1, _offset0;

        public TempoStretcher(int rate)
        {
            _rate = rate;
            _st.Channels = 2;
            _st.SampleRate = rate;
            _st.SetSetting(SettingId.UseQuickSeek, 0);
            _st.SetSetting(SettingId.SequenceDurationMs, SequenceMs);
            _st.SetSetting(SettingId.SeekWindowDurationMs, SeekWindowMs);
            _st.SetSetting(SettingId.OverlapDurationMs, OverlapMs);
        }

        internal int PadEvents { get; private set; }
        internal int HoldEvents { get; private set; }
        internal double CurrentFactor => _factor;
        internal int GetSetting(SettingId id) => _st.GetSetting(id);

        /// <summary>Starts so that the next output frame corresponds to source frame <paramref name="srcStart"/>.</summary>
        public void Begin(AudioSource src, long srcStart, double factor)
        {
            _src = src;
            _st.Clear();
            _queued = 0;
            _flushed = false;
            _factor = factor;
            _st.Tempo = factor;
            int preroll = (int)(PrerollSec * _rate);
            _cursor = srcStart - preroll;
            // Measured: output content is time-aligned with input, so the preroll maps to preroll/factor output frames.
            int discard = (int)Math.Round(preroll / factor);
            Discard(Math.Max(0, discard));
            _offset0 = 0;
            _offset0 = EstimateSourceAtNextOutput() - srcStart;
        }

        /// <summary>
        /// Sets the factor for the coming beat, corrected toward <paramref name="plannedSrc"/> (the source frame the
        /// next output frame should map to) over <paramref name="beatSrcFrames"/>.
        /// </summary>
        public void SetBeat(double factor, double plannedSrc, double beatSrcFrames)
        {
            double error = EstimateSourceAtNextOutput() - plannedSrc;
            double nudge = beatSrcFrames > 0 ? Math.Clamp(-error / beatSrcFrames, -MaxNudge, MaxNudge) : 0;
            _factor = factor * (1 + nudge);
            _st.Tempo = _factor;
        }

        internal double DriftFrames(double plannedSrc) => EstimateSourceAtNextOutput() - plannedSrc;

        /// <summary>Exactly <c>dst.Length/2</c> frames of stretched output.</summary>
        public void Read(Span<float> dst)
        {
            int frames = dst.Length / 2;
            Fill(frames);
            int take = Math.Min(frames, _queued);
            _queue.AsSpan(0, take * 2).CopyTo(dst);
            if (take < frames)
            {
                dst.Slice(take * 2).Clear();
                PadEvents++;
            }
            Dequeue(take);
        }

        private void Discard(int frames)
        {
            while (frames > 0)
            {
                int n = Math.Min(frames, 4096);
                Fill(n);
                int take = Math.Min(n, _queued);
                Dequeue(take);
                frames -= n;
                if (take < n) break;
            }
        }

        private void Fill(int frames)
        {
            while (_queued < frames)
            {
                Receive();
                if (_queued >= frames) break;
                if (_flushed) break;
                if (_src!.Ended && _cursor >= _src.Position)
                {
                    _st.Flush();
                    _flushed = true;
                    Receive();
                    break;
                }
                _src.ReadAt(_cursor, _feed);
                _cursor += FeedFrames;
                _st.PutSamples(_feed, FeedFrames);
            }
        }

        private void Receive()
        {
            int avail = _st.AvailableSamples;
            if (avail <= 0) return;
            if ((_queued + avail) * 2 > _queue.Length)
                Array.Resize(ref _queue, Math.Max(_queue.Length * 2, (_queued + avail) * 2));
            int got = _st.ReceiveSamples(_queue.AsSpan(_queued * 2, avail * 2), avail);
            _queued += got;
        }

        private void Dequeue(int frames)
        {
            if (frames <= 0) return;
            _queue.AsSpan(frames * 2, (_queued - frames) * 2).CopyTo(_queue);
            _queued -= frames;
        }

        // Source frame the next handed-out frame maps to, up to a constant removed by _offset0.
        private double EstimateSourceAtNextOutput() =>
            _cursor - _st.UnprocessedSampleCount - (_queued + _st.AvailableSamples) * _factor - _offset0;
    }
}
