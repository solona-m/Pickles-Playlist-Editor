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
        private bool _hasNext;
        private string _stemsText = "";
        private string _stemsName = "";

        internal BlendQueueItem(BlendSource source) => Source = source;

        internal BlendSource Source { get; }

        public int Position { get => _position; internal set => Set(ref _position, value, nameof(Position)); }
        public string Label { get => _label; internal set => Set(ref _label, value, nameof(Label)); }
        public string StatsText { get => _statsText; internal set => Set(ref _statsText, value, nameof(StatsText)); }
        public bool HasNext { get => _hasNext; internal set => Set(ref _hasNext, value, nameof(HasNext)); }
        public string StemsText { get => _stemsText; internal set => Set(ref _stemsText, value, nameof(StemsText)); }
        public string StemsName { get => _stemsName; internal set => Set(ref _stemsName, value, nameof(StemsName)); }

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
        // stem choices by song pair; kept while the pair isn't adjacent, dropped when the queue empties
        private readonly Dictionary<(string From, string To), StemMoves> _moves = new(BlendJob.PairKeyComparer.Instance);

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

        public bool HasNext(BlendQueueItem item) => PairAfter(item) != null;

        /// <summary>The (item, next song) pair key; null for the last row or an item not queued.</summary>
        public (string From, string To)? PairAfter(BlendQueueItem item)
        {
            int i = Items.IndexOf(item);
            return i < 0 || i >= Items.Count - 1 ? null : BlendJob.PairKey(item.Source, Items[i + 1].Source);
        }

        public StemMoves MovesAfter(BlendQueueItem item) =>
            PairAfter(item) is { } k && _moves.TryGetValue(k, out var m) ? m : default;

        /// <summary>False for the last row or an item not queued. Auto removes the entry; Changed only on a real change.</summary>
        public bool SetMovesAfter(BlendQueueItem item, StemMoves moves)
        {
            if (PairAfter(item) is not { } k) return false;
            if (MovesAfter(item) == moves) return true;
            Batch(() => { if (moves.IsAuto) _moves.Remove(k); else _moves[k] = moves; });
            return true;
        }

        /// <summary>A snapshot of the non-Auto choices of the pairs adjacent now.</summary>
        public IReadOnlyDictionary<(string From, string To), StemMoves> Moves()
        {
            var snap = new Dictionary<(string From, string To), StemMoves>(BlendJob.PairKeyComparer.Instance);
            for (int i = 0; i < Items.Count - 1; i++)
            {
                var k = BlendJob.PairKey(Items[i].Source, Items[i + 1].Source);
                if (_moves.TryGetValue(k, out var m) && !m.IsAuto) snap[k] = m;
            }
            return snap;
        }

        private void Batch(Action body, Func<bool>? raise = null)
        {
            _batchDepth++;
            try { body(); }
            finally { _batchDepth--; }
            if (_batchDepth == 0 && (raise?.Invoke() ?? true)) Changed?.Invoke();
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                Items[i].Position = i + 1;
                Items[i].HasNext = i < Items.Count - 1;
            }
            if (Items.Count == 0) _moves.Clear();
            if (_batchDepth == 0) Changed?.Invoke();
        }
    }
}
