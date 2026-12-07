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
            IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> skipped, BlendPlan plan)
        {
            JobDir = jobDir; Wav = wav; Transitions = transitions; Skipped = skipped; Plan = plan;
        }

        public string JobDir { get; }
        public string Wav { get; }
        public IReadOnlyList<(string From, string To, TransitionPlan T)> Transitions { get; }
        public IReadOnlyList<(string Name, BlendSkipReason Reason, string Error)> Skipped { get; }
        public BlendPlan Plan { get; }

        public void Dispose() => BlendJob.DeleteDir(JobDir);
    }

    /// <summary>Prepare → Analyse → Plan → Render. Reads the mod only to copy sources; writes nothing there.</summary>
    internal static class BlendJob
    {
        public const string PlaylistName = "Blends";
        internal const double WavBytesPerSourceByte = 8, SpaceMargin = 1.3;

        public static BlendRender Run(BlendRequest req, string modRoot, IProgress<BlendProgress> p, CancellationToken ct,
            Func<string, long>? freeBytes = null, LibraryReadGate? gate = null)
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
                        if (!gate.IsFree) p.Report(new BlendProgress(BlendPhase.Preparing, i, total, i * 10 / Math.Max(1, total), true, Waiting: true));
                        gate.Enter(ct, "blend");
                        try { path = ScdOggExtractor.ExtractForDecode(full, Path.Combine(jobDir, $"src-{i:00}")); }
                        finally { gate.Exit(); }
                        string cacheKey = Path.Combine(modRoot, src.ScdRel);
                        prepared.Add((src, path, BPMDetector.TryGetCachedBpmAt(cacheKey), Camelot.Code(KeyDetector.TryGetCachedKeyAt(cacheKey))));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { skipped.Add((src.DisplayName, BlendSkipReason.Unreadable, ex.Message)); }
                }
                if (prepared.Count < 2) throw new BlendNotEnoughSongsException(skipped);

                int rate = OutputRate(prepared.Select(x => { try { return AudioSource.NativeRate(x.Path); } catch { return 0; } }));
                var analysed = new List<(BlendSource Src, string Path, TrackAnalysis A)>();
                for (int i = 0; i < prepared.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var x = prepared[i];
                    p.Report(new BlendProgress(BlendPhase.Analysing, i, prepared.Count, 10 + i * 25 / prepared.Count, true));
                    try
                    {
                        var a = TrackAnalyzer.Analyze(x.Path, x.Src.DisplayName, rate, x.Bpm is > 0 ? x.Bpm : null, x.Camelot, req.Options.Bars, ct);
                        analysed.Add((x.Src, x.Path, a));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { skipped.Add(ex.Message == "no audio" ? (x.Src.DisplayName, BlendSkipReason.Silent, "") : (x.Src.DisplayName, BlendSkipReason.Unreadable, ex.Message)); }
                }
                if (analysed.Count < 2) throw new BlendNotEnoughSongsException(skipped);

                var plan = BlendPlanner.Plan(analysed.Select(x => x.A).ToList(), req.Options, rate);
                string wav = Path.Combine(jobDir, "mix.wav");
                int last = -1;
                BlendRenderer.Render(plan, analysed.Select(x => x.Path).ToList(), wav, pct =>
                {
                    int overall = 35 + pct / 2;
                    if (overall != last) { last = overall; p.Report(new BlendProgress(BlendPhase.Rendering, pct, 100, overall, true)); }
                }, ct);

                // Sources are no longer needed; only mix.wav goes on to the import.
                foreach (var x in analysed) TryDelete(x.Path);
                var transitions = plan.Transitions.Select(t => (analysed[t.From].Src.DisplayName, analysed[t.To].Src.DisplayName, t)).ToList();
                return new BlendRender(jobDir, wav, transitions, skipped, plan);
            }
            catch
            {
                DeleteDir(jobDir);
                throw;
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
