using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System;
using System.IO;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// A prepared .ogg or .wav as stereo float at the output rate. Forward-only: it never seeks the decoder
    /// (NVorbis can hang after a seek, see EnergyOggAnalysis); skipping decodes, and the history ring is the only way back.
    /// </summary>
    internal sealed class AudioSource : IStretchSource, IDisposable
    {
        internal const double HistorySec = 4;
        private readonly IDisposable _reader;
        private readonly ISampleProvider _provider;
        private readonly float[] _ring;     // stereo frames
        private readonly int _ringFrames;
        private float[] _scratch = new float[8192];
        private bool _ended;

        private AudioSource(IDisposable reader, ISampleProvider provider, int rate)
        {
            _reader = reader;
            _provider = provider;
            Rate = rate;
            _ringFrames = (int)(HistorySec * rate);
            _ring = new float[_ringFrames * 2];
        }

        public int Rate { get; }

        public int Channels => 2;

        /// <summary>Frames decoded so far.</summary>
        public long Position { get; private set; }

        public bool Ended => _ended;

        public static int NativeRate(string path)
        {
            if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            {
                using var w = new WaveFileReader(path);
                return w.WaveFormat.SampleRate;
            }
            using var v = new VorbisWaveReader(path);
            return v.WaveFormat.SampleRate;
        }

        public static AudioSource Open(string path, int outRate)
        {
            WaveStream reader = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? new WaveFileReader(path)
                : new VorbisWaveReader(path);
            try
            {
                ISampleProvider p = reader.ToSampleProvider();
                if (p.WaveFormat.Channels == 1) p = new MonoToStereoSampleProvider(p);
                else if (p.WaveFormat.Channels > 2) p = new DownmixToStereo(p);
                if (p.WaveFormat.SampleRate != outRate) p = new WdlResamplingSampleProvider(p, outRate);
                return new AudioSource(reader, p, outRate);
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        /// <summary>Reads the next frames into <paramref name="stereo"/>; returns the frame count (0 at the end).</summary>
        public int Read(Span<float> stereo)
        {
            int want = stereo.Length / 2, got = 0;
            while (got < want && !_ended)
            {
                int n = Math.Min(want - got, _scratch.Length / 2);
                int r = _provider.Read(_scratch.AsSpan(0, n * 2)) / 2;
                if (r == 0) { _ended = true; break; }
                _scratch.AsSpan(0, r * 2).CopyTo(stereo.Slice(got * 2));
                Remember(_scratch.AsSpan(0, r * 2));
                got += r;
            }
            return got;
        }

        /// <summary>Decodes and discards up to <paramref name="frame"/>.</summary>
        public void SkipTo(long frame)
        {
            var buf = new float[8192];
            while (Position < frame && !_ended)
                Read(buf.AsSpan(0, (int)Math.Min(buf.Length, (frame - Position) * 2)));
        }

        /// <summary>
        /// Frames from <paramref name="fromFrame"/>: out of the history ring where already decoded, decoding forward otherwise.
        /// Frames before the start, past the end, or older than the ring read as silence. Returns frames that held audio.
        /// </summary>
        public int ReadAt(long fromFrame, Span<float> stereo)
        {
            int want = stereo.Length / 2;
            long end = fromFrame + want;
            if (end > Position) SkipTo(end);
            stereo.Clear();
            int real = 0;
            long oldest = Position - _ringFrames;
            for (int i = 0; i < want; i++)
            {
                long f = fromFrame + i;
                if (f < 0 || f < oldest || f >= Position) continue;
                int slot = (int)(f % _ringFrames);
                stereo[i * 2] = _ring[slot * 2];
                stereo[i * 2 + 1] = _ring[slot * 2 + 1];
                real++;
            }
            return real;
        }

        private void Remember(ReadOnlySpan<float> stereo)
        {
            int frames = stereo.Length / 2;
            for (int i = 0; i < frames; i++)
            {
                int slot = (int)((Position + i) % _ringFrames);
                _ring[slot * 2] = stereo[i * 2];
                _ring[slot * 2 + 1] = stereo[i * 2 + 1];
            }
            Position += frames;
        }

        public void Dispose() => _reader.Dispose();

        private sealed class DownmixToStereo : ISampleProvider
        {
            private readonly ISampleProvider _src;
            private readonly int _ch;
            private float[] _buf = Array.Empty<float>();

            public DownmixToStereo(ISampleProvider src)
            {
                _src = src;
                _ch = src.WaveFormat.Channels;
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, 2);
            }

            public WaveFormat WaveFormat { get; }

            public int Read(Span<float> buffer)
            {
                int frames = buffer.Length / 2;
                if (_buf.Length < frames * _ch) _buf = new float[frames * _ch];
                int got = _src.Read(_buf.AsSpan(0, frames * _ch)) / _ch;
                for (int f = 0; f < got; f++)
                {
                    float l = 0, r = 0;
                    for (int c = 0; c < _ch; c++)
                    {
                        float s = _buf[f * _ch + c];
                        if (c % 2 == 0) l += s; else r += s;
                    }
                    buffer[f * 2] = l / ((_ch + 1) / 2);
                    buffer[f * 2 + 1] = r / (_ch / 2);
                }
                return got * 2;
            }
        }
    }
}
