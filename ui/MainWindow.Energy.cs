using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;

namespace Pickles_Playlist_Editor
{
    // Re-rank energy: the one path that replaces an existing energy tag (only at the end of the base).
    public sealed partial class MainWindow
    {
        private async void RerankEnergyMenuItem_Click(object sender, object e)
        {
            string title = AppStrings.Get("Dlg_RerankEnergy_Title");
            if (_statsGate.IsRunning) { await ShowDialogAsync(title, AppStrings.Get("Stats_AlreadyRunning")); return; }
            var targets = GetSongTargets();
            if (targets.Count == 0) { await ShowDialogAsync(title, AppStrings.Dlg_NoSongs); return; }
            if (!Settings.ShowEnergyInName) { await ShowDialogAsync(title, AppStrings.Get("Rerank_EnergyOff")); return; }
            var confirm = await ShowDialogAsync(title, AppStrings.RerankEnergyConfirm(targets.Count), AppStrings.Btn_Yes, null, AppStrings.Btn_No);
            if (confirm != ContentDialogResult.Primary) return;
            // In the background like Compute Stats; the summary follows when it finishes.
            if (!StartStatsRun(targets, StatsPassKind.Manual, rerankEnergy: true))
                await ShowDialogAsync(title, AppStrings.Get("Stats_AlreadyRunning"));
        }
    }
}
