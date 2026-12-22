using System;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils.Avfx
{
    /// <summary>
    /// Removes the sounds an effect's emitters request: each emitter's SdNm is dropped and its SdNo set
    /// to -1, the state silent emitters already ship in. Every other chunk is written back unchanged.
    /// </summary>
    internal static class AvfxSoundStrip
    {
        /// <summary>The silenced file, or null if it can't be done safely. Never throws; never changes its input.</summary>
        public static byte[]? Strip(byte[] avfx)
        {
            try
            {
                var root = AvfxChunk.Parse(avfx);
                bool removed = false;
                foreach (var emitter in root.All("Emit").Where(e => e.Children != null))
                {
                    var names = emitter.All("SdNm").ToList();
                    if (names.Count == 0) continue;
                    var numbers = emitter.All("SdNo").ToList();
                    if (numbers.Count != 1 || numbers[0].Data is not { Length: 4 }) return null;

                    foreach (var name in names) emitter.Children!.Remove(name);
                    numbers[0].Data = BitConverter.GetBytes(-1);
                    removed = true;
                }
                return removed ? root.ToBytes() : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }
    }
}
