using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor.Utils;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Pickles_Playlist_Editor.Tools;

internal sealed record DenoUpdaterLimits(TimeSpan Api, TimeSpan ReadStall, TimeSpan Total, TimeSpan Version, long MaxZipBytes)
{
    public static readonly DenoUpdaterLimits Default = new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(30),
        TimeSpan.FromSeconds(60), 200L * 1024 * 1024);
}

/// <summary>
/// Installs deno.exe, and keeps it current with a check at most once a day that runs in the background.
/// The new exe is unpacked and verified beside the old one and swapped in by rename, under a lock file.
/// </summary>
internal sealed class DenoUpdater
{
    internal const string ExeName = "deno.exe";
    internal const string NewName = "deno.new.exe";
    internal const string OldName = "deno.exe.old";
    internal const string StampFileName = "deno-update-check.txt";
    internal const string LockFileName = "deno-update.lock";
    private const string LegacyZipName = "deno.zip";
    private const string AssetName = "deno-x86_64-pc-windows-msvc.zip";
    internal const string ApiUrl = "https://api.github.com/repos/denoland/deno/releases/latest";
    internal const string LatestZipUrl = "https://github.com/denoland/deno/releases/latest/download/" + AssetName;
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    private const int MaxApiBytes = 1024 * 1024;

    private readonly string _dir;
    private readonly HttpMessageHandler? _handler;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string, CancellationToken, Task<string?>> _readVersion;
    private readonly DenoUpdaterLimits _limits;

    public DenoUpdater(string toolDir, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null,
        Func<string, CancellationToken, Task<string?>>? readVersion = null, DenoUpdaterLimits? limits = null)
    {
        _dir = toolDir;
        _handler = handler;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _limits = limits ?? DenoUpdaterLimits.Default;
        _readVersion = readVersion ?? RunVersionAsync;
    }

    private string PathOf(string name) => Path.Combine(_dir, name);
    internal static string TagZipUrl(Version v) => $"https://github.com/denoland/deno/releases/download/v{v.ToString(3)}/{AssetName}";

    /// <summary>
    /// Recovers from an interrupted update and installs deno inline if it is missing (throws on failure).
    /// Otherwise returns the background daily check without awaiting it.
    /// </summary>
    public async Task<Task> EnsureAsync(SingleFlight backgroundFlight)
    {
        using (var held = TryTakeLock())
        {
            if (held == null)
            {
                Logger.LogInfo("Deno update in progress, continuing.");
                return Task.CompletedTask;
            }
            Recover();
            if (!File.Exists(PathOf(ExeName)))
            {
                await FreshInstallAsync().ConfigureAwait(false);
                return Task.CompletedTask;
            }
        }
        return backgroundFlight.RunAsync(() => Task.Run(UpdateIfDueAsync));
    }

    /// <summary>The daily check. Never throws.</summary>
    public async Task UpdateIfDueAsync()
    {
        try
        {
            if (!IsDue(ReadStamp(), _now())) return;
            WriteStamp(); // before the network, so a failing check also waits a day

            using var client = CreateClient();
            var latest = await GetLatestAsync(client).ConfigureAwait(false);
            if (latest == null)
            {
                Logger.LogWarn("Deno update check: no readable version in GitHub's answer.");
                return;
            }
            var installed = ParseDenoVersion(await ReadVersionSafeAsync(PathOf(ExeName)).ConfigureAwait(false));
            if (installed != null && installed >= latest) return;

            using var held = TryTakeLock();
            if (held == null)
            {
                Logger.LogInfo("Deno update skipped: another update is in progress.");
                return;
            }
            await InstallAsync(client, TagZipUrl(latest), latest).ConfigureAwait(false);
            Logger.LogInfo("Deno {Old} → {New}", installed?.ToString(3) ?? "unreadable", latest.ToString(3));
        }
        catch (Exception ex)
        {
            Logger.LogWarn("Deno update failed (keeping the installed version): {Error}", YtDlpService.SafeDetail(ex));
        }
    }

    private async Task FreshInstallAsync()
    {
        using var client = CreateClient();
        Version? latest = null;
        try { latest = await GetLatestAsync(client).ConfigureAwait(false); }
        catch (Exception ex) { Logger.LogWarn("Deno version lookup failed, using the latest download link: {Error}", YtDlpService.SafeDetail(ex)); }
        await InstallAsync(client, latest != null ? TagZipUrl(latest) : LatestZipUrl, latest).ConfigureAwait(false);
        WriteStamp();
    }

    internal static bool IsDue(string? stampText, DateTimeOffset now)
    {
        if (!DateTimeOffset.TryParseExact(stampText?.Trim(), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last))
            return true;
        return last > now || now - last >= CheckInterval;
    }

    private static readonly Regex DenoVersionLine = new(@"^deno (\d+)\.(\d+)\.(\d+)", RegexOptions.Multiline);
    private static readonly Regex TagPattern = new(@"^v(\d+)\.(\d+)\.(\d+)$");

    internal static Version? ParseDenoVersion(string? output)
    {
        var m = output == null ? null : DenoVersionLine.Match(output);
        return m is { Success: true } ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null;
    }

    internal static Version? ParseLatestTag(string json)
    {
        try
        {
            var tag = JObject.Parse(json).Value<string>("tag_name");
            var m = tag == null ? null : TagPattern.Match(tag);
            return m is { Success: true } ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null;
        }
        catch (Exception) { return null; }
    }

    private HttpClient CreateClient()
    {
        var client = _handler == null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
        client.Timeout = Timeout.InfiniteTimeSpan; // each step has its own limit
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PicklesPlaylistEditor/" + AppVersion.Display.Replace(' ', '-'));
        return client;
    }

    private async Task<Version?> GetLatestAsync(HttpClient client)
    {
        using var cts = new CancellationTokenSource(_limits.Api);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new DenoUpdateException($"GitHub API answered {(int)response.StatusCode}");
        if (response.Content.Headers.ContentLength > MaxApiBytes)
            throw new DenoUpdateException("GitHub API answer too large");
        var body = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        await using var bodyScope = body.ConfigureAwait(false);
        var buf = new byte[MaxApiBytes + 1];
        int got = 0, n;
        while (got < buf.Length && (n = await body.ReadAsync(buf.AsMemory(got), cts.Token).ConfigureAwait(false)) > 0)
            got += n;
        if (got > MaxApiBytes)
            throw new DenoUpdateException("GitHub API answer too large");
        return ParseLatestTag(Encoding.UTF8.GetString(buf, 0, got));
    }

    /// <summary>Downloads, unpacks and verifies the new exe, then swaps it in. Throws on failure; leaves no temp file.</summary>
    private async Task InstallAsync(HttpClient client, string url, Version? expected)
    {
        string part = PathOf($"deno.{Guid.NewGuid():N}.zip.part");
        string fresh = PathOf(NewName);
        try
        {
            using var total = new CancellationTokenSource(_limits.Total);
            HttpResponseMessage headers;
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(total.Token))
            {
                wait.CancelAfter(_limits.ReadStall);
                headers = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, wait.Token).ConfigureAwait(false);
            }
            using (var response = headers)
            {
                if (!response.IsSuccessStatusCode)
                    throw new DenoUpdateException($"deno download answered {(int)response.StatusCode}");
                if (response.Content.Headers.ContentLength > _limits.MaxZipBytes)
                    throw new DenoUpdateException("deno download too large");
                var body = await response.Content.ReadAsStreamAsync(total.Token).ConfigureAwait(false);
                await using var bodyScope = body.ConfigureAwait(false);
                var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using var fileScope = file.ConfigureAwait(false);
                var buf = new byte[81920];
                long got = 0;
                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
                    stall.CancelAfter(_limits.ReadStall);
                    int n = await body.ReadAsync(buf, stall.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    got += n;
                    if (got > _limits.MaxZipBytes) throw new DenoUpdateException("deno download too large");
                    await file.WriteAsync(buf.AsMemory(0, n), total.Token).ConfigureAwait(false);
                }
            }

            await Task.Run(() => ExtractExe(part, fresh, _limits.MaxZipBytes * 4)).ConfigureAwait(false);
            var version = ParseDenoVersion(await ReadVersionSafeAsync(fresh).ConfigureAwait(false))
                ?? throw new DenoUpdateException("the new deno.exe did not report a version");
            if (expected != null && version != expected)
                throw new DenoUpdateException($"version mismatch: expected {expected.ToString(3)}, got {version.ToString(3)}");
            Swap(fresh);
        }
        finally
        {
            TryDelete(part);
            TryDelete(fresh);
        }
    }

    // Only the root deno.exe entry is ever written, and only to deno.new.exe.
    private static void ExtractExe(string zipPath, string target, long maxBytes)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName == ExeName) ?? throw new DenoUpdateException("zip has no deno.exe");
        if (entry.Length > maxBytes) throw new DenoUpdateException("deno.exe in the zip is too large");
        // Counted copy: the declared size could lie.
        using var src = entry.Open();
        using var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        var buf = new byte[81920];
        long written = 0;
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            written += n;
            if (written > maxBytes) throw new DenoUpdateException("deno.exe in the zip is too large");
            dst.Write(buf, 0, n);
        }
    }

    // A running exe can be renamed but not overwritten.
    private void Swap(string fresh)
    {
        string exe = PathOf(ExeName), old = PathOf(OldName);
        bool hadExe = File.Exists(exe);
        if (hadExe)
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
        }
        try
        {
            File.Move(fresh, exe);
        }
        catch (Exception)
        {
            if (hadExe)
            {
                try { File.Move(old, exe); }
                catch (Exception ex) { Logger.LogWarn("Could not put the old deno.exe back: {Error}", YtDlpService.SafeDetail(ex)); }
            }
            throw;
        }
        if (hadExe) TryDelete(old);
    }

    /// <summary>Cleans up after an interrupted install or update. Never throws; call with the lock held.</summary>
    private void Recover()
    {
        string exe = PathOf(ExeName), old = PathOf(OldName);
        if (!File.Exists(exe) && File.Exists(old))
        {
            try
            {
                File.Move(old, exe);
                Logger.LogInfo("Restored deno.exe after an interrupted update.");
            }
            catch (Exception ex) { Logger.LogWarn("Could not restore {File}: {Error}", Path.GetFileName(old), YtDlpService.SafeDetail(ex)); }
        }

        var leftovers = new List<string> { PathOf(NewName), PathOf(LegacyZipName) };
        try { leftovers.AddRange(Directory.GetFiles(_dir, "deno.*.zip.part")); }
        catch (Exception ex) { Logger.LogWarn("Could not list deno leftovers: {Error}", YtDlpService.SafeDetail(ex)); }
        if (File.Exists(exe)) leftovers.Add(old);

        foreach (var file in leftovers)
        {
            if (!File.Exists(file)) continue;
            try { File.Delete(file); }
            catch (Exception ex) { Logger.LogWarn("Could not remove {File}: {Error}", Path.GetFileName(file), YtDlpService.SafeDetail(ex)); }
        }
    }

    /// <summary>The lock file, or null when another update (in any app instance) holds it. Never waits.</summary>
    private FileStream? TryTakeLock()
    {
        try
        {
            Directory.CreateDirectory(_dir);
            return new FileStream(PathOf(LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private string? ReadStamp()
    {
        try { return File.Exists(PathOf(StampFileName)) ? File.ReadAllText(PathOf(StampFileName)) : null; }
        catch (Exception) { return null; }
    }

    private void WriteStamp()
    {
        try { File.WriteAllText(PathOf(StampFileName), _now().ToString("O", CultureInfo.InvariantCulture)); }
        catch (Exception ex) { Logger.LogWarn("Could not save the deno check time: {Error}", YtDlpService.SafeDetail(ex)); }
    }

    private async Task<string?> ReadVersionSafeAsync(string exe)
    {
        if (!File.Exists(exe)) return null;
        try
        {
            using var cts = new CancellationTokenSource(_limits.Version);
            return await _readVersion(exe, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception) { return null; }
    }

    private async Task<string?> RunVersionAsync(string exe, CancellationToken ct) =>
        await YtDlpService.RunProcessAsync(exe, "--version", _limits.Version, ct, maxOutputChars: YtDlpService.SmallOutputCap).ConfigureAwait(false);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }
}
