using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>Why a lookup run ended early. InvalidKey and Refused mean the app needs updating.</summary>
    internal enum LookupStop { None, Cancelled, InvalidKey, Refused, Unreachable }

    /// <summary>The run's outside world, injected so it can be tested without fpcalc or the network.</summary>
    internal sealed record ArtistLookupDeps(
        Action<CancellationToken> GateEnter,
        Action GateExit,
        Func<string, CancellationToken, string> HashOf,
        Func<string, CancellationToken, Fingerprint> FingerprintOf,
        Func<Fingerprint, CancellationToken, Task<AcoustIdResponse>> Lookup,
        AcoustIdCache Cache);

    internal sealed class ArtistLookupResults
    {
        public Dictionary<string, IReadOnlyList<AcoustIdRecording>> Recordings { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ArtistSkip> Failures { get; } = new(StringComparer.OrdinalIgnoreCase);
        public SortedDictionary<string, int> RejectedByCode { get; } = new(StringComparer.Ordinal);
        public int CacheHits { get; set; }
        public int Queried { get; set; }
        public LookupStop Stop { get; set; }
        public int? StopCode { get; set; }

        /// <summary>"3×2, http 404×1": per-song rejections for the log.</summary>
        public string RejectedText => string.Join(", ", RejectedByCode.Select(kv => $"{kv.Key}×{kv.Value}"));
    }

    /// <summary>
    /// Look up artists, the background part: hash each song and check the cache; on a miss fingerprint it (one song at a time,
    /// under the library read gate) and hand it to a second stage that asks AcoustID. Any stop ends both stages.
    /// </summary>
    internal static class ArtistLookupRun
    {
        public const int ChannelSize = 4, UnreachableInARow = 5, LoggedWarnings = 10;

        private sealed record Item(string Path, string Hash, Fingerprint Fingerprint);

        public static async Task<ArtistLookupResults> RunAsync(IReadOnlyList<string> fullPaths, ArtistLookupDeps deps,
            IProgress<(int Done, int Total)>? progress, CancellationToken ct)
        {
            var results = new ArtistLookupResults();
            var paths = fullPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int done = 0, warnings = 0;
            LookupStop reason = LookupStop.None;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var channel = Channel.CreateBounded<Item>(ChannelSize);

            void Finished()
            {
                int n = Interlocked.Increment(ref done);
                progress?.Report((n, paths.Count));
            }

            void Fail(string path, ArtistSkip skip, string what, string error)
            {
                lock (results) results.Failures[path] = skip;
                if (Interlocked.Increment(ref warnings) <= LoggedWarnings)
                    Logger.LogWarn("Look up artists: {What} failed for {Path}: {Error}", what, path, error);
            }

            async Task Stage1()
            {
                Exception? error = null;
                try
                {
                    foreach (string path in paths)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        deps.GateEnter(stop.Token);
                        string hash;
                        Fingerprint fp;
                        try
                        {
                            hash = deps.HashOf(path, stop.Token);
                            if (deps.Cache.TryGet(hash) is { } hit)
                            {
                                lock (results) { results.Recordings[path] = hit; results.CacheHits++; }
                                Finished();
                                continue;
                            }
                            fp = deps.FingerprintOf(path, stop.Token);
                        }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
                        catch (Exception ex)
                        {
                            Fail(path, ArtistSkip.FingerprintFailed, "fingerprint", ex.Message);
                            Finished();
                            continue;
                        }
                        finally { deps.GateExit(); }
                        await channel.Writer.WriteAsync(new Item(path, hash, fp), stop.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) { error = ex; throw; }
                finally { channel.Writer.TryComplete(error is OperationCanceledException ? null : error); }
            }

            async Task Stage2()
            {
                try { await Stage2Loop().ConfigureAwait(false); }
                catch { stop.Cancel(); throw; } // never leave stage 1 blocked on a full channel
            }

            async Task Stage2Loop()
            {
                int streak = 0;
                await foreach (var item in channel.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    var r = await deps.Lookup(item.Fingerprint, stop.Token).ConfigureAwait(false);
                    lock (results) results.Queried++;
                    switch (r.Status)
                    {
                        case AcoustIdStatus.Ok or AcoustIdStatus.NotFound:
                            streak = 0;
                            lock (results) results.Recordings[item.Path] = r.Recordings;
                            deps.Cache.Set(item.Hash, r.Recordings);
                            deps.Cache.FlushIfDue();
                            break;
                        case AcoustIdStatus.Rejected:
                            string code = r.ErrorCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? $"http {r.HttpStatus}";
                            lock (results) results.RejectedByCode[code] = results.RejectedByCode.GetValueOrDefault(code) + 1;
                            Fail(item.Path, ArtistSkip.LookupFailed, "lookup", "rejected, " + code);
                            break;
                        case AcoustIdStatus.Unreachable:
                            Fail(item.Path, ArtistSkip.LookupFailed, "lookup", "no answer");
                            if (++streak >= UnreachableInARow) { reason = LookupStop.Unreachable; stop.Cancel(); }
                            break;
                        default: // InvalidKey, Refused: every later request would fail the same way
                            reason = r.Status == AcoustIdStatus.InvalidKey ? LookupStop.InvalidKey : LookupStop.Refused;
                            results.StopCode = r.ErrorCode;
                            stop.Cancel();
                            break;
                    }
                    Finished();
                    stop.Token.ThrowIfCancellationRequested();
                }
            }

            try
            {
                var first = Task.Run(Stage1, CancellationToken.None);
                var second = Stage2();
                try { await Task.WhenAll(first, second).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
            finally { deps.Cache.Flush(); }

            if (warnings > LoggedWarnings) Logger.LogWarn("Look up artists: {Count} more songs failed", warnings - LoggedWarnings);
            results.Stop = reason != LookupStop.None ? reason : ct.IsCancellationRequested ? LookupStop.Cancelled : LookupStop.None;
            return results;
        }
    }
}
