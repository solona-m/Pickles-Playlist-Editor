using Pickles_Playlist_Editor.Tools;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>Separates a span of a source into a <see cref="StemFile"/>.</summary>
    internal interface IStemSeparator : IDisposable
    {
        /// <summary>Model runs needed for a span of <paramref name="frames"/> plan-rate frames.</summary>
        int Segments(long frames, int planRate);

        void Separate(string sourcePath, int planRate, long from, long to, string outFile, Action<int> segmentDone, CancellationToken ct);
    }

    /// <summary>Time left from the segments done so far; null until the first one.</summary>
    internal static class StemEta
    {
        public static TimeSpan? Remaining(int done, int total, TimeSpan elapsed) =>
            done <= 0 ? null : TimeSpan.FromTicks(elapsed.Ticks / done * Math.Max(0, total - done));
    }

    /// <summary>Separating progress: transition <c>Index</c> of <c>Count</c>, segments done of total, time left.</summary>
    internal readonly record struct StemProgress(int Index, int Count, int Done, int Total, TimeSpan? Eta);

    /// <summary>The Separating phase's result: stems per transition index, or why there are none (or fewer).</summary>
    internal sealed record StemPhaseResult(IReadOnlyDictionary<int, TransitionStems> Stems, StemsFallback Fallback, bool Entered);

    /// <summary>
    /// The Separating phase of a blend. Checks, in order: the resolver's answer, temp disk, available memory, model load.
    /// Each falls back to standard transitions everywhere. If transition k fails, it and every later one fall back.
    /// Runs on the job thread at below-normal priority; one model, one run at a time.
    /// </summary>
    internal static class StemPhase
    {
        internal const double DiskMargin = 1.1;

        public static StemPhaseResult Run(BlendPlan plan, IReadOnlyList<string> sources, string jobDir, StemsRequest request,
            Func<string, IStemSeparator> separatorFactory, Func<long> availPhysBytes, Func<string, long> freeBytes,
            Action<StemProgress> progress, CancellationToken ct)
        {
            var none = new Dictionary<int, TransitionStems>();
            var work = new List<(int Index, TransitionPlan T, long AFrom, long ATo, long BFrom, long BTo)>();
            for (int j = 0; j < plan.Transitions.Count; j++)
            {
                var t = plan.Transitions[j];
                if (t.Mode != TransitionMode.BeatMatched) continue;
                var (af, at, bf, bt) = StemRegions.For(t, plan.SampleRate, new StemWeights(t));
                work.Add((j, t, af, at, bf, bt));
            }
            if (work.Count == 0) return new StemPhaseResult(none, StemsFallback.None, false);
            if (request.Fallback != StemsFallback.None || request.ModelPath == null)
                return new StemPhaseResult(none, request.Fallback == StemsFallback.None ? StemsFallback.DownloadFailed : request.Fallback, false);

            long frames = work.Sum(w => (w.ATo - w.AFrom) + (w.BTo - w.BFrom));
            long free = freeBytes(jobDir);
            if (free >= 0 && free < (long)(frames * StemFile.BytesPerFrame * DiskMargin))
                return Fallback(StemsFallback.LowDiskTemp, $"{free / (1024 * 1024)} MB free");
            long avail = availPhysBytes();
            if (avail >= 0 && avail < StemThreading.MinAvailableBytes)
                return Fallback(StemsFallback.LowMemory, $"{avail / (1024 * 1024)} MB available");

            using var priority = ThreadPriorityScope.BelowNormal();
            IStemSeparator separator;
            try { separator = separatorFactory(request.ModelPath); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return Fallback(StemsFallback.ModelLoadFailed, ex.Message); }

            var stems = new Dictionary<int, TransitionStems>();
            using (separator)
            {
                int total = work.Sum(w => (w.ATo > w.AFrom ? separator.Segments(w.ATo - w.AFrom, plan.SampleRate) : 0)
                    + (w.BTo > w.BFrom ? separator.Segments(w.BTo - w.BFrom, plan.SampleRate) : 0));
                int done = 0;
                var clock = Stopwatch.StartNew();
                for (int k = 0; k < work.Count; k++)
                {
                    var w = work[k];
                    progress(new StemProgress(k, work.Count, done, total, StemEta.Remaining(done, total, clock.Elapsed)));
                    void Step(int n)
                    {
                        done += n;
                        progress(new StemProgress(k, work.Count, Math.Min(done, total), total, StemEta.Remaining(done, total, clock.Elapsed)));
                    }
                    try
                    {
                        string? a = null, b = null;
                        if (w.ATo > w.AFrom)
                        {
                            a = Path.Combine(jobDir, $"stems-{w.Index:00}-a.f32");
                            separator.Separate(sources[w.T.From], plan.SampleRate, w.AFrom, w.ATo, a, Step, ct);
                        }
                        if (w.BTo > w.BFrom)
                        {
                            b = Path.Combine(jobDir, $"stems-{w.Index:00}-b.f32");
                            separator.Separate(sources[w.T.To], plan.SampleRate, w.BFrom, w.BTo, b, Step, ct);
                        }
                        stems[w.Index] = new TransitionStems(a, w.AFrom, w.ATo, b, w.BFrom, w.BTo);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        Logger.LogWarn("Blend: stem separation failed on transition {Index}, standard transitions from there: {Error}", w.Index, ex.Message);
                        foreach (var f in Directory.EnumerateFiles(jobDir, "stems-*.f32"))
                            if (!stems.Values.Any(s => s.AFile == f || s.BFile == f)) TryDelete(f);
                        return new StemPhaseResult(stems, StemsFallback.SeparationFailed, true);
                    }
                }
                progress(new StemProgress(work.Count - 1, work.Count, total, total, TimeSpan.Zero));
            }
            return new StemPhaseResult(stems, StemsFallback.None, true);

            StemPhaseResult Fallback(StemsFallback reason, string detail)
            {
                Logger.LogInfo("Blend: standard transitions ({Reason}): {Detail}", reason, detail);
                return new StemPhaseResult(none, reason, false);
            }
        }

        /// <summary>The real separator: HTDemucs on ONNX Runtime with the thread rule.</summary>
        public static IStemSeparator OpenHtDemucs(string modelPath)
        {
            var model = HtDemucsModel.Load(modelPath, StemThreading.IntraOp(StemThreading.PhysicalCores()));
            return new HtDemucsSeparator(model, model);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch { }
        }
    }
}
