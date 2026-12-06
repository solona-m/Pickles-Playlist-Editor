using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Pickles_Playlist_Editor.Utils;
using System;
using System.Collections.Generic;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Pickles_Playlist_Editor
{
    /// <summary>Clickable Camelot wheel: 12 numbers, inner A (minor) ring, outer B (major) ring. Not focusable.</summary>
    internal sealed partial class CamelotWheel : Grid
    {
        private const double Size = CamelotWheelGeometry.Size;

        private readonly Dictionary<string, (Path Segment, TextBlock Label)> _parts = new(StringComparer.Ordinal);
        private IReadOnlyCollection<string> _selection = Array.Empty<string>();
        private string? _picked;
        private Brush? _strokeBrush, _dimLabelBrush;
        private readonly Brush _darkLabel = new SolidColorBrush(Microsoft.UI.Colors.Black);

        internal event Action<string>? KeyClicked;

        internal CamelotWheel()
        {
            Width = Size;
            Height = Size;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // hit-testable
            AutomationProperties.SetName(this, AppStrings.Filter_Wheel);
            ToolTipService.SetToolTip(this, AppStrings.Filter_WheelTooltip);

            var canvas = new Canvas { Width = Size, Height = Size, IsHitTestVisible = false };
            foreach (var code in Camelot.AllCodes)
            {
                Camelot.TryParseCode(code, out int n, out bool minor);
                var path = new Path
                {
                    Data = SectorGeometry(n, minor),
                    Fill = Camelot.Background(n, minor) is { } c ? new SolidColorBrush(c) : null,
                    IsHitTestVisible = false,
                };
                var label = new TextBlock { Text = code, FontSize = 11, IsHitTestVisible = false };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var (lx, ly) = CamelotWheelGeometry.LabelPosition(n, minor, Size);
                Canvas.SetLeft(label, lx - label.DesiredSize.Width / 2);
                Canvas.SetTop(label, ly - label.DesiredSize.Height / 2);
                canvas.Children.Add(path);
                canvas.Children.Add(label);
                _parts[code] = (path, label);
            }
            Children.Add(canvas);

            Tapped += (_, e) => Click(e.GetPosition(this));
            DoubleTapped += (_, e) => Click(e.GetPosition(this)); // the second click of a fast pair
            ActualThemeChanged += (_, _) => { LoadBrushes(); SetSelection(_selection, _picked); };
            LoadBrushes();
            SetSelection(_selection, _picked);
        }

        private void LoadBrushes()
        {
            _strokeBrush = Lookup("TextFillColorPrimaryBrush");
            _dimLabelBrush = Lookup("TextFillColorSecondaryBrush");
        }

        private Brush? Lookup(string key) =>
            Resources.TryGetValue(key, out var b) || Application.Current.Resources.TryGetValue(key, out b) ? b as Brush : null;

        private static PathGeometry SectorGeometry(int number, bool minor)
        {
            var s = CamelotWheelGeometry.Segment(number, minor, Size);
            double r0 = Size / 2;
            double outer = minor ? CamelotWheelGeometry.MidFraction * r0 : r0;
            double inner = minor ? CamelotWheelGeometry.InnerFraction * r0 : CamelotWheelGeometry.MidFraction * r0;
            var fig = new PathFigure { StartPoint = new Point(s.OuterStart.X, s.OuterStart.Y), IsClosed = true };
            fig.Segments.Add(new ArcSegment { Point = new Point(s.OuterEnd.X, s.OuterEnd.Y), Size = new Size(outer, outer), SweepDirection = SweepDirection.Clockwise });
            fig.Segments.Add(new LineSegment { Point = new Point(s.InnerStart.X, s.InnerStart.Y) });
            fig.Segments.Add(new ArcSegment { Point = new Point(s.InnerEnd.X, s.InnerEnd.Y), Size = new Size(inner, inner), SweepDirection = SweepDirection.Counterclockwise });
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            return geo;
        }

        private void Click(Point p)
        {
            if (CamelotWheelGeometry.HitTest(p.X, p.Y, CamelotWheelGeometry.Size) is string code)
                KeyClicked?.Invoke(code);
        }

        /// <summary>The picked key gets a thicker outline: clicking it again clears.</summary>
        internal void SetSelection(IReadOnlyCollection<string> codes, string? picked)
        {
            _selection = codes;
            _picked = picked;
            bool any = codes.Count > 0;
            foreach (var (code, (segment, label)) in _parts)
            {
                bool selected = false;
                foreach (var c in codes) if (c == code) { selected = true; break; }
                var (opacity, darkLabel, stroke) = CamelotWheelGeometry.SegmentStyle(any, selected);
                segment.Opacity = opacity;
                segment.Stroke = stroke ? _strokeBrush : null;
                segment.StrokeThickness = !stroke ? 0 : code == picked ? 3 : 2;
                label.Foreground = darkLabel ? _darkLabel : _dimLabelBrush;
            }
        }
    }
}
