using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor
{
    internal enum FilterChipKind { Bpm, Key, Energy }

    internal readonly record struct FilterChip(FilterChipKind Kind, string? Code);

    /// <summary>The search panel's BPM range, energy range and Camelot keys. Session only: nothing here is saved.</summary>
    internal sealed class SearchFilterState
    {
        internal const int BpmFloor = OggAnalysis.MinBpm, BpmCeiling = OggAnalysis.MaxBpm;
        internal const int EnergyFloor = 1, EnergyCeiling = 10;

        private HashSet<string> _keys = new(StringComparer.Ordinal);

        internal int BpmMin { get; private set; } = BpmFloor;
        internal int BpmMax { get; private set; } = BpmCeiling;
        internal bool HalfDoubleTime { get; set; }
        internal bool IncludeUnanalysed { get; set; }
        internal int EnergyMin { get; private set; } = EnergyFloor;
        internal int EnergyMax { get; private set; } = EnergyCeiling;
        internal bool IncludeNoEnergy { get; set; }
        /// <summary>The clicked wheel key; the filter shows it and its compatible keys.</summary>
        internal string? PickedKey { get; private set; }
        internal IReadOnlyCollection<string> Keys => _keys;

        internal bool BpmActive => BpmMin > BpmFloor || BpmMax < BpmCeiling;
        internal bool KeyActive => PickedKey != null;
        internal bool EnergyActive => EnergyMin > EnergyFloor || EnergyMax < EnergyCeiling;
        internal bool IsActive => BpmActive || KeyActive || EnergyActive;

        internal void SetBpmMin(int value) => BpmMin = Math.Clamp(value, BpmFloor, BpmMax);
        internal void SetBpmMax(int value) => BpmMax = Math.Clamp(value, BpmMin, BpmCeiling);

        internal void ResetBpm() { BpmMin = BpmFloor; BpmMax = BpmCeiling; }

        /// <summary>Sets both bounds at once, so a new range never clamps against the old opposite bound.</summary>
        internal void SetBpmRange(int lower, int upper)
        {
            int lo = Math.Clamp(lower, BpmFloor, BpmCeiling);
            BpmMax = Math.Clamp(upper, lo, BpmCeiling);
            BpmMin = lo;
        }

        /// <summary>The tempos the blender can beat-match after this song (unclamped; SetBpmRange clamps).</summary>
        internal static (int Lower, int Upper) CompatibleBpmBounds(int bpm) =>
            ((int)Math.Ceiling(bpm * (1 - BlendPlanner.MaxTempoDiff) - 1e-9), (int)Math.Floor(bpm * (1 + BlendPlanner.MaxTempoDiff) + 1e-9));

        internal static int CompatibleTempoPercent => (int)Math.Round(BlendPlanner.MaxTempoDiff * 100);

        internal static bool CanFilterCompatible(int? bpm, string? key) => bpm is > 0 || Camelot.Code(key) != null;

        /// <summary>
        /// Songs that mix with this one: the beat-matchable BPM range when it has a BPM, its key plus compatible keys when it has a key.
        /// A part it lacks is cleared, so the previous song's range doesn't linger. Every other filter stays. False and no change when it has neither.
        /// </summary>
        internal bool FilterCompatible(int? bpm, string? key)
        {
            if (!CanFilterCompatible(bpm, key)) return false;
            if (bpm is int b && b > 0) { var (lo, hi) = CompatibleBpmBounds(b); SetBpmRange(lo, hi); }
            else ResetBpm();
            if (Camelot.Code(key) is string code) SelectKey(code);
            else ClearKeys();
            return true;
        }

        internal void SetEnergyMin(int value) => EnergyMin = Math.Clamp(value, EnergyFloor, EnergyMax);
        internal void SetEnergyMax(int value) => EnergyMax = Math.Clamp(value, EnergyMin, EnergyCeiling);

        internal void ResetEnergy() { EnergyMin = EnergyFloor; EnergyMax = EnergyCeiling; }

        /// <summary>Picks a key and its compatible set; the picked key again clears. Invalid codes are ignored. True when picked.</summary>
        internal bool PickKey(string code)
        {
            if (!Camelot.TryParseCode(code, out int n, out bool minor)) return false;
            string c = Camelot.CodeOf(n, minor);
            if (c == PickedKey) { ClearKeys(); return false; }
            SelectKey(c);
            return true;
        }

        // never toggles: picking the same key again keeps it
        private void SelectKey(string code)
        {
            PickedKey = code;
            _keys = new HashSet<string>(Camelot.Compatible(code), StringComparer.Ordinal);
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
            ResetEnergy();
            IncludeNoEnergy = false;
        }

        /// <summary>The active filters against one song. Missing BPM/key passes only with IncludeUnanalysed, missing energy only with IncludeNoEnergy.</summary>
        internal bool Matches(int? bpm, string? key, int? energy)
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
            if (EnergyActive)
            {
                if (energy is not int e || e < EnergyFloor || e > EnergyCeiling)
                {
                    if (!IncludeNoEnergy) return false;
                }
                else if (e < EnergyMin || e > EnergyMax)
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
            return Matches(bpm, key, EnergyActive ? OptionStatsNaming.EnergyOf(songName) : null);
        }

        /// <summary>BPM chip first, then energy, then one chip for the picked key.</summary>
        internal IReadOnlyList<FilterChip> Chips()
        {
            var chips = new List<FilterChip>();
            if (BpmActive) chips.Add(new FilterChip(FilterChipKind.Bpm, null));
            if (EnergyActive) chips.Add(new FilterChip(FilterChipKind.Energy, null));
            if (PickedKey != null) chips.Add(new FilterChip(FilterChipKind.Key, PickedKey));
            return chips;
        }

        internal void Remove(FilterChip chip)
        {
            switch (chip.Kind)
            {
                case FilterChipKind.Bpm: ResetBpm(); break;
                case FilterChipKind.Energy: ResetEnergy(); break;
                default: ClearKeys(); break;
            }
        }
    }
}
