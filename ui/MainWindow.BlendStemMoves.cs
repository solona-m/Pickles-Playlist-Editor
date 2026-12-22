using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    // Blend's transition panel: per handover, its length and how drums, bass, vocals and melody hand over (pads or list).
    public sealed partial class MainWindow
    {
        private BlendQueueItem? _blendStemsTarget;
        private (string From, string To)? _blendStemsPair; // the pair the panel was opened for
        private bool _fillingStemBoxes;

        private (Stem Stem, ComboBox Box)[] StemBoxes() => new[]
        {
            (Stem.Drums, BlendStemDrumsBox), (Stem.Bass, BlendStemBassBox), (Stem.Vocals, BlendStemVocalsBox), (Stem.Other, BlendStemOtherBox),
        };

        private ToggleButton[] LengthButtons() => new[] { BlendLenDefault, BlendLen8, BlendLen16, BlendLen32, BlendLen64 };

        private void InitBlendStemMoves()
        {
            foreach (var (stem, box) in StemBoxes())
            {
                foreach (var m in Enum.GetValues<StemMove>()) box.Items.Add(new ComboBoxItem { Tag = m });
                box.Header = AppStrings.BlendStemName(stem);
                AutomationProperties.SetName(box, AppStrings.BlendStemName(stem));
            }
            BlendLenDefault.Content = AppStrings.BlendLength_Default;
            foreach (var b in LengthButtons())
                AutomationProperties.SetName(b, AppStrings.BlendLengthButtonName(b == BlendLenDefault ? AppStrings.BlendLength_Default : AppStrings.BlendBars(int.Parse((string)b.Tag))));
            InitBlendStemPads();
            ApplyBlendStemsView();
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
            RefreshBlendStemsPanel();
            BlendStemsFlyout.ShowAt(anchor);
        }

        private int EffectiveBars(Handover h) => h.Bars ?? BlendOptionsFromPane().Bars;

        // Repaints every control from the stored handover; stores nothing.
        private void RefreshBlendStemsPanel()
        {
            if (_blendStemsTarget is not { } target) return;
            var h = _blendQueue.HandoverAfter(target);
            var ctx = AutoContextAfter(target);
            var auto = ctx is { } c ? StemAuto.Pick(c) : default;
            int bars = EffectiveBars(h);
            int autoBars = BlendStemsText.PanelBars(bars, ctx?.Key ?? KeyRelation.Unknown);
            _fillingStemBoxes = true;
            try
            {
                foreach (var b in LengthButtons()) b.IsChecked = int.Parse((string)b.Tag) == (h.Bars ?? 0);
                foreach (var (stem, box) in StemBoxes())
                {
                    foreach (var it in box.Items.OfType<ComboBoxItem>())
                        it.Content = (StemMove)it.Tag == StemMove.Auto ? AutoLabel(auto[stem], autoBars) : AppStrings.BlendMoveName((StemMove)it.Tag, bars);
                    box.SelectedIndex = -1; // re-select so the closed box shows the relabelled item
                    box.SelectedIndex = (int)h.Moves[stem];
                }
                RefreshBlendStemPads(h.Moves, auto, bars, autoBars);
            }
            finally { _fillingStemBoxes = false; }
        }

        // Stores the panel's choice. False when refused or the panel went stale (hidden); true even when unchanged,
        // so the caller's repaint re-checks a toggle clicked off.
        private bool ApplyHandover(Handover h)
        {
            if (_fillingStemBoxes || !_blendPaneReady || _blendRunning) return false;
            if (_blendStemsTarget is not { } target || !StemsTargetCurrent()) { BlendStemsFlyout.Hide(); return false; }
            _blendQueue.SetHandoverAfter(target, h);
            return true;
        }

        private Handover CurrentHandover() => _blendStemsTarget is { } t ? _blendQueue.HandoverAfter(t) : default;

        private void BlendStemBox_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_fillingStemBoxes) return;
            var moves = default(StemMoves);
            foreach (var (stem, box) in StemBoxes())
                if (box.SelectedItem is ComboBoxItem { Tag: StemMove m }) moves = moves.With(stem, m);
            if (ApplyHandover(CurrentHandover() with { Moves = moves })) RefreshBlendStemsPanel();
        }

        private void BlendStemsLength_Click(object sender, RoutedEventArgs e)
        {
            int bars = int.Parse((string)((FrameworkElement)sender).Tag);
            if (ApplyHandover(CurrentHandover() with { Bars = bars == 0 ? null : bars })) RefreshBlendStemsPanel();
        }

        private void BlendStemsResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (ApplyHandover(default)) RefreshBlendStemsPanel();
        }

        private void BlendStemsView_Click(object sender, RoutedEventArgs e)
        {
            Settings.BlendStemsPads = sender == BlendStemsPadsViewButton;
            ApplyBlendStemsView();
            if (ApplyHandover(CurrentHandover())) RefreshBlendStemsPanel();
        }

        private void ApplyBlendStemsView()
        {
            bool pads = Settings.BlendStemsPads;
            BlendStemsPadsViewButton.IsChecked = pads;
            BlendStemsListViewButton.IsChecked = !pads;
            BlendStemsPadsPanel.Visibility = pads ? Visibility.Visible : Visibility.Collapsed;
            BlendStemsListPanel.Visibility = pads ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BlendStemsFlyout_Closed(object sender, object e)
        {
            if (BlendStemsFlyout.IsOpen) return; // reopened on another row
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

        // What Auto would pick for the handover after item, from the same cached stats and options the job reads.
        private AutoContext? AutoContextAfter(BlendQueueItem item)
        {
            int i = _blendQueue.Items.IndexOf(item);
            if (i < 0 || i + 1 >= _blendQueue.Items.Count) return null;
            var next = _blendQueue.Items[i + 1];
            var (bpmA, keyA) = CachedStats(item);
            var (bpmB, keyB) = CachedStats(next);
            return StemAuto.For(item.Source, next.Source, (bpmA, Camelot.Code(keyA)), (bpmB, Camelot.Code(keyB)), BlendOptionsFromPane());
        }

        private static string AutoLabel(StemMove auto, int autoBars) => auto == StemMove.Auto
            ? AppStrings.BlendMoveName(StemMove.Auto, autoBars) : AppStrings.BlendAutoAs(AppStrings.BlendMoveName(auto, autoBars));

        private static string MoveLabel(StemMove chosen, StemMove auto, int bars, int autoBars)
            => chosen == StemMove.Auto ? AutoLabel(auto, autoBars) : AppStrings.BlendMoveName(chosen, bars);

        // The summary's list: all four stems as rendered, Auto picks marked.
        private static string RenderedMovesText(StemMoves chosen, StemMoves auto, int bars)
            => string.Join(", ", Enum.GetValues<Stem>().Select(s => AppStrings.BlendStemMoveItem(AppStrings.BlendStemName(s), MoveLabel(chosen[s], auto[s], bars, bars))));

        private static string StemMovesText(StemMoves m, int bars) => m.IsAuto ? AppStrings.BlendMoveName(StemMove.Auto, bars)
            : string.Join(", ", m.Custom.Select(c => AppStrings.BlendStemMoveItem(AppStrings.BlendStemName(c.Stem), AppStrings.BlendMoveName(c.Move, bars))));

        private void RefreshBlendStemsRows()
        {
            int paneBars = BlendOptionsFromPane().Bars;
            var items = _blendQueue.Items;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var h = _blendQueue.HandoverAfter(item);
                int bars = h.Bars ?? paneBars;
                string length = h.Bars == null ? AppStrings.BlendLengthDefault(paneBars) : AppStrings.BlendBars(bars);
                string text = AppStrings.BlendHandoverRow(length, AppStrings.BlendStemsRow(StemMovesText(h.Moves, bars)));
                item.StemsText = text;
                item.StemsName = i + 1 < items.Count ? AppStrings.BlendStemsRowName(item.Source.DisplayName, items[i + 1].Source.DisplayName, text) : "";
            }
        }
    }
}
