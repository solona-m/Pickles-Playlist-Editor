using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>A span's stems on disk: raw little-endian float32, 6 per frame (drums, bass, vocals; L then R), plan rate.</summary>
    internal static class StemFile
    {
        public const int Channels = 6, BytesPerFrame = Channels * 4;

        internal sealed class Writer : IDisposable
        {
            private readonly FileStream _fs;
            private readonly byte[] _zeros = new byte[BytesPerFrame * 1024];

            public Writer(string path) => _fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);

            public void Write(ReadOnlySpan<float> frames) => _fs.Write(MemoryMarshal.AsBytes(frames));

            public void WriteSilence(long frames)
            {
                long bytes = frames * BytesPerFrame;
                while (bytes > 0)
                {
                    int n = (int)Math.Min(bytes, _zeros.Length);
                    _fs.Write(_zeros, 0, n);
                    bytes -= n;
                }
            }

            public void Dispose() => _fs.Dispose();
        }

        /// <summary>Random access to frames [From, From + Frames); anything outside reads as zeros.</summary>
        internal sealed class Reader : IDisposable
        {
            private readonly FileStream _fs;
            private byte[] _buf = Array.Empty<byte>();
            public long From { get; }
            public long Frames { get; }

            public Reader(string path, long from)
            {
                _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                From = from;
                Frames = _fs.Length / BytesPerFrame;
            }

            /// <summary>Fills <paramref name="dst"/> (6 floats per frame) starting at plan frame <paramref name="frame"/>.</summary>
            public void Read(long frame, Span<float> dst)
            {
                dst.Clear();
                int want = dst.Length / Channels;
                long lo = Math.Max(frame, From), hi = Math.Min(frame + want, From + Frames);
                if (hi <= lo) return;
                int n = (int)(hi - lo);
                if (_buf.Length < n * BytesPerFrame) _buf = new byte[n * BytesPerFrame];
                _fs.Position = (lo - From) * BytesPerFrame;
                _fs.ReadExactly(_buf, 0, n * BytesPerFrame);
                MemoryMarshal.Cast<byte, float>(_buf.AsSpan(0, n * BytesPerFrame)).CopyTo(dst.Slice((int)(lo - frame) * Channels));
            }

            public void Dispose() => _fs.Dispose();
        }
    }
}
