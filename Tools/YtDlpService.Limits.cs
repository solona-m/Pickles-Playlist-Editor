using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using System.Text;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Tools;

/// <summary>A track of a link set that stopped responding and was skipped.</summary>
public sealed record TimedOutTrack(int Index, string? Title);

/// <summary>An app-made failure whose message holds no path, so it can be logged.</summary>
internal sealed class DenoUpdateException(string message) : Exception(message);

public static partial class YtDlpService
{
    internal static readonly TimeSpan InfoProbeTimeout = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan UpdateCheckTimeout = TimeSpan.FromMinutes(10); // a full ~18 MB self-update on a slow link
    internal static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(180);
    internal static readonly TimeSpan ConvertStallTimeout = TimeSpan.FromMinutes(10);
    internal const int MaxStallResumes = 3;
    internal const int SmallOutputCap = 512 * 1024;
    internal const int ProbeOutputCap = 16 * 1024 * 1024;
    internal const int ErrorOutputCap = 512 * 1024;

    /// <summary>All the runs of one download: stalled items are skipped and the rest resumed.</summary>
    internal sealed record DownloadRunOutcome(int ExitCode, string Error, List<int> TimedOutItems, bool StoppedEarly, bool AnyStalled, IReadOnlySet<string> Excluded);

    /// <summary>The exception type, plus the message only for types whose messages carry no local path.</summary>
    internal static string SafeDetail(Exception ex) =>
        ex is HttpRequestException or InvalidDataException or DenoUpdateException
            ? $"{ex.GetType().Name}: {ex.Message}"
            : ex.GetType().Name;

    /// <summary>Reads to the end, keeping at most <paramref name="cap"/> chars; the rest is drained and dropped.</summary>
    internal static async Task<string> ReadCappedAsync(StreamReader reader, int cap, Action? onOverflow)
    {
        var sb = new StringBuilder();
        var buf = new char[4096];
        bool overflowed = false;
        int n;
        while ((n = await reader.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
        {
            int room = cap - sb.Length;
            if (room > 0) sb.Append(buf, 0, Math.Min(room, n));
            if (n > room && !overflowed)
            {
                overflowed = true;
                onOverflow?.Invoke();
            }
        }
        return sb.ToString();
    }

    private static readonly Regex ItemLine = new(@"^\[download\] Downloading (?:item|video) (\d+) of (\S+)", RegexOptions.Compiled);

    /// <summary>True for an item line whose count matches the run's; any other count means the position is unknown.</summary>
    internal static bool TryParseItemLine(string line, int expectedCount, out int item)
    {
        item = 0;
        var m = ItemLine.Match(line);
        if (!m.Success || !int.TryParse(m.Groups[2].Value, out int count) || count != expectedCount) return false;
        return int.TryParse(m.Groups[1].Value, out item) && item > 0;
    }

    /// <summary>True when a flat probe lists whole sets (a user's sets page, a channel's playlists or tabs) rather than tracks.</summary>
    internal static bool HasNestedEntries(JObject probe) =>
        probe["entries"] is JArray entries && entries.OfType<JObject>().Any(e =>
            string.Equals(e.Value<string>("_type"), "playlist", StringComparison.OrdinalIgnoreCase)
            || e["entries"] is JArray
            || string.Equals(e.Value<string>("ie_key"), "YoutubeTab", StringComparison.OrdinalIgnoreCase)
            || IsSetUrl(e["url"]?.Type == JTokenType.String ? e.Value<string>("url") : null));

    private static bool IsSetUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.AbsolutePath.Contains("/sets/", StringComparison.OrdinalIgnoreCase)
            || u.AbsolutePath.TrimEnd('/').Equals("/playlist", StringComparison.OrdinalIgnoreCase));

    internal static string? ProbeTitleAt(JObject probe, int index)
    {
        if (probe["entries"] is JArray entries)
            return index >= 1 && index <= entries.Count ? (entries[index - 1] as JObject)?.Value<string>("title") : null;
        return probe.Value<string>("title");
    }

    /// <summary>
    /// Deletes what a stalled run may have half written. Never throws: a file that can't be deleted
    /// goes into <paramref name="excluded"/> so it isn't imported.
    /// </summary>
    internal static void DeleteStalledFiles(string dir, bool numbered, int? abs, bool convertingAtStall, DateTime runStartUtc, ISet<string> excluded)
    {
        List<string> doomed;
        try
        {
            var oggs = Directory.GetFiles(dir, "*.ogg", SearchOption.TopDirectoryOnly);
            if (!numbered)
                doomed = oggs.ToList();
            else if (abs is { } i)
                doomed = oggs.Where(f => Path.GetFileName(f).StartsWith($"{i:D5} - ", StringComparison.Ordinal)).ToList();
            else if (convertingAtStall)
                doomed = oggs.Select(f => (f, t: File.GetLastWriteTimeUtc(f))).Where(x => x.t >= runStartUtc)
                    .OrderByDescending(x => x.t).Take(1).Select(x => x.f).ToList();
            else
                doomed = new();
        }
        catch (Exception ex)
        {
            Logger.LogWarn("Could not list the files of a stalled download: {Error}", SafeDetail(ex));
            return;
        }

        foreach (var file in doomed)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Delete(file);
                    break;
                }
                catch (Exception ex)
                {
                    if (attempt >= 3)
                    {
                        excluded.Add(file);
                        Logger.LogWarn("Could not delete the unfinished {File}, leaving it out: {Error}", Path.GetFileName(file), SafeDetail(ex));
                        break;
                    }
                }
                Thread.Sleep(250);
            }
        }
    }

    /// <summary>
    /// Runs a download; when a run stalls, skips the stuck item and resumes from the next one
    /// (at most <see cref="MaxStallResumes"/> times, and only when its position is known).
    /// With <paramref name="nested"/> sets the printed position belongs to an inner set, so nothing is
    /// deleted or resumed by number: what finished is kept and the download is reported as stopped early.
    /// </summary>
    internal static async Task<DownloadRunOutcome> RunWithStallResumeAsync(Func<string, int, Task<YtDlpRunResult>> runOnce,
        string firstItemsArg, bool numbered, int totalItems, string outputDirectory, CancellationToken ct, bool nested = false)
    {
        int start = 1, resumes = 0, exitCode = 0;
        string itemsArg = firstItemsArg;
        var error = new StringBuilder();
        var timedOut = new List<int>();
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool stoppedEarly = false, anyStalled = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var runStart = DateTime.UtcNow;
            var run = await runOnce(itemsArg, start).ConfigureAwait(false);
            if (run.ExitCode != 0) exitCode = run.ExitCode;
            if (run.Error.Length > 0 && error.Length < ErrorOutputCap)
            {
                if (error.Length > 0) error.Append(Environment.NewLine);
                error.Append(run.Error, 0, Math.Min(run.Error.Length, ErrorOutputCap - error.Length));
            }
            if (!run.Stalled) break;

            anyStalled = true;
            int? abs = nested && numbered ? null : run.LastItem is { } i ? start - 1 + i : (numbered ? null : 1);
            await Task.Run(() => DeleteStalledFiles(outputDirectory, numbered, abs, run.ConvertingAtStall, runStart, excluded)).ConfigureAwait(false);
            if (abs is { } a) timedOut.Add(a);
            if (!numbered || abs == null || abs >= totalItems || resumes >= MaxStallResumes)
            {
                stoppedEarly = numbered && (abs == null || abs < totalItems);
                break;
            }
            resumes++;
            start = abs.Value + 1;
            itemsArg = $"--playlist-items {start}:";
            Logger.LogWarn("Item {Item} stopped responding; skipping it and carrying on from item {Next}.", abs, start);
        }

        return new DownloadRunOutcome(anyStalled ? -1 : exitCode, error.ToString(), timedOut, stoppedEarly, anyStalled, excluded);
    }

    /// <summary>Shifts a resumed run's progress so it counts on from where it started.</summary>
    internal static YtDlpProgressInfo OffsetProgress(YtDlpProgressInfo p, int start, int totalItems) =>
        p.FallbackTitle != null ? p : new YtDlpProgressInfo
        {
            Stage = p.Stage,
            Current = p.Current + start - 1,
            Total = totalItems,
            Percent = p.Percent,
        };

    internal static readonly TimeSpan ToolReadStall = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan ToolDownloadTotal = TimeSpan.FromMinutes(10);

    /// <summary>Downloads to a .part file and moves it into place only when complete. A read stall or the total limit throws.</summary>
    internal static async Task DownloadToFileAtomicAsync(HttpClient client, string url, string path, TimeSpan? readStall = null, TimeSpan? total = null)
    {
        string part = $"{path}.{Guid.NewGuid():N}.part";
        var stallLimit = readStall ?? ToolReadStall;
        try
        {
            using var overall = new CancellationTokenSource(total ?? ToolDownloadTotal);
            HttpResponseMessage headers;
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(overall.Token))
            {
                wait.CancelAfter(stallLimit);
                headers = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, wait.Token).ConfigureAwait(false);
            }
            using (var response = headers)
            {
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStreamAsync(overall.Token).ConfigureAwait(false);
                await using (body.ConfigureAwait(false))
                {
                    var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    await using (file.ConfigureAwait(false))
                    {
                        var buf = new byte[81920];
                        while (true)
                        {
                            using var stall = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
                            stall.CancelAfter(stallLimit);
                            int n = await body.ReadAsync(buf, stall.Token).ConfigureAwait(false);
                            if (n == 0) break;
                            await file.WriteAsync(buf.AsMemory(0, n), overall.Token).ConfigureAwait(false);
                        }
                    }
                }
            }
            File.Move(part, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(part); } catch (Exception) { }
        }
    }
}
