using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    /// <summary>One queued song. Public for x:Bind; Source stays internal so the XAML compiler never sees BlendSource.</summary>
    public sealed class BlendQueueItem : INotifyPropertyChanged
    {
        private int _position;
        private string _label = "";
        private string _statsText = "";

        internal BlendQueueItem(BlendSource source) => Source = source;

        internal BlendSource Source { get; }

        public int Position { get => _position; internal set => Set(ref _position, value, nameof(Position)); }
        public string Label { get => _label; internal set => Set(ref _label, value, nameof(Label)); }
        public string StatsText { get => _statsText; internal set => Set(ref _statsText, value, nameof(StatsText)); }

        public event PropertyChangedEventHandler? PropertyChanged;

        public override string ToString() => Label; // what Narrator reads for the row

        private void Set<T>(ref T field, T value, string name)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>The Blend pane's queue: session only, deduped by file, tied to the mod folder it was filled from.</summary>
    internal sealed class BlendQueue
    {
        private int _batchDepth;

        public BlendQueue()
        {
            // first subscriber: positions are renumbered before anyone hears of a change
            Items.CollectionChanged += OnItemsChanged;
        }

        public ObservableCollection<BlendQueueItem> Items { get; } = new();

        public string? ModRoot { get; private set; }

        /// <summary>After renumbering; once per own operation, once per outside collection event (a ListView drag is two).</summary>
        public event Action? Changed;

        internal static string PathKey(string scdRel) => ModPath.Key(scdRel);

        internal static bool SameRoot(string? a, string? b) =>
            string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);

        private static string? Norm(string? root) => root?.Replace('/', '\\').TrimEnd('\\', '/');

        /// <summary>Appends in order, skipping files already queued (including repeats in this batch). Returns the added items.</summary>
        public IReadOnlyList<BlendQueueItem> Add(IEnumerable<BlendSource> sources, string modRoot)
        {
            var queued = new HashSet<string>(Items.Select(i => PathKey(i.Source.ScdRel)), StringComparer.OrdinalIgnoreCase);
            var added = new List<BlendQueueItem>();
            bool wasEmpty = Items.Count == 0;
            Batch(() =>
            {
                foreach (var s in sources)
                {
                    if (string.IsNullOrWhiteSpace(s.ScdRel) || !queued.Add(PathKey(s.ScdRel))) continue;
                    var item = new BlendQueueItem(s);
                    Items.Add(item);
                    added.Add(item);
                }
                if (added.Count > 0 && (wasEmpty || ModRoot == null)) ModRoot = modRoot; // an emptied queue starts over
            }, raise: () => added.Count > 0);
            return added;
        }

        /// <summary>Clears the queue when it was filled from another mod folder. True when it did.</summary>
        public bool ResetIfModRootChanged(string modRoot)
        {
            if (Items.Count == 0 || SameRoot(ModRoot, modRoot)) return false;
            Clear();
            return true;
        }

        public void Remove(BlendQueueItem item) => Batch(() => Items.Remove(item));

        /// <summary>Moves one step up (-1) or down (+1); false at the ends.</summary>
        public bool Move(BlendQueueItem item, int delta)
        {
            int from = Items.IndexOf(item), to = from + delta;
            if (from < 0 || to < 0 || to >= Items.Count || Math.Abs(delta) != 1) return false;
            Batch(() => Items.Move(from, to));
            return true;
        }

        public void Clear()
        {
            Batch(() => { Items.Clear(); ModRoot = null; });
        }

        public IReadOnlyList<BlendSource> Sources() => Items.Select(i => i.Source).ToList();

        private void Batch(Action body, Func<bool>? raise = null)
        {
            _batchDepth++;
            try { body(); }
            finally { _batchDepth--; }
            if (_batchDepth == 0 && (raise?.Invoke() ?? true)) Changed?.Invoke();
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            for (int i = 0; i < Items.Count; i++) Items[i].Position = i + 1;
            if (_batchDepth == 0) Changed?.Invoke();
        }
    }
}
