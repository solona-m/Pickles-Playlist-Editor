using NAudio.Vorbis;
using System;
using System.IO;
using System.Threading;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>A song's loudness envelope (docs: waveform contract v1). Peak and rms are 0–255 per bucket.</summary>
    internal sealed record WaveformEnvelope(int SampleRate, long Frames, byte[] Peak, byte[] Rms)
    {
        public double Seconds => Frames / (double)SampleRate;
        public int Count => Peak.Length;
    }

    /// <summary>Streams interleaved samples into N buckets; bucket i covers frames floor(i·F/N) up to floor((i+1)·F/N).</summary>
    internal sealed class WaveformEnvelopeBuilder
    {
        public const int Buckets = 1024;

        private readonly int _channels, _sampleRate, _buckets;
        private readonly long _totalFrames;
        private readonly byte[] _peak, _rms;
        private int _bucket;
        private long _bucketEnd;
        private float _max;
        private double _sumSq;
        private long _samples;

        public long FramesAdded { get; private set; }

        public WaveformEnvelopeBuilder(int channels, int sampleRate, long totalFrames, int buckets = Buckets)
        {
            if (channels < 1) throw new InvalidDataException("no channels");
            if (sampleRate < 1) throw new InvalidDataException("no sample rate");
            if (totalFrames < buckets) throw new ArgumentOutOfRangeException(nameof(totalFrames));
            _channels = channels; _sampleRate = sampleRate; _totalFrames = totalFrames; _buckets = buckets;
            _peak = new byte[buckets]; _rms = new byte[buckets];
            _bucketEnd = EndOf(0);
        }

        private long EndOf(int i) => (long)((Int128)(i + 1) * _totalFrames / _buckets);

        public void Add(ReadOnlySpan<float> interleaved)
        {
            int frames = interleaved.Length / _channels;
            for (int f = 0; f < frames; f++)
            {
                if (FramesAdded >= _totalFrames) { FramesAdded += frames - f; return; } // counted, so Finish sees the mismatch
                var frame = interleaved.Slice(f * _channels, _channels);
                foreach (float s in frame)
                {
                    float a = Math.Abs(s);
                    if (a > _max) _max = a;
                    _sumSq += (double)s * s;
                }
                _samples += _channels;
                FramesAdded++;
                while (FramesAdded >= _bucketEnd && _bucket < _buckets) Close();
            }
        }

        private void Close()
        {
            _peak[_bucket] = Quantise(_max);
            _rms[_bucket] = Quantise(_samples > 0 ? Math.Sqrt(_sumSq / _samples) : 0);
            _max = 0; _sumSq = 0; _samples = 0;
            _bucket++;
            if (_bucket < _buckets) _bucketEnd = EndOf(_bucket);
        }

        /// <exception cref="InvalidDataException">Fewer or more frames arrived than declared.</exception>
        public WaveformEnvelope Finish()
        {
            if (FramesAdded != _totalFrames) throw new InvalidDataException("frame count mismatch");
            return new WaveformEnvelope(_sampleRate, _totalFrames, _peak, _rms);
        }

        public static byte Quantise(double a) =>
            (byte)Math.Clamp(Math.Round(a * 255, MidpointRounding.AwayFromZero), 0, 255);
    }

    internal interface IWaveformSource : IDisposable
    {
        int Channels { get; }
        int SampleRate { get; }
        long DeclaredFrames { get; }
        int Read(float[] buffer, int offset, int count);
    }

    internal sealed class VorbisWaveformSource : IWaveformSource
    {
        private readonly VorbisWaveReader _reader;
        public VorbisWaveformSource(string oggPath) => _reader = new VorbisWaveReader(oggPath);
        public int Channels => _reader.WaveFormat.Channels;
        public int SampleRate => _reader.WaveFormat.SampleRate;
        public long DeclaredFrames => _reader.Length / Math.Max(1, _reader.WaveFormat.BlockAlign);
        public int Read(float[] buffer, int offset, int count) => _reader.Read(buffer, offset, count);
        public void Dispose() => _reader.Dispose();
    }

    /// <summary>Decodes a whole stream once, start to end (never seeks, never loops), into an envelope.</summary>
    internal static class WaveformDecode
    {
        private const int BlockFrames = 4096;

        /// <returns>The envelope, or null when the stream has fewer than 1024 frames.</returns>
        public static WaveformEnvelope? FromSource(Func<IWaveformSource> open, CancellationToken ct)
        {
            long? counted = null;
            for (int pass = 0; pass < 2; pass++)
            {
                using var src = open();
                long frames = counted ?? src.DeclaredFrames;
                if (frames < WaveformEnvelopeBuilder.Buckets)
                {
                    if (counted != null) return null;
                    // A declared length can be wrong; count before giving up.
                    long n = Count(src, ct);
                    if (n < WaveformEnvelopeBuilder.Buckets) return null;
                    counted = n;
                    continue;
                }
                var builder = new WaveformEnvelopeBuilder(src.Channels, src.SampleRate, frames);
                var buffer = new float[BlockFrames * src.Channels];
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = src.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    builder.Add(buffer.AsSpan(0, read - read % src.Channels));
                }
                if (builder.FramesAdded == frames) return builder.Finish();
                if (counted != null) throw new InvalidDataException("frame count mismatch");
                counted = builder.FramesAdded;
                if (counted < WaveformEnvelopeBuilder.Buckets) return null;
            }
            throw new InvalidDataException("frame count mismatch");
        }

        private static long Count(IWaveformSource src, CancellationToken ct)
        {
            var buffer = new float[BlockFrames * src.Channels];
            long n = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read = src.Read(buffer, 0, buffer.Length);
                if (read <= 0) return n;
                n += read / src.Channels;
            }
        }

        public static WaveformEnvelope? FromOgg(string oggPath, CancellationToken ct) =>
            FromSource(() => new VorbisWaveformSource(oggPath), ct);
    }
}
