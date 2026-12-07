using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Xunit;
using static ScdAudioTests.YtDlpLimitsTests;

namespace ScdAudioTests;

/// <summary>Daily, atomic deno.exe update (no network: fake handler, clock and version reader).</summary>
public class DenoUpdaterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pickles-deno-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _dir;
    private DateTimeOffset _now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public DenoUpdaterTests()
    {
        _dir = Path.Combine(_root, "tools");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (Exception) { } }

    private string P(string name) => Path.Combine(_dir, name);
    private static readonly byte[] OldBytes = Encoding.ASCII.GetBytes("old deno");
    private static readonly byte[] NewBytes = Encoding.ASCII.GetBytes("new deno");

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }
        return ms.ToArray();
    }

    private static string Tag(string v) => "{\"tag_name\":\"v" + v + "\"}";

    /// <summary>Routes the API and zip URLs; records every request.</summary>
    private sealed class Fake : HttpMessageHandler
    {
        public readonly List<string> Urls = new();
        public readonly List<string> Agents = new();
        public Func<CancellationToken, Task<HttpResponseMessage>>? Api;
        public Func<string, CancellationToken, Task<HttpResponseMessage>>? Zip;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString();
            lock (Urls)
            {
                Urls.Add(url);
                Agents.Add(request.Headers.UserAgent.ToString());
            }
            if (url == DenoUpdater.ApiUrl)
                return Api?.Invoke(ct) ?? Task.FromException<HttpResponseMessage>(new HttpRequestException("no api"));
            return Zip?.Invoke(url, ct) ?? Task.FromException<HttpResponseMessage>(new HttpRequestException("no zip"));
        }

        public int ZipRequests { get { lock (Urls) return Urls.Count(u => u != DenoUpdater.ApiUrl); } }
        public int ApiRequests { get { lock (Urls) return Urls.Count(u => u == DenoUpdater.ApiUrl); } }
    }

    private static Task<HttpResponseMessage> Ok(string body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    private static Task<HttpResponseMessage> Ok(byte[] body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    private static Task<HttpResponseMessage> Ok(Stream body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });

    // Version reader: installed deno.exe reports `installed`; deno.new.exe reports `fresh`.
    private Func<string, CancellationToken, Task<string?>> Versions(string? installed, string? fresh) => (exe, _) =>
        Task.FromResult(Path.GetFileName(exe) == DenoUpdater.NewName
            ? fresh == null ? null : $"deno {fresh} (stable, release, x86_64-pc-windows-msvc)"
            : installed == null ? null : $"deno {installed} (stable, release, x86_64-pc-windows-msvc)");

    private static readonly DenoUpdaterLimits Fast = new(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5), 200L * 1024 * 1024);

    private DenoUpdater Updater(Fake fake, string? installed = "2.1.0", string? fresh = "2.2.0", DenoUpdaterLimits? limits = null) =>
        new(_dir, fake, () => _now, Versions(installed, fresh), limits ?? DenoUpdaterLimits.Default);

    private Fake NewerRelease(byte[]? zip = null) => new()
    {
        Api = _ => Ok(Tag("2.2.0")),
        Zip = (_, _) => Ok(zip ?? Zip(("deno.exe", NewBytes))),
    };

    private void InstallOld() => File.WriteAllBytes(P("deno.exe"), OldBytes);

    private void AssertNoLeftovers()
    {
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
        Assert.False(File.Exists(P(DenoUpdater.NewName)));
        Assert.False(File.Exists(P(DenoUpdater.LockFileName)));
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-7]
    public async Task NewerRelease_DownloadsAndSwapsAtomically()
    {
        InstallOld();
        var fake = NewerRelease();
        await Updater(fake).UpdateIfDueAsync();
        Assert.Equal(NewBytes, File.ReadAllBytes(P("deno.exe")));
        AssertNoLeftovers();
        Assert.False(File.Exists(P(DenoUpdater.OldName)));
        Assert.Equal(new[] { DenoUpdater.ApiUrl, "https://github.com/denoland/deno/releases/download/v2.2.0/deno-x86_64-pc-windows-msvc.zip" }, fake.Urls);
        Assert.Equal(_now, DateTimeOffset.Parse(File.ReadAllText(P(DenoUpdater.StampFileName))));
        Assert.All(fake.Agents, a => Assert.StartsWith("PicklesPlaylistEditor/", a));
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-7] [EDGE-ytdlp-limits-stop-deno-26]
    public async Task SameOrOlderOrBadTag_NoDownload()
    {
        foreach (var body in new[] { Tag("2.1.0"), Tag("2.0.9"), "{\"name\":\"x\"}", "not json", "{\"tag_name\":\"latest\"}" })
        {
            InstallOld();
            File.Delete(P(DenoUpdater.StampFileName));
            var fake = new Fake { Api = _ => Ok(body), Zip = (_, _) => Ok(Zip(("deno.exe", NewBytes))) };
            await Updater(fake).UpdateIfDueAsync();
            Assert.Equal(1, fake.ApiRequests);
            Assert.Equal(0, fake.ZipRequests);
            Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
        }
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-7] [EDGE-ytdlp-limits-stop-deno-24] [EDGE-ytdlp-limits-stop-deno-33]
    public async Task Daily_IsDueAndSecondCallSkips()
    {
        Assert.True(DenoUpdater.IsDue(null, _now));
        Assert.True(DenoUpdater.IsDue("garbage", _now));
        Assert.False(DenoUpdater.IsDue(_now.AddHours(-23).AddMinutes(-59).ToString("O"), _now));
        Assert.True(DenoUpdater.IsDue(_now.AddHours(-24).ToString("O"), _now));
        Assert.True(DenoUpdater.IsDue(_now.AddHours(1).ToString("O"), _now));

        InstallOld();
        var fake = new Fake { Api = _ => Ok(Tag("2.1.0")) };
        var updater = Updater(fake);
        await updater.UpdateIfDueAsync();
        await updater.UpdateIfDueAsync();
        Assert.Equal(1, fake.ApiRequests);
        _now = _now.AddHours(24);
        await updater.UpdateIfDueAsync();
        Assert.Equal(2, fake.ApiRequests);

        // A running background check is shared.
        _now = _now.AddHours(24);
        var gate = new TaskCompletionSource();
        var blocked = new Fake { Api = async ct => { await gate.Task.WaitAsync(ct); return await Ok(Tag("2.1.0")); } };
        var flight = new SingleFlight();
        var slow = Updater(blocked, limits: DenoUpdaterLimits.Default);
        var a = await slow.EnsureAsync(flight);
        var b = await slow.EnsureAsync(flight);
        Assert.Same(a, b);
        gate.SetResult();
        await a;
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-7]
    public async Task HttpClient_PerCall_HandlerReused()
    {
        InstallOld();
        var fake = new Fake { Api = _ => Ok(Tag("2.1.0")) };
        var updater = Updater(fake);
        await updater.UpdateIfDueAsync();
        _now = _now.AddHours(24);
        await updater.UpdateIfDueAsync();
        Assert.Equal(2, fake.ApiRequests); // the handler wasn't disposed by the first call

        string src = Src("Tools", "DenoUpdater.cs");
        Assert.DoesNotContain("IDisposable", src);
        Assert.Contains("disposeHandler: false", src);
        Assert.Equal(2, Regex.Matches(src, @"using var client = CreateClient\(\);").Count);
        Assert.Single(Regex.Matches(src, @"new HttpClient\(_handler, disposeHandler: false\)"));
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-8] [EDGE-ytdlp-limits-stop-deno-37]
    public async Task Ensure_DoesNotWaitForBackgroundUpdate()
    {
        InstallOld();
        var gate = new TaskCompletionSource();
        var fake = NewerRelease();
        fake.Api = async ct => { await gate.Task.WaitAsync(ct); return await Ok(Tag("2.2.0")); };
        var sw = Stopwatch.StartNew();
        var bg = await Updater(fake).EnsureAsync(new SingleFlight());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
        Assert.False(bg.IsCompleted);
        gate.SetResult();
        await bg.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(NewBytes, File.ReadAllBytes(P("deno.exe")));
    }

    /// <summary>A body that serves <paramref name="first"/> bytes, then blocks until cancelled or released.</summary>
    private sealed class BlockingStream(byte[] first, Task? release = null) : Stream
    {
        private int _pos;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pos < first.Length)
            {
                int n = Math.Min(buffer.Length, first.Length - _pos);
                first.AsMemory(_pos, n).CopyTo(buffer);
                _pos += n;
                return n;
            }
            if (release != null) { await release.WaitAsync(ct); return 0; }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-8] [EDGE-ytdlp-limits-stop-deno-31]
    public async Task FailuresNeverThrow_KeepOld_StampWritten()
    {
        var cases = new List<(string Name, Fake Fake)>
        {
            ("403", new Fake { Api = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)) }),
            ("500", new Fake { Api = _ => Ok(Tag("2.2.0")), Zip = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)) }),
            ("transport", new Fake { Api = _ => Task.FromException<HttpResponseMessage>(new HttpRequestException("down")) }),
            ("hanging api", new Fake { Api = async ct => { await Task.Delay(Timeout.Infinite, ct); return null!; } }),
            ("big api", new Fake { Api = _ => Ok(new string(' ', 1024 * 1024 + 10) + Tag("2.2.0")) }),
            ("read stall", new Fake { Api = _ => Ok(Tag("2.2.0")), Zip = (_, _) => Ok(new BlockingStream(new byte[100])) }),
        };
        foreach (var (name, fake) in cases)
        {
            InstallOld();
            File.Delete(P(DenoUpdater.StampFileName));
            var sw = Stopwatch.StartNew();
            await Updater(fake, limits: Fast).UpdateIfDueAsync();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{name} took {sw.Elapsed}");
            Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
            AssertNoLeftovers();
            Assert.True(File.Exists(P(DenoUpdater.StampFileName)), name);
        }

        // Total limit: a slow trickle that never stalls long enough to trip the read limit.
        InstallOld();
        File.Delete(P(DenoUpdater.StampFileName));
        var trickle = new Fake { Api = _ => Ok(Tag("2.2.0")), Zip = (_, _) => Ok(new TrickleStream()) };
        var limits = Fast with { ReadStall = TimeSpan.FromSeconds(1), Total = TimeSpan.FromMilliseconds(300) };
        var t = Stopwatch.StartNew();
        await Updater(trickle, limits: limits).UpdateIfDueAsync();
        Assert.True(t.Elapsed < TimeSpan.FromSeconds(3), $"total took {t.Elapsed}");
        Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
        AssertNoLeftovers();

        Assert.Equal(TimeSpan.FromMinutes(30), DenoUpdaterLimits.Default.Total);
        Assert.Equal(TimeSpan.FromSeconds(30), DenoUpdaterLimits.Default.ReadStall);
        Assert.Equal(TimeSpan.FromSeconds(20), DenoUpdaterLimits.Default.Api);
    }

    private sealed class TrickleStream : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(50, ct);
            buffer.Span[0] = 1;
            return 1;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-8]
    public void Wiring_BackgroundUpdateNotAwaited()
    {
        string core = Method(Src("Tools", "YtDlpService.cs"), "private static async Task EnsureUpToDateCoreAsync");
        Assert.Contains("_ = await new DenoUpdater(ToolDirectory).EnsureAsync(DenoUpdateFlight)", core);
        string svc = Src("Tools", "YtDlpService.cs");
        Assert.Contains("private static readonly SingleFlight DenoUpdateFlight = new();", svc);
        Assert.Contains("private static readonly SingleFlight UpdateFlight = new();", svc);

        string src = Src("Tools", "DenoUpdater.cs");
        Assert.Matches(@"return backgroundFlight\.RunAsync\(\(\) => Task\.Run\(UpdateIfDueAsync\)\);", src);
        Assert.DoesNotMatch(@"await backgroundFlight", src);
        Assert.Contains("catch (Exception ex)", Method(src, "public async Task UpdateIfDueAsync"));

        // Every await (outside comments) is configured off the caller's context.
        string code = string.Join("\n", src.Split('\n').Select(l => Regex.Replace(l, @"//.*$", "")));
        int awaits = Regex.Matches(code, @"\bawait (?!using\b)").Count;
        int configured = Regex.Matches(code, @"\bawait (?!using\b)[^;]*\.ConfigureAwait\(false\)").Count;
        Assert.True(awaits > 0);
        Assert.Equal(awaits, configured);
        foreach (Match m in Regex.Matches(code, @"\bawait using\b[^;]*;"))
            Assert.Contains(".ConfigureAwait(false)", m.Value);
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-9] [EDGE-ytdlp-limits-stop-deno-30]
    public async Task Recovery_RestoresOldAndCleansLeftovers()
    {
        File.WriteAllBytes(P(DenoUpdater.OldName), OldBytes);
        File.WriteAllText(P(DenoUpdater.StampFileName), _now.ToString("O"));
        File.WriteAllText(P("deno.ab12.zip.part"), "x");
        File.WriteAllText(P(DenoUpdater.NewName), "x");
        File.WriteAllText(P("deno.zip"), "x");
        var fake = new Fake();
        var bg = await Updater(fake).EnsureAsync(new SingleFlight());
        await bg;
        Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
        Assert.Empty(fake.Urls);
        Assert.False(File.Exists(P("deno.ab12.zip.part")));
        Assert.False(File.Exists(P(DenoUpdater.NewName)));
        Assert.False(File.Exists(P("deno.zip")));

        File.WriteAllBytes(P(DenoUpdater.OldName), OldBytes);
        await await Updater(fake).EnsureAsync(new SingleFlight());
        Assert.False(File.Exists(P(DenoUpdater.OldName)));
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-9] [EDGE-ytdlp-limits-stop-deno-25]
    public async Task UnreadableInstalled_IsReplaced()
    {
        InstallOld();
        await Updater(NewerRelease(), installed: null).UpdateIfDueAsync();
        Assert.Equal(NewBytes, File.ReadAllBytes(P("deno.exe")));
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-9] [EDGE-ytdlp-limits-stop-deno-39]
    public async Task Recovery_SkipsWhileBackgroundUpdateHoldsLock()
    {
        InstallOld();
        var release = new TaskCompletionSource();
        var zip = Zip(("deno.exe", NewBytes));
        var fakeA = new Fake
        {
            Api = _ => Ok(Tag("2.2.0")),
            Zip = (_, _) => Ok(new ReleasingStream(zip, release.Task)),
        };
        var a = Updater(fakeA).UpdateIfDueAsync();
        await WaitUntil(() => Directory.GetFiles(_dir, "*.part").Length > 0);

        File.WriteAllText(P(DenoUpdater.NewName), "stale");
        File.WriteAllBytes(P(DenoUpdater.OldName), OldBytes);
        var fakeB = new Fake();
        var sw = Stopwatch.StartNew();
        var bg = await Updater(fakeB).EnsureAsync(new SingleFlight());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
        Assert.True(bg.IsCompleted);
        Assert.NotEmpty(Directory.GetFiles(_dir, "*.part"));
        Assert.True(File.Exists(P(DenoUpdater.NewName)));
        Assert.True(File.Exists(P(DenoUpdater.OldName)));
        Assert.Empty(fakeB.Urls);

        release.SetResult();
        await a.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(NewBytes, File.ReadAllBytes(P("deno.exe")));
        AssertNoLeftovers();
    }

    /// <summary>Serves the first half, waits for release, then the rest.</summary>
    private sealed class ReleasingStream(byte[] data, Task release) : Stream
    {
        private int _pos;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int half = data.Length / 2;
            if (_pos == half) await release.WaitAsync(ct);
            int end = _pos < half ? half : data.Length;
            int n = Math.Min(buffer.Length, end - _pos);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "timed out waiting");
            await Task.Delay(20);
        }
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-9] [EDGE-ytdlp-limits-stop-deno-39]
    public async Task FreshInstall_SkippedWhileLocked()
    {
        using (new FileStream(P(DenoUpdater.LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var fake = NewerRelease();
            var bg = await Updater(fake).EnsureAsync(new SingleFlight());
            Assert.True(bg.IsCompleted);
            Assert.Empty(fake.Urls);
            Assert.False(File.Exists(P("deno.exe")));

            InstallOld();
            var fake2 = NewerRelease();
            await Updater(fake2).UpdateIfDueAsync();
            Assert.Equal(1, fake2.ApiRequests);
            Assert.Equal(0, fake2.ZipRequests);
            Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
        }
    }

    [Fact] // [AC-ytdlp-limits-stop-deno-9] [EDGE-ytdlp-limits-stop-deno-40]
    public async Task Recovery_LockedLeftoverDoesNotThrow()
    {
        InstallOld();
        File.WriteAllText(P(DenoUpdater.StampFileName), _now.ToString("O"));
        File.WriteAllText(P(DenoUpdater.OldName), "x");
        File.WriteAllText(P("deno.cd34.zip.part"), "x");
        File.WriteAllText(P(DenoUpdater.NewName), "x");
        using (new FileStream(P(DenoUpdater.OldName), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(P("deno.cd34.zip.part"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await await Updater(new Fake()).EnsureAsync(new SingleFlight());
            Assert.False(File.Exists(P(DenoUpdater.NewName)));
            Assert.True(File.Exists(P(DenoUpdater.OldName)));
            Assert.True(File.Exists(P("deno.cd34.zip.part")));
        }

        string recover = Method(Src("Tools", "DenoUpdater.cs"), "private void Recover");
        // Each file operation has its own try.
        Assert.Equal(Regex.Matches(recover, @"File\.(Delete|Move)\(").Count + 1, Regex.Matches(recover, @"\btry\b").Count);
        foreach (Match warn in Regex.Matches(recover, @"Logger\.LogWarn\([^;]*;"))
            Assert.Contains("SafeDetail(", warn.Value);
        Assert.Equal(2, Regex.Matches(recover, @"Path\.GetFileName\(").Count);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-27]
    public async Task BadZips_Discarded_OnlyRootEntryExtracted()
    {
        foreach (var bad in new[] { Zip(("readme.txt", NewBytes)), Zip(("sub/deno.exe", NewBytes)), Encoding.ASCII.GetBytes("garbage, not a zip") })
        {
            InstallOld();
            File.Delete(P(DenoUpdater.StampFileName));
            await Updater(NewerRelease(bad)).UpdateIfDueAsync();
            Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
            AssertNoLeftovers();
        }

        InstallOld();
        File.Delete(P(DenoUpdater.StampFileName));
        await Updater(NewerRelease(Zip(("../evil.exe", OldBytes), ("deno.exe", NewBytes)))).UpdateIfDueAsync();
        Assert.Equal(NewBytes, File.ReadAllBytes(P("deno.exe")));
        Assert.Empty(Directory.GetFiles(_root, "evil.exe", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_root)!, "evil.exe")));
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-28]
    public async Task WrongVersionOrUnrunnable_Discarded()
    {
        foreach (var fresh in new[] { "2.1.9", null })
        {
            InstallOld();
            File.Delete(P(DenoUpdater.StampFileName));
            await Updater(NewerRelease(), fresh: fresh).UpdateIfDueAsync();
            Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
            Assert.False(File.Exists(P(DenoUpdater.NewName)));
        }
        Assert.Equal(TimeSpan.FromSeconds(60), DenoUpdaterLimits.Default.Version);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-29]
    public async Task TargetInUse_SwapStillWorks_OrRollsBack()
    {
        InstallOld();
        using (new FileStream(P("deno.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            await Updater(NewerRelease()).UpdateIfDueAsync();
        Assert.Equal(NewBytes, File.ReadAllBytes(P("deno.exe")));

        File.Delete(P(DenoUpdater.OldName));
        InstallOld();
        File.Delete(P(DenoUpdater.StampFileName));
        using (new FileStream(P("deno.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Updater(NewerRelease()).UpdateIfDueAsync();
        Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
        Assert.False(File.Exists(P(DenoUpdater.NewName)));

        // The final rename fails (deno.new.exe held open by its version check): deno.exe.old goes back.
        InstallOld();
        File.Delete(P(DenoUpdater.StampFileName));
        FileStream? held = null;
        try
        {
            var updater = new DenoUpdater(_dir, NewerRelease(), () => _now, (exe, _) =>
            {
                if (Path.GetFileName(exe) != DenoUpdater.NewName) return Task.FromResult<string?>("deno 2.1.0");
                held = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Task.FromResult<string?>("deno 2.2.0");
            });
            await updater.UpdateIfDueAsync();
            Assert.NotNull(held);
            Assert.Equal(OldBytes, File.ReadAllBytes(P("deno.exe")));
            Assert.False(File.Exists(P(DenoUpdater.OldName)));
        }
        finally { held?.Dispose(); }
    }

    /// <summary>Serves <paramref name="data"/>; reports <paramref name="length"/> as Content-Length, or none.</summary>
    private sealed class SizedContent(byte[] data, long? length) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(data).AsTask();
        protected override bool TryComputeLength(out long len) { len = length ?? 0; return length != null; }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(data));
    }

    private static Task<HttpResponseMessage> Serve(byte[] data, long? length) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new SizedContent(data, length) });

    // Each case trips exactly one size check; the others would let it through.
    [Fact] // [AC-ytdlp-limits-stop-deno-8] [EDGE-ytdlp-limits-stop-deno-31]
    public async Task SizeCaps_EachCheckOnItsOwn_KeepOld()
    {
        var tiny = Zip(("deno.exe", new byte[] { 1 }));
        var zeros = Zip(("deno.exe", new byte[10_000]));
        Assert.True(tiny.Length > 100 && tiny.Length < 500, $"tiny zip is {tiny.Length} bytes");
        Assert.True(zeros.Length < 1000, $"zero zip is {zeros.Length} bytes");
        var apiBody = Encoding.ASCII.GetBytes(Tag("2.2.0") + new string(' ', 1024 * 1024 + 10));

        var cases = new List<(string Name, Fake Fake, long MaxZip)>
        {
            ("declared length", new Fake { Api = _ => Ok(Tag("2.2.0")), Zip = (_, _) => Serve(tiny, 1000) }, 500),
            ("streamed count", new Fake { Api = _ => Ok(Tag("2.2.0")), Zip = (_, _) => Serve(tiny, null) }, 100),
            ("unpacked size", new Fake { Api = _ => Ok(Tag("2.2.0")), Zip = (_, _) => Serve(zeros, null) }, 1000),
            ("api streamed", new Fake { Api = _ => Serve(apiBody, null), Zip = (_, _) => Serve(tiny, null) }, 500),
        };
        foreach (var (name, fake, maxZip) in cases)
        {
            InstallOld();
            File.Delete(P(DenoUpdater.StampFileName));
            await Updater(fake, limits: DenoUpdaterLimits.Default with { MaxZipBytes = maxZip }).UpdateIfDueAsync();
            Assert.True(OldBytes.SequenceEqual(File.ReadAllBytes(P("deno.exe"))), name);
            AssertNoLeftovers();
        }

        // Control: the same tiny zip installs when nothing is over a limit.
        InstallOld();
        File.Delete(P(DenoUpdater.StampFileName));
        await Updater(new Fake { Api = _ => Ok(Tag("2.2.0")), Zip = (_, _) => Serve(tiny, null) },
            limits: DenoUpdaterLimits.Default with { MaxZipBytes = 500 }).UpdateIfDueAsync();
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(P("deno.exe")));
        Assert.Equal(200L * 1024 * 1024, DenoUpdaterLimits.Default.MaxZipBytes);
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-32]
    public async Task FreshInstall_InlineAtomic_FallbackUrl_Throws()
    {
        var fake = new Fake
        {
            Api = _ => Task.FromException<HttpResponseMessage>(new HttpRequestException("api down")),
            Zip = (_, _) => Ok(Zip(("deno.exe", NewBytes))),
        };
        var bg = await Updater(fake, installed: null).EnsureAsync(new SingleFlight());
        Assert.True(bg.IsCompleted);
        Assert.Equal(NewBytes, File.ReadAllBytes(P("deno.exe")));
        Assert.Equal(new[] { DenoUpdater.ApiUrl, DenoUpdater.LatestZipUrl }, fake.Urls);
        Assert.True(File.Exists(P(DenoUpdater.StampFileName)));

        File.Delete(P("deno.exe"));
        var down = new Fake();
        await Assert.ThrowsAnyAsync<Exception>(() => Updater(down, installed: null).EnsureAsync(new SingleFlight()));
        Assert.False(File.Exists(P("deno.exe")));
        AssertNoLeftovers();
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-41]
    public void DenoArgFor_CoversRenameGap()
    {
        Assert.Equal("", YtDlpService.DenoArgFor(_dir));
        foreach (var name in new[] { DenoUpdater.OldName, DenoUpdater.NewName, DenoUpdater.ExeName })
        {
            File.WriteAllText(P(name), "x");
            string arg = YtDlpService.DenoArgFor(_dir);
            Assert.Contains("deno:", arg);
            Assert.EndsWith("\\deno.exe\"", arg);
            File.Delete(P(name));
        }
        Assert.Contains("private static string DenoArg => DenoArgFor(ToolDirectory);", Src("Tools", "YtDlpService.cs"));
    }

    [Fact] // [EDGE-ytdlp-limits-stop-deno-24]
    public void ParseHelpers()
    {
        Assert.Equal(new Version(2, 1, 4), DenoUpdater.ParseDenoVersion("deno 2.1.4 (stable, release, x86_64-pc-windows-msvc)\nv8 13.0\ntypescript 5.6"));
        Assert.Null(DenoUpdater.ParseDenoVersion("garbage"));
        Assert.Null(DenoUpdater.ParseDenoVersion(null));
        Assert.Equal(new Version(2, 5, 6), DenoUpdater.ParseLatestTag("{\"tag_name\":\"v2.5.6\"}"));
        Assert.Null(DenoUpdater.ParseLatestTag("{\"tag_name\":\"v2.5\"}"));
    }
}
