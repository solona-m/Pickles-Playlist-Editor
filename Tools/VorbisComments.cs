using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>
    /// The comments of an Ogg Vorbis stream, read straight from its comment header: every entry in order, repeats kept,
    /// split at the first "=" (NVorbis 0.10 cuts a value at a later "=").
    /// </summary>
    internal static class VorbisComments
    {
        /// <summary>The comment entries, or null when the second header packet isn't a Vorbis comment header.</summary>
        public static List<KeyValuePair<string, string>>? Read(byte[] ogg)
        {
            if (SecondPacket(ogg) is not { } p || p.Length < 7 || p[0] != 3 || Encoding.ASCII.GetString(p, 1, 6) != "vorbis") return null;
            int at = 7;
            if (!TryInt(p, ref at, out int vendor) || vendor > p.Length - at) return null;
            at += vendor;
            if (!TryInt(p, ref at, out int count)) return null;
            var list = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < count; i++)
            {
                if (!TryInt(p, ref at, out int len) || len > p.Length - at) return null;
                string entry = Encoding.UTF8.GetString(p, at, len);
                at += len;
                int eq = entry.IndexOf('=');
                if (eq > 0) list.Add(new(entry[..eq], entry[(eq + 1)..]));
            }
            return list;
        }

        /// <summary>The values of one key, any case, in order.</summary>
        public static List<string> Get(IEnumerable<KeyValuePair<string, string>> comments, string key) =>
            comments.Where(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(c => c.Value).ToList();

        private static bool TryInt(byte[] p, ref int at, out int value)
        {
            value = 0;
            if (at + 4 > p.Length) return false;
            uint v = BitConverter.ToUInt32(p, at);
            at += 4;
            if (v > int.MaxValue) return false;
            value = (int)v;
            return true;
        }

        // The first stream's second packet, joined across pages.
        private static byte[]? SecondPacket(byte[] ogg)
        {
            var packet = new List<byte>();
            int pos = 0, index = 0;
            uint? serial = null;
            while (pos + 27 <= ogg.Length && ogg[pos] == 'O' && ogg[pos + 1] == 'g' && ogg[pos + 2] == 'g' && ogg[pos + 3] == 'S')
            {
                uint s = BitConverter.ToUInt32(ogg, pos + 14);
                int segments = ogg[pos + 26];
                int body = pos + 27 + segments;
                if (body > ogg.Length) return null;
                serial ??= s;
                int bodyAt = body;
                for (int i = 0; i < segments; i++)
                {
                    int lace = ogg[pos + 27 + i];
                    if (bodyAt + lace > ogg.Length) return null;
                    if (s == serial && index == 1) packet.AddRange(new ArraySegment<byte>(ogg, bodyAt, lace));
                    bodyAt += lace;
                    if (lace < 255 && s == serial)
                    {
                        if (index == 1) return packet.ToArray();
                        index++;
                    }
                }
                pos = bodyAt;
            }
            return null;
        }
    }
}
