using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using Windows.System;

namespace Pickles_Playlist_Editor
{
    /// <summary>A searchable checkbox dropdown of mods. Ticks live in the rows, so filtering never loses them.</summary>
    public sealed partial class ModCheckList : UserControl
    {
        private readonly ModCheckState _state = new();

        public event EventHandler? TickedChanged;

        public ModCheckList()
        {
            this.InitializeComponent();
            _state.TickedChanged += (_, _) =>
            {
                UpdateSummary();
                TickedChanged?.Invoke(this, EventArgs.Empty);
            };
            UpdateSummary();
        }

        internal IReadOnlyList<string> TickedNames => _state.TickedNames;

        internal void SetRows(IReadOnlyList<ModCheckRow> rows)
        {
            _state.SetRows(rows);
            ApplyFilter();
            UpdateSummary();
        }

        internal void Untick(IEnumerable<string> names) => _state.Untick(names);

        internal void Tick(IEnumerable<string> names) => _state.Tick(names);

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        // Enter must not press the dialog's OK, and Escape should close only this flyout.
        private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Escape)
            {
                PickerFlyout.Hide();
                e.Handled = true;
            }
        }

        private void ApplyFilter()
        {
            RowsList.ItemsSource = _state.Visible(SearchBox.Text);
            bool none = ((IReadOnlyList<ModCheckRow>)RowsList.ItemsSource).Count == 0;
            NoMatchText.Visibility = none && _state.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateSummary()
        {
            int ticked = _state.TickedNames.Count;
            SummaryText.Text = ticked == 0
                ? AppStrings.ModCheckListSummaryNone(_state.Rows.Count)
                : AppStrings.ModCheckListSummary(ticked, _state.Rows.Count);
        }
    }
}
