using Microsoft.UI.Xaml.Media;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor
{
    // The playing song's waveform behind the seek bar, from the envelope file the stats pass writes.
    public sealed partial class MainWindow
    {
        private readonly WaveformDisplayState _waveformState = new();
        private double _waveformBarSeconds = -1;
        private long _waveformWarnedGeneration = -1;

        private void StartWaveformFor(string scdPath)
        {
            _waveformState.Start(scdPath, DateTime.UtcNow);
            _waveformBarSeconds = -1;
            ClearWaveformShapes();
        }

        private void ClearWaveform()
        {
            _waveformState.Clear();
            ClearWaveformShapes();
        }

        private void ClearWaveformShapes()
        {
            WaveformPeakShape.Points = new PointCollection();
            WaveformRmsShape.Points = new PointCollection();
        }

        // While the song has no envelope, looks for its file every few seconds, off the UI thread.
        private void TickWaveform()
        {
            if (!_waveformState.TryBeginCheck(DateTime.UtcNow, out long gen, out string path)) return;
            _ = Task.Run(() =>
            {
                WaveformEnvelope? env = null;
                try { env = WaveformStore.Default.TryLoad(path); }
                catch (Exception ex)
                {
                    if (System.Threading.Interlocked.Exchange(ref _waveformWarnedGeneration, gen) != gen)
                        Logger.LogWarn("Waveform not loaded for {File}: {Error}", Path.GetFileName(path), ex.GetType().Name);
                }
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_waveformState.Complete(gen, env, DateTime.UtcNow)) RedrawWaveform();
                });
            });
        }

        private void RedrawWaveform()
        {
            var bar = Player.IsPlaying ? Player.GetDuration().TotalSeconds : 0;
            _waveformBarSeconds = bar;
            var env = _waveformState.Envelope;
            double width = SeekWaveform.ActualWidth, height = SeekWaveform.ActualHeight;
            if (env == null || width < 1 || height < 1 || bar <= 0)
            {
                ClearWaveformShapes();
                return;
            }
            int columns = (int)width;
            var cols = WaveformGeometry.Columns(env, bar, columns);
            WaveformPeakShape.Points = ToPoints(WaveformGeometry.Outline(cols, false, columns, width, height));
            WaveformRmsShape.Points = ToPoints(WaveformGeometry.Outline(cols, true, columns, width, height));
        }

        private static PointCollection ToPoints(System.Collections.Generic.List<(double X, double Y)> outline)
        {
            var pc = new PointCollection();
            foreach (var (x, y) in outline) pc.Add(new Windows.Foundation.Point(x, y));
            return pc;
        }
    }
}
