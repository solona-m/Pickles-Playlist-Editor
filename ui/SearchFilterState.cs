using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor
{
    internal enum FilterChipKind { Bpm, Key }

    internal readonly record struct FilterChip(FilterChipKind Kind, string? Code);

    /// <summary>The search panel's BPM range and Camelot keys. Session only: nothing here is saved.</summary>
    internal sealed class SearchFilterState
    {
        internal const int BpmFloor = OggAnalysis.MinBpm, BpmCeiling = OggAnalysis.MaxBpm;

        private HashSet<string> _keys = new(StringComparer.Ordinal);

        internal int BpmMin { get; private set; } = BpmFloor;
        internal int BpmMax { get; private set; } = BpmCeiling;
        internal bool HalfDoubleTime { get; set; }
        internal bool IncludeUnanalysed { get; set; }
        /// <summary>The clicked wheel key; the filter shows it and its compatible keys.</summary>
        internal string? PickedKey { get; private set; }
        internal IReadOnlyCollection<string> Keys => _keys;

        internal bool BpmActive => BpmMin > BpmFloor || BpmMax < BpmCeiling;
        internal bool KeyActive => PickedKey != null;
        internal bool IsActive => BpmActive || KeyActive;

        internal void SetBpmMin(int value) => BpmMin = Math.Clamp(value, BpmFloor, BpmMax);
        internal void SetBpmMax(int value) => BpmMax = Math.Clamp(value, BpmMin, BpmCeiling);

        internal void ResetBpm() { BpmMin = BpmFloor; BpmMax = BpmCeiling; }

        /// <summary>Picks a key and its compatible set; the picked key again clears. Invalid codes are ignored. True when picked.</summary>
        internal bool PickKey(string code)
        {
            if (!Camelot.TryParseCode(code, out int n, out bool minor)) return false;
            string c = Camelot.CodeOf(n, minor);
            if (c == PickedKey) { ClearKeys(); return false; }
            PickedKey = c;
            _keys = new HashSet<string>(Camelot.Compatible(c), StringComparer.Ordinal);
            return true;
        }

        internal void ClearKeys()
        {
            PickedKey = null;
            _keys = new HashSet<string>(StringComparer.Ordinal);
        }

        internal void Reset()
        {
            ResetBpm();
            HalfDoubleTime = false;
            IncludeUnanalysed = false;
            ClearKeys();
        }

        /// <summary>The active filters against one song. Missing BPM/key passes only with IncludeUnanalysed.</summary>
        internal bool Matches(int? bpm, string? key)
        {
            if (BpmActive)
            {
                if (bpm is not int b || b <= 0)
                {
                    if (!IncludeUnanalysed) return false;
                }
                else if (!InRange(b) && !(HalfDoubleTime && (InRange(b * 2.0) || InRange(b / 2.0))))
                    return false;
            }
            if (KeyActive)
            {
                if (Camelot.Code(key) is not string code)
                {
                    if (!IncludeUnanalysed) return false;
                }
                else if (!_keys.Contains(code))
                    return false;
            }
            return true;
        }

        private bool InRange(double bpm) => bpm >= BpmMin && bpm <= BpmMax;

        /// <summary>True when no filter is on. The "Off" placeholder never passes an active filter.</summary>
        internal bool Passes(string? songName, int? bpm, string? key)
        {
            if (!IsActive) return true;
            if (SongMove.IsPlaceholder(songName)) return false;
            return Matches(bpm, key);
        }

        /// <summary>BPM chip first, then one chip for the picked key.</summary>
        internal IReadOnlyList<FilterChip> Chips()
        {
            var chips = new List<FilterChip>();
            if (BpmActive) chips.Add(new FilterChip(FilterChipKind.Bpm, null));
            if (PickedKey != null) chips.Add(new FilterChip(FilterChipKind.Key, PickedKey));
            return chips;
        }

        internal void Remove(FilterChip chip)
        {
            if (chip.Kind == FilterChipKind.Bpm) ResetBpm();
            else ClearKeys();
        }
    }
}
