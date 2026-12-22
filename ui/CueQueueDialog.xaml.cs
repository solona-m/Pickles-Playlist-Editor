using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    /// <summary>Picks a saved Cue-cumber queue and names the playlist made from it.</summary>
    public sealed partial class CueQueueDialog : ContentDialog
    {
        private readonly IReadOnlyList<CueSavedQueue> _queues;
        private readonly Func<CueSavedQueue, CueResolution> _resolve;
        private readonly IReadOnlyCollection<string> _taken;
        private readonly Dictionary<CueSavedQueue, CueResolution> _resolved = new();
        private string? _autoName;

        // Internal: a Playlist-typed public member makes the XAML compiler fail (see MergePlaylistsDialog).
        internal CueQueueDialog(IReadOnlyList<CueSavedQueue> queues, Func<CueSavedQueue, CueResolution> resolve, IReadOnlyCollection<string> takenNames)
        {
            this.InitializeComponent();
            _queues = queues;
            _resolve = resolve;
            _taken = takenNames;
            foreach (var q in queues)
                CueQueueList.Items.Add(AppStrings.CueQueueEntry(q.Name, q.Items.Count,
                    q.SavedUtc is { } d ? d.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "?"));
            if (queues.Count > 0)
            {
                CueQueueList.SelectedIndex = 0;
                _autoName = CueQueueImport.DefaultName(queues[0].Name, _taken); // set here too: SelectionChanged may not fire before load
                CueQueueNameBox.Text = _autoName;
            }
            Validate();
        }

        internal CueSavedQueue? SelectedQueue => CueQueueList.SelectedIndex is int i && i >= 0 && i < _queues.Count ? _queues[i] : null;

        internal string ChosenName { get; private set; } = "";

        private CueResolution? Resolution(CueSavedQueue q)
        {
            if (!_resolved.TryGetValue(q, out var r)) _resolved[q] = r = _resolve(q);
            return r;
        }

        private void CueQueueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // The name follows the queue until the user types their own.
            if (SelectedQueue is { } q && (string.IsNullOrWhiteSpace(CueQueueNameBox.Text) || CueQueueNameBox.Text == _autoName))
            {
                _autoName = CueQueueImport.DefaultName(q.Name, _taken);
                CueQueueNameBox.Text = _autoName;
            }
            Validate();
        }

        private void CueQueueNameBox_TextChanged(object sender, TextChangedEventArgs e) => Validate();

        private void Validate()
        {
            var q = SelectedQueue;
            var r = q == null ? null : Resolution(q);
            CueQueueFoundText.Text = q == null || r == null ? "" : AppStrings.CueQueueFound(r.Found.Count, q.Items.Count);
            var error = CueQueueImport.Validate(CueQueueNameBox.Text, _taken);
            CueQueueNameError.Text = error switch
            {
                CueNameError.Empty => AppStrings.CueQueue_NameEmpty,
                CueNameError.Invalid => AppStrings.CueQueueNameInvalid(string.Join(" ", Playlist.InvalidNameChars.Where(c => !char.IsControl(c)))),
                CueNameError.Taken => AppStrings.CueQueueNameTaken(CueQueueNameBox.Text.Trim()),
                CueNameError.TooLong => AppStrings.BlendNameTooLong(CueQueueImport.MaxNameLength),
                _ => "",
            };
            CueQueueNameError.Visibility = error == CueNameError.None ? Visibility.Collapsed : Visibility.Visible;
            IsPrimaryButtonEnabled = q != null && error == CueNameError.None && r is { Found.Count: > 0 };
        }

        private void CreateButton_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            if (!IsPrimaryButtonEnabled) { args.Cancel = true; return; }
            ChosenName = CueQueueNameBox.Text.Trim();
        }
    }
}
