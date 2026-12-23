using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>A rendered mix in its job folder. Dispose deletes the folder.</summary>
    internal sealed class BlendRender : IDisposable
    {
        public BlendRender(string jobDir, string wav, IReadOnlyList<(string From, string To, TransitionPlan T)> transitions,
            IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> skipped, BlendPlan plan,
            IReadOnlySet<int>? stemTransitions = null, StemsFallback stemsFallback = StemsFallback.None, bool stemsFallbackSilent = false)
        {
            JobDir = jobDir; Wav = wav; Transitions = transitions; Skipped = skipped; Plan = plan;
            StemTransitions = stemTransitions ?? new HashSet<int>();
            StemsFallback = stemsFallback;
            StemsFallbackSilent = stemsFallbackSilent;
        }

        public string JobDir { get; }
        public string Wav { get; }
        public IReadOnlyList<(string From, string To, TransitionPlan T)> Transitions { get; }
        public IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> Skipped { get; }
        public BlendPlan Plan { get; }

        /// <summary>Songs with a long silence inside, of which only the longest part was used.</summary>
        public IReadOnlyList<string> Shortened { get; init; } = Array.Empty<string>();

        /// <summary>Indexes of the transitions rendered with AI stems.</summary>
        public IReadOnlySet<int> StemTransitions { get; }

        /// <summary>Why some or all beat-matched transitions used standard transitions; None if AI stems weren't asked for.</summary>
        public StemsFallback StemsFallback { get; }

        /// <summary>The summary leaves the fallback reason out (already reported this session).</summary>
        public bool StemsFallbackSilent { get; }

        public void Dispose() => BlendJob.DeleteDir(JobDir);
    }

    /// <summary>Prepare → Analyse → Plan → Render. Reads the mod only to copy sources; writes nothing there.</summary>
    internal static class BlendJob
    {
        public const string PlaylistName = "Blends";
        internal const double WavBytesPerSourceByte = 8, SpaceMargin = 1.3;

        /// <summary>The key of a song pair's stem choices; compare with <see cref="PairKeyComparer"/>.</summary>
        internal static (string From, string To) PairKey(BlendSource from, BlendSource to) => (ModPath.Key(from.ScdRel), ModPath.Key(to.ScdRel));

        internal sealed class PairKeyComparer : IEqualityComparer<(string From, string To)>
        {
            public static readonly PairKeyComparer Instance = new();

            public bool Equals((string From, string To) x, (string From, string To) y) =>
                StringComparer.OrdinalIgnoreCase.Equals(x.From, y.From) && StringComparer.OrdinalIgnoreCase.Equals(x.To, y.To);

            public int GetHashCode((string From, string To) k) =>
                HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.From ?? ""), StringComparer.OrdinalIgnoreCase.GetHashCode(k.To ?? ""));
        }

        private static Dictionary<(string From, string To), Handover>? Normalized(IReadOnlyDictionary<(string From, string To), Handover>? handovers)
        {
            if (handovers == null || handovers.Count == 0) return null;
            var byPair = new Dictionary<(string From, string To), Handover>(PairKeyComparer.Instance);
            foreach (var kv in handovers) byPair[(ModPath.Key(kv.Key.From), ModPath.Key(kv.Key.To))] = kv.Value;
            return byPair;
        }

        /// <summary>One handover per analysed pair (a skipped song's neighbours meet on the defaults).</summary>
        internal static IReadOnlyList<Handover> PairChoices(IReadOnlyList<BlendSource> analysed, IReadOnlyDictionary<(string From, string To), Handover>? handovers)
        {
            var byPair = Normalized(handovers);
            var list = new List<Handover>();
            for (int i = 0; i + 1 < analysed.Count; i++)
                list.Add(byPair != null && byPair.TryGetValue(PairKey(analysed[i], analysed[i + 1]), out var h) ? h : default);
            return list;
        }

        /// <summary>Puts each pair's stem moves on its transition.</summary>
        internal static BlendPlan ApplyMoves(BlendPlan plan, IReadOnlyList<Handover> choices)
        {
            if (choices.All(c => c.Moves.IsAuto)) return plan;
            return plan with { Transitions = plan.Transitions.Select(t => t.From < choices.Count ? t with { Moves = choices[t.From].Moves } : t).ToList() };
        }

        /// <summary>One Auto context per analysed pair, from the songs' cached BPM and key.</summary>
        internal static IReadOnlyList<AutoContext> AutoContexts(IReadOnlyList<(BlendSource Src, int? Bpm, string? Camelot)> songs, BlendOptions o)
        {
            var list = new List<AutoContext>();
            for (int i = 0; i + 1 < songs.Count; i++)
                list.Add(StemAuto.For(songs[i].Src, songs[i + 1].Src, (songs[i].Bpm, songs[i].Camelot), (songs[i + 1].Bpm, songs[i + 1].Camelot), o));
            return list;
        }

        /// <summary>Stamps Auto's picks on beat-matched transitions; the others never render stems.</summary>
        internal static BlendPlan ApplyAuto(BlendPlan plan, IReadOnlyList<AutoContext> autos)
            => plan with { Transitions = plan.Transitions.Select(t => t.Mode == TransitionMode.BeatMatched && t.From < autos.Count
                ? t with { AutoMoves = StemAuto.Pick(autos[t.From]) } : t).ToList() };

        /// <summary>A song's analysis window: the longest transition that may touch it.</summary>
        internal static int AnalysisBars(BlendSource s, int paneBars, IReadOnlyDictionary<(string From, string To), Handover>? handovers)
        {
            int bars = paneBars;
            if (handovers == null) return bars;
            string key = ModPath.Key(s.ScdRel);
            foreach (var kv in handovers)
                if (kv.Value.Bars is int b && (StringComparer.OrdinalIgnoreCase.Equals(ModPath.Key(kv.Key.From), key) || StringComparer.OrdinalIgnoreCase.Equals(ModPath.Key(kv.Key.To), key)))
                    bars = Math.Max(bars, b);
            return bars;
        }

        /// <summary>
        /// With <c>req.AiStems</c> and a beat-matched transition, <paramref name="resolveStems"/> is called once on this
        /// thread after planning (it may block on the consent and download dialogs); a null or throwing resolver means
        /// DownloadFailed. Anything short of a ready model renders standard transitions.
        /// </summary>
        public static BlendRender Run(BlendRequest req, string modRoot, IProgress<BlendProgress> p, CancellationToken ct,
            Func<string, long>? freeBytes = null, LibraryReadGate? gate = null, Func<CancellationToken, StemsRequest>? resolveStems = null,
            Func<string, IStemSeparator>? separatorFactory = null, Func<long>? availPhysBytes = null)
        {
            gate ??= LibraryReadGate.Shared;
            int total = req.Sources.Count;

            var resolved = new List<(BlendSource Src, string? Full)>();
            foreach (var s in req.Sources) resolved.Add((s, ModPath.ResolveInside(modRoot, s.ScdRel)));
            long sourceBytes = resolved.Sum(r => r.Full != null && File.Exists(r.Full) ? new FileInfo(r.Full).Length : 0);
            long needed = (long)(sourceBytes * WavBytesPerSourceByte * SpaceMargin) + sourceBytes * 4;
            string root = BlendTemp.Root;
            long free = (freeBytes ?? FreeBytes)(root);
            if (free >= 0 && free < needed) throw new BlendNoDiskSpaceException(needed);

            string jobDir = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(jobDir);
            try
            {
                var skipped = new List<(string Name, BlendSkipReason Reason, string Error)>();
                var prepared = new List<(BlendSource Src, string Path, int? Bpm, string? Camelot)>();
                for (int i = 0; i < resolved.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (src, full) = resolved[i];
                    p.Report(new BlendProgress(BlendPhase.Preparing, i, total, i * 10 / Math.Max(1, total), true));
                    if (full == null) { skipped.Add((src.DisplayName, BlendSkipReason.OutsideMod, "")); continue; }
                    try
                    {
                        string path;
                        bool surround;
                        if (!gate.IsFree) p.Report(new BlendProgress(BlendPhase.Preparing, i, total, i * 10 / Math.Max(1, total), true, Waiting: true));
                        gate.Enter(ct, "blend");
                        try { path = ScdOggExtractor.ExtractForDecode(full, Path.Combine(jobDir, $"src-{i:00}"), out surround); }
                        finally { gate.Exit(); }
                        string cacheKey = Path.Combine(modRoot, src.ScdRel);
                        // Older versions measured surround songs from noise, so their cached stats can't be trusted.
                        prepared.Add(surround ? (src, path, null, null)
                            : (src, path, BPMDetector.TryGetCachedBpmAt(cacheKey), Camelot.Code(KeyDetector.TryGetCachedKeyAt(cacheKey))));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { skipped.Add((src.DisplayName, BlendSkipReason.Unreadable, ex.Message)); }
                }
                if (prepared.Count < 2) throw new BlendNotEnoughSongsException(skipped);

                int rate = OutputRate(prepared.Select(x => { try { return AudioSource.NativeRate(x.Path); } catch { return 0; } }));
                var analysed = new List<(BlendSource Src, string Path, TrackAnalysis A, int? Bpm)>();
                for (int i = 0; i < prepared.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var x = prepared[i];
                    p.Report(new BlendProgress(BlendPhase.Analysing, i, prepared.Count, 10 + i * 25 / prepared.Count, true));
                    try
                    {
                        var a = TrackAnalyzer.Analyze(x.Path, x.Src.DisplayName, rate, x.Bpm is > 0 ? x.Bpm : null, x.Camelot, AnalysisBars(x.Src, req.Options.Bars, req.Handovers), ct);
                        analysed.Add((x.Src, x.Path, a, x.Bpm));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { skipped.Add(ex.Message == "no audio" ? (x.Src.DisplayName, BlendSkipReason.Silent, "") : (x.Src.DisplayName, BlendSkipReason.Unreadable, ex.Message)); }
                }
                if (analysed.Count < 2) throw new BlendNotEnoughSongsException(skipped);

                IReadOnlyList<Handover> choices;
                BlendPlan basePlan;
                while (true)
                {
                    choices = PairChoices(analysed.Select(x => x.Src).ToList(), req.Handovers);
                    try
                    {
                        basePlan = BlendPlanner.Plan(analysed.Select(x => x.A).ToList(), req.Options, rate,
                            req.Handovers == null ? null : choices.Select(c => c.Bars).ToList());
                        break;
                    }
                    catch (BlendTrackTooShortException e) when (analysed.Count > 2 && e.Index >= 0 && e.Index < analysed.Count)
                    {
                        // Leave it out and join its neighbours instead of failing the whole mix.
                        skipped.Add((analysed[e.Index].Src.DisplayName, BlendSkipReason.TooShort, ""));
                        TryDelete(analysed[e.Index].Path);
                        analysed.RemoveAt(e.Index);
                    }
                    catch (BlendTrackTooShortException e) when (skipped.Any(s => s.Reason == BlendSkipReason.TooShort))
                    {
                        // Name every short song, not just the last one.
                        skipped.Add((e.Track, BlendSkipReason.TooShort, ""));
                        throw new BlendNotEnoughSongsException(skipped);
                    }
                }
                var plan = ApplyAuto(ApplyMoves(basePlan, choices),
                    AutoContexts(analysed.Select(x => (x.Src, x.Bpm, x.A.CamelotCode)).ToList(), req.Options));
                var paths = analysed.Select(x => x.Path).ToList();
                StemPhaseResult? stems = null;
                bool silent = false;
                if (req.AiStems && plan.Transitions.Any(t => t.Mode == TransitionMode.BeatMatched))
                {
                    var request = Resolve(resolveStems, ct);
                    silent = request.Silent;
                    int lastSep = -1;
                    stems = StemPhase.Run(plan, paths, jobDir, request, separatorFactory ?? StemPhase.OpenHtDemucs,
                        availPhysBytes ?? (() => StemThreading.Memory().Available), freeBytes ?? FreeBytes, sp =>
                        {
                            int overall = 35 + (int)(25L * sp.Done / Math.Max(1, sp.Total));
                            if (overall < lastSep) overall = lastSep;
                            lastSep = overall;
                            p.Report(new BlendProgress(BlendPhase.Separating, sp.Index, sp.Count, Math.Min(overall, 59), true, Eta: sp.Eta));
                        }, ct);
                }
                string wav = Path.Combine(jobDir, "mix.wav");
                int last = -1;
                bool separated = stems?.Entered == true;
                BlendRenderer.Render(plan, paths, wav, pct =>
                {
                    int overall = separated ? 60 + pct / 4 : 35 + pct / 2;
                    if (overall != last) { last = overall; p.Report(new BlendProgress(BlendPhase.Rendering, pct, 100, overall, true)); }
                }, ct, stems?.Stems);
                foreach (var f in Directory.EnumerateFiles(jobDir, "stems-*.f32")) TryDelete(f);

                // Sources are no longer needed; only mix.wav goes on to the import.
                foreach (var x in analysed) TryDelete(x.Path);
                var transitions = plan.Transitions.Select(t => (analysed[t.From].Src.DisplayName, analysed[t.To].Src.DisplayName, t)).ToList();
                var fallback = stems?.Fallback ?? StemsFallback.None;
                return new BlendRender(jobDir, wav, transitions, skipped, plan, stems?.Stems.Keys.ToHashSet(), fallback,
                    silent && fallback != StemsFallback.None && stems?.Entered != true)
                {
                    Shortened = analysed.Where(x => x.A.Shortened).Select(x => x.Src.DisplayName).ToList(),
                };
            }
            catch
            {
                DeleteDir(jobDir);
                throw;
            }
        }

        private static StemsRequest Resolve(Func<CancellationToken, StemsRequest>? resolve, CancellationToken ct)
        {
            if (resolve == null) return new StemsRequest(null, StemsFallback.DownloadFailed);
            try { return resolve(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Logger.LogWarn("Blend: stem separation unavailable: {Error}", ex.Message);
                return new StemsRequest(null, StemsFallback.DownloadFailed);
            }
        }

        /// <summary>The most common source rate; ties go to 44100 when it is among them.</summary>
        internal static int OutputRate(IEnumerable<int> rates)
        {
            var groups = rates.Where(r => r > 0).GroupBy(r => r).Select(g => (Rate: g.Key, Count: g.Count())).ToList();
            if (groups.Count == 0) return 44100;
            int max = groups.Max(g => g.Count);
            var top = groups.Where(g => g.Count == max).Select(g => g.Rate).ToList();
            return top.Contains(44100) ? 44100 : top.Max();
        }

        private static long FreeBytes(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
            catch { return -1; }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch { }
        }

        internal static void DeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) { Logger.LogWarn("Blend: could not delete '{Dir}': {Error}", dir, ex.Message); }
        }
    }
}
