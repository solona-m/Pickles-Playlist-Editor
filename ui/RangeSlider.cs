using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System;

namespace Pickles_Playlist_Editor
{
    /// <summary>Two-thumb integer slider. Drags commit on release (RangeChanged); RangeChanging follows the pointer.</summary>
    internal sealed partial class RangeSlider : Grid
    {
        private const double ThumbSize = 16, Inset = ThumbSize / 2;

        private readonly int _min, _max;
        private readonly Canvas _canvas = new();
        private readonly Rectangle _track = new() { Height = 4, RadiusX = 2, RadiusY = 2 };
        private readonly Rectangle _range = new() { Height = 4 };
        private readonly ContentControl _lowerThumb, _upperThumb;

        private bool _dragging;
        private ThumbPick _dragThumb;
        private double _pressX;
        private int _dragStartLower, _dragStartUpper;

        internal int Lower { get; private set; }
        internal int Upper { get; private set; }

        internal event Action<int, int>? RangeChanging;
        internal event Action<int, int>? RangeChanged;

        internal RangeSlider(int minimum, int maximum)
        {
            _min = minimum;
            _max = maximum;
            Lower = minimum;
            Upper = maximum;
            Height = 32;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // hit-testable track area
            ManipulationMode = ManipulationModes.TranslateX; // touch drags stay with the thumb inside a scroller

            _track.Fill = Brush("ControlStrongFillColorDefaultBrush");
            _range.Fill = Brush("AccentFillColorDefaultBrush");
            _lowerThumb = MakeThumb();
            _upperThumb = MakeThumb();
            _canvas.Children.Add(_track);
            _canvas.Children.Add(_range);
            _canvas.Children.Add(_lowerThumb);
            _canvas.Children.Add(_upperThumb);
            Children.Add(_canvas);

            SizeChanged += (_, _) => Layout();
            PointerPressed += OnPointerPressed;
            PointerMoved += OnPointerMoved;
            PointerReleased += OnPointerReleased;
            PointerCaptureLost += (_, _) => EndDrag();
        }

        private static Brush? Brush(string key) =>
            Application.Current.Resources.TryGetValue(key, out var b) ? b as Brush : null;

        private ContentControl MakeThumb()
        {
            var thumb = new ContentControl
            {
                IsTabStop = true,
                UseSystemFocusVisuals = true,
                Width = ThumbSize,
                Height = ThumbSize,
                Content = new Ellipse { Width = ThumbSize, Height = ThumbSize, Fill = Brush("AccentFillColorDefaultBrush") },
            };
            thumb.KeyDown += OnThumbKeyDown;
            return thumb;
        }

        private double Track => Math.Max(0, ActualWidth - ThumbSize);

        /// <summary>Programmatic: moves the thumbs without raising either event.</summary>
        internal void SetRange(int lower, int upper)
        {
            Lower = Math.Clamp(lower, _min, _max);
            Upper = Math.Clamp(upper, Lower, _max);
            Layout();
        }

        internal void SetThumbNames(string lowerName, string upperName)
        {
            AutomationProperties.SetName(_lowerThumb, lowerName);
            AutomationProperties.SetName(_upperThumb, upperName);
        }

        private void Layout()
        {
            double y = (ActualHeight - ThumbSize) / 2;
            double lo = RangeSliderMath.OffsetOf(Lower, _min, _max, Track);
            double hi = RangeSliderMath.OffsetOf(Upper, _min, _max, Track);
            _track.Width = Track;
            Canvas.SetLeft(_track, Inset);
            Canvas.SetTop(_track, y + Inset - 2);
            _range.Width = Math.Max(0, hi - lo);
            Canvas.SetLeft(_range, Inset + lo);
            Canvas.SetTop(_range, y + Inset - 2);
            Canvas.SetLeft(_lowerThumb, lo);
            Canvas.SetLeft(_upperThumb, hi);
            Canvas.SetTop(_lowerThumb, y);
            Canvas.SetTop(_upperThumb, y);
            bool lowerOnTop = RangeSliderMath.TopThumb(Lower, Upper, _min, _max) == ThumbPick.Lower;
            Canvas.SetZIndex(_lowerThumb, lowerOnTop ? 2 : 1);
            Canvas.SetZIndex(_upperThumb, lowerOnTop ? 1 : 2);
        }

        private int ValueAtX(double x) => RangeSliderMath.ValueAt(x - Inset, _min, _max, Track);

        private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
            double x = point.Position.X;
            int value = ValueAtX(x);
            _dragThumb = RangeSliderMath.PickThumb(value, Lower, Upper, _min, _max);
            _pressX = x;
            _dragStartLower = Lower;
            _dragStartUpper = Upper;
            _dragging = true; // even if capture fails, release over the slider still ends the drag
            CapturePointer(e.Pointer);
            if (_dragThumb != ThumbPick.Undecided)
            {
                (_dragThumb == ThumbPick.Lower ? _lowerThumb : _upperThumb).Focus(FocusState.Pointer);
                MoveDragged(value);
            }
            e.Handled = true;
        }

        private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_dragging) return;
            if (!e.Pointer.IsInContact) { EndDrag(); return; } // released outside without capture
            double x = e.GetCurrentPoint(this).Position.X;
            if (_dragThumb == ThumbPick.Undecided)
            {
                _dragThumb = RangeSliderMath.ResolveByDirection(x - _pressX);
                if (_dragThumb == ThumbPick.Undecided) return;
                (_dragThumb == ThumbPick.Lower ? _lowerThumb : _upperThumb).Focus(FocusState.Pointer);
            }
            MoveDragged(ValueAtX(x));
        }

        private void MoveDragged(int value)
        {
            if (_dragThumb == ThumbPick.Lower) Lower = Math.Clamp(value, _min, Upper);
            else Upper = Math.Clamp(value, Lower, _max);
            Layout();
            RangeChanging?.Invoke(Lower, Upper);
        }

        private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
        {
            ReleasePointerCapture(e.Pointer);
            EndDrag();
        }

        /// <summary>Release and capture-lost both land here; only the first commits.</summary>
        private void EndDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            if (Lower != _dragStartLower || Upper != _dragStartUpper)
                RangeChanged?.Invoke(Lower, Upper);
        }

        private void OnThumbKeyDown(object sender, KeyRoutedEventArgs e)
        {
            bool lower = ReferenceEquals(sender, _lowerThumb);
            int? target = lower
                ? RangeSliderMath.KeyTarget(e.Key, Lower, _min, Upper)
                : RangeSliderMath.KeyTarget(e.Key, Upper, Lower, _max);
            if (target is not int t) return;
            e.Handled = true;
            if (t == (lower ? Lower : Upper)) return;
            if (lower) Lower = t; else Upper = t;
            Layout();
            RangeChanged?.Invoke(Lower, Upper);
        }
    }
}
