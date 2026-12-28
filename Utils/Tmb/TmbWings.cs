using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils.Tmb
{
    /// <summary>Where a timeline's wing event comes from, if it has one.</summary>
    internal enum WingTrigger
    {
        None,

        /// <summary>The one wing event of an older DJ block, which is safe to remove.</summary>
        LegacyDjBlock,

        /// <summary>Something fires the wing path that this app can't place. Never touched.</summary>
        Unrecognised,
    }

    internal sealed record WingFinding(WingTrigger Kind, int EntryOffset, bool Doubled, string Problem);

    /// <summary>
    /// The wing event older DJ packs (up to V6.587) put in every dance. From V6.588 a shared timeline
    /// fires it instead, so a dance that still carries its own shows a second pair that can't be moved.
    /// </summary>
    internal static class TmbWings
    {
        public const string EffectPath = "vfx/pickles18.avfx";

        /// <summary>The whole path, whatever its slashes and case. Never a substring.</summary>
        public static bool IsWingPath(string? path) => string.Equals(
            (path ?? string.Empty).Replace('\\', '/').TrimStart('/'), EffectPath, StringComparison.OrdinalIgnoreCase);

        public static bool FiresWings(TmbLayout layout) => WingEvents(layout).Count > 0;

        /// <summary>
        /// Removable only when it is the one C012 for that path and shares its track with other DJ effects.
        /// A track firing nothing but wings may be someone's own effect sitting next to the block.
        /// </summary>
        public static WingFinding Examine(TmbLayout layout, ISet<string> djStrings)
        {
            var events = WingEvents(layout);
            if (events.Count == 0) return new WingFinding(WingTrigger.None, -1, false, string.Empty);

            WingFinding Unrecognised(string why) => new(WingTrigger.Unrecognised, -1, false,
                $"fires the wing effect '{EffectPath}' {why}");

            if (events.Count > 1) return Unrecognised("more than once");
            var (wing, path) = events[0];
            if (wing.Magic != TmbBinary.EffectEntry) return Unrecognised($"from an unexpected entry type ({wing.Magic})");

            // The current effect set no longer names the wings, and one unknown path ends the trailing scan.
            var known = new HashSet<string>(djStrings, StringComparer.OrdinalIgnoreCase) { path };
            var tracks = TmbTrackBundle.FindDjTracks(layout, known);
            var home = tracks.Where(t => ItemIds(layout, t).Contains(wing.Id)).ToList();
            if (home.Count != 1) return Unrecognised("outside the DJ effect block");
            if (ItemIds(layout, home[0]).All(id => id == wing.Id)) return Unrecognised("from a track of its own");

            return new WingFinding(WingTrigger.LegacyDjBlock, wing.Offset, HasDoubledEffects(layout, known), string.Empty);
        }

        /// <summary>Whether the DJ block fires any of its effects more than once, as two blocks would.</summary>
        public static bool HasDoubledEffects(TmbLayout layout, ISet<string> djStrings)
        {
            var ids = new HashSet<short>(TmbTrackBundle.FindDjTracks(layout, djStrings).SelectMany(t => ItemIds(layout, t)));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return layout.Entries.Where(e => TmbTrackBundle.IsEffectEntry(e.Magic) && ids.Contains(e.Id))
                .Any(e => !seen.Add(TmbBinary.ResolveString(layout, e, PathField(e))));
        }

        /// <summary>
        /// The timeline without its old wing event, or the same bytes when it has none. Throws rather than
        /// return a timeline where anything else changed.
        /// </summary>
        public static byte[] Strip(byte[] timeline, ISet<string> djStrings, out bool doubled)
        {
            var before = TmbBinary.Walk(timeline);
            var finding = Examine(before, djStrings);
            doubled = finding.Doubled;
            if (finding.Kind == WingTrigger.None) return timeline;
            if (finding.Kind != WingTrigger.LegacyDjBlock)
                throw new TmbFormatException($"This timeline {finding.Problem}, so it needs checking by hand.");

            var drop = TmbSplice.WithEmptiedTracks(before, new[] { finding.EntryOffset });
            byte[] result = TmbSplice.Remove(timeline, drop);

            var after = TmbBinary.Walk(result);
            if (FiresWings(after) || TmbBinary.BrokenPaths(after).Count > 0)
                throw new TmbFormatException("The old wing event could not be removed cleanly. The timeline was not rewritten.");
            AssertOnlyRemoved(before, after, new HashSet<int>(drop));
            return result;
        }

        private static List<(TmbEntry Entry, string Path)> WingEvents(TmbLayout layout)
        {
            var found = new List<(TmbEntry, string)>();
            foreach (var entry in layout.Entries)
            {
                if (!TmbTrackBundle.IsEffectEntry(entry.Magic)) continue;
                foreach (var field in entry.Fields)
                    if (field.Kind == TmbFieldKind.String
                        && TmbBinary.TryResolveString(layout, entry, field, out string path, out _) && IsWingPath(path))
                        found.Add((entry, path));
            }
            return found;
        }

        private static TmbField PathField(TmbEntry entry) => entry.Fields.First(f => f.Kind == TmbFieldKind.String);

        private static short[] ItemIds(TmbLayout layout, TmbEntry track) =>
            TmbBinary.ResolveInt16List(layout, track, track.Fields[0]);

        /// <summary>Every surviving entry has its old bytes and data; only ids, offsets and list lengths may move.</summary>
        private static void AssertOnlyRemoved(TmbLayout before, TmbLayout after, HashSet<int> dropped)
        {
            var kept = before.Entries.Where(e => !dropped.Contains(e.Offset)).ToList();
            bool same = kept.Count == after.Entries.Count;
            var oldAt = Positions(kept);
            var newAt = Positions(after.Entries);
            var gone = new HashSet<short>(before.Entries.Where(e => dropped.Contains(e.Offset)).Select(e => e.Id));

            for (int i = 0; same && i < kept.Count; i++)
            {
                var (a, b) = (kept[i], after.Entries[i]);
                same = a.Magic == b.Magic && a.Size == b.Size && Masked(before, a).AsSpan().SequenceEqual(Masked(after, b));
                foreach (var field in a.Fields)
                {
                    if (!same) break;
                    same = field.Kind switch
                    {
                        TmbFieldKind.String => RawString(before, a, field).SequenceEqual(RawString(after, b, field)),
                        TmbFieldKind.Float32List => TmbBinary.ResolveFloat32List(before, a, field)
                            .SequenceEqual(TmbBinary.ResolveFloat32List(after, b, field)),
                        _ => TmbBinary.ResolveInt16List(before, a, field).Where(id => !gone.Contains(id)).Select(id => At(oldAt, id))
                            .SequenceEqual(TmbBinary.ResolveInt16List(after, b, field).Select(id => At(newAt, id))),
                    };
                }
            }

            if (!same)
                throw new TmbFormatException("Removing the old wing event would change something else in this timeline. " +
                    "It was not rewritten.");
        }

        private static Dictionary<short, int> Positions(IReadOnlyList<TmbEntry> entries)
        {
            var at = new Dictionary<short, int>();
            for (int i = 0; i < entries.Count; i++)
                if (TmbBinary.CarriesId(entries[i].Magic)) at[entries[i].Id] = i;
            return at;
        }

        private static int At(Dictionary<short, int> positions, short id) => positions.TryGetValue(id, out int i) ? i : -1;

        /// <summary>The entry's bytes with everything a rebuild rewrites set to zero.</summary>
        private static byte[] Masked(TmbLayout layout, TmbEntry entry)
        {
            byte[] bytes = layout.Bytes.AsSpan(entry.Offset, entry.Size).ToArray();
            if (TmbBinary.CarriesId(entry.Magic)) bytes.AsSpan(TmbBinary.EntryHeaderBytes, 2).Clear();
            foreach (var field in entry.Fields)
            {
                bytes.AsSpan(TmbBinary.EntryHeaderBytes + field.BodyOffset, 4).Clear();
                if (field.Kind == TmbFieldKind.Int16List)
                    bytes.AsSpan(TmbBinary.EntryHeaderBytes + field.CountBodyOffset, 4).Clear();
            }
            return bytes;
        }

        /// <summary>Undecoded, because the ASCII reader turns every other byte into the same '?'.</summary>
        private static byte[] RawString(TmbLayout layout, TmbEntry entry, TmbField field)
        {
            int at = TmbBinary.Target(layout, entry, field);
            int end = Array.IndexOf(layout.Bytes, (byte)0, at);
            return layout.Bytes[at..end];
        }
    }
}
