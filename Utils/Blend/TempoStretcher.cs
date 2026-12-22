using SoundTouch;
using System;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>A forward-read source of interleaved frames for <see cref="TempoStretcher"/>.</summary>
    internal interface IStretchSource
    {
        int Channels { get; }
        long Position { get; }
        bool Ended { get; }
        int ReadAt(long fromFrame, Span<float> frames);
    }

    /// <summary>
    /// Pitch-preserving tempo change of one source over a span, fed ahead from a forward-only <see cref="IStretchSource"/>.
    /// SoundTouch settings are fixed so its latency doesn't move with tempo; the start is compensated, and per-beat
    /// factors are nudged (at most ±0.5 %) to keep the consumed source on the plan. Pads only past the source's end.
    /// Channel-agnostic: SoundTouch splices every channel at the same offsets.
    /// </summary>
    internal sealed class TempoStretcher
    {
        internal const int SequenceMs = 40, SeekWindowMs = 15, OverlapMs = 8;
        internal const double PrerollSec = 0.25, MaxNudge = 0.005;
        // 4-ch overflows above 1024 frames on a 256 KB stack (2048); 1 MB: 8192. Wider sources keep the same sample count.
        internal static int FeedFramesFor(int channels) => channels <= 4 ? 1024 : 4096 / channels;
        private readonly int _feedFrames;

        private readonly SoundTouchProcessor _st = new();
        private readonly int _rate;
        private IStretchSource? _src;
        private long _cursor;              // next source frame to feed
        private float[] _queue = new float[1 << 16];
        private int _queued;               // frames received but not yet handed out
        private readonly float[] _feed;
        private bool _flushed;
        private double _factor = 1, _offset0;

        public TempoStretcher(int rate, int channels = 2)
        {
            _rate = rate;
            Channels = channels;
            _feedFrames = FeedFramesFor(channels);
            _feed = new float[_feedFrames * channels];
            _st.Channels = channels;
            _st.SampleRate = rate;
            _st.SetSetting(SettingId.UseQuickSeek, 0);
            _st.SetSetting(SettingId.SequenceDurationMs, SequenceMs);
            _st.SetSetting(SettingId.SeekWindowDurationMs, SeekWindowMs);
            _st.SetSetting(SettingId.OverlapDurationMs, OverlapMs);
        }

        internal int Channels { get; }

        internal int PadEvents { get; private set; }
        internal double CurrentFactor => _factor;
        internal int GetSetting(SettingId id) => _st.GetSetting(id);

        /// <summary>Starts so that the next output frame corresponds to source frame <paramref name="srcStart"/>.</summary>
        public void Begin(IStretchSource src, long srcStart, double factor)
        {
            if (src.Channels != Channels) throw new ArgumentException($"source has {src.Channels} channels, stretcher {Channels}", nameof(src));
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

        /// <summary>Exactly <c>dst.Length/Channels</c> frames of stretched output.</summary>
        public void Read(Span<float> dst)
        {
            int frames = dst.Length / Channels;
            Fill(frames);
            int take = Math.Min(frames, _queued);
            _queue.AsSpan(0, take * Channels).CopyTo(dst);
            if (take < frames)
            {
                dst.Slice(take * Channels).Clear();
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
                _cursor += _feedFrames;
                _st.PutSamples(_feed, _feedFrames);
            }
        }

        private void Receive()
        {
            int avail = _st.AvailableSamples;
            if (avail <= 0) return;
            if ((_queued + avail) * Channels > _queue.Length)
                Array.Resize(ref _queue, Math.Max(_queue.Length * 2, (_queued + avail) * Channels));
            int got = _st.ReceiveSamples(_queue.AsSpan(_queued * Channels, avail * Channels), avail);
            _queued += got;
        }

        private void Dequeue(int frames)
        {
            if (frames <= 0) return;
            _queue.AsSpan(frames * Channels, (_queued - frames) * Channels).CopyTo(_queue);
            _queued -= frames;
        }

        // Source frame the next handed-out frame maps to, up to a constant removed by _offset0.
        private double EstimateSourceAtNextOutput() =>
            _cursor - _st.UnprocessedSampleCount - (_queued + _st.AvailableSamples) * _factor - _offset0;
    }
}
