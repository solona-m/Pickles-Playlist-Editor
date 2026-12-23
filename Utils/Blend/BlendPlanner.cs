using System;
using System.Collections.Generic;
using System.Linq;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Pure: turns per-track analysis and options into a frame-exact mix timeline.</summary>
    internal static class BlendPlanner
    {
        internal const double MaxTempoDiff = 0.15, FallbackFadeSec = 8, MaxBoostDb = 9, CeilingDb = -1, TargetFloorBelowMedianDb = 6, MinGainDb = -12;
        internal const int MinBars = 4, CappedBars = 8, CutBeats = 2;
        internal const double CutRampSec = 0.008;
        internal const double FitMarginSec = 0.1;
        internal static readonly TimeSpan MaxLength = TimeSpan.FromHours(1);

        private sealed class Pair
        {
            public TransitionMode Mode;
            public TransitionReason Reason;
            public int Bars;
            public bool BarPhase;
            public double M = 1, BpmA, BpmB;
            public double FadeSec = FallbackFadeSec;
        }

        /// <summary><paramref name="pairBars"/>: a handover's own length (null entries use <c>o.Bars</c>); the caps and fit halving still apply.</summary>
        public static BlendPlan Plan(IReadOnlyList<TrackAnalysis> tracks, BlendOptions o, int sampleRate, IReadOnlyList<int?>? pairBars = null)
        {
            if (tracks.Count < 2) throw new ArgumentException("A blend needs at least 2 tracks.");
            double target = TargetLufs(tracks.Select(t => (t.LoudnessLufs, t.SamplePeakDb)).ToList());
            var gains = tracks.Select(t => GainDb(t.LoudnessLufs, t.SamplePeakDb, target)).ToArray();

            var pairs = new Pair[tracks.Count - 1];
            for (int i = 0; i < pairs.Length; i++) pairs[i] = Decide(tracks[i], tracks[i + 1], o, pairBars is { } pb && i < pb.Count ? pb[i] : null);

            // Shorten until every track's head overlap ends before its tail overlap starts.
            // Each pass shortens one pair by one step, so the bound scales with the list.
            for (int guard = 0; guard < 16 * pairs.Length + 16; guard++)
            {
                int bad = FirstMisfit(tracks, pairs, sampleRate);
                if (bad < 0) break;
                int left = bad - 1, right = bad;   // the transitions touching track `bad`
                int pick = PickToShorten(pairs, left, right);
                if (pick < 0) break;
                var p = pairs[pick];
                // Order matters: a Cut must become a fade before the generic halving, or it would be halved as a Cut.
                if (p.Mode == TransitionMode.BeatMatched && p.Bars > MinBars) p.Bars /= 2;
                else if (p.Mode == TransitionMode.BeatMatched)
                {
                    p.Mode = TransitionMode.Cut;
                    p.Reason = TransitionReason.TooShort;
                    p.FadeSec = CutBeats * 60.0 / p.BpmA;
                }
                else if (p.Mode == TransitionMode.Cut)
                {
                    p.Mode = TransitionMode.Crossfade;
                    p.Reason = TransitionReason.TooShort;
                    p.FadeSec = ShortFade(tracks[pick], tracks[pick + 1]);
                    p.BarPhase = false;
                }
                else if (p.Reason != TransitionReason.TooShort || p.FadeSec > 0.5)
                {
                    p.Reason = TransitionReason.TooShort;
                    p.FadeSec = Math.Min(p.FadeSec / 2, ShortFade(tracks[pick], tracks[pick + 1]));
                }
                else break;
            }

            if (FirstMisfit(tracks, pairs, sampleRate) is int misfit and >= 0)
                throw new BlendTrackTooShortException(tracks[misfit].Name, misfit);

            var transitions = new List<TransitionPlan>();
            var spans = new List<TrackSpan>();
            var built = new List<(long AS, long AE, long BS, long BE, long Out, List<long> Offsets, double TFrom, double TTo)>();
            for (int i = 0; i < pairs.Length; i++) built.Add(Cue(tracks[i], tracks[i + 1], pairs[i], sampleRate));

            long outPos = 0;
            for (int j = 0; j < tracks.Count; j++)
            {
                var t = tracks[j];
                long soloStart = j == 0 ? Frames(t.ContentStartSec, sampleRate) : built[j - 1].BE;
                long soloEnd = j == tracks.Count - 1 ? Frames(t.ContentEndSec, sampleRate) : built[j].AS;
                if (soloEnd < soloStart) soloEnd = soloStart;
                spans.Add(new TrackSpan(j, gains[j], soloStart, soloEnd, outPos));
                outPos += soloEnd - soloStart;
                if (j < pairs.Length)
                {
                    var b = built[j];
                    var p = pairs[j];
                    transitions.Add(new TransitionPlan(j, j + 1, p.Mode, p.Reason, p.Mode == TransitionMode.BeatMatched ? p.Bars : 0, p.Mode != TransitionMode.Crossfade && p.BarPhase,
                        outPos, b.Out, b.AS, b.AE, b.BS, b.BE, b.TFrom, b.TTo, p.M, b.Offsets,
                        p.Mode == TransitionMode.BeatMatched && o.BassSwap ? p.Bars * 4 / 2 : null,
                        p.Mode == TransitionMode.BeatMatched && o.DrumsFirst ? p.Bars * 4 / 2 : null));
                    outPos += b.Out;
                }
            }
            var length = TimeSpan.FromSeconds(outPos / (double)sampleRate);
            if (length > MaxLength) throw new BlendTooLongException(length);
            return new BlendPlan(sampleRate, spans, transitions, outPos);
        }

        private static Pair Decide(TrackAnalysis a, TrackAnalysis b, BlendOptions o, int? bars)
        {
            var p = new Pair { Mode = TransitionMode.Crossfade, Bars = bars ?? o.Bars };
            if (!o.BeatMatch) { p.Reason = TransitionReason.BeatMatchOff; return p; }
            if (a.Tail is not { IsConfident: true } ga || b.Head is not { IsConfident: true } gb) { p.Reason = TransitionReason.BeatUnclear; return p; }
            var (m, ratio) = FoldTempo(ga.Bpm, gb.Bpm);
            p.BpmA = ga.Bpm; p.BpmB = gb.Bpm;
            p.BarPhase = ga.DownbeatAmbiguous || gb.DownbeatAmbiguous;
            if (!WithinBeatMatch(ratio))
            {
                p.Mode = TransitionMode.Cut;
                p.Reason = TransitionReason.TempoTooFar;
                p.FadeSec = CutBeats * 60.0 / ga.Bpm;
                return p;
            }
            p.Mode = TransitionMode.BeatMatched;
            p.M = m;
            p.Reason = TransitionReason.Matched;
            bool clash = a.CamelotCode != null && b.CamelotCode != null && !Camelot.Compatible(a.CamelotCode).Contains(b.CamelotCode);
            if (clash) { p.Bars = Math.Min(p.Bars, CappedBars); p.Reason = TransitionReason.KeyClashShortened; }
            if (p.BarPhase)
            {
                p.Bars = Math.Min(p.Bars, CappedBars);
                if (!clash) p.Reason = TransitionReason.BarPhaseUncertain;
            }
            return p;
        }

        private static double ShortFade(TrackAnalysis a, TrackAnalysis b) =>
            Math.Min(FallbackFadeSec, Math.Min((a.ContentEndSec - a.ContentStartSec) / 3, (b.ContentEndSec - b.ContentStartSec) / 3));

        private static int PickToShorten(Pair[] pairs, int left, int right)
        {
            double Len(int i) => i < 0 || i >= pairs.Length ? -1
                : pairs[i].Mode == TransitionMode.BeatMatched ? pairs[i].Bars * 4 * 60.0 / pairs[i].BpmA : pairs[i].FadeSec;
            double l = Len(left), r = Len(right);
            if (l < 0 && r < 0) return -1;
            return l >= r ? left : right;
        }

        /// <summary>Index of the first track whose overlaps collide (or run outside its content), or -1.</summary>
        private static int FirstMisfit(IReadOnlyList<TrackAnalysis> tracks, Pair[] pairs, int rate)
        {
            long margin = Frames(FitMarginSec, rate);
            var cues = pairs.Select((p, i) => Cue(tracks[i], tracks[i + 1], p, rate)).ToList();
            for (int j = 0; j < tracks.Count; j++)
            {
                var t = tracks[j];
                long start = j == 0 ? Frames(t.ContentStartSec, rate) : cues[j - 1].BE + ExtraBeatB(pairs[j - 1], rate);
                long end = j == tracks.Count - 1 ? Frames(t.ContentEndSec, rate) : cues[j].AS - ExtraBeatA(pairs[j], rate);
                // a Cut's de-click ramp may start before the file (read as silence)
                bool inside = (j == 0 || cues[j - 1].BS >= 0 || pairs[j - 1].Mode == TransitionMode.Cut) && (j == tracks.Count - 1 || cues[j].AE <= t.TotalFrames);
                if (!inside || end - start < margin) return j;
            }
            return -1;
        }

        private static long ExtraBeatA(Pair p, int rate) => p.Mode == TransitionMode.BeatMatched ? Frames(60.0 / p.BpmA, rate) : 0;

        private static long ExtraBeatB(Pair p, int rate) => p.Mode == TransitionMode.BeatMatched ? Frames(60.0 / (p.M * p.BpmB), rate) : 0;

        private static (long AS, long AE, long BS, long BE, long Out, List<long> Offsets, double TFrom, double TTo) Cue(
            TrackAnalysis a, TrackAnalysis b, Pair p, int rate)
        {
            if (p.Mode == TransitionMode.BeatMatched)
            {
                var ga = a.Tail!.Value;
                var gb = b.Head!.Value;
                int n = p.Bars * 4;
                long kEnd = LastDownbeatAtOrBefore(ga, Math.Min(a.PhraseEndSec, a.ContentEndSec));
                long kStart = kEnd - n;
                long aStart = Frames(ga.BeatSec(kStart), rate), aEnd = Frames(ga.BeatSec(kEnd), rate);
                long kB = FirstDownbeatAtOrAfter(gb, Math.Max(b.PhraseStartSec, b.ContentStartSec));
                double bEff = p.M * gb.Bpm;
                double bStartSec = gb.BeatSec(kB);
                long bStart = Frames(bStartSec, rate);
                long bEnd = Frames(bStartSec + n * 60.0 / bEff, rate);
                var offsets = GlideOffsets(ga.Bpm, bEff, n, rate);
                return (aStart, aEnd, bStart, bEnd, offsets[^1], offsets, ga.Bpm, bEff);
            }
            if (p.Mode == TransitionMode.Cut)
            {
                var ga = a.Tail!.Value;
                var gb = b.Head!.Value;
                long f = Frames(p.FadeSec, rate), r = Math.Min(Frames(CutRampSec, rate), f);
                long aEnd = Frames(ga.BeatSec(LastDownbeatAtOrBefore(ga, Math.Min(a.PhraseEndSec, a.ContentEndSec))), rate);
                long bDown = Frames(gb.BeatSec(FirstDownbeatAtOrAfter(gb, Math.Max(b.PhraseStartSec, b.ContentStartSec))), rate);
                return (aEnd - f, aEnd, bDown - r, bDown, f, new List<long>(), 0, 0);
            }
            long fade = Frames(p.FadeSec, rate);
            long ae = Frames(Math.Min(a.PhraseEndSec, a.ContentEndSec), rate);
            long bs = Frames(Math.Max(b.PhraseStartSec, b.ContentStartSec), rate);
            return (ae - fade, ae, bs, bs + fade, fade, new List<long>(), 0, 0);
        }

        internal static long LastDownbeatAtOrBefore(BeatGridResult g, double sec)
        {
            long k = (long)Math.Floor((sec - g.FirstBeatSec) * g.Bpm / 60.0 + 1e-9);
            while (Mod4(k - g.DownbeatOffset) != 0) k--;
            return k;
        }

        internal static long FirstDownbeatAtOrAfter(BeatGridResult g, double sec)
        {
            long k = (long)Math.Ceiling((sec - g.FirstBeatSec) * g.Bpm / 60.0 - 1e-9);
            while (Mod4(k - g.DownbeatOffset) != 0) k++;
            return k;
        }

        private static long Mod4(long x) => ((x % 4) + 4) % 4;

        private static long Frames(double sec, int rate) => (long)Math.Round(sec * rate);

        /// <summary>The one beat-match rule (planner, estimate, compatible filter); the tolerance keeps 0.85 and 1.15 inside.</summary>
        internal static bool WithinBeatMatch(double ratio) => Math.Abs(ratio - 1) <= MaxTempoDiff + 1e-9;

        /// <summary>m ∈ {½, 1, 2} bringing B nearest A, and the resulting ratio m·bpmB / bpmA.</summary>
        internal static (double Multiplier, double Ratio) FoldTempo(double bpmA, double bpmB)
        {
            double best = 1, bestDist = double.PositiveInfinity;
            foreach (double m in new[] { 1.0, 0.5, 2.0 })
            {
                double d = Math.Abs(Math.Log(m * bpmB / bpmA));
                if (d < bestDist - 1e-12) { bestDist = d; best = m; }
            }
            return (best, best * bpmB / bpmA);
        }

        /// <summary>Tempo of output beat k of n: linear in beats from A's to B's effective tempo.</summary>
        internal static double GlideTempo(double bpmA, double bpmBEff, int k, int n) => bpmA + (bpmBEff - bpmA) * (k + 0.5) / n;

        internal static double GlideSeconds(double bpmA, double bpmBEff, int beats)
        {
            double s = 0;
            for (int k = 0; k < beats; k++) s += 60.0 / GlideTempo(bpmA, bpmBEff, k, beats);
            return s;
        }

        /// <summary>Output frame of each beat boundary (n+1 values), rounded once from the running sum.</summary>
        internal static List<long> GlideOffsets(double bpmA, double bpmBEff, int n, int rate)
        {
            var list = new List<long>(n + 1) { 0 };
            double acc = 0;
            for (int k = 0; k < n; k++)
            {
                acc += 60.0 / GlideTempo(bpmA, bpmBEff, k, n) * rate;
                list.Add((long)Math.Round(acc));
            }
            return list;
        }

        internal static double BoostCapDb(double samplePeakDb) => Math.Max(0, Math.Min(MaxBoostDb, CeilingDb - samplePeakDb));

        internal static double TargetLufs(IReadOnlyList<(double Lufs, double PeakDb)> songs)
        {
            var valid = songs.Where(s => !double.IsInfinity(s.Lufs) && !double.IsNaN(s.Lufs)).ToList();
            if (valid.Count == 0) return -14;
            double reach = valid.Min(s => s.Lufs + BoostCapDb(s.PeakDb));
            var sorted = valid.Select(s => s.Lufs).OrderBy(x => x).ToList();
            double median = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
            return Math.Max(reach, median - TargetFloorBelowMedianDb);
        }

        internal static double GainDb(double lufs, double peakDb, double target)
        {
            if (double.IsInfinity(lufs) || double.IsNaN(lufs)) return 0;
            return Math.Max(MinGainDb, Math.Min(target - lufs, BoostCapDb(peakDb)));
        }
    }
}
