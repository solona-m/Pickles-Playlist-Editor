using Microsoft.ML.OnnxRuntime;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>Process-wide ONNX Runtime setup shared by the models: telemetry off before any session exists.</summary>
    internal static class OrtSetup
    {
        private static readonly object s_lock = new();
        private static bool s_telemetryOff;

        public static void EnsureTelemetryOff()
        {
            lock (s_lock)
            {
                if (s_telemetryOff) return;
                OrtEnv.Instance().DisableTelemetryEvents();
                s_telemetryOff = true;
            }
        }
    }
}
