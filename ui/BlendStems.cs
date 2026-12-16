using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    /// <summary>
    /// Stem-separation state for this app session. Suppressed: a failure that shouldn't prompt again until the box is re-ticked or the app restarts, written on
    /// the UI thread and read on the job thread.
    /// </summary>
    internal sealed class StemsSession
    {
        private int _suppressed = -1; // StemsFallback, or -1
        private int _lowMemoryReported;

        public StemsFallback? Suppressed
        {
            get { int v = Volatile.Read(ref _suppressed); return v < 0 ? null : (StemsFallback)v; }
            set => Volatile.Write(ref _suppressed, value is { } f ? (int)f : -1);
        }

        /// <summary>Re-ticking the box: the next blend asks again.</summary>
        public void ClearSuppressed() => Volatile.Write(ref _suppressed, -1);

        /// <summary>True only for the first caller in a session.</summary>
        public bool TryMarkLowMemoryReported() => Interlocked.CompareExchange(ref _lowMemoryReported, 1, 0) == 0;
    }

    /// <summary>What an opt-in outcome means for the blend, the checkbox and the session.</summary>
    internal static class BlendStemsChoice
    {
        public static (StemsFallback Fallback, bool Untick, bool Suppress) Decide(AiOptInOutcome outcome) => outcome switch
        {
            AiOptInOutcome.Enabled or AiOptInOutcome.AlreadyReady => (StemsFallback.None, false, false),
            AiOptInOutcome.Declined => (StemsFallback.Declined, true, false),
            AiOptInOutcome.Cancelled => (StemsFallback.DownloadCancelled, true, false),
            AiOptInOutcome.NotShown => (StemsFallback.DownloadFailed, false, false),
            AiOptInOutcome.NotFound => (StemsFallback.NotAvailableYet, false, true),
            AiOptInOutcome.LowDisk => (StemsFallback.LowDiskDownload, false, true),
            _ => (StemsFallback.DownloadFailed, false, true),
        };
    }

    /// <summary>The summary's resource key for each fallback reason.</summary>
    internal static class BlendStemsText
    {
        public static string ReasonKey(StemsFallback f) => "Stems_Reason_" + f;
        /// <summary>The middle three points share one "at bar {0}" key per kind.</summary>
        public static string MoveKey(StemMove m) => (StemMoveInfo.Kind(m), StemMoveInfo.Point(m)) switch
        {
            (StemMoveKind.Cut, 0) => "BlendMove_CutAtStart",
            (StemMoveKind.Cut, 4) => "BlendMove_CutAtEnd",
            (StemMoveKind.Cut, _) => "BlendMove_CutAtBar",
            (StemMoveKind.Echo, 0) => "BlendMove_EchoAtStart",
            (StemMoveKind.Echo, 4) => "BlendMove_EchoAtEnd",
            (StemMoveKind.Echo, _) => "BlendMove_EchoAtBar",
            _ => "BlendMove_" + m,
        };

        public static string StemKey(Stem s) => "BlendStem_" + s;

        /// <summary>Bars elapsed at a cut or echo of a <paramref name="bars"/>-bar handover.</summary>
        public static int BarNumber(StemMove m, int bars) => StemWeights.CutBeat(m, bars) / 4;

        /// <summary>The bar strip's five values, e.g. 32 → {0, 8, 16, 24, 32}.</summary>
        public static int[] StripBars(int bars) => Enumerable.Range(0, 5).Select(p => StemWeights.CutBeat(StemMove.CutAtStart + p, bars) / 4).ToArray();

        /// <summary>Bars for Auto pick labels: a known key clash caps the transition, as the planner will.</summary>
        public static int PanelBars(int effectiveBars, KeyRelation key) => key == KeyRelation.Clash ? Math.Min(effectiveBars, BlendPlanner.CappedBars) : effectiveBars;

        /// <summary>The pad's theme background; null keeps the default (Auto).</summary>
        public static string? PadBrushKey(StemMoveKind k) => k switch
        {
            StemMoveKind.Fade => "SystemFillColorAttentionBackgroundBrush",
            StemMoveKind.Cut => "SystemFillColorCriticalBackgroundBrush",
            StemMoveKind.Echo => "SystemFillColorCautionBackgroundBrush",
            _ => null,
        };
    }

    /// <summary>
    /// Answers the blend job's "is the stems model ready?" on the job thread. Not ready: posts the consent and download
    /// dialogs to the UI thread (overlay hidden meanwhile) and waits for them; the outcome's effects (untick, suppress)
    /// run there too. Built on the UI thread before the job starts.
    /// </summary>
    internal sealed class StemsResolver(Func<long> totalPhysBytes, Func<bool> isReady, string modelPath, Func<Func<Task>, bool> tryEnqueue,
        Func<Task<AiOptInOutcome>> runOptIn, Action<bool> setOverlayVisible, Func<AiOptInOutcome, StemsRequest> applyOutcome, StemsSession session)
    {
        public StemsRequest Resolve(CancellationToken ct)
        {
            Task<StemsRequest> pending;
            try
            {
                long total = totalPhysBytes();
                if (total >= 0 && total < StemThreading.MinTotalBytes)
                    return new StemsRequest(null, StemsFallback.LowMemory, Silent: !session.TryMarkLowMemoryReported());
                if (isReady()) return new StemsRequest(modelPath, StemsFallback.None);
                if (session.Suppressed is { } reason) { Logger.LogInfo("Stems: model not ready, {Reason} this session", reason); return new StemsRequest(null, reason); }
                Logger.LogInfo("Stems: model not ready, asking");

                var tcs = new TaskCompletionSource<StemsRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool queued = tryEnqueue(async () =>
                {
                    if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return; } // cancelled before the dialogs opened
                    try
                    {
                        setOverlayVisible(false);
                        var outcome = await runOptIn();
                        Logger.LogInfo("Stems: question answered {Outcome}{Cancelled}", outcome, ct.IsCancellationRequested ? " after the blend was cancelled" : "");
                        // Cancelled or closing meanwhile: the outcome may be shutdown noise, so the box and session stay as they are.
                        tcs.TrySetResult(ct.IsCancellationRequested ? new StemsRequest(null, StemsFallback.DownloadCancelled) : applyOutcome(outcome));
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError("Stems download question failed: {Error}", ex);
                        tcs.TrySetResult(new StemsRequest(null, StemsFallback.DownloadFailed));
                    }
                    finally
                    {
                        if (!ct.IsCancellationRequested) setOverlayVisible(true);
                    }
                });
                if (!queued) { Logger.LogWarn("Stems: the question couldn't be posted"); return new StemsRequest(null, StemsFallback.DownloadFailed); }
                pending = tcs.Task;
            }
            catch (Exception ex)
            {
                Logger.LogWarn("Stems check failed: {Error}", ex.Message);
                return new StemsRequest(null, StemsFallback.DownloadFailed);
            }
            pending.Wait(ct);
            return pending.Result;
        }
    }
}
