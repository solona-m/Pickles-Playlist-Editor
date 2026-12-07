using NAudio.Vorbis;
using System;
using System.IO;
using System.Threading;

namespace Pickles_Playlist_Editor.Tools
{
    /// <summary>Decodes a song's body from an .ogg and measures it. Holds no cache, so tests can run it freely.</summary>
    internal static class EnergyOggAnalysis
    {
        private const int BlockFrames = 4096;

        /// <returns>The features, or null when the body is silent.</returns>
        /// <exception cref="InvalidDataException">No audio could be decoded from the window.</exception>
        public static EnergyFeatures? Analyze(string oggPath, CancellationToken ct)
        {
            using var reader = new VorbisWaveReader(oggPath);
            int channels = reader.WaveFormat.Channels, rate = reader.WaveFormat.SampleRate;
            var (start, end) = EnergyBody.Window(reader.TotalTime);
            long startFrame = (long)(start.TotalSeconds * rate), endFrame = (long)(end.TotalSeconds * rate);
            if (endFrame <= startFrame) throw new InvalidDataException("no audio decoded");

            var buffer = new float[BlockFrames * channels];
            long position = 0;
            if (startFrame > 0)
            {
                try { reader.CurrentTime = start; position = startFrame; }
                catch { position = 0; } // seek failed: decode and discard up to the body
            }

            var analyzer = new EnergyAnalyzer(channels, rate);
            while (position < endFrame)
            {
                ct.ThrowIfCancellationRequested();
                int read = reader.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                long frames = read / channels;
                long from = Math.Max(0, startFrame - position), to = Math.Min(frames, endFrame - position);
                if (to > from) analyzer.Add(buffer.AsSpan((int)(from * channels), (int)((to - from) * channels)));
                position += frames;
            }
            if (analyzer.Frames == 0) throw new InvalidDataException("no audio decoded");
            return analyzer.Finish();
        }
    }
}
