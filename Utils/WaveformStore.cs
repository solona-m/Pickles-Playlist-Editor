using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum WaveformOutcome { Written, Present, NoEnvelope, Failed }

    /// <summary>
    /// The waveform folder (contract v1): envelopes named by the SHA-256 of the song's .scd. Hashes are cached in memory
    /// per (path, size, last write). Songs that can't give an envelope are recorded for the session. Never deletes an
    /// envelope; the only deletes are its own temp files.
    /// </summary>
    internal sealed class WaveformStore
    {
        public const long MaxScdBytes = 64L * 1024 * 1024;
        public static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan ImportBudget = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan MinStepBudget = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan SongLimitMargin = TimeSpan.FromSeconds(15);
        public static readonly TimeSpan TimeoutRaceSlack = TimeSpan.FromMilliseconds(100);
        private const int Chunk = 81920;

        private static readonly Lazy<WaveformStore> s_default = new(() => new WaveformStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Pickles Playlist Editor", "waveforms")));

        public static WaveformStore Default => s_default.Value;

        private readonly string _folder, _tempDir;
        private readonly TimeSpan _fullBudget;
        private readonly ConcurrentDictionary<string, (long Size, DateTime WriteUtc, string Hash)> _hashes = new();
        private readonly ConcurrentDictionary<string, byte> _noEnvelope = new(); // "h:<hash>" and "s:<key>|<size>|<ticks>"
        private readonly ConcurrentDictionary<string, byte> _oversizeLogged = new();
        private int _hashComputations, _copiesMade;

        internal int HashComputations => _hashComputations;
        internal int CopiesMade => _copiesMade;
        internal Action<string>? AfterHashed { get; set; }
        internal Action<string>? AfterCopied { get; set; }

        public WaveformStore(string folder, TimeSpan? budget = null, string? tempDir = null)
        {
            _folder = folder;
            _fullBudget = budget ?? Budget;
            _tempDir = tempDir ?? Path.GetTempPath();
        }

        public string Folder => _folder;

        public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        private string EnvelopePath(string hash) => Path.Combine(_folder, hash + ".json");

        private bool HasValidEnvelope(string hash) => WaveformFile.TryRead(EnvelopePath(hash)) != null;

        private static string StatKey(string key, long size, DateTime writeUtc) => $"s:{key}|{size}|{writeUtc.Ticks}";

        /// <summary>The time a stats-pass step may spend: the budget, cut to what the song's limit leaves; null when too little.</summary>
        public static TimeSpan? StepBudget(TimeSpan elapsed, TimeSpan songLimit, TimeSpan budget)
        {
            var left = songLimit - elapsed - SongLimitMargin;
            var b = left < budget ? left : budget;
            return b < MinStepBudget ? null : b;
        }

        /// <summary>A deterministic failure, not worth retrying this session.</summary>
        internal static bool IsSessionFailure(Exception ex) => ex switch
        {
            InvalidDataException => true,
            InvalidOperationException { InnerException: TimeoutException } => false,
            InvalidOperationException { InnerException: null or InvalidOperationException } => true,
            _ => false,
        };

        /// <summary>The step's limit ran out: its token fired, or ffmpeg was killed at the deadline just before it did.</summary>
        internal static bool LimitRanOut(Exception ex, bool limitCancelled, TimeSpan elapsed, TimeSpan granted) =>
            limitCancelled || ex is InvalidOperationException { InnerException: TimeoutException } && elapsed >= granted - TimeoutRaceSlack;

        private string? CachedHash(string key, FileInfo fi) =>
            _hashes.TryGetValue(key, out var c) && c.Size == fi.Length && c.WriteUtc == fi.LastWriteTimeUtc ? c.Hash : null;

        /// <summary>The current hash from the cache only (no read).</summary>
        internal string? KnownHash(string full)
        {
            try
            {
                var fi = new FileInfo(full);
                return fi.Exists ? CachedHash(AiScoreCache.Key(full), fi) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        }

        /// <summary>The song's SHA-256, from the session cache or read now. I/O errors propagate.</summary>
        internal string HashOf(string full, CancellationToken ct)
        {
            var fi = new FileInfo(full);
            if (!fi.Exists) throw new FileNotFoundException(null, full);
            string key = AiScoreCache.Key(full);
            return CachedHash(key, fi) ?? HashFile(full, key, fi, ct);
        }

        /// <summary>For planning: true when nothing is left to do for this file this session. Reads no song bytes.</summary>
        public bool IsSettled(string full)
        {
            try
            {
                var fi = new FileInfo(full);
                if (!fi.Exists || fi.Length > MaxScdBytes) return true;
                string key = AiScoreCache.Key(full);
                if (_noEnvelope.ContainsKey(StatKey(key, fi.Length, fi.LastWriteTimeUtc))) return true;
                return CachedHash(key, fi) is { } hash && (_noEnvelope.ContainsKey("h:" + hash) || HasValidEnvelope(hash));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return true; }
        }

        // Streams the song in place (shared open, nothing written); caches the hash if the file didn't change meanwhile.
        private string HashFile(string full, string key, FileInfo before, CancellationToken token)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk))
            {
                var buffer = new byte[Chunk];
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.AppendData(buffer, 0, read);
                }
            }
            Interlocked.Increment(ref _hashComputations);
            string hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            AfterHashed?.Invoke(full);
            var after = new FileInfo(full);
            if (after.Exists && after.Length == before.Length && after.LastWriteTimeUtc == before.LastWriteTimeUtc)
                _hashes[key] = (before.Length, before.LastWriteTimeUtc, hash);
            return hash;
        }

        private static string CopyAndHash(string full, string copy, CancellationToken token)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk))
            using (var dst = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None, Chunk))
            {
                var buffer = new byte[Chunk];
                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.AppendData(buffer, 0, read);
                    dst.Write(buffer, 0, read);
                }
            }
            return Convert.ToHexStringLower(sha.GetHashAndReset());
        }

        /// <summary>
        /// Makes sure the song has an envelope: hash first, decode only when there is none. OCE escapes only for
        /// <paramref name="ct"/>; running out of <paramref name="budget"/> returns normally.
        /// </summary>
        public WaveformOutcome EnsureFor(string full, CancellationToken ct, TimeSpan? budget = null,
            Func<string, CancellationToken, Func<TimeSpan>, WaveformEnvelope?>? analyse = null)
        {
            string file = Path.GetFileName(full);
            ct.ThrowIfCancellationRequested();
            FileInfo fi;
            string key, statKey;
            try
            {
                fi = new FileInfo(full);
                if (!fi.Exists) throw new FileNotFoundException();
                key = AiScoreCache.Key(full);
                statKey = StatKey(key, fi.Length, fi.LastWriteTimeUtc);
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Waveform failed for {File}: {Error}", file, ex.GetType().Name);
                return WaveformOutcome.Failed;
            }
            if (fi.Length > MaxScdBytes)
            {
                _noEnvelope.TryAdd(statKey, 0);
                if (_oversizeLogged.TryAdd(statKey, 0)) Logger.LogInfo("Waveform skipped for {File}: {Error}", file, "too large");
                return WaveformOutcome.NoEnvelope;
            }
            if (_noEnvelope.ContainsKey(statKey)) return WaveformOutcome.NoEnvelope;
            string? hash = CachedHash(key, fi);
            if (hash != null)
            {
                if (HasValidEnvelope(hash)) return WaveformOutcome.Present;
                if (_noEnvelope.ContainsKey("h:" + hash)) return WaveformOutcome.NoEnvelope;
            }

            var granted = budget ?? _fullBudget;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(granted);
            var sw = Stopwatch.StartNew();
            Func<TimeSpan> timeLeft = () => granted - sw.Elapsed;
            string? copy = null, copyHash = null;
            try
            {
                hash ??= HashFile(full, key, fi, limit.Token);
                if (HasValidEnvelope(hash)) return WaveformOutcome.Present;
                if (_noEnvelope.ContainsKey("h:" + hash)) return WaveformOutcome.NoEnvelope;

                Directory.CreateDirectory(_folder); // before the decode: a folder that can't be made fails cheaply
                copy = Path.Combine(_tempDir, $"pickles-wave-{Guid.NewGuid():N}.scd"); // .scd: ScdFile.Import branches on the extension
                copyHash = CopyAndHash(full, copy, limit.Token);
                Interlocked.Increment(ref _copiesMade);
                AfterCopied?.Invoke(full);
                if (copyHash != hash)
                {
                    _hashes.TryRemove(key, out _); // changed since it was hashed
                    if (HasValidEnvelope(copyHash)) return WaveformOutcome.Present;
                    if (_noEnvelope.ContainsKey("h:" + copyHash)) return WaveformOutcome.NoEnvelope;
                }

                var env = analyse != null
                    ? analyse(copy, limit.Token, timeLeft)
                    : ScdOggExtractor.WithExtractedOggFromCopy(copy, ogg => WaveformDecode.FromOgg(ogg, limit.Token), timeLeft, quietFfmpegLog: true);
                ct.ThrowIfCancellationRequested();
                if (env == null)
                {
                    Record(statKey, copyHash);
                    Logger.LogInfo("Waveform skipped for {File}: {Error}", file, "too short");
                    return WaveformOutcome.NoEnvelope;
                }
                try { WriteAtomic(copyHash, WaveformFile.Serialize(env)); }
                catch (Exception ex)
                {
                    Logger.LogWarn("Waveform not saved for {File}: {Error}", file, ex.GetType().Name);
                    return WaveformOutcome.Failed;
                }
                return WaveformOutcome.Written;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (!ct.IsCancellationRequested && LimitRanOut(ex, limit.IsCancellationRequested, sw.Elapsed, granted))
            {
                Logger.LogWarn("Waveform failed for {File}: {Error}", file, "timeout");
                if (granted < _fullBudget) return WaveformOutcome.Failed; // a shortened limit: try again with the full one
                Record(statKey, copyHash);
                return WaveformOutcome.NoEnvelope;
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Waveform failed for {File}: {Error}", file, ex.GetType().Name);
                if (!IsSessionFailure(ex)) return WaveformOutcome.Failed;
                Record(statKey, copyHash);
                return WaveformOutcome.NoEnvelope;
            }
            finally
            {
                if (copy != null) try { File.Delete(copy); } catch { }
            }
        }

        private void Record(string statKey, string? hash)
        {
            _noEnvelope.TryAdd(statKey, 0);
            if (hash != null) _noEnvelope.TryAdd("h:" + hash, 0);
        }

        /// <summary>Writes a temp file in the folder, then moves it over the envelope, so no reader sees half a file.</summary>
        internal void WriteAtomic(string hash, byte[] json, Action<string>? afterTempWritten = null)
        {
            Directory.CreateDirectory(_folder);
            string tmp = Path.Combine(_folder, $"{hash}.json.tmp-{Guid.NewGuid():N}");
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    fs.Write(json, 0, json.Length);
                afterTempWritten?.Invoke(tmp);
                File.Move(tmp, EnvelopePath(hash), overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }

        /// <summary>A rewritten song with the same audio keeps its envelope: copied to the new hash, the old one kept.</summary>
        internal bool CarryOver(string oldHash, string newHash)
        {
            if (oldHash == newHash || HasValidEnvelope(newHash) || !HasValidEnvelope(oldHash)) return false;
            WriteAtomic(newHash, File.ReadAllBytes(EnvelopePath(oldHash)));
            return true;
        }

        /// <summary>For the display: the song's envelope, or null. Hashes through the cache; I/O errors propagate.</summary>
        public WaveformEnvelope? TryLoad(string full)
        {
            var fi = new FileInfo(full);
            if (!fi.Exists) throw new FileNotFoundException();
            if (fi.Length > MaxScdBytes) return null;
            string key = AiScoreCache.Key(full);
            string hash = CachedHash(key, fi) ?? HashFile(full, key, fi, CancellationToken.None);
            return WaveformFile.TryRead(EnvelopePath(hash));
        }
    }
}
