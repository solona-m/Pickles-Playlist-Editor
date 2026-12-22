using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Pickles_Playlist_Editor.Utils.Blend;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    // The transition panel's pads view: a pad per stem cycling Auto → Fade → Cut → Echo, and its bar strip for a cut or echo.
    public sealed partial class MainWindow
    {
        private (Stem Stem, Button Pad, StackPanel Strip)[] StemPads() => new[]
        {
            (Stem.Drums, BlendPadDrums, BlendPadDrumsStrip), (Stem.Bass, BlendPadBass, BlendPadBassStrip),
            (Stem.Vocals, BlendPadVocals, BlendPadVocalsStrip), (Stem.Other, BlendPadOther, BlendPadOtherStrip),
        };

        private void InitBlendStemPads()
        {
            foreach (var (stem, pad, strip) in StemPads())
            {
                pad.Tag = stem;
                pad.HorizontalAlignment = HorizontalAlignment.Stretch;
                strip.Tag = stem;
                for (int p = 0; p < 5; p++)
                {
                    var b = new ToggleButton { Tag = p, MinWidth = 44, MinHeight = 44 };
                    b.Click += BlendStemBar_Click;
                    strip.Children.Add(b);
                }
            }
        }

        private void RefreshBlendStemPads(StemMoves moves, StemMoves auto, int bars, int autoBars)
        {
            int[] marks = BlendStemsText.StripBars(bars);
            foreach (var (stem, pad, strip) in StemPads())
            {
                var m = moves[stem];
                var kind = StemMoveInfo.Kind(m);
                pad.Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = AppStrings.BlendStemName(stem), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = kind == StemMoveKind.Auto ? AutoLabel(auto[stem], autoBars) : AppStrings.BlendKindName(kind), FontSize = 12,
                            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
                    },
                };
                if (BlendStemsText.PadBrushKey(kind) is { } key && Application.Current.Resources.TryGetValue(key, out var brush) && brush is Brush b)
                    pad.Background = b;
                else pad.ClearValue(Control.BackgroundProperty);
                AutomationProperties.SetName(pad, AppStrings.BlendPadName(AppStrings.BlendStemName(stem), MoveLabel(m, auto[stem], bars, autoBars)));

                strip.Visibility = kind is StemMoveKind.Cut or StemMoveKind.Echo ? Visibility.Visible : Visibility.Collapsed;
                foreach (var t in strip.Children.OfType<ToggleButton>())
                {
                    int p = (int)t.Tag;
                    t.Content = p == 0 ? AppStrings.Blend_BarStart : p == 4 ? AppStrings.Blend_BarEnd : marks[p].ToString();
                    t.IsChecked = p == StemMoveInfo.Point(m);
                    AutomationProperties.SetName(t, AppStrings.BlendPadName(AppStrings.BlendStemName(stem),
                        AppStrings.BlendMoveName(StemMoveInfo.Make(kind is StemMoveKind.Echo ? StemMoveKind.Echo : StemMoveKind.Cut, p), bars)));
                }
            }
        }

        private void BlendStemPad_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: Stem stem }) return;
            var h = CurrentHandover();
            if (ApplyHandover(h with { Moves = h.Moves.With(stem, StemMoveInfo.Next(h.Moves[stem])) })) RefreshBlendStemsPanel();
        }

        private void BlendStemBar_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: int point, Parent: FrameworkElement { Tag: Stem stem } }) return;
            var h = CurrentHandover();
            if (ApplyHandover(h with { Moves = h.Moves.With(stem, StemMoveInfo.WithPoint(h.Moves[stem], point)) })) RefreshBlendStemsPanel();
        }
    }
}
