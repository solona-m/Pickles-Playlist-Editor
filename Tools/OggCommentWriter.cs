using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>
    /// Rewrites an Ogg Vorbis file's title/artist/album in place of ffmpeg: only the header pages are rebuilt, every audio
    /// page keeps its bytes (sequence number and CRC aside), whatever tool paginated it. Other comments are kept as they were.
    /// </summary>
    internal static class OggCommentWriter
    {
        /// <summary>Replaces TITLE/ARTIST/ALBUM with the non-empty values given. Throws on a file it can't read as one Vorbis stream.</summary>
        public static void Rewrite(string oggPath, SongTags embed) => File.WriteAllBytes(oggPath, Rewrite(File.ReadAllBytes(oggPath), embed));

        public static byte[] Rewrite(byte[] ogg, SongTags embed)
        {
            var comments = VorbisComments.Read(ogg) ?? throw new InvalidDataException("No Vorbis comment header");
            var add = new List<KeyValuePair<string, string>>();
            if (embed.Title.Length > 0) add.Add(new("TITLE", embed.Title));
            if (embed.Artist.Length > 0) add.Add(new("ARTIST", embed.Artist));
            if (embed.Album.Length > 0) add.Add(new("ALBUM", embed.Album));
            var replaced = new HashSet<string>(add.Select(a => a.Key), StringComparer.OrdinalIgnoreCase);
            return WithComments(ogg, comments.Where(c => !replaced.Contains(c.Key)).Concat(add).ToList());
        }

        /// <summary>The same stream with exactly these comments (vendor string kept).</summary>
        internal static byte[] WithComments(byte[] ogg, List<KeyValuePair<string, string>> kept)
        {
            var (packets, serial, headerEnd) = HeaderPackets(ogg) ?? throw new InvalidDataException("Not a single Vorbis stream");
            using var ms = new MemoryStream();
            int seq = 0;
            WritePages(ms, serial, ref seq, [packets[0]], bos: true);
            WritePages(ms, serial, ref seq, [CommentPacket(Vendor(packets[1]), kept), packets[2]], bos: false);
            for (int pos = headerEnd; pos < ogg.Length;)
            {
                int len = 27 + ogg[pos + 26] + Enumerable.Range(0, ogg[pos + 26]).Sum(i => ogg[pos + 27 + i]);
                byte[] page = ogg[pos..(pos + len)];
                if (BitConverter.ToUInt32(page, 14) != serial) throw new InvalidDataException("More than one stream");
                BitConverter.TryWriteBytes(page.AsSpan(18), seq++);
                SetCrc(page);
                ms.Write(page);
                pos += len;
            }
            return ms.ToArray();
        }

        // The three header packets of the only stream, and where its audio pages start.
        private static (List<byte[]> Packets, uint Serial, int HeaderEnd)? HeaderPackets(byte[] ogg)
        {
            if (OggLayout.Read(ogg) is not { StreamCount: 1 } layout) return null;
            var packets = new List<byte[]>();
            var current = new List<byte>();
            uint serial = BitConverter.ToUInt32(ogg, 14);
            for (int pos = 0; pos < layout.HeaderEnd;)
            {
                int segments = ogg[pos + 26], body = pos + 27 + segments;
                for (int i = 0; i < segments; i++)
                {
                    int lace = ogg[pos + 27 + i];
                    current.AddRange(new ArraySegment<byte>(ogg, body, lace));
                    body += lace;
                    if (lace < 255) { packets.Add([.. current]); current.Clear(); }
                }
                pos = body;
            }
            return packets.Count == 3 && current.Count == 0 ? (packets, serial, layout.HeaderEnd) : null;
        }

        private static byte[] Vendor(byte[] commentPacket)
        {
            int len = BitConverter.ToInt32(commentPacket, 7);
            return commentPacket[11..(11 + len)];
        }

        private static byte[] CommentPacket(byte[] vendor, List<KeyValuePair<string, string>> comments)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((byte)3);
            w.Write("vorbis"u8);
            w.Write(vendor.Length);
            w.Write(vendor);
            w.Write(comments.Count);
            foreach (var (k, v) in comments)
            {
                byte[] e = Encoding.UTF8.GetBytes(k + "=" + v);
                w.Write(e.Length);
                w.Write(e);
            }
            w.Write((byte)1); // framing bit
            w.Flush();
            return ms.ToArray();
        }

        // Laces the packets onto fresh pages (at most 255 segments each); the last ends the headers, so audio starts a page.
        private static void WritePages(Stream output, uint serial, ref int seq, List<byte[]> packets, bool bos)
        {
            var laces = new List<(byte Lace, byte[] Data, int Start, bool Ends)>();
            foreach (var p in packets)
            {
                int at = 0;
                while (true)
                {
                    int n = Math.Min(255, p.Length - at);
                    laces.Add(((byte)n, p, at, n < 255));
                    at += n;
                    if (n < 255) break;
                }
            }
            bool continued = false;
            for (int i = 0; i < laces.Count; i += 255)
            {
                var page = laces.Skip(i).Take(255).ToList();
                bool anyEnds = page.Any(l => l.Ends);
                using var ms = new MemoryStream();
                ms.Write("OggS"u8);
                ms.WriteByte(0);
                ms.WriteByte((byte)((continued ? 1 : 0) | (bos && i == 0 ? 2 : 0)));
                ms.Write(BitConverter.GetBytes(anyEnds ? 0L : -1L)); // no packet ends here: granule -1
                ms.Write(BitConverter.GetBytes(serial));
                ms.Write(BitConverter.GetBytes(seq++));
                ms.Write(new byte[4]);
                ms.WriteByte((byte)page.Count);
                foreach (var l in page) ms.WriteByte(l.Lace);
                foreach (var l in page) ms.Write(l.Data, l.Start, l.Lace);
                byte[] bytes = ms.ToArray();
                SetCrc(bytes);
                output.Write(bytes);
                continued = !page[^1].Ends;
            }
        }

        private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
        {
            uint r = (uint)i << 24;
            for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            return r;
        }).ToArray();

        private static void SetCrc(byte[] page)
        {
            Array.Clear(page, 22, 4);
            uint crc = 0;
            foreach (byte b in page) crc = (crc << 8) ^ CrcTable[((crc >> 24) & 0xFF) ^ b];
            BitConverter.TryWriteBytes(page.AsSpan(22), crc);
        }
    }
}
