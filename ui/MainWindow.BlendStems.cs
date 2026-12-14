using Microsoft.UI.Xaml;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace Pickles_Playlist_Editor
{
    // Blend's stem separation: the persisted checkbox, the first-use download, the resolver handed to the blend job, summary text.
    public sealed partial class MainWindow
    {
        private AiAssetDownloadService? _stemAssets;
        private readonly StemsSession _stemsSession = new();
        private bool _initStems;

        /// <summary>One stems download service for the app's lifetime; disposed when the window closes.</summary>
        private AiAssetDownloadService StemAssetsService => _stemAssets ??= new AiAssetDownloadService(AiAssets.Stems);

        private void InitBlendStems()
        {
            _initStems = true;
            try { BlendAiStemsCheckBox.IsChecked = Settings.BlendAiStems; }
            finally { _initStems = false; }
            ToolTipService.SetToolTip(BlendAiStemsCheckBox, AppStrings.BlendAiStemsTip((AiAssets.Stems.TotalBytes + 999_999) / 1_000_000));
        }

        private void BlendAiStems_Changed(object sender, RoutedEventArgs e)
        {
            if (_initStems || !_blendPaneReady) return;
            bool on = BlendAiStemsCheckBox.IsChecked == true;
            Settings.BlendAiStems = on;
            if (on) _stemsSession.ClearSuppressed();
        }

        /// <summary>Built on the UI thread before the job starts; the job calls it at most once.</summary>
        private StemsResolver CreateStemsResolver()
        {
            var service = StemAssetsService;
            var queue = _uiDispatcherQueue;
            return new StemsResolver(
                () => StemThreading.Memory().Total,
                () => { using (ThreadPriorityScope.BelowNormal()) return service.IsReady(); },
                service.PathFor(AiAssets.StemsModel),
                work => queue.TryEnqueue(async () => await work()),
                () => AiAssetOptIn.RunAsync(new ContentDialogOptInUi(() => this.Content.XamlRoot, ShowGatedAsync, AiAssetKind.Stems), AiAssets.Stems,
                    AiAssetKind.Stems, service, AiScoreOptIn.HasFreeSpace, _ => { }, new AiOptInFlags(false, AnnounceReady: false, AnnounceCancel: false)),
                SetBusyOverlayVisible,
                ApplyStemsOutcome,
                _stemsSession);
        }

        private int _stemsDeclines; // UI thread; Blend it stops asking once this moves

        // UI thread: what the opt-in outcome does to the box, the setting and the session.
        private StemsRequest ApplyStemsOutcome(AiOptInOutcome outcome)
        {
            var (fallback, untick, suppress) = BlendStemsChoice.Decide(outcome);
            if (untick)
            {
                BlendAiStemsCheckBox.IsChecked = false; // its handler writes the setting
                Settings.BlendAiStems = false;
                _stemsDeclines++;
            }
            if (suppress) _stemsSession.Suppressed = fallback;
            Logger.LogInfo("Blend stems download: {Outcome}", outcome);
            return new StemsRequest(fallback == StemsFallback.None ? StemAssetsService.PathFor(AiAssets.StemsModel) : null, fallback);
        }

        private static string StemsProgressText(BlendProgress p) => p.Eta is { } left
            ? AppStrings.BlendSeparatingEta(p.Done + 1, p.Total, FormatEta(left))
            : AppStrings.BlendSeparating(p.Done + 1, p.Total);

        private static string FormatEta(TimeSpan t) => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}:{t.Seconds:00}" : $"0:{Math.Max(0, t.Seconds):00}";

        private static string StemsReasonText(StemsFallback f) => AppStrings.StemsReason(BlendStemsText.ReasonKey(f));

        /// <summary>The summary's AI stems note: a fallback reason, unless it was already reported this session.</summary>
        private static void AppendStemsFallback(StringBuilder sb, BlendRender render)
        {
            if (render.StemsFallback == StemsFallback.None || render.StemsFallbackSilent) return;
            sb.AppendLine().AppendLine().Append(AppStrings.BlendStemsFallback(StemsReasonText(render.StemsFallback)));
        }
    }
}
