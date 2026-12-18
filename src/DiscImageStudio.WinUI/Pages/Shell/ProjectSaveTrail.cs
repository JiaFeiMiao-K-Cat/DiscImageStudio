using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace DiscImageStudio.WinUI.Pages.Shell;

/// <summary>WinUI port of the WPF ProjectSaveTrail. Saved-project acknowledgement: one solid
/// line segment runs once around the project header's rounded rectangle. The head follows a
/// cubic Bezier timing curve and the tail length follows the same curve's instantaneous
/// speed, so the segment stretches through the fast middle of the lap and contracts as it
/// eases into the start again. One alpha along the whole stroke: no fading tail, halo, glow
/// or head dot. Presentation only, never hit-testable.</summary>
internal sealed class ProjectSaveTrail : Grid
{
    private const double LapDurationMs = 1150;
    private const double FadeInFraction = 0.07;
    private const double FadeOutFraction = 0.18;
    private const double PathSampleStep = 1.5;
    private const double EaseX1 = 0.55, EaseY1 = 0, EaseX2 = 0.2, EaseY2 = 1;
    private static readonly double PeakSpeed = ComputeMaximumSpeed();

    private readonly Stopwatch _clock = new();
    private readonly List<Point> _path = [];
    private readonly List<double> _distances = [];
    private readonly Path _stroke = new()
    {
        StrokeThickness = 2,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        IsHitTestVisible = false,
    };
    private bool _rendering;
    private bool _playPending;
    private bool _loop;
    private double _totalLength;
    private Size _builtSize;

    internal ProjectSaveTrail(Brush? stroke = null)
    {
        IsHitTestVisible = false;
        _stroke.Stroke = stroke ?? Ui.Brush("SystemFillColorSuccessBrush");
        Children.Add(_stroke);
        SizeChanged += (_, _) =>
        {
            _builtSize = default;
            if (_playPending) Play(_loop);
        };
        Unloaded += (_, _) => Stop();
    }

    internal double CornerRadiusValue { get; set; } = 2;

    internal double TrailLength { get; set; } = 62;

    /// <summary>True while a lap is drawing (smoke check).</summary>
    internal bool IsPlaying => _rendering;

    /// <summary>Runs the lap once; a second call while running restarts it. With
    /// <paramref name="loop"/> the lap repeats seamlessly until <see cref="StopLoop"/>, which
    /// turns the same stroke into a waiting signal instead of an acknowledgement.</summary>
    internal void Play(bool loop = false)
    {
        if (!Motion.StudioTiming.Enabled)
        {
            Stop();
            return;
        }
        _loop = loop;
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            _playPending = true;
            return;
        }
        _playPending = false;
        EnsurePath();
        _clock.Restart();
        if (!_rendering)
        {
            _rendering = true;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    /// <summary>Ends a looping lap: the current lap keeps running and fades out on its own
    /// schedule, so ending a wait never blinks the stroke away mid-corner.</summary>
    internal void StopLoop() => _loop = false;

    private void Stop()
    {
        _loop = false;
        if (_rendering)
        {
            CompositionTarget.Rendering -= OnRendering;
            _rendering = false;
        }
        _clock.Stop();
        _stroke.Data = null;
    }

    private void OnRendering(object? sender, object e)
    {
        double progress = _clock.Elapsed.TotalMilliseconds / LapDurationMs;
        if (progress >= 1)
        {
            if (!_loop)
            {
                Stop();
                return;
            }
            // Restarting continues the head across the seam; the tail is carried over the wrap.
            _clock.Restart();
            progress = 0;
        }
        EnsurePath();
        if (_totalLength <= 0 || _path.Count < 2) return;
        // A looping lap is a wait, not a confirmation: it does not fade at the seam.
        _stroke.Opacity = _loop ? 1 : Fade(progress);
        double head = EaseProgress(progress) * _totalLength;
        double tail = head - TrailLengthAt(progress, TrailLength);
        var geometry = new PathGeometry();
        if (_loop && tail < 0) AddSegment(geometry, tail + _totalLength, _totalLength);
        AddSegment(geometry, Math.Max(0, tail), head);
        _stroke.Data = geometry.Figures.Count > 0 ? geometry : null;
    }

    /// <summary>The segment follows the sampled path, so it stays on the rounded rectangle while
    /// the head turns a corner.</summary>
    private void AddSegment(PathGeometry geometry, double tail, double head)
    {
        if (head - tail < 0.5) return;
        var figure = new PathFigure { StartPoint = PointAt(tail), IsClosed = false, IsFilled = false };
        int found = _distances.BinarySearch(tail);
        int first = found >= 0 ? found + 1 : ~found;
        for (int index = first; index < _distances.Count && _distances[index] < head; index++)
            figure.Segments.Add(new LineSegment { Point = _path[index] });
        figure.Segments.Add(new LineSegment { Point = PointAt(head) });
        geometry.Figures.Add(figure);
    }

    private static double Fade(double progress)
    {
        double rise = Math.Clamp(progress / FadeInFraction, 0, 1);
        double fall = Math.Clamp((1 - progress) / FadeOutFraction, 0, 1);
        return Math.Min(rise, fall);
    }

    private void EnsurePath()
    {
        var size = new Size(ActualWidth, ActualHeight);
        if (_builtSize == size && _path.Count > 0) return;
        _builtSize = size;
        _path.Clear();
        _distances.Clear();
        double inset = 1.5;
        double left = inset, top = inset, right = size.Width - inset, bottom = size.Height - inset;
        if (right <= left || bottom <= top)
        {
            _totalLength = 0;
            return;
        }
        double radius = Math.Clamp(CornerRadiusValue, 0, Math.Min(size.Width, size.Height) / 2);
        double r = Math.Min(radius, Math.Min(right - left, bottom - top) / 2);
        AddLine(new Point(left + r, top), new Point(right - r, top));
        AddArc(new Point(right - r, top + r), r, -90, 0);
        AddLine(new Point(right, top + r), new Point(right, bottom - r));
        AddArc(new Point(right - r, bottom - r), r, 0, 90);
        AddLine(new Point(right - r, bottom), new Point(left + r, bottom));
        AddArc(new Point(left + r, bottom - r), r, 90, 180);
        AddLine(new Point(left, bottom - r), new Point(left, top + r));
        AddArc(new Point(left + r, top + r), r, 180, 270);
        if (_path.Count > 0) AddPoint(_path[0]);
        double distance = 0;
        _distances.Add(0);
        for (int index = 1; index < _path.Count; index++)
        {
            distance += Length(_path[index], _path[index - 1]);
            _distances.Add(distance);
        }
        _totalLength = distance;
    }

    private static double Length(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void AddLine(Point from, Point to)
    {
        if (_path.Count == 0) AddPoint(from);
        int steps = Math.Max(1, (int)Math.Ceiling(Length(from, to) / PathSampleStep));
        for (int step = 1; step <= steps; step++)
            AddPoint(new Point(from.X + (to.X - from.X) * step / steps, from.Y + (to.Y - from.Y) * step / steps));
    }

    private void AddArc(Point center, double radius, double startDegrees, double endDegrees)
    {
        if (radius <= 0) return;
        double sweep = endDegrees - startDegrees;
        double length = Math.Abs(sweep) * Math.PI / 180.0 * radius;
        int steps = Math.Max(1, (int)Math.Ceiling(length / PathSampleStep));
        for (int step = 1; step <= steps; step++)
        {
            double angle = (startDegrees + sweep * step / steps) * Math.PI / 180.0;
            AddPoint(new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)));
        }
    }

    private void AddPoint(Point point)
    {
        if (_path.Count > 0 && Length(_path[^1], point) < 0.01) return;
        _path.Add(point);
    }

    private Point PointAt(double distance)
    {
        if (_distances.Count == 0) return default;
        if (distance <= 0) return _path[0];
        if (distance >= _totalLength) return _path[^1];
        int index = _distances.BinarySearch(distance);
        if (index < 0) index = ~index;
        if (index <= 0) return _path[0];
        if (index >= _distances.Count) return _path[^1];
        double previous = _distances[index - 1];
        double span = _distances[index] - previous;
        double fraction = span <= 0 ? 0 : (distance - previous) / span;
        Point from = _path[index - 1], to = _path[index];
        return new Point(from.X + (to.X - from.X) * fraction, from.Y + (to.Y - from.Y) * fraction);
    }

    private static double ComputeMaximumSpeed()
    {
        double max = 0;
        for (int step = 0; step <= 100; step++)
        {
            double p = step / 100.0;
            max = Math.Max(max, (CubicBezier(Math.Min(1, p + 0.01)) - CubicBezier(Math.Max(0, p - 0.01))) / 0.02);
        }
        return max;
    }

    private static double EaseProgress(double progress) => CubicBezier(Math.Clamp(progress, 0, 1));

    private static double TrailLengthAt(double progress, double baseTrailLength)
    {
        double p = Math.Clamp(progress, 0, 1);
        double speed = Math.Max(0, (CubicBezier(Math.Min(1, p + 0.01)) - CubicBezier(Math.Max(0, p - 0.01))) / 0.02);
        return baseTrailLength * (0.35 + 0.65 * Math.Clamp(speed / PeakSpeed, 0, 1));
    }

    private static double CubicBezier(double x)
    {
        double low = 0, high = 1, t = x;
        for (int iteration = 0; iteration < 18; iteration++)
        {
            double estimate = Bezier(t, EaseX1, EaseX2) - x;
            if (Math.Abs(estimate) < 1e-6) break;
            if (estimate < 0) low = t; else high = t;
            t = (low + high) / 2;
        }
        return Bezier(t, EaseY1, EaseY2);
    }

    private static double Bezier(double t, double control1, double control2)
    {
        double inverse = 1 - t;
        return 3 * inverse * inverse * t * control1 + 3 * inverse * t * t * control2 + t * t * t;
    }
}
