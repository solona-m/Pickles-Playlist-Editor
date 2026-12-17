using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>
    /// What a lookup came to. InvalidKey and Refused stop a run (the app needs updating); Rejected is this song only;
    /// Unreachable is still failing after every retry.
    /// </summary>
    internal enum AcoustIdStatus { Ok, NotFound, InvalidKey, Refused, Rejected, Unreachable }

    internal sealed record AcoustIdResponse(AcoustIdStatus Status, IReadOnlyList<AcoustIdRecording> Recordings, int? ErrorCode, int HttpStatus);

    /// <summary>AcoustID's lookup: one POST per fingerprint, paced to 3 a second, with retries for passing failures.</summary>
    internal sealed class AcoustIdClient : IDisposable
    {
        public const string Endpoint = "https://api.acoustid.org/v2/lookup";
        public const int MaxAttempts = 3, MaxResponseBytes = 1 << 20, MaxRecordings = 8;
        private const int MaxWarnings = 10;
        private int _warnings, _logged;
        internal int LoggedWarnings => _logged;
        public static readonly TimeSpan MinGap = TimeSpan.FromMilliseconds(334), RequestTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

        internal enum Verdict { Ok, NotFound, InvalidKey, Refused, Rejected, Transient }

        // Codes from acoustid-server's api/errors.py. Refused codes are about the request itself, so every song would fail.
        private static readonly HashSet<int> RefusedCodes = [1, 2, 6, 7, 9, 10, 11, 12, 15, 16, 20, 21];

        private readonly HttpClient _http;
        private readonly string _key;
        private readonly RequestPacer _pacer;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        public AcoustIdClient(string key, HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? delay = null,
            Func<DateTime>? clock = null)
        {
            _key = key;
            _delay = delay ?? Task.Delay;
            _pacer = new RequestPacer(clock ?? (() => DateTime.UtcNow), _delay);
            _http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            _http.Timeout = Timeout.InfiniteTimeSpan; // each request gets its own limit below
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("PicklesPlaylistEditor/" + AppVersion.Display.Replace(' ', '-'));
        }

        public void Dispose() => _http.Dispose();

        /// <summary>Error code first, then HTTP status. Network errors and timeouts arrive as status 0.</summary>
        internal static Verdict Classify(int httpStatus, int? errorCode, bool okBody)
        {
            if (okBody) return Verdict.Ok;
            switch (errorCode)
            {
                case 4 or 17: return Verdict.InvalidKey;
                case 18: return Verdict.NotFound;
                case 5 or 13 or 14: return Verdict.Transient;
                case int c when RefusedCodes.Contains(c): return Verdict.Refused;
                case not null: return Verdict.Rejected;
            }
            return httpStatus is 0 or 429 or >= 500 ? Verdict.Transient : Verdict.Rejected;
        }

        public async Task<AcoustIdResponse> LookupAsync(int duration, string fingerprint, CancellationToken ct)
        {
            int status = 0;
            int? code = null;
            for (int attempt = 1; ; attempt++)
            {
                await _pacer.WaitAsync(ct).ConfigureAwait(false);
                (status, string? body) = await SendOnceAsync(duration, fingerprint, ct).ConfigureAwait(false);
                var parsed = body == null ? null : Parse(body);
                code = parsed?.ErrorCode;
                switch (Classify(status, code, parsed?.Ok == true))
                {
                    case Verdict.Ok: return new(AcoustIdStatus.Ok, parsed!.Recordings, null, status);
                    case Verdict.NotFound: return new(AcoustIdStatus.NotFound, [], code, status);
                    case Verdict.InvalidKey: return new(AcoustIdStatus.InvalidKey, [], code, status);
                    case Verdict.Refused: return new(AcoustIdStatus.Refused, [], code, status);
                    case Verdict.Rejected: return new(AcoustIdStatus.Rejected, [], code, status);
                }
                if (attempt >= MaxAttempts) return new(AcoustIdStatus.Unreachable, [], code, status);
                await _delay(Backoff[attempt - 1], ct).ConfigureAwait(false);
            }
        }

        // The key goes only in the form body, never in the URL or a log line.
        private async Task<(int Status, string? Body)> SendOnceAsync(int duration, string fingerprint, CancellationToken ct)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(RequestTimeout);
            try
            {
                using var form = new FormUrlEncodedContent(
                [
                    new("client", _key), new("meta", "recordings"), new("duration", duration.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new("fingerprint", fingerprint), new("format", "json"),
                ]);
                using var response = await _http.PostAsync(Endpoint, form, limit.Token).ConfigureAwait(false);
                return ((int)response.StatusCode, await ReadCappedAsync(response.Content, limit.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                if (Interlocked.Increment(ref _warnings) <= MaxWarnings)
                {
                    Interlocked.Increment(ref _logged);
                    Logger.LogWarn("Look up artists: AcoustID request failed: {Error}", ex.GetType().Name);
                }
                return (0, null);
            }
        }

        // Null when the body is bigger than the cap: then the status alone decides.
        private static async Task<string?> ReadCappedAsync(HttpContent content, CancellationToken ct)
        {
            if (content.Headers.ContentLength > MaxResponseBytes) return null;
            await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) return null;
                buffer.Write(chunk, 0, read);
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        internal sealed record Parsed(bool Ok, int? ErrorCode, IReadOnlyList<AcoustIdRecording> Recordings);

        /// <summary>
        /// The response body, or null when it isn't AcoustID JSON. Recordings without a title or artists are dropped first,
        /// then the first 8 are kept, each with the full artist credit (names plus join phrases).
        /// </summary>
        internal static Parsed? Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var st) || st.ValueKind != JsonValueKind.String) return null;
                if (st.GetString() != "ok")
                {
                    int? code = root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object
                        && err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out int n) ? n : null;
                    return new Parsed(false, code, []);
                }
                var recs = new List<AcoustIdRecording>();
                if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
                {
                    foreach (var res in results.EnumerateArray())
                    {
                        if (res.ValueKind != JsonValueKind.Object || !res.TryGetProperty("score", out var sc) || sc.ValueKind != JsonValueKind.Number
                            || !sc.TryGetDouble(out double score) || !double.IsFinite(score)) continue;
                        if (!res.TryGetProperty("recordings", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                        foreach (var rec in list.EnumerateArray())
                            if (Recording(rec, score) is { } r) recs.Add(r);
                    }
                }
                return new Parsed(true, null, recs.Count > MaxRecordings ? recs.GetRange(0, MaxRecordings) : recs);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
        }

        private static AcoustIdRecording? Recording(JsonElement rec, double score)
        {
            if (rec.ValueKind != JsonValueKind.Object) return null;
            string title = rec.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
            if (title.Length == 0 || !rec.TryGetProperty("artists", out var artists) || artists.ValueKind != JsonValueKind.Array) return null;
            var credit = new StringBuilder();
            string pendingJoin = "";
            int count = 0;
            foreach (var a in artists.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(name.GetString())) continue; // a join phrase only sits between two names
                if (count++ > 0) credit.Append(pendingJoin);
                credit.Append(name.GetString());
                pendingJoin = a.TryGetProperty("joinphrase", out var join) && join.ValueKind == JsonValueKind.String ? join.GetString() ?? "" : "";
            }
            return count == 0 ? null : new AcoustIdRecording(score, title, credit.ToString().Trim());
        }
    }

    /// <summary>Request starts at least <see cref="AcoustIdClient.MinGap"/> apart, retries included.</summary>
    internal sealed class RequestPacer(Func<DateTime> clock, Func<TimeSpan, CancellationToken, Task> delay)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private DateTime _last = DateTime.MinValue;

        public async Task WaitAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var due = _last == DateTime.MinValue ? clock() : _last + AcoustIdClient.MinGap;
                var now = clock();
                if (due > now) await delay(due - now, ct).ConfigureAwait(false);
                _last = clock();
            }
            finally { _gate.Release(); }
        }
    }
}
