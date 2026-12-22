using Pickles_Playlist_Editor.Tools;
using System;

namespace Pickles_Playlist_Editor
{
    /// <summary>The now-playing waveform: which song, its envelope, and when to look for its file again.</summary>
    internal sealed class WaveformDisplayState
    {
        internal static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(5);

        public long Generation { get; private set; }
        public string? Path { get; private set; }
        public WaveformEnvelope? Envelope { get; private set; }
        public bool InFlight { get; private set; }
        public DateTime NextCheckUtc { get; private set; }
        /// <summary>The current song's file has been looked for at least once.</summary>
        public bool Checked { get; private set; }

        /// <summary>Strip or slider: the strip with an envelope; while the new song's first look is pending, whatever showed last (no height jump).</summary>
        internal static bool ShowStrip(bool shownLast, bool hasEnvelope, bool checkedOnce) => hasEnvelope || (shownLast && !checkedOnce);

        public long Start(string path, DateTime now)
        {
            Generation++;
            Path = path;
            Envelope = null;
            InFlight = false; // a load still running for the previous song is dropped on completion
            Checked = false;
            NextCheckUtc = now;
            return Generation;
        }

        public void Clear()
        {
            Generation++;
            Path = null;
            Envelope = null;
            InFlight = false;
            Checked = false;
        }

        public bool TryBeginCheck(DateTime now, out long gen, out string path)
        {
            gen = Generation;
            path = Path ?? "";
            if (Path == null || Envelope != null || InFlight || now < NextCheckUtc) return false;
            InFlight = true;
            return true;
        }

        /// <returns>True when the envelope changed (redraw).</returns>
        public bool Complete(long gen, WaveformEnvelope? env, DateTime now)
        {
            if (gen != Generation) return false;
            InFlight = false;
            Checked = true;
            if (env == null)
            {
                NextCheckUtc = now + RecheckInterval;
                return false;
            }
            Envelope = env;
            return true;
        }
    }
}
