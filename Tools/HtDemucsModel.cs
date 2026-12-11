using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Pickles_Playlist_Editor.Utils.Blend;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>
    /// HTDemucs on ONNX Runtime (devtools/aiscan/export_htdemucs.py): one 7.8 s stereo segment and its spectrogram in,
    /// the four sources' time and spectrogram branches out (drums, bass, other, vocals). One run at a time.
    /// </summary>
    internal sealed class HtDemucsModel : IHtDemucsCore, IDisposable
    {
        internal const int Segment = 343980, SpecFrames = 336, Sources = 4;
        internal const string MixName = "mix", SpecName = "spec", TimeName = "time", SpecOutName = "spec_out";

        private readonly InferenceSession _session;
        private readonly object _runLock = new();

        private HtDemucsModel(InferenceSession session) => _session = session;

        public static HtDemucsModel Load(string onnxPath, int intraOp)
        {
            OrtSetup.EnsureTelemetryOff();
            using var options = new SessionOptions
            {
                IntraOpNumThreads = intraOp,
                InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                EnableCpuMemArena = false,  // halves the peak (about 2.3 GB instead of 4.8 GB per run)
                EnableMemoryPattern = false,
            };
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            var session = new InferenceSession(onnxPath, options);
            try
            {
                string? error = ValidateSignature(
                    session.InputMetadata.ToDictionary(kv => kv.Key, kv => (kv.Value.ElementDataType, kv.Value.Dimensions)),
                    session.OutputMetadata.ToDictionary(kv => kv.Key, kv => (kv.Value.ElementDataType, kv.Value.Dimensions)));
                if (error != null) throw new InvalidOperationException("Unexpected stems model: " + error);
                return new HtDemucsModel(session);
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        internal static readonly (string Name, int[] Dims)[] Inputs =
            [(MixName, [1, 2, Segment]), (SpecName, [1, 4, DemucsSpectrogram.Bins, SpecFrames])];
        internal static readonly (string Name, int[] Dims)[] Outputs =
            [(TimeName, [1, Sources, 2, Segment]), (SpecOutName, [1, Sources, 4, DemucsSpectrogram.Bins, SpecFrames])];

        /// <summary>Null when the inputs and outputs are float32 with the export script's names and shapes.</summary>
        internal static string? ValidateSignature(IReadOnlyDictionary<string, (TensorElementType Type, int[] Dims)> inputs,
            IReadOnlyDictionary<string, (TensorElementType Type, int[] Dims)> outputs)
        {
            foreach (var (set, want) in new[] { (inputs, Inputs), (outputs, Outputs) })
                foreach (var (name, dims) in want)
                {
                    if (!set.TryGetValue(name, out var got)) return $"no '{name}'";
                    if (got.Type != TensorElementType.Float) return $"'{name}' is {got.Type}, not float";
                    if (!got.Dims.SequenceEqual(dims)) return $"'{name}' is [{string.Join(", ", got.Dims)}], not [{string.Join(", ", dims)}]";
                }
            return null;
        }

        public (float[] Time, float[] Spec) Run(float[] mix, float[] spec, CancellationToken ct)
        {
            lock (_runLock)
            {
                ct.ThrowIfCancellationRequested();
                using var runOptions = new RunOptions();
                using var reg = ct.Register(() => runOptions.Terminate = true);
                using var m = OrtValue.CreateTensorValueFromMemory(mix, new long[] { 1, 2, Segment });
                using var s = OrtValue.CreateTensorValueFromMemory(spec, new long[] { 1, 4, DemucsSpectrogram.Bins, SpecFrames });
                IDisposableReadOnlyCollection<OrtValue> results;
                try { results = _session.Run(runOptions, new[] { MixName, SpecName }, new[] { m, s }, new[] { TimeName, SpecOutName }); }
                catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                using (results)
                    return (results[0].GetTensorDataAsSpan<float>().ToArray(), results[1].GetTensorDataAsSpan<float>().ToArray());
            }
        }

        public void Dispose() => _session.Dispose();
    }
}
