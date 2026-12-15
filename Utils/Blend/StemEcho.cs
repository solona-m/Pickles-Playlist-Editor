using System;
using System.Collections.Generic;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>
    /// Echo out: the stem's last beat before the cut repeats <see cref="Repeats"/> times, one per beat, each
    /// <see cref="Feedback"/> times the last (the first at <see cref="Wet"/>). Each repeat is ramped at its edges.
    /// </summary>
    internal static class StemEcho
    {
        public const int DelayBeats = 1, Repeats = 4;
        public const float Wet = 0.6f, Feedback = 0.5f;

        /// <summary>
        /// The tail as stereo from the cut. Repeat k plays the send cut or zero-padded to its span, at
        /// <see cref="Wet"/>·<see cref="Feedback"/>^k, with quarter-sine edges of 1/64 beat.
        /// </summary>
        public static float[] Tail(ReadOnlySpan<float> sendStereo, IReadOnlyList<(long Start, int Frames)> spans)
        {
            int d = sendStereo.Length / 2;
            if (d == 0 || spans.Count == 0) return Array.Empty<float>();
            var tail = new float[(spans[^1].Start + spans[^1].Frames) * 2];
            float g = Wet;
            for (int k = 0; k < spans.Count; k++, g *= Feedback)
            {
                var (at, len) = spans[k];
                int play = Math.Min(len, d);
                int r = Math.Min(Math.Max(1, Math.Min(d, len) / StemWeights.CutRampDivisor), Math.Max(1, play / 2));
                for (int f = 0; f < play; f++)
                {
                    float e = f < r ? (float)Math.Sin(Math.PI / 2 * f / r) : f >= play - r ? (float)Math.Cos(Math.PI / 2 * (f - (play - r) + 1) / r) : 1f;
                    tail[(at + f) * 2] += sendStereo[f * 2] * g * e;
                    tail[(at + f) * 2 + 1] += sendStereo[f * 2 + 1] * g * e;
                }
            }
            return tail;
        }

        /// <summary>Each repeat's (start from the cut, frames): the transition's beats while inside it, then <paramref name="sendFrames"/> apart.</summary>
        public static IReadOnlyList<(long Start, int Frames)> RepeatSpans(IReadOnlyList<long> beatOutOffsets, int cutBeat, long sendFrames)
        {
            int n = beatOutOffsets.Count - 1;
            var spans = new (long, int)[Repeats];
            for (int k = 0; k < Repeats; k++)
            {
                int beat = cutBeat + k * DelayBeats;
                spans[k] = beat < n
                    ? (beatOutOffsets[beat] - beatOutOffsets[cutBeat], (int)(beatOutOffsets[beat + 1] - beatOutOffsets[beat]))
                    : (beatOutOffsets[n] - beatOutOffsets[cutBeat] + (beat - n) * sendFrames, (int)sendFrames);
            }
            return spans;
        }

        /// <summary>One stem of an 8-channel [full, drums, bass, vocals] frame as stereo; Other is full less the three.</summary>
        public static void Send(ReadOnlySpan<float> buf8, int frame, Stem stem, float gain, Span<float> lr)
        {
            float k = 1f / PercussiveSource.PScale;
            for (int c = 0; c < 2; c++)
            {
                int i = frame * 8 + c;
                lr[c] = gain * stem switch
                {
                    Stem.Drums => buf8[i + 2] * k,
                    Stem.Bass => buf8[i + 4] * k,
                    Stem.Vocals => buf8[i + 6] * k,
                    _ => buf8[i] - (buf8[i + 2] + buf8[i + 4] + buf8[i + 6]) * k,
                };
            }
        }
    }
}
