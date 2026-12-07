using Pickles_Playlist_Editor.Utils;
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

        internal void SetEnergyMin(int value) => EnergyMin = Math.Clamp(value, EnergyFloor, EnergyMax);
        internal void SetEnergyMax(int value) => EnergyMax = Math.Clamp(value, EnergyMin, EnergyCeiling);

        internal void ResetEnergy() { EnergyMin = EnergyFloor; EnergyMax = EnergyCeiling; }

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
