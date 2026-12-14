using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum CueNameError { None, Empty, Invalid, Taken, TooLong }

    /// <summary>The file work, injected so tests use fakes. Paths are mod-relative.</summary>
    internal sealed record CueImportIo(Func<string, string> NewRelFor, Action<string, string> Copy, Action<string> DeleteCopy, Action Save);

    internal sealed record CueImportResult(int Added, IReadOnlyList<CueMiss> Missed, IReadOnlyList<(string FromRel, string ToRel)> Copied);

    /// <summary>Builds the new playlist: each found song's audio copied into it, so it shares no file with the original.</summary>
    internal static class CueQueueImport
    {
        internal const int MaxNameLength = Blend.BlendPreview.MaxNameLength; // keeps copied paths under 260

        public static string DefaultName(string queueName, IEnumerable<string> taken)
        {
            var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            string name = new string((queueName ?? "").Select(c => Playlist.InvalidNameChars.Contains(c) ? ' ' : c).ToArray()).Trim();
            if (name.Length == 0) name = "Queue";
            if (name.Length > MaxNameLength - 4) name = Blend.BlendIt.Cut(name, MaxNameLength - 4); // room for " 999"
            if (!set.Contains(name)) return name;
            for (int i = 2; ; i++)
                if (!set.Contains($"{name} {i}")) return $"{name} {i}";
        }

        public static CueNameError Validate(string? name, IEnumerable<string> taken)
        {
            if (string.IsNullOrWhiteSpace(name)) return CueNameError.Empty;
            if (!Playlist.IsValidName(name)) return CueNameError.Invalid;
            string trimmed = name.Trim();
            if (trimmed.Length > MaxNameLength) return CueNameError.TooLong;
            return taken.Any(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) ? CueNameError.Taken : CueNameError.None;
        }

        /// <summary>A new option (new Id) with the same name; every file entry that pointed at oldRel points at newRel.</summary>
        public static Option CloneForCopy(Option src, string oldRel, string newRel)
        {
            string old = ModPath.Key(oldRel);
            var clone = new Option
            {
                Id = Guid.NewGuid(),
                Name = src.Name,
                Description = src.Description,
                Manipulations = (Newtonsoft.Json.Linq.JArray?)src.Manipulations?.DeepClone(),
            };
            foreach (var (k, v) in src.Files ?? new Dictionary<string, string>())
                clone.Files[k] = string.Equals(ModPath.Key(v), old, StringComparison.OrdinalIgnoreCase) ? newRel : v;
            foreach (var (k, v) in src.FileSwaps ?? new Dictionary<string, string>()) clone.FileSwaps[k] = v;
            return clone;
        }

        /// <summary>
        /// Copies and appends in order, then saves once. A failed copy is skipped; a cancel, a mod change or a failed
        /// save deletes every copy, removes the added songs and rethrows.
        /// </summary>
        public static CueImportResult Run(Playlist target, CueResolution resolution, CueImportIo io, Action<int>? progress, CancellationToken ct)
        {
            var missed = new List<CueMiss>(resolution.Missed);
            var copied = new List<(string From, string To)>();
            var added = new List<Option>();
            int done = 0;

            void Rollback()
            {
                foreach (var (_, to) in copied) { try { io.DeleteCopy(to); } catch { } }
                foreach (var o in added) target.Options.Remove(o);
            }

            foreach (var (playlist, song) in resolution.Found)
            {
                string? dst = null;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string src = Playlist.GetScdPath(song);
                    dst = io.NewRelFor(src);
                    io.Copy(src, dst);
                    var clone = CloneForCopy(song, src, dst);
                    target.Options.Add(clone);
                    added.Add(clone);
                    copied.Add((src, dst));
                    dst = null; // kept: Rollback owns it now
                }
                catch (Exception ex) when (ex is OperationCanceledException or PenumbraMetaException)
                {
                    if (dst != null) { try { io.DeleteCopy(dst); } catch { } }
                    Rollback();
                    throw;
                }
                catch (Exception ex)
                {
                    if (dst != null && !AlreadyExists(ex)) { try { io.DeleteCopy(dst); } catch { } } // a partial file, not one that was there
                    missed.Add(new CueMiss(new CueQueueItem("", playlist.Name ?? "", song.Name ?? ""), CueMissReason.CopyFailed, ex.Message));
                }
                progress?.Invoke(++done * 100 / Math.Max(1, resolution.Found.Count));
            }

            if (added.Count == 0) return new CueImportResult(0, missed, copied); // nothing to save: the caller removes the playlist
            try { io.Save(); }
            catch { Rollback(); throw; }
            return new CueImportResult(added.Count, missed, copied);
        }

        // ERROR_FILE_EXISTS / ERROR_ALREADY_EXISTS from a copy that won't overwrite.
        private static bool AlreadyExists(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 80 or 183;
    }
}
