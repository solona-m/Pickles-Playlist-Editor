using NAudio.Wave;
using System;
using System.Threading;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>The sound device behind <see cref="PlaybackEngine"/>, swappable for a fake in tests.</summary>
    internal interface IAudioOutput : IDisposable
    {
        void Init(ISampleProvider source);
        void Play();
        /// <summary>Starts again a device that stopped by itself and whose Stopped has been handled.</summary>
        void Restart();
        void Pause();
        void Stop();
        /// <summary>Raised once per playback: the source drained, Stop was called, or the device failed (non-null).</summary>
        event Action<Exception?> Stopped;
    }

    internal sealed class WaveOutAudioOutput : IAudioOutput
    {
        private readonly WaveOut _out; // event-callback device (NAudio 2's WaveOutEvent)
        public event Action<Exception?>? Stopped;

        public WaveOutAudioOutput()
        {
            // WaveOut posts PlaybackStopped to the context it was built on; with none it raises
            // it on its own playback thread, which is what PlaybackEngine's locking expects.
            var saved = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            // 2 x 100 ms = the 200 ms DesiredLatency NAudio 2 used.
            try { _out = new WaveOut { NumberOfBuffers = 2, BufferMilliseconds = 100 }; }
            finally { SynchronizationContext.SetSynchronizationContext(saved); }
            _out.PlaybackStopped += (_, e) => Stopped?.Invoke(e.Exception);
        }

        private IWaveProvider? _provider;
        private bool _started;

        public void Init(ISampleProvider source)
        {
            _provider = source.ToWaveProvider16();
            _out.Init(_provider);
        }

        public void Play()
        {
            // PlaybackEngine plays an output once, then calls Play only to resume from a pause. A device that is
            // Stopped by then stopped by itself between the pause and the resume, and its Stopped is still on its
            // way (once handled, the engine calls Restart instead): it finds the engine playing and ends the song.
            // Restarting here would make NAudio 3.4 wait for that playback thread, which is waiting for the
            // engine's lock this call runs under. Left open: the thread can still set Stopped in the few
            // instructions between this check and WaveOut.Play's own.
            if (_started && _out.PlaybackState == PlaybackState.Stopped) return;
            _started = true;
            _out.Play();
        }

        // Re-opens the device first: a pause that reached WinMM just before the playback thread stopped leaves the
        // handle paused (waveOutPause, never restarted), and buffers written to it would never play. Init waits
        // for the old playback thread, which has already handled its Stopped and holds no lock.
        public void Restart()
        {
            _out.Init(_provider ?? throw new InvalidOperationException("Must call Init first"));
            _out.Play();
        }
        public void Pause() => _out.Pause();
        public void Stop() => _out.Stop();
        public void Dispose() => _out.Dispose();
    }
}
