using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>A source file's tags (null when unreadable) and its duration (null when unknown).</summary>
    internal readonly record struct SourceRead(SongTags? Tags, TimeSpan? Duration);

    /// <summary>
    /// Artist, album, title and comment-type tags from an imported mp3/m4a/flac/wav itself (#20): the SCD made from it
    /// keeps only a cleaned title/artist/album (SongTagNaming), so these full tags go to the tag cache. Never throws.
    /// </summary>
    internal static class SourceTagReader
    {
        public static SongTags? Read(string sourcePath) => Read(sourcePath, null);

        internal static SongTags? Read(string sourcePath, TimeSpan? timeout)
        {
            try { return FromFields(FFMpeg.ReadFfMetadata(sourcePath, timeout)); }
            catch (Exception ex)
            {
                Logger.LogWarn("Could not read tags from '{File}': {Error}", Path.GetFileName(sourcePath), ex.Message);
                return null;
            }
        }

        /// <summary>Tags and duration for Backfill tags from folder: ffmpeg at low priority, 15 s bound. Never throws.</summary>
        internal static SourceRead ReadForBackfill(string sourcePath)
        {
            try
            {
                var (fields, duration) = FFMpeg.ReadFfMetadataWithDuration(sourcePath, null, lowPriority: true);
                return new SourceRead(FromFields(fields), duration);
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Could not read tags from '{File}': {Error}", Path.GetFileName(sourcePath), ex.Message);
                return new SourceRead(null, null);
            }
        }

        public static SongTags FromFields(IEnumerable<KeyValuePair<string, string>> fields)
        {
            var list = fields.ToList();
            IEnumerable<string> Values(string key) => list
                .Where(f => f.Key.Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Value);
            // ffmpeg joins repeated fields with ";". In a title or album it is punctuation, unless it only repeats one value.
            static string Once(string v) => v.Split(';').Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [var only] ? only : v;
            string marker = AiGeneratorMarker.MarkerText(list);
            return SongTags.From(Values("artist").SelectMany(v => v.Split(';')), Values("album").Select(Once), Values("title").Select(Once), AiGeneratorMarker.DetectText(marker), marker);
        }

        /// <summary>Tags worth storing for an import; null for .ogg/.scd (their SCD keeps its own tags), on failure, or when empty.</summary>
        public static SongTags? ForImport(string sourcePath, Func<string, SongTags?> read)
        {
            string ext = Path.GetExtension(sourcePath);
            if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".scd", StringComparison.OrdinalIgnoreCase)) return null;
            try { return read(sourcePath) is { IsEmpty: false } t ? t : null; }
            catch { return null; }
        }
    }
}
