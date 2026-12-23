using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>One mod in a searchable checkbox list. Public for x:Bind.</summary>
    public sealed class ModCheckRow : INotifyPropertyChanged
    {
        private bool _isChecked;

        public string Name { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
        public bool Selectable { get; init; }
        public int Count { get; init; }

        /// <summary>Ticking a row that can't be selected is ignored.</summary>
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                bool next = value && Selectable;
                if (next == _isChecked) return;
                _isChecked = next;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    internal static class ModCheckOrder
    {
        /// <summary>Selectable first, then count descending, then name ignoring case. Stable.</summary>
        public static List<T> Sort<T>(IEnumerable<T> items, Func<T, bool> selectable, Func<T, int> count, Func<T, string> name) =>
            items.OrderByDescending(selectable)
                .ThenByDescending(count)
                .ThenBy(name, StringComparer.OrdinalIgnoreCase)
                .ToList();
    }

    /// <summary>The rows behind a mod picker: ordering, search and ticks, with no UI.</summary>
    internal sealed class ModCheckState
    {
        private List<ModCheckRow> _rows = new();

        public IReadOnlyList<ModCheckRow> Rows => _rows;

        public event EventHandler? TickedChanged;

        /// <summary>Replaces the rows, keeping ticks by name where the new row can still be ticked.</summary>
        public void SetRows(IEnumerable<ModCheckRow> rows)
        {
            var ticked = new HashSet<string>(TickedNames, StringComparer.OrdinalIgnoreCase);
            foreach (var row in _rows)
                row.PropertyChanged -= OnRowChanged;

            _rows = ModCheckOrder.Sort(rows, r => r.Selectable, r => r.Count, r => r.Name);
            foreach (var row in _rows)
            {
                if (ticked.Contains(row.Name))
                    row.IsChecked = true;
                row.PropertyChanged += OnRowChanged;
            }
            TickedChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Unticks the named rows, e.g. once they have been changed.</summary>
        public void Untick(IEnumerable<string> names)
        {
            var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            foreach (var row in _rows.Where(r => set.Contains(r.Name)))
                row.IsChecked = false;
        }

        /// <summary>Ticks the named rows that can be ticked.</summary>
        public void Tick(IEnumerable<string> names)
        {
            var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            foreach (var row in _rows.Where(r => set.Contains(r.Name)))
                row.IsChecked = true;
        }

        public IReadOnlyList<ModCheckRow> Visible(string? query) => _rows.Where(r => Matches(r, query)).ToList();

        /// <summary>Every word of the query must appear in the name or one of the paths, ignoring case.</summary>
        public static bool Matches(ModCheckRow row, string? query)
        {
            foreach (string token in (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                bool hit = Has(row.Name, token) || row.Paths.Any(p => Has(p, token));
                if (!hit) return false;
            }
            return true;
        }

        // Ignores case and accents, so "cafe" finds "Café".
        private static bool Has(string text, string token) =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, token,
                CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

        /// <summary>Ticked rows across all rows, filtered out or not.</summary>
        public IReadOnlyList<string> TickedNames => _rows.Where(r => r.IsChecked).Select(r => r.Name).ToList();

        private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ModCheckRow.IsChecked))
                TickedChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
