using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor.Tools
{
    internal sealed record OggPage(int Offset, int Length, long Granule, ReadOnlyMemory<byte> Body, ReadOnlyMemory<byte> Page);

    /// <summary>
    /// An Ogg file's page layout: where the three Vorbis header packets end and the audio pages after them. CRCs are
    /// not checked (a remux recomputes them anyway); a chained stream counts as more than one stream.
    /// </summary>
    internal static class OggLayout
    {
        public static (int HeaderEnd, IReadOnlyList<OggPage> AudioPages, int StreamCount)? Read(byte[] ogg)
        {
            var serials = new HashSet<uint>();
            var audio = new List<OggPage>();
            int pos = 0, packets = 0, headerEnd = -1, bos = 0;
            while (pos < ogg.Length)
            {
                if (pos + 27 > ogg.Length || ogg[pos] != 'O' || ogg[pos + 1] != 'g' || ogg[pos + 2] != 'g' || ogg[pos + 3] != 'S') return null;
                byte type = ogg[pos + 5];
                long granule = BitConverter.ToInt64(ogg, pos + 6);
                uint serial = BitConverter.ToUInt32(ogg, pos + 14);
                int segments = ogg[pos + 26];
                if (pos + 27 + segments > ogg.Length) return null;
                int bodyLen = 0, ends = 0;
                for (int i = 0; i < segments; i++)
                {
                    byte lace = ogg[pos + 27 + i];
                    bodyLen += lace;
                    if (lace < 255) ends++;
                }
                int len = 27 + segments + bodyLen;
                if (pos + len > ogg.Length) return null;
                serials.Add(serial);
                if ((type & 0x02) != 0) bos++;
                if (headerEnd < 0)
                {
                    packets += ends;
                    if (packets >= 3) headerEnd = pos + len;
                }
                else audio.Add(new OggPage(pos, len, granule, ogg.AsMemory(pos + 27 + segments, bodyLen), ogg.AsMemory(pos, len)));
                pos += len;
            }
            if (headerEnd < 0) return null;
            return (headerEnd, audio, Math.Max(serials.Count, bos));
        }

        /// <summary>Same audio pages, byte for byte except serial, sequence number and CRC (a remux may renumber them).</summary>
        public static bool SameAudio(IReadOnlyList<OggPage> a, IReadOnlyList<OggPage> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i].Page.Span;
                var y = b[i].Page.Span;
                if (x.Length != y.Length || !x[..14].SequenceEqual(y[..14]) || !x[26..].SequenceEqual(y[26..])) return false;
            }
            return true;
        }

        /// <summary>A loop point (bytes into the ogg) moved by the header's change in size; 0 stays 0.</summary>
        public static int Shift(int loop, int oldHeaderEnd, int newHeaderEnd) => loop == 0 ? 0 : loop + (newHeaderEnd - oldHeaderEnd);
    }
}
