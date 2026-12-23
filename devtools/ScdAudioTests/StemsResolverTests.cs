using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils.Blend;
using Xunit;

namespace ScdAudioTests;

/// <summary>The job-thread resolver with a fake dispatcher (a thread that runs one posted callback at a time).</summary>
public sealed class StemsResolverTests
{
    private sealed class FakeDispatcher : IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Func<Task>> _q = new();
        private readonly Thread _thread;
        public bool Refuse;
        public int Posted;
        public volatile bool InCallback;

        public FakeDispatcher()
        {
            _thread = new Thread(() =>
            {
                foreach (var work in _q.GetConsumingEnumerable())
                {
                    InCallback = true;
                    try { work().GetAwaiter().GetResult(); } finally { InCallback = false; }
                }
            }) { IsBackground = true };
            _thread.Start();
        }

        public bool TryEnqueue(Func<Task> work)
        {
            if (Refuse) return false;
            Interlocked.Increment(ref Posted);
            _q.Add(work);
            return true;
        }

        // Resolve returns once the result is set; the overlay is restored after, in the queued work's finally.
        public void Drain()
        {
            using var done = new ManualResetEventSlim();
            _q.Add(() => { done.Set(); return Task.CompletedTask; });
            Assert.True(done.Wait(5000));
        }

        public void Dispose() => _q.CompleteAdding();
    }

    // Not Task.Run: on a small, busy machine the thread pool can take seconds to start it.
    private static Task<T> OwnThread<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private sealed class Host
    {
        public long Total = 16L << 30;
        public bool Ready;
        public bool ReadyThrows;
        public int ReadyChecks;
        public AiOptInOutcome Outcome = AiOptInOutcome.Enabled;
        public Func<Task<AiOptInOutcome>>? OptIn;
        public readonly List<bool> Overlay = new();
        public readonly List<(AiOptInOutcome Outcome, bool OnUi)> Applied = new();
        public bool Ticked = true;
        public readonly StemsSession Session = new();
        public FakeDispatcher Ui = new();

        public StemsResolver Resolver() => new(
            () => Total,
            () => { ReadyChecks++; if (ReadyThrows) throw new IOException("locked"); return Ready; },
            "C:/m/htdemucs.onnx",
            Ui.TryEnqueue,
            OptIn ?? (() => Task.FromResult(Outcome)),
            v => { lock (Overlay) Overlay.Add(v); },
            o =>
            {
                Applied.Add((o, Ui.InCallback));
                var (f, untick, suppress) = BlendStemsChoice.Decide(o);
                if (untick) Ticked = false;
                if (suppress) Session.Suppressed = f;
                return new StemsRequest(f == StemsFallback.None ? "C:/m/htdemucs.onnx" : null, f);
            },
            Session);
    }

    [Fact] // [AC-blend-ai-stems-2]
    public void NotReady_RunsOptInInsideEnqueue_ReturnsModelPath()
    {
        var h = new Host();
        var r = h.Resolver().Resolve(CancellationToken.None);
        Assert.Equal(new StemsRequest("C:/m/htdemucs.onnx", StemsFallback.None), r);
        Assert.Equal(1, h.Ui.Posted);
        h.Ui.Drain();
        Assert.Equal(new[] { false, true }, h.Overlay);
    }

    [Fact] // [AC-blend-ai-stems-4] [EDGE-blend-ai-stems-44]
    public void Ready_NoEnqueue()
    {
        var h = new Host { Ready = true };
        Assert.Equal(new StemsRequest("C:/m/htdemucs.onnx", StemsFallback.None), h.Resolver().Resolve(CancellationToken.None));
        Assert.Equal(0, h.Ui.Posted);
        Assert.Empty(h.Overlay);
    }

    [Fact] // [AC-blend-ai-stems-3] [EDGE-blend-ai-stems-4]
    public void Decline_Unticks_Failure_Suppresses()
    {
        var h = new Host { Outcome = AiOptInOutcome.Declined };
        Assert.Equal(StemsFallback.Declined, h.Resolver().Resolve(default).Fallback);
        Assert.False(h.Ticked);
        Assert.Null(h.Session.Suppressed);

        var f = new Host { Outcome = AiOptInOutcome.Failed };
        Assert.Equal(StemsFallback.DownloadFailed, f.Resolver().Resolve(default).Fallback);
        Assert.True(f.Ticked);
        Assert.Equal(StemsFallback.DownloadFailed, f.Session.Suppressed);
    }

    [Fact] // [EDGE-blend-ai-stems-48]
    public void Suppressed_NoEnqueue_SameReason_ReadyWins()
    {
        var h = new Host { Outcome = AiOptInOutcome.NotFound };
        var res = h.Resolver();
        Assert.Equal(StemsFallback.NotAvailableYet, res.Resolve(default).Fallback);
        Assert.Equal(StemsFallback.NotAvailableYet, res.Resolve(default).Fallback);
        Assert.Equal(1, h.Ui.Posted); // the second blend asks nothing
        h.Ready = true;
        Assert.Equal(StemsFallback.None, res.Resolve(default).Fallback);
    }

    [Fact] // [EDGE-blend-ai-stems-15]
    public void CancelWhileWaiting_ThrowsOce_OverlayNotRestored()
    {
        var gate = new TaskCompletionSource<AiOptInOutcome>();
        var h = new Host { OptIn = () => gate.Task };
        using var cts = new CancellationTokenSource();
        var job = OwnThread(() => h.Resolver().Resolve(cts.Token));
        SpinWait.SpinUntil(() => h.Overlay.Count == 1, 5000);
        cts.Cancel();
        var ex = Record.Exception(() => job.Wait(5000));
        Assert.IsAssignableFrom<OperationCanceledException>(Assert.IsType<AggregateException>(ex).InnerException);
        int posted = h.Ui.Posted;
        gate.SetResult(AiOptInOutcome.Cancelled); // the dialog closes after the window began closing
        Thread.Sleep(200);
        Assert.Equal(new[] { false }, h.Overlay);
        Assert.Empty(h.Applied); // shutdown noise doesn't untick the box
        Assert.True(h.Ticked);
        Assert.Equal(1, posted);
    }

    [Fact] // [EDGE-blend-ai-stems-15] cancelled between the post and the callback: no dialogs open for a blend that's gone
    public void CancelBeforeCallback_NoDialogs()
    {
        var h = new Host();
        var block = new ManualResetEventSlim();
        h.Ui.TryEnqueue(() => { block.Wait(); return Task.CompletedTask; }); // the UI thread is busy
        bool optInRan = false;
        h.OptIn = () => { optInRan = true; return Task.FromResult(AiOptInOutcome.Enabled); };
        using var cts = new CancellationTokenSource();
        var job = OwnThread(() => h.Resolver().Resolve(cts.Token));
        SpinWait.SpinUntil(() => h.Ui.Posted == 2, 5000);
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => { try { job.Wait(5000); } catch (AggregateException a) { throw a.InnerException!; } });
        block.Set();
        var drained = new ManualResetEventSlim();
        h.Ui.TryEnqueue(() => { drained.Set(); return Task.CompletedTask; }); // runs after the resolver's callback
        Assert.True(drained.Wait(5000));
        Assert.False(optInRan);
        Assert.Empty(h.Overlay);
        Assert.Empty(h.Applied);
    }

    [Fact] // a failed download is suppressed until the box is ticked again
    public void ClearSuppressed_AsksAgain()
    {
        var h = new Host { Outcome = AiOptInOutcome.Failed };
        var res = h.Resolver();
        res.Resolve(default);
        res.Resolve(default);
        Assert.Equal(1, h.Ui.Posted);
        h.Session.ClearSuppressed();
        h.Outcome = AiOptInOutcome.Enabled;
        Assert.Equal(StemsFallback.None, res.Resolve(default).Fallback);
        Assert.Equal(2, h.Ui.Posted);
        string changed = BlendStemsWiringTests.Method(File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "MainWindow.BlendStems.cs")), "private void BlendAiStems_Changed(");
        Assert.Contains("if (on) _stemsSession.ClearSuppressed();", changed);
    }

    [Fact] // unknown total RAM doesn't block the stems
    public void UnknownTotalRam_NotLowMemory() =>
        Assert.Equal(StemsFallback.None, new Host { Total = -1, Ready = true }.Resolver().Resolve(default).Fallback);

    [Fact] // [EDGE-blend-ai-stems-45]
    public void Overlay_HiddenDuringOptIn_RestoredUnlessCancelled()
    {
        bool hiddenDuring = false;
        var h = new Host();
        h.OptIn = () => { lock (h.Overlay) hiddenDuring = h.Overlay.SequenceEqual(new[] { false }); return Task.FromResult(AiOptInOutcome.Enabled); };
        h.Resolver().Resolve(default);
        Assert.True(hiddenDuring);
        h.Ui.Drain();
        Assert.Equal(new[] { false, true }, h.Overlay);
    }

    [Fact] // [EDGE-blend-ai-stems-50]
    public void Throws_MapsToDownloadFailed()
    {
        var h = new Host { OptIn = () => throw new InvalidOperationException("xaml root gone") };
        Assert.Equal(StemsFallback.DownloadFailed, h.Resolver().Resolve(default).Fallback);
        h.Ui.Drain();
        Assert.Equal(new[] { false, true }, h.Overlay);
        var t = new Host { ReadyThrows = true };
        Assert.Equal(StemsFallback.DownloadFailed, t.Resolver().Resolve(default).Fallback);
        Assert.Equal(0, t.Ui.Posted);
    }

    [Fact] // [EDGE-blend-ai-stems-51]
    public void EnqueueRefused_DownloadFailed_NoWait()
    {
        var h = new Host();
        h.Ui.Refuse = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(StemsFallback.DownloadFailed, h.Resolver().Resolve(default).Fallback);
        Assert.True(sw.ElapsedMilliseconds < 2000);
        Assert.Null(h.Session.Suppressed);
    }

    [Fact] // [EDGE-blend-ai-stems-53]
    public void LowTotalRam_LowMemory_NoEnqueueNoReadyCheck()
    {
        var h = new Host { Total = StemThreading.MinTotalBytes - 1 };
        var r = h.Resolver().Resolve(default);
        Assert.Equal(StemsFallback.LowMemory, r.Fallback);
        Assert.Null(r.ModelPath);
        Assert.Equal(0, h.ReadyChecks);
        Assert.Equal(0, h.Ui.Posted);
        Assert.True(h.Ticked);
        Assert.Null(h.Session.Suppressed);
        Assert.Equal(StemsFallback.None, new Host { Total = StemThreading.MinTotalBytes, Ready = true }.Resolver().Resolve(default).Fallback);
    }

    [Fact] // [EDGE-blend-ai-stems-56]
    public void LowTotalRam_ReportedOncePerSession()
    {
        var h = new Host { Total = 1L << 30 };
        var res = h.Resolver();
        Assert.False(res.Resolve(default).Silent);
        Assert.True(res.Resolve(default).Silent);
        Assert.True(h.Resolver().Resolve(default).Silent); // same session, new resolver
        Assert.False(new Host { Total = 1L << 30 }.Resolver().Resolve(default).Silent); // a new app session reports again
    }

    [Fact] // [EDGE-blend-ai-stems-55]
    public void OutcomeEffects_RunInsideDispatcherCallback()
    {
        var h = new Host { Outcome = AiOptInOutcome.Declined };
        h.Resolver().Resolve(default);
        var (outcome, onUi) = Assert.Single(h.Applied);
        Assert.Equal(AiOptInOutcome.Declined, outcome);
        Assert.True(onUi);
        // In the app, the box, the setting and the session are only written inside ApplyStemsOutcome (passed as applyOutcome).
        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "ui", "MainWindow.BlendStems.cs")).Replace("\r\n", "\n");
        string apply = BlendStemsWiringTests.Method(src, "private StemsRequest ApplyStemsOutcome(");
        foreach (var write in new[] { "BlendAiStemsCheckBox.IsChecked = false", "Settings.BlendAiStems = false", "_stemsSession.Suppressed = " })
        {
            Assert.Contains(write, apply);
            Assert.Equal(1, Regex.Matches(src, Regex.Escape(write)).Count);
        }
        Assert.Contains("ApplyStemsOutcome,", src);
    }
}

public class StemsSessionTests
{
    [Fact] // [EDGE-blend-ai-stems-56]
    public void TryMarkLowMemoryReported_ThreadSafe()
    {
        var s = new StemsSession();
        int trues = 0;
        Parallel.For(0, 64, _ => { if (s.TryMarkLowMemoryReported()) Interlocked.Increment(ref trues); });
        Assert.Equal(1, trues);
        Assert.Null(s.Suppressed);
        s.Suppressed = StemsFallback.NotAvailableYet;
        Assert.Equal(StemsFallback.NotAvailableYet, s.Suppressed);
        s.Suppressed = null;
        Assert.Null(s.Suppressed);
    }
}

public class BlendStemsChoiceTests
{
    [Theory] // [AC-blend-ai-stems-3] [EDGE-blend-ai-stems-4]
    [InlineData("Enabled", "None", false, false)]
    [InlineData("AlreadyReady", "None", false, false)]
    [InlineData("Declined", "Declined", true, false)]
    [InlineData("Cancelled", "DownloadCancelled", true, false)]
    [InlineData("NotShown", "DownloadFailed", false, false)]
    [InlineData("Failed", "DownloadFailed", false, true)]
    [InlineData("NotFound", "NotAvailableYet", false, true)]
    [InlineData("LowDisk", "LowDiskDownload", false, true)]
    public void Outcome_Mapping(string outcome, string fallback, bool untick, bool suppress) =>
        Assert.Equal((Enum.Parse<StemsFallback>(fallback), untick, suppress), BlendStemsChoice.Decide(Enum.Parse<AiOptInOutcome>(outcome)));
}

public class BlendStemsTextTests
{
    [Fact] // [AC-blend-ai-stems-9]
    public void EveryReasonHasKey()
    {
        foreach (var lang in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
        {
            var names = XDocument.Load(Path.Combine(RuntimeTargetTests.RepoRoot(), "Strings", lang, "Resources.resw")).Root!.Elements("data")
                .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
            foreach (var f in Enum.GetValues<StemsFallback>().Where(f => f != StemsFallback.None))
                Assert.True(names.TryGetValue(BlendStemsText.ReasonKey(f), out var v) && !string.IsNullOrWhiteSpace(v), $"{lang}: {f}");
        }
    }
}
