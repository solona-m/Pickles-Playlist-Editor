using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using NameError = Pickles_Playlist_Editor.Utils.Blend.BlendNameError;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    /// <summary>Names the mix and picks its options; shows the songs in mix order with their cached stats.</summary>
    public sealed partial class BlendDialog : ContentDialog
    {
        internal sealed record Track(BlendSource Source, int? Bpm, string? Key, TimeSpan? Duration);

        private static readonly int[] BarChoices = { 8, 16, 32 };
        private readonly IReadOnlyList<Track> _tracks;
        private readonly IReadOnlyList<string> _blendsNames;

        // Internal: a public BlendSource-typed member would drag the type into the XAML compiler's view.
        internal BlendDialog(IReadOnlyList<Track> tracks, IReadOnlyList<string> blendsOptionNames)
        {
            this.InitializeComponent();
            _tracks = tracks;
            _blendsNames = blendsOptionNames;

            foreach (int bars in BarChoices) BlendBarsBox.Items.Add(new ComboBoxItem { Content = AppStrings.BlendBars(bars), Tag = bars });
            BlendBarsBox.SelectedIndex = Array.IndexOf(BarChoices, new BlendOptions().Bars);
            BlendNameBox.Text = BlendPreview.DefaultName(blendsOptionNames);
            Refresh();
        }

        internal BlendRequest? Request { get; private set; }

        private BlendOptions Options() => new(
            BlendBarsBox.SelectedItem is ComboBoxItem { Tag: int bars } ? bars : new BlendOptions().Bars,
            BlendBeatMatchCheckBox.IsChecked == true,
            BlendBassSwapCheckBox.IsChecked == true);

        private void BlendNameBox_TextChanged(object sender, TextChangedEventArgs e) => Refresh();

        private void Options_Changed(object sender, RoutedEventArgs e) => Refresh();

        // Rebuilds the track list, the estimate and the name check; Primary is on only when all pass.
        private void Refresh()
        {
            if (BlendTrackList == null || BlendLengthText == null) return; // events fire during InitializeComponent

            BlendTrackList.Children.Clear();
            for (int i = 0; i < _tracks.Count; i++)
            {
                var t = _tracks[i];
                var row = new StackPanel { Spacing = 0 };
                row.Children.Add(new TextBlock { Text = AppStrings.BlendTrackEntry(i + 1, t.Source.DisplayName), TextWrapping = TextWrapping.Wrap });
                row.Children.Add(new TextBlock
                {
                    Text = AppStrings.BlendTrackStats(t.Bpm is > 0 ? t.Bpm.Value.ToString() : "?",
                        Camelot.Code(t.Key) ?? "?"),
                    Opacity = 0.7,
                });
                BlendTrackList.Children.Add(row);
            }

            var estimate = BlendPreview.EstimateLength(_tracks.Select(t => t.Duration).ToList(), _tracks.Select(t => t.Bpm).ToList(), Options());
            bool tooLong = BlendPreview.IsTooLong(estimate);
            BlendLengthText.Text = estimate is not { } e ? ""
                : tooLong ? AppStrings.BlendTooLong(Format(e))
                : AppStrings.BlendEstimatedLength(Format(e));

            var error = BlendPreview.Validate(BlendNameBox.Text, _blendsNames);
            BlendNameError.Text = error switch
            {
                NameError.Empty => AppStrings.Blend_NameEmpty,
                NameError.Invalid => AppStrings.BlendNameInvalid(@"\ / : * ? "" < > |"),
                NameError.TrailingDot => AppStrings.Blend_NameTrailingDot,
                NameError.TooLong => AppStrings.BlendNameTooLong(BlendPreview.MaxNameLength),
                NameError.Taken => AppStrings.BlendNameTaken(BlendNameBox.Text.Trim()),
                _ => "",
            };
            BlendNameError.Visibility = error == NameError.None ? Visibility.Collapsed : Visibility.Visible;

            IsPrimaryButtonEnabled = error == NameError.None && !tooLong && _tracks.Count >= 2;
        }

        internal static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

        private void BlendButton_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            if (BlendPreview.Validate(BlendNameBox.Text, _blendsNames) != NameError.None) { args.Cancel = true; return; }
            Request = new BlendRequest(BlendNameBox.Text.Trim(), _tracks.Select(t => t.Source).ToList(), Options());
        }
    }
}
