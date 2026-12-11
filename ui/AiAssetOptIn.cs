using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    internal enum AiAssetKind { Score, Stems }

    /// <summary>NotShown: the consent dialog never opened (it collided with another dialog), so nobody decided.</summary>
    internal enum AiConsentAnswer { Accepted, Declined, NotShown }

    /// <summary>AnnounceReady: show the "ready" outcome; AnnounceCancel: show the "cancelled" outcome.</summary>
    internal sealed record AiOptInFlags(bool Redownload, bool AnnounceReady, bool AnnounceCancel);

    /// <summary>Fetching a set of pinned files with consent: check, ask, download with progress and cancel, report.</summary>
    internal static class AiAssetOptIn
    {
        public static async Task<AiOptInOutcome> RunAsync(IAiOptInUi ui, AiAssetSet set, AiAssetKind kind, AiAssetDownloadService service,
            Func<long, string, bool> hasFreeSpace, Action<bool> setEnabled, AiOptInFlags flags)
        {
            string folder = System.IO.Path.GetDirectoryName(service.PathFor(set.Files[0]))!;
            bool ready = await Task.Run(() => { using (ThreadPriorityScope.BelowNormal()) return service.IsReady(); });
            if (ready)
            {
                setEnabled(true);
                if (flags.AnnounceReady) await ui.ShowOutcomeAsync(new(AiOptInOutcome.AlreadyReady, AiAssetFailure.None, 0, folder, kind));
                return AiOptInOutcome.AlreadyReady;
            }

            switch (await ui.AskAsync(new AiConsent(set.TotalBytes, folder, AiAssets.SourceHosts, flags.Redownload, kind)))
            {
                case AiConsentAnswer.Declined: return AiOptInOutcome.Declined;
                case AiConsentAnswer.NotShown: return AiOptInOutcome.NotShown;
            }

            long needed = set.TotalBytes + set.TotalBytes / 10;
            if (!hasFreeSpace(needed, folder))
            {
                await ui.ShowOutcomeAsync(new(AiOptInOutcome.LowDisk, AiAssetFailure.Disk, needed, folder, kind));
                return AiOptInOutcome.LowDisk;
            }

            AiAssetResult result;
            try { result = await ui.RunWithProgressAsync((progress, ct) => service.EnsureAsync(progress, ct)); }
            catch (OperationCanceledException)
            {
                // Only reached after the download task has finished: the progress UI awaits it before returning.
                if (flags.AnnounceCancel) await ui.ShowOutcomeAsync(new(AiOptInOutcome.Cancelled, AiAssetFailure.None, 0, folder, kind));
                return AiOptInOutcome.Cancelled;
            }

            if (result.Ok)
            {
                setEnabled(true);
                if (flags.AnnounceReady) await ui.ShowOutcomeAsync(new(AiOptInOutcome.Enabled, AiAssetFailure.None, 0, folder, kind));
                return AiOptInOutcome.Enabled;
            }
            Logger.LogWarn("{Set} download failed: {Detail}", set.Id, result.Detail);
            var outcome = result.Failure == AiAssetFailure.NotFound ? AiOptInOutcome.NotFound : AiOptInOutcome.Failed;
            await ui.ShowOutcomeAsync(new(outcome, result.Failure, 0, folder, kind));
            return outcome;
        }
    }
}
