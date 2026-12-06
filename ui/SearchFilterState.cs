using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor
{
    internal enum FilterChipKind { Bpm, Key }

    internal readonly record struct FilterChip(FilterChipKind Kind, string? Code);

    /// <summary>The search panel's BPM range and Camelot keys. Session only: nothing here is saved.</summary>
    internal sealed class SearchFilterState
    {
        internal const int BpmFloor = OggAnalysis.MinBpm, BpmCeiling = OggAnalysis.MaxBpm;

        private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

        internal int BpmMin { get; private set; } = BpmFloor;
        internal int BpmMax { get; private set; } = BpmCeiling;
        internal bool HalfDoubleTime { get; set; }
        internal bool IncludeUnanalysed { get; set; }
        internal IReadOnlyCollection<string> Keys => _keys;

        internal bool BpmActive => BpmMin > BpmFloor || BpmMax < BpmCeiling;
        internal bool KeyActive => _keys.Count > 0;
        internal bool IsActive => BpmActive || KeyActive;

        internal void SetBpmMin(int value) => BpmMin = Math.Clamp(value, BpmFloor, BpmMax);
        internal void SetBpmMax(int value) => BpmMax = Math.Clamp(value, BpmMin, BpmCeiling);

        internal void ResetBpm() { BpmMin = BpmFloor; BpmMax = BpmCeiling; }

        /// <summary>Flips a key; invalid codes are ignored. Returns whether it is now selected.</summary>
        internal bool ToggleKey(string code)
        {
            if (!Camelot.TryParseCode(code, out int n, out bool minor)) return false;
            string c = Camelot.CodeOf(n, minor);
            if (_keys.Remove(c)) return false;
            _keys.Add(c);
            return true;
        }

        internal void SetKeys(IEnumerable<string> codes)
        {
            _keys.Clear();
            foreach (var code in codes)
                if (Camelot.TryParseCode(code, out int n, out bool minor)) _keys.Add(Camelot.CodeOf(n, minor));
        }

        internal void ClearKeys() => _keys.Clear();

        internal void Reset()
        {
            ResetBpm();
            HalfDoubleTime = false;
            IncludeUnanalysed = false;
            _keys.Clear();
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

        /// <summary>BPM chip first, then keys in wheel order.</summary>
        internal IReadOnlyList<FilterChip> Chips()
        {
            var chips = new List<FilterChip>();
            if (BpmActive) chips.Add(new FilterChip(FilterChipKind.Bpm, null));
            foreach (var code in Camelot.AllCodes.Where(_keys.Contains))
                chips.Add(new FilterChip(FilterChipKind.Key, code));
            return chips;
        }

        internal void Remove(FilterChip chip)
        {
            if (chip.Kind == FilterChipKind.Bpm) ResetBpm();
            else if (chip.Code != null) _keys.Remove(chip.Code);
        }
    }
}
