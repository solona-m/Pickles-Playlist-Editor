using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>One HTDemucs forward pass on a segment: planar mix [2, Segment] and spectrogram [4, 2048, 336] in.</summary>
    internal interface IHtDemucsCore
    {
        (float[] Time, float[] Spec) Run(float[] mix, float[] spec, CancellationToken ct);
    }

    /// <summary>
    /// Separates a span of a song into drums, bass and vocals the way demucs' apply_model(shifts=0, split=True,
    /// overlap=0.25) does, with the track normalisation over the span (context included) and no mean added back, so
    /// the DC stays in the residual. Reads through <see cref="AudioSource"/> at the plan rate like the renderer, so the
    /// stems line up with what it reads; other rates go to 44.1 kHz and back with a zero-lag resampler.
    /// One chunk is in flight and finished frames leave the accumulation window as soon as no later chunk can touch them.
    /// </summary>
    internal sealed class HtDemucsSeparator : IStemSeparator
    {
        internal const int ModelRate = 44100, Segment = 343980, Stride = Segment * 3 / 4, SpecFrames = 336;
        internal const double ContextSec = 2.0;
        internal static readonly string[] Sources = ["drums", "bass", "other", "vocals"];
        private static readonly int[] s_defaultKept = [0, 1, 3]; // drums, bass, vocals; "other" is the residual
        private readonly int[] _kept;

        private readonly IHtDemucsCore _core;
        private readonly IDisposable? _owned;
        private readonly double _contextSec;
        private static readonly float[] s_weight = BuildWeight();

        internal int PeakBufferedFrames, CoreCalls; // test seams

        public HtDemucsSeparator(IHtDemucsCore core, IDisposable? owned = null, double contextSec = ContextSec, int[]? kept = null)
        {
            _kept = kept ?? s_defaultKept;
            _core = core;
            _owned = owned;
            _contextSec = contextSec;
        }

        public void Dispose() => _owned?.Dispose();

        private static float[] BuildWeight()
        {
            var w = new float[Segment];
            const float max = Segment / 2;
            for (int i = 0; i < Segment; i++) w[i] = (i < Segment / 2 ? i + 1 : Segment - i) / max;
            return w;
        }

        /// <summary>apply_model's chunks over <paramref name="frames"/> model-rate frames: offset, length, padded start.</summary>
        internal static List<(int Offset, int Length, int Start)> ChunkPlan(int frames)
        {
            var rows = new List<(int, int, int)>();
            for (int off = 0; off < frames; off += Stride)
            {
                int len = Math.Min(frames - off, Segment);
                rows.Add((off, len, off - (Segment - len) / 2));
            }
            return rows;
        }

        private static int ModelFrames(long planFrames, int planRate) =>
            planRate == ModelRate ? (int)planFrames : OfflineResampler.OutFrames((int)planFrames, planRate, ModelRate);

        private long Context(int planRate) => (long)Math.Round(_contextSec * planRate);

        public int Segments(long frames, int planRate) => ChunkPlan(ModelFrames(frames + 2 * Context(planRate), planRate)).Count;

        public void Separate(string sourcePath, int planRate, long from, long to, string outFile, Action<int> segmentDone, CancellationToken ct)
        {
            long ctx = Context(planRate), a = from - ctx;
            int n = (int)(to + ctx - a);
            var region = new float[n * 2];
            using (var src = AudioSource.Open(sourcePath, planRate))
            {
                const int block = 4096; // well inside AudioSource's history ring
                for (int off = 0; off < n; off += block)
                {
                    ct.ThrowIfCancellationRequested();
                    int len = Math.Min(block, n - off);
                    src.ReadAt(a + off, region.AsSpan(off * 2, len * 2));
                }
            }
            float[] x = planRate == ModelRate ? region : OfflineResampler.Resample(region, 2, planRate, ModelRate);
            region = null!;
            int frames = x.Length / 2;

            // demucs.api: ref = channel mean; (x − mean)/std with the unbiased std + 1e-8.
            double sum = 0;
            for (int i = 0; i < frames; i++) sum += (x[i * 2] + x[i * 2 + 1]) * 0.5;
            double mean = sum / Math.Max(1, frames), ss = 0;
            for (int i = 0; i < frames; i++) { double d = (x[i * 2] + x[i * 2 + 1]) * 0.5 - mean; ss += d * d; }
            double rawStd = frames > 1 ? Math.Sqrt(ss / (frames - 1)) : 0;
            var plan = ChunkPlan(frames);
            using var writer = new StemFile.Writer(outFile);
            if (rawStd <= 1e-8)
            {
                writer.WriteSilence(to - from);
                segmentDone(plan.Count);
                return;
            }
            double std = rawStd + 1e-8;
            var xl = new float[frames];
            var xr = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                xl[i] = (float)((x[i * 2] - mean) / std);
                xr[i] = (float)((x[i * 2 + 1] - mean) / std);
            }
            x = null!;

            var sink = new Sink(writer, planRate, a, from, to, frames);
            int window = Segment + Stride;
            var acc = new float[6][];
            for (int c = 0; c < 6; c++) acc[c] = new float[window];
            var wsum = new float[window];
            int basePos = 0; // model frame of acc[.][0]

            var mix = new float[2 * Segment];
            var spec = new float[4 * DemucsSpectrogram.Bins * SpecFrames];
            var re = new float[DemucsSpectrogram.Bins * SpecFrames];
            var im = new float[DemucsSpectrogram.Bins * SpecFrames];
            var y = new float[Segment];
            int planeSize = DemucsSpectrogram.Bins * SpecFrames;
            foreach (var (off, len, start) in plan)
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < Segment; i++)
                {
                    int j = start + i;
                    bool inside = j >= 0 && j < frames;
                    mix[i] = inside ? xl[j] : 0f;
                    mix[Segment + i] = inside ? xr[j] : 0f;
                }
                for (int ch = 0; ch < 2; ch++)
                {
                    DemucsSpectrogram.Spec(mix.AsSpan(ch * Segment, Segment), re, im);
                    re.CopyTo(spec, (ch * 2) * planeSize);
                    im.CopyTo(spec, (ch * 2 + 1) * planeSize);
                }
                CoreCalls++;
                var (time, specOut) = _core.Run(mix, spec, ct);
                int delta = Segment - len, skip = delta / 2;
                for (int k = 0; k < _kept.Length; k++)
                {
                    int s = _kept[k];
                    for (int ch = 0; ch < 2; ch++)
                    {
                        int baseSpec = (s * 4 + ch * 2) * planeSize;
                        DemucsSpectrogram.Ispec(specOut.AsSpan(baseSpec, planeSize), specOut.AsSpan(baseSpec + planeSize, planeSize), SpecFrames, y);
                        int tBase = (s * 2 + ch) * Segment;
                        var dst = acc[k * 2 + ch];
                        for (int i = 0; i < len; i++)
                        {
                            float v = y[skip + i] + time[tBase + skip + i];
                            if (!float.IsFinite(v)) throw new InvalidDataException("the stems model returned a non-finite value");
                            dst[off - basePos + i] += s_weight[i] * v;
                        }
                    }
                }
                for (int i = 0; i < len; i++) wsum[off - basePos + i] += s_weight[i];
                PeakBufferedFrames = Math.Max(PeakBufferedFrames, off + len - basePos);
                segmentDone(1);

                // Frames before the next chunk's offset are final.
                int done = Math.Min(off + Stride, frames) - basePos;
                for (int i = 0; i < done; i++)
                {
                    float inv = (float)(std / wsum[i]);
                    sink.Add(acc[0][i] * inv, acc[1][i] * inv, acc[2][i] * inv, acc[3][i] * inv, acc[4][i] * inv, acc[5][i] * inv);
                }
                for (int c = 0; c < 6; c++)
                {
                    Array.Copy(acc[c], done, acc[c], 0, window - done);
                    Array.Clear(acc[c], window - done, done);
                }
                Array.Copy(wsum, done, wsum, 0, window - done);
                Array.Clear(wsum, window - done, done);
                basePos += done;
            }
            sink.Finish();
        }

        // Model-rate stem frames in, plan-rate frames [from, to) out to the file.
        private sealed class Sink(StemFile.Writer writer, int planRate, long regionStart, long from, long to, int modelFrames)
        {
            private readonly float[]? _all = planRate == ModelRate ? null : new float[modelFrames * 6];
            private long _k;
            private readonly float[] _frame = new float[6];

            public void Add(float dl, float dr, float bl, float br, float vl, float vr)
            {
                if (_all != null)
                {
                    long o = _k * 6;
                    _all[o] = dl; _all[o + 1] = dr; _all[o + 2] = bl; _all[o + 3] = br; _all[o + 4] = vl; _all[o + 5] = vr;
                }
                else
                {
                    long f = regionStart + _k;
                    if (f >= from && f < to)
                    {
                        _frame[0] = dl; _frame[1] = dr; _frame[2] = bl; _frame[3] = br; _frame[4] = vl; _frame[5] = vr;
                        writer.Write(_frame);
                    }
                }
                _k++;
            }

            public void Finish()
            {
                if (_all == null) return;
                var back = OfflineResampler.Resample(_all, 6, ModelRate, planRate);
                int got = back.Length / 6;
                for (long f = from; f < to; f++)
                {
                    long k = f - regionStart;
                    if (k >= 0 && k < got) writer.Write(back.AsSpan((int)k * 6, 6));
                    else writer.WriteSilence(1);
                }
            }
        }
    }
}
