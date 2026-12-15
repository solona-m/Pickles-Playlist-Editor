using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    // Blend's stem buttons: per transition, how drums, bass, vocals and melody hand over to the next song.
    public sealed partial class MainWindow
    {
        private BlendQueueItem? _blendStemsTarget;
        private (string From, string To)? _blendStemsPair; // the pair the panel was opened for
        private bool _fillingStemBoxes;

        private (Stem Stem, ComboBox Box)[] StemBoxes() => new[]
        {
            (Stem.Drums, BlendStemDrumsBox), (Stem.Bass, BlendStemBassBox), (Stem.Vocals, BlendStemVocalsBox), (Stem.Other, BlendStemOtherBox),
        };

        private void InitBlendStemMoves()
        {
            foreach (var (stem, box) in StemBoxes())
            {
                foreach (var m in Enum.GetValues<StemMove>()) box.Items.Add(new ComboBoxItem { Content = AppStrings.BlendMoveName(m), Tag = m });
                box.Header = AppStrings.BlendStemName(stem);
                AutomationProperties.SetName(box, AppStrings.BlendStemName(stem));
            }
            _blendQueue.Changed += CloseBlendStemsIfStale;
        }

        private void BlendStemsButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BlendQueueItem item } anchor) OpenBlendStems(item, anchor);
        }

        private void OpenBlendStems(BlendQueueItem item, FrameworkElement anchor)
        {
            if (_blendRunning || _blendQueue.PairAfter(item) is not { } pair) return;
            _blendStemsTarget = item;
            _blendStemsPair = pair;
            var next = _blendQueue.Items[_blendQueue.Items.IndexOf(item) + 1];
            BlendStemsTitle.Text = AppStrings.BlendStemsTitle(item.Source.DisplayName, next.Source.DisplayName);
            FillStemBoxes(_blendQueue.MovesAfter(item));
            BlendStemsFlyout.ShowAt(anchor);
        }

        private void FillStemBoxes(StemMoves moves)
        {
            _fillingStemBoxes = true;
            try
            {
                foreach (var (stem, box) in StemBoxes()) box.SelectedIndex = (int)moves[stem];
            }
            finally { _fillingStemBoxes = false; }
        }

        private void BlendStemBox_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_fillingStemBoxes || !_blendPaneReady || _blendRunning) return;
            if (_blendStemsTarget is not { } target || !StemsTargetCurrent()) { BlendStemsFlyout.Hide(); return; }
            var moves = default(StemMoves);
            foreach (var (stem, box) in StemBoxes())
                if (box.SelectedItem is ComboBoxItem { Tag: StemMove m }) moves = moves.With(stem, m);
            _blendQueue.SetMovesAfter(target, moves);
        }

        private void BlendStemsResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_blendRunning) return;
            if (_blendStemsTarget is not { } target || !StemsTargetCurrent()) { BlendStemsFlyout.Hide(); return; }
            _blendQueue.SetMovesAfter(target, default);
            FillStemBoxes(default);
        }

        private void BlendStemsFlyout_Closed(object sender, object e)
        {
            _blendStemsTarget = null;
            _blendStemsPair = null;
        }

        // A reorder or removal that breaks the panel's pair closes it.
        private void CloseBlendStemsIfStale()
        {
            if (_blendStemsTarget != null && !StemsTargetCurrent()) BlendStemsFlyout.Hide();
        }

        private bool StemsTargetCurrent() =>
            _blendStemsTarget is { } t && _blendQueue.PairAfter(t) is { } p && _blendStemsPair is { } open
            && BlendJob.PairKeyComparer.Instance.Equals(p, open);

        private static string StemMovesText(StemMoves m) => m.IsAuto ? AppStrings.BlendMoveName(StemMove.Auto)
            : string.Join(", ", m.Custom.Select(c => AppStrings.BlendStemMoveItem(AppStrings.BlendStemName(c.Stem), AppStrings.BlendMoveName(c.Move))));

        private void RefreshBlendStemsRow(BlendQueueItem item, BlendQueueItem? next)
        {
            string text = StemMovesText(_blendQueue.MovesAfter(item));
            item.StemsText = AppStrings.BlendStemsRow(text);
            item.StemsName = next == null ? "" : AppStrings.BlendStemsRowName(item.Source.DisplayName, next.Source.DisplayName, text);
        }
    }
}
