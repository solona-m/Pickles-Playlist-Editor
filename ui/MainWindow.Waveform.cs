using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using System;
using System.IO;
using System.Threading.Tasks;
using Windows.System;

namespace Pickles_Playlist_Editor
{
    // The playing song's waveform in place of the seek bar (as Cue-cumber draws it), from the envelope file the stats pass writes.
    public sealed partial class MainWindow
    {
        private readonly WaveformDisplayState _waveformState = new();
        private double _waveformBarSeconds = -1;
        private long _waveformWarnedGeneration = -1;
        private bool _waveformDragging;
        private double _waveformDragFraction;

        private void InitializeWaveform()
        {
            SeekWaveform.SizeChanged += (_, _) => RedrawWaveform();
            SeekWaveform.PointerPressed += SeekWaveform_PointerPressed;
            SeekWaveform.PointerMoved += SeekWaveform_PointerMoved;
            SeekWaveform.PointerReleased += SeekWaveform_PointerReleased;
            SeekWaveform.PointerCaptureLost += (_, _) => EndWaveformDrag(commit: false);
            SeekWaveformHost.KeyDown += SeekWaveformHost_KeyDown;
        }

        private void StartWaveformFor(string scdPath)
        {
            _waveformState.Start(scdPath, DateTime.UtcNow);
            _waveformBarSeconds = -1;
            ShowWaveform(false);
        }

        private void ClearWaveform()
        {
            _waveformState.Clear();
            ShowWaveform(false);
        }

        // The waveform replaces the slider while there is one to draw; otherwise the plain slider.
        private void ShowWaveform(bool on)
        {
            if (!on) EndWaveformDrag(commit: false);
            SeekWaveformHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            SeekSlider.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            if (on) return;
            foreach (var path in new[] { WaveformRestPeak, WaveformRestRms, WaveformPlayedPeak, WaveformPlayedRms }) path.Data = null;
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
            if (env == null || bar <= 0)
            {
                ShowWaveform(false);
                return;
            }
            ShowWaveform(true);
            double width = SeekWaveform.ActualWidth, height = SeekWaveform.ActualHeight;
            if (width < WaveformGeometry.Pitch || height < 2) return; // laid out on the next SizeChanged
            var cols = WaveformGeometry.Columns(env, bar, WaveformGeometry.ColumnsFor(width));
            WaveformRestPeak.Data = ToGeometry(WaveformGeometry.Bars(cols, false, height));
            WaveformRestRms.Data = ToGeometry(WaveformGeometry.Bars(cols, true, height));
            WaveformPlayedPeak.Data = ToGeometry(WaveformGeometry.Bars(cols, false, height));
            WaveformPlayedRms.Data = ToGeometry(WaveformGeometry.Bars(cols, true, height));
            UpdateWaveformPlayhead();
        }

        // Moves the played colour to the playhead, or to the drag point while seeking.
        private void UpdateWaveformPlayhead()
        {
            if (SeekWaveformHost.Visibility != Visibility.Visible) return;
            double width = SeekWaveform.ActualWidth, height = SeekWaveform.ActualHeight;
            double played = _waveformDragging
                ? width * _waveformDragFraction
                : WaveformGeometry.PlayedWidth(width, Player.GetPosition().TotalSeconds, Player.GetDuration().TotalSeconds);
            WaveformPlayedClip.Rect = new Windows.Foundation.Rect(0, 0, played, Math.Max(0, height));
        }

        private void SeekWaveform_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (!Player.IsPlaying) return;
            SeekWaveformHost.Focus(FocusState.Pointer);
            _waveformDragging = SeekWaveform.CapturePointer(e.Pointer);
            _isSeeking = true;
            DragWaveformTo(e);
            e.Handled = true;
        }

        private void SeekWaveform_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_waveformDragging) return;
            DragWaveformTo(e);
            e.Handled = true;
        }

        private void SeekWaveform_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_waveformDragging) return;
            DragWaveformTo(e);
            EndWaveformDrag(commit: true);
            SeekWaveform.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }

        private void DragWaveformTo(PointerRoutedEventArgs e)
        {
            _waveformDragFraction = WaveformGeometry.FractionAt(e.GetCurrentPoint(SeekWaveform).Position.X, SeekWaveform.ActualWidth);
            ElapsedLabel.Text = FormatTime(Player.GetDuration() * _waveformDragFraction);
            UpdateWaveformPlayhead();
        }

        private void EndWaveformDrag(bool commit)
        {
            if (!_waveformDragging) return;
            _waveformDragging = false;
            _isSeeking = false;
            if (commit && Player.IsPlaying) Player.Seek(Player.GetDuration() * _waveformDragFraction);
            UpdateWaveformPlayhead();
        }

        // Left and right step 5 s, as the slider's arrow keys did.
        private void SeekWaveformHost_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (!Player.IsPlaying || (e.Key != VirtualKey.Left && e.Key != VirtualKey.Right)) return;
            var duration = Player.GetDuration();
            var step = TimeSpan.FromSeconds(e.Key == VirtualKey.Left ? -5 : 5);
            var target = Player.GetPosition() + step;
            Player.Seek(target < TimeSpan.Zero ? TimeSpan.Zero : target > duration ? duration : target);
            e.Handled = true;
        }

        private static GeometryGroup ToGeometry(System.Collections.Generic.List<(double X, double Y, double W, double H)> bars)
        {
            var group = new GeometryGroup();
            foreach (var (x, y, w, h) in bars) group.Children.Add(new RectangleGeometry { Rect = new Windows.Foundation.Rect(x, y, w, h) });
            return group;
        }
    }
}
