using System.Net;
using System.Security.Cryptography;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

/// <summary>The generalised opt-in run for Blend's stems set, against a fake UI and the real downloader over a fake handler.</summary>
public sealed class BlendStemsOptInTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "stems-optin-" + Guid.NewGuid().ToString("N"));
    private readonly AiAsset _pin;
    private readonly byte[] _body;
    private int _requests;

    public BlendStemsOptInTests()
    {
        _body = new byte[300_000]; new Random(7).NextBytes(_body);
        _pin = new AiAsset("htdemucs.onnx", "aiscan-v2", _body.Length, Convert.ToHexString(SHA256.HashData(_body)).ToLowerInvariant());
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private AiAssetSet Set => new("stems", [_pin], _root);

    private AiAssetDownloadService Service(Func<HttpRequestMessage, Task<HttpResponseMessage>>? respond = null) =>
        new(_root, [_pin], tag => [$"https://m.test/{tag}/", $"https://g.test/{tag}/"], new Handler(req =>
        {
            Interlocked.Increment(ref _requests);
            return respond?.Invoke(req) ?? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_body) });
        }), (_, _) => TimeSpan.Zero);

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => f(r);
    }

    private sealed class FakeUi : IAiOptInUi
    {
        public AiConsentAnswer Answer = AiConsentAnswer.Accepted;
        public AiConsent? Consent;
        public bool CancelDuringWork;
        public long LastProgressDone, LastProgressTotal;
        public readonly List<AiOptInReport> Reports = new();

        public Task<bool> ConfirmAsync(AiConsent c) => throw new InvalidOperationException("the stems flow asks through AskAsync");

        public Task<AiConsentAnswer> AskAsync(AiConsent c)
        {
            Consent = c;
            return Task.FromResult(Answer);
        }

        public async Task<AiAssetResult> RunWithProgressAsync(Func<IProgress<AiAssetProgress>, CancellationToken, Task<AiAssetResult>> work)
        {
            using var cts = new CancellationTokenSource();
            if (CancelDuringWork) cts.Cancel();
            return await work(new SyncProgress(p => { LastProgressDone = p.BytesDone; LastProgressTotal = p.BytesTotal; }), cts.Token);
        }

        public Task ShowOutcomeAsync(AiOptInReport r)
        {
            Reports.Add(r);
            return Task.CompletedTask;
        }
    }

    private sealed class SyncProgress(Action<AiAssetProgress> a) : IProgress<AiAssetProgress> { public void Report(AiAssetProgress v) => a(v); }

    private static readonly AiOptInFlags s_flags = new(false, AnnounceReady: false, AnnounceCancel: false);

    private Task<AiOptInOutcome> Run(FakeUi ui, AiAssetDownloadService svc, bool space = true) =>
        AiAssetOptIn.RunAsync(ui, Set, AiAssetKind.Stems, svc, (_, _) => space, _ => { }, s_flags);

    [Fact] // [AC-blend-ai-stems-2]
    public async Task FirstUse_ConsentFieldsThenDownloadThenRequest()
    {
        var ui = new FakeUi();
        using var svc = Service();
        Assert.Equal(AiOptInOutcome.Enabled, await Run(ui, svc));
        Assert.Equal(AiAssetKind.Stems, ui.Consent!.Kind);
        Assert.Equal(_body.Length, ui.Consent.Bytes);
        Assert.EndsWith("aiscan-v2", ui.Consent.Folder);
        Assert.Equal(new[] { "dl.solona.info", "github.com" }, ui.Consent.Sources);
        Assert.Equal(ui.LastProgressTotal, ui.LastProgressDone);
        Assert.Empty(ui.Reports); // the blend just carries on
        Assert.True(File.Exists(svc.PathFor(_pin)));
        Assert.Equal(174266049L, AiAssets.Stems.TotalBytes); // the real set's consent size
    }

    [Fact] // [AC-blend-ai-stems-4] [EDGE-blend-ai-stems-44]
    public async Task AlreadyReady_NoDialogs()
    {
        using (var svc = Service()) await Run(new FakeUi(), svc);
        var ui = new FakeUi();
        using var svc2 = Service();
        int before = _requests;
        Assert.Equal(AiOptInOutcome.AlreadyReady, await Run(ui, svc2));
        Assert.Null(ui.Consent);
        Assert.Empty(ui.Reports);
        Assert.Equal(before, _requests);
    }

    [Fact] // [EDGE-blend-ai-stems-4]
    public async Task Declined_NoRequest()
    {
        var ui = new FakeUi { Answer = AiConsentAnswer.Declined };
        using var svc = Service();
        Assert.Equal(AiOptInOutcome.Declined, await Run(ui, svc));
        Assert.Equal(0, _requests);
        Assert.Empty(ui.Reports);
    }

    [Fact] // [EDGE-blend-ai-stems-5]
    public async Task Cancel_NoOutcomeDialog_FlagsQuiet()
    {
        var ui = new FakeUi { CancelDuringWork = true };
        using var svc = Service();
        Assert.Equal(AiOptInOutcome.Cancelled, await Run(ui, svc));
        Assert.Empty(ui.Reports);
    }

    [Fact] // [EDGE-blend-ai-stems-6]
    public async Task Failure_ShowsStemsOutcome()
    {
        var ui = new FakeUi();
        using var svc = Service(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new ByteArrayContent([]) }));
        Assert.Equal(AiOptInOutcome.Failed, await Run(ui, svc));
        var r = Assert.Single(ui.Reports);
        Assert.Equal(AiAssetKind.Stems, r.Kind);
        Assert.Equal(AiOptInOutcome.Failed, r.Outcome);
    }

    [Fact] // [EDGE-blend-ai-stems-7]
    public async Task NotFound_ShowsNotFound()
    {
        var ui = new FakeUi();
        using var svc = Service(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) }));
        Assert.Equal(AiOptInOutcome.NotFound, await Run(ui, svc));
        Assert.Equal(AiOptInOutcome.NotFound, Assert.Single(ui.Reports).Outcome);
    }

    [Fact] // [EDGE-blend-ai-stems-8]
    public async Task LowDisk_NoDownload()
    {
        var ui = new FakeUi();
        using var svc = Service();
        Assert.Equal(AiOptInOutcome.LowDisk, await Run(ui, svc, space: false));
        Assert.Equal(0, _requests);
        var r = Assert.Single(ui.Reports);
        Assert.Equal(AiAssetKind.Stems, r.Kind);
        Assert.True(r.BytesNeeded > _body.Length);
    }

    [Fact] // [EDGE-blend-ai-stems-9]
    public async Task CorruptFile_ReconsentAndRedownload()
    {
        using (var svc = Service()) await Run(new FakeUi(), svc);
        string path = Path.Combine(_root, "aiscan-v2", "htdemucs.onnx");
        var bad = File.ReadAllBytes(path); bad[10] ^= 0xFF; File.WriteAllBytes(path, bad);
        var ui = new FakeUi();
        using var svc2 = Service();
        Assert.Equal(AiOptInOutcome.Enabled, await Run(ui, svc2));
        Assert.NotNull(ui.Consent);
        Assert.Equal(_body, File.ReadAllBytes(path));
    }

    [Fact] // [EDGE-blend-ai-stems-49]
    public async Task ConsentNotShown_NotShownOutcome()
    {
        var ui = new FakeUi { Answer = AiConsentAnswer.NotShown };
        using var svc = Service();
        Assert.Equal(AiOptInOutcome.NotShown, await Run(ui, svc));
        Assert.Equal(0, _requests);
        Assert.Empty(ui.Reports);
        var src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "AiScoreOptIn.cs"));
        Assert.Contains("dialog.Opened += (_, _) => { opened = true;", src);
        Assert.Contains("return opened ? AiConsentAnswer.Declined : AiConsentAnswer.NotShown;", src);
    }

    [Fact] // [EDGE-blend-ai-stems-49] the AI score never sees NotShown: it stays a decline there
    public async Task ScoreWrapper_MapsNotShownToDeclined()
    {
        var ui = new FakeUi { Answer = AiConsentAnswer.NotShown };
        using var svc = new AiAssetDownloadService(_root, [_pin], tag => [$"https://m.test/{tag}/"], new Handler(_ => throw new InvalidOperationException()), (_, _) => TimeSpan.Zero);
        Assert.Equal(AiOptInOutcome.Declined, await AiScoreOptIn.RunAsync(ui, svc, (_, _) => true, _ => { }, redownload: false));
    }
}
