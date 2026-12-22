using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    /// <summary>NotShown: the consent dialog never opened; only the stems opt-in reports it, the AI score sees Declined.</summary>
    internal enum AiOptInOutcome { Enabled, AlreadyReady, Declined, Cancelled, Failed, NotFound, LowDisk, NotShown }

    internal sealed record AiConsent(long Bytes, string Folder, IReadOnlyList<string> Sources, bool Redownload, AiAssetKind Kind = AiAssetKind.Score);

    internal sealed record AiOptInReport(AiOptInOutcome Outcome, AiAssetFailure Failure, long BytesNeeded, string Folder, AiAssetKind Kind = AiAssetKind.Score);

    /// <summary>What the opt-in needs from the window. Gets data, never text, so the flow is testable without WinUI.</summary>
    internal interface IAiOptInUi
    {
        Task<bool> ConfirmAsync(AiConsent consent);
        Task<AiAssetResult> RunWithProgressAsync(Func<IProgress<AiAssetProgress>, CancellationToken, Task<AiAssetResult>> work);
        Task ShowOutcomeAsync(AiOptInReport report);

        /// <summary>Like <see cref="ConfirmAsync"/>, but tells a dialog that never opened from a decline.</summary>
        async Task<AiConsentAnswer> AskAsync(AiConsent consent) => await ConfirmAsync(consent) ? AiConsentAnswer.Accepted : AiConsentAnswer.Declined;
    }

    /// <summary>Turning the AI score on: check the files, ask, download with progress and cancel, report.</summary>
    internal static class AiScoreOptIn
    {
        public static async Task<AiOptInOutcome> RunAsync(IAiOptInUi ui, AiAssetDownloadService service, Func<long, string, bool> hasFreeSpace,
            Action<bool> setEnabled, bool redownload)
        {
            var outcome = await AiAssetOptIn.RunAsync(ui, AiAssets.Score, AiAssetKind.Score, service, hasFreeSpace, setEnabled,
                new AiOptInFlags(redownload, AnnounceReady: !redownload, AnnounceCancel: true));
            return outcome == AiOptInOutcome.NotShown ? AiOptInOutcome.Declined : outcome;
        }

        public static bool HasFreeSpace(long bytes, string folder)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(folder));
                return string.IsNullOrEmpty(root) || new DriveInfo(root).AvailableFreeSpace >= bytes;
            }
            catch { return true; } // unknown: let the download find out
        }
    }

    /// <summary>Passes on at most one report per interval, and always the final one.</summary>
    internal sealed class ThrottledProgress<T>(IProgress<T> inner, Func<T, bool> isFinal, TimeSpan interval, Func<long>? clockMs = null) : IProgress<T>
    {
        private readonly Func<long> _clock = clockMs ?? (() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency);
        private long _last = long.MinValue;

        public void Report(T value)
        {
            long now = _clock();
            if (!isFinal(value) && _last != long.MinValue && now - Interlocked.Read(ref _last) < (long)interval.TotalMilliseconds) return;
            Interlocked.Exchange(ref _last, now);
            inner.Report(value);
        }
    }

    /// <summary>The opt-in's dialogs, worded for the AI score or for Blend's stems. Each show goes through the window's dialog gate.</summary>
    internal sealed class ContentDialogOptInUi(Func<XamlRoot> xamlRoot, Func<ContentDialog, Task<ContentDialogResult>> showGated,
        AiAssetKind kind = AiAssetKind.Score) : IAiOptInUi
    {
        private static long Mb(long bytes) => (bytes + 999_999) / 1_000_000;
        private bool Stems => kind == AiAssetKind.Stems;

        public async Task<bool> ConfirmAsync(AiConsent c) => await AskAsync(c) == AiConsentAnswer.Accepted;

        public async Task<AiConsentAnswer> AskAsync(AiConsent c)
        {
            string text = Stems ? AppStrings.StemsConsent(Mb(c.Bytes), c.Folder, string.Join(", ", c.Sources))
                : c.Redownload ? AppStrings.AiScoreRedownload(Mb(c.Bytes)) : AppStrings.AiScoreConsent(Mb(c.Bytes), c.Folder, string.Join(", ", c.Sources));
            var dialog = new ContentDialog
            {
                Title = Stems ? AppStrings.Stems_Consent_Title : AppStrings.AiScore_Consent_Title,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = AppStrings.AiScore_Btn_Download,
                CloseButtonText = AppStrings.Btn_Cancel,
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = xamlRoot(),
            };
            bool opened = false;
            dialog.Opened += (_, _) => { opened = true; Logger.LogInfo("{Kind} download question shown", kind); };
            var result = await showGated(dialog);
            Logger.LogInfo("{Kind} download question closed: {Result}, shown {Opened}", kind, result, opened);
            if (result == ContentDialogResult.Primary) return AiConsentAnswer.Accepted;
            return opened ? AiConsentAnswer.Declined : AiConsentAnswer.NotShown; // None without Opened: it collided with another dialog
        }

        public async Task<AiAssetResult> RunWithProgressAsync(Func<IProgress<AiAssetProgress>, CancellationToken, Task<AiAssetResult>> work)
        {
            var text = new TextBlock { Text = AppStrings.AiScore_Checking, TextWrapping = TextWrapping.Wrap };
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Margin = new Thickness(0, 12, 0, 0) };
            var panel = new StackPanel();
            panel.Children.Add(text);
            panel.Children.Add(bar);
            var dialog = new ContentDialog
            {
                Title = Stems ? AppStrings.Stems_Downloading_Title : AppStrings.AiScore_Downloading_Title,
                Content = panel,
                CloseButtonText = AppStrings.Btn_Cancel,
                XamlRoot = xamlRoot(),
            };
            using var cts = new CancellationTokenSource();
            Task<AiAssetResult>? running = null;
            bool closing = false;
            void RequestCancel()
            {
                cts.Cancel();
                dialog.CloseButtonText = "";
                text.Text = AppStrings.AiScore_Cancelling;
            }
            dialog.CloseButtonClick += (_, args) =>
            {
                if (closing) return;
                args.Cancel = true; // stay open until the download has actually stopped
                RequestCancel();
            };
            // Esc, or anything else that closes it, is a cancel too, and also waits for the download.
            dialog.Closing += (_, args) =>
            {
                if (closing) return;
                args.Cancel = true;
                RequestCancel();
            };
            var progress = new ThrottledProgress<AiAssetProgress>(new Progress<AiAssetProgress>(p =>
            {
                if (cts.IsCancellationRequested) return;
                text.Text = AppStrings.AiScoreProgress(p.FileName, p.FileIndex + 1, p.FileCount, Mb(p.BytesDone), Mb(p.BytesTotal));
                bar.Value = p.BytesTotal == 0 ? 0 : 100.0 * p.BytesDone / p.BytesTotal;
            }), p => p.BytesDone >= p.BytesTotal, TimeSpan.FromMilliseconds(100));

            dialog.Opened += (_, _) => running ??= work(progress, cts.Token);
            var shown = showGated(dialog);
            while (running == null && !shown.IsCompleted) await Task.Delay(20);
            if (running == null) return new(false, AiAssetFailure.None, null, "the progress dialog could not open"); // collided with another dialog
            try { return await running; }
            finally
            {
                closing = true;
                dialog.Hide();
                await shown;
            }
        }

        public async Task ShowOutcomeAsync(AiOptInReport r)
        {
            string content = Stems ? r.Outcome switch
            {
                AiOptInOutcome.LowDisk => AppStrings.StemsLowDisk(Mb(r.BytesNeeded), r.Folder),
                AiOptInOutcome.NotFound => AppStrings.Stems_NotFound,
                _ => AppStrings.StemsDownloadFailed(AppStrings.Get(AiScoreText.FailureKey(r.Outcome, r.Failure) ?? "AiScore_Fail_Http")),
            } : r.Outcome switch
            {
                AiOptInOutcome.Enabled or AiOptInOutcome.AlreadyReady => AppStrings.AiScore_Ready,
                AiOptInOutcome.LowDisk => AppStrings.AiScoreLowDisk(Mb(r.BytesNeeded), r.Folder),
                AiOptInOutcome.NotFound => AppStrings.Get("AiScore_Fail_NotFound"),
                _ => AppStrings.AiScoreDownloadFailed(AppStrings.Get(AiScoreText.FailureKey(r.Outcome, r.Failure) ?? "AiScore_Fail_Http")),
            };
            var dialog = new ContentDialog
            {
                Title = Stems ? AppStrings.Stems_Title : AppStrings.Summary_AiScore,
                Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "OK",
                XamlRoot = xamlRoot(),
            };
            await showGated(dialog);
        }
    }
}
