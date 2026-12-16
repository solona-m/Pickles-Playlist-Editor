using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VfxEditor.ScdFormat;
using VfxEditor.ScdFormat.Music.Data;

namespace Pickles_Playlist_Editor.Tools
{
    // CommentsLost: the rewrite would drop or merge another comment (cover art, a repeated key), so it isn't used.
    internal enum TagWriteOutcome { Written, AlreadyTagged, NotPlainVorbis, MultiStream, LayoutChanged, ChangedMeanwhile, CommentsLost }

    internal sealed record TagWriteResult(TagWriteOutcome Outcome, string? OldHash = null, string? NewHash = null);

    /// <summary>
    /// Writes title/artist/album into an editor-made Vorbis SCD without re-encoding. The audio pages must come back
    /// identical; the original is backed up first; the file is staged, rechecked and moved, so a failure leaves it as it was.
    /// </summary>
    internal static class ScdTagWriter
    {
        public static TagWriteResult Write(string fullScdPath, SongTags embed, string backupPath, Func<bool>? stillCurrent = null,
            Action<string, SongTags>? rewrite = null, Action<string>? afterBackupTempWritten = null)
        {
            rewrite ??= FFMpeg.RewriteOggTags;
            if (stillCurrent != null && !stillCurrent()) return new(TagWriteOutcome.ChangedMeanwhile);

            var before = new FileInfo(fullScdPath);
            long size = before.Length;
            DateTime mtime = before.LastWriteTimeUtc;
            byte[] original;
            using (var fs = new FileStream(fullScdPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                original = new byte[fs.Length];
                fs.ReadExactly(original);
            }

            ScdFile scd;
            using (var br = new BinaryReader(new MemoryStream(original))) scd = new ScdFile(br, false);
            if (scd.Audio.Count != 1 || scd.Audio[0].Data is not ScdVorbis { IsPlainOgg: true } vorbis) return new(TagWriteOutcome.NotPlainVorbis);
            byte[] oldOgg = vorbis.Data;
            if (OggLayout.Read(oldOgg) is not { } oldLayout) return new(TagWriteOutcome.NotPlainVorbis);
            if (oldLayout.StreamCount > 1) return new(TagWriteOutcome.MultiStream);
            if (AlreadyTagged(oldOgg, embed)) return new(TagWriteOutcome.AlreadyTagged);

            string dir = Path.GetDirectoryName(fullScdPath)!;
            string tmpDir = Path.Combine(Path.GetTempPath(), "pickles-tagwrite", Guid.NewGuid().ToString("N"));
            string scdTmp = Path.Combine(dir, Path.GetFileName(fullScdPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Directory.CreateDirectory(tmpDir);
                string ogg = Path.Combine(tmpDir, "song.ogg");
                File.WriteAllBytes(ogg, oldOgg);
                rewrite(ogg, embed);
                byte[] newOgg = File.ReadAllBytes(ogg);
                if (OggLayout.Read(newOgg) is not { } newLayout || newLayout.StreamCount > 1
                    || !OggLayout.SameAudio(oldLayout.AudioPages, newLayout.AudioPages)) return new(TagWriteOutcome.LayoutChanged);
                if (!CommentsKept(oldOgg, newOgg, embed)) return new(TagWriteOutcome.CommentsLost);

                var old = scd.Audio[0];
                var entry = ScdVorbis.ImportOggAsIs(ogg, old);
                entry.LoopStart = OggLayout.Shift(old.LoopStart, oldLayout.HeaderEnd, newLayout.HeaderEnd);
                entry.LoopEnd = OggLayout.Shift(old.LoopEnd, oldLayout.HeaderEnd, newLayout.HeaderEnd);
                scd.Replace(old, entry);
                byte[] updated;
                using (var ms = new MemoryStream())
                {
                    using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) scd.Write(bw);
                    updated = ms.ToArray();
                }
                File.WriteAllBytes(scdTmp, updated);

                var now = new FileInfo(fullScdPath);
                if (!now.Exists || now.Length != size || now.LastWriteTimeUtc != mtime || (stillCurrent != null && !stillCurrent()))
                    return new(TagWriteOutcome.ChangedMeanwhile);

                Backup(original, backupPath, afterBackupTempWritten);
                File.Move(scdTmp, fullScdPath, overwrite: true);
                return new(TagWriteOutcome.Written, WaveformStore.Sha256Hex(original), WaveformStore.Sha256Hex(updated));
            }
            finally
            {
                try { if (File.Exists(scdTmp)) File.Delete(scdTmp); } catch { }
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        // Each wanted value present exactly once, exactly as wanted.
        private static bool AlreadyTagged(byte[] ogg, SongTags embed) =>
            VorbisComments.Read(ogg) is { } c && Has(c, embed);

        private static bool Has(List<KeyValuePair<string, string>> c, SongTags embed)
        {
            bool One(string key, string want) => want.Length == 0 || VorbisComments.Get(c, key) is { Count: 1 } v && v[0] == want;
            return One("TITLE", embed.Title) && One("ARTIST", embed.Artist) && One("ALBUM", embed.Album);
        }

        // Every comment not being replaced comes back exactly (order aside), and the wanted values are in.
        private static bool CommentsKept(byte[] oldOgg, byte[] newOgg, SongTags embed)
        {
            if (VorbisComments.Read(oldOgg) is not { } before || VorbisComments.Read(newOgg) is not { } after || !Has(after, embed)) return false;
            var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ENCODER" };
            if (embed.Title.Length > 0) replaced.Add("TITLE");
            if (embed.Artist.Length > 0) replaced.Add("ARTIST");
            if (embed.Album.Length > 0) replaced.Add("ALBUM");
            static string Key(string k) => k.ToUpperInvariant() is "COMMENT" ? "DESCRIPTION" : k.ToUpperInvariant(); // ffmpeg may rename one to the other
            static List<string> Kept(List<KeyValuePair<string, string>> c, HashSet<string> skip) =>
                c.Where(kv => !skip.Contains(kv.Key)).Select(kv => Key(kv.Key) + "=" + kv.Value).Order(StringComparer.Ordinal).ToList();
            return Kept(before, replaced).SequenceEqual(Kept(after, replaced));
        }

        // Temp then move: a failure partway leaves no file at the backup path.
        private static void Backup(byte[] original, string backupPath, Action<string>? afterTempWritten)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            string tmp = backupPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tmp, original);
                afterTempWritten?.Invoke(tmp);
                File.Move(tmp, backupPath, overwrite: false);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }
    }
}
