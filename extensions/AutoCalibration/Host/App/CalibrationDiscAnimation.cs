using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace DiscImageStudio.AutoCalibration;

internal enum CalibrationStage
{
    Idle, Probe, Start, Image, Erase, Burn, Wait, Reinsert, Verify, Timing, Measure, RepeatCheck, Fit, Complete, Stopped,
}

internal static class AutoCalibrationProgress
{
    // Stage weights give an overall completion indicator. Indeterminate phases hold
    // at their starting mark until the worker advances to the next phase.
    internal static double Overall(CalibrationStage stage, double? percent, bool writesDisc)
    {
        (double start, double end) = stage switch
        {
            CalibrationStage.Image => (0, 8),
            CalibrationStage.Erase => (8, 12),
            CalibrationStage.Burn => (12, 35),
            CalibrationStage.Wait or CalibrationStage.Reinsert => (35, 37),
            CalibrationStage.Verify => (writesDisc ? 37 : 0, writesDisc ? 43 : 9),
            CalibrationStage.Timing => (writesDisc ? 43 : 9, writesDisc ? 56 : 22),
            CalibrationStage.Measure => (writesDisc ? 56 : 22, 91),
            CalibrationStage.RepeatCheck => (91, 97),
            CalibrationStage.Fit => (97, 99),
            CalibrationStage.Complete => (100, 100),
            _ => (0, 0),
        };
        return start + (end - start) * Math.Clamp(percent ?? 0, 0, 100) / 100;
    }
}

public sealed class CalibrationDiscAnimation : FrameworkElement
{
    public static readonly DependencyProperty PlateProperty = RegisterBrush(nameof(Plate));
    public static readonly DependencyProperty TrackProperty = RegisterBrush(nameof(Track));
    public static readonly DependencyProperty AccentProperty = RegisterBrush(nameof(Accent));
    public static readonly DependencyProperty DoneProperty = RegisterBrush(nameof(Done));

    private readonly DispatcherTimer _frames;
    private readonly Stopwatch _clock = new();
    private CalibrationStage _stage;
    private double _percent;

    public CalibrationDiscAnimation()
    {
        _frames = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _frames.Tick += (_, _) => InvalidateVisual();
        IsVisibleChanged += (_, _) => UpdateMotion();
        Unloaded += (_, _) => _frames.Stop();
    }

    public Brush Plate { get => (Brush)GetValue(PlateProperty); set => SetValue(PlateProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public Brush Done { get => (Brush)GetValue(DoneProperty); set => SetValue(DoneProperty, value); }

    internal void SetProgress(CalibrationStage stage, double percent)
    {
        if (_stage != stage)
        {
            _stage = stage;
            _clock.Restart();
            UpdateMotion();
        }
        _percent = percent;
        InvalidateVisual();
    }

    private static DependencyProperty RegisterBrush(string name) => DependencyProperty.Register(name,
        typeof(Brush), typeof(CalibrationDiscAnimation),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    private void UpdateMotion()
    {
        if (IsVisible && SystemParameters.ClientAreaAnimation
            && _stage is not (CalibrationStage.Idle or CalibrationStage.Stopped or CalibrationStage.Complete))
            _frames.Start();
        else
            _frames.Stop();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        Point center = new(ActualWidth / 2, ActualHeight / 2);
        const double outer = 152, hub = 63;
        drawing.DrawEllipse(Plate, new Pen(Track, 1), center, outer, outer);
        for (int track = 78; track <= 138; track += 10)
            drawing.DrawEllipse(null, new Pen(Track, 1), center, track, track);
        drawing.DrawEllipse(Plate, new Pen(Track, 1), center, hub, hub);

        // Spindle ticks and the outside arc encode the overall percentage.
        var tickPen = new Pen(Track, 1);
        for (int tick = 0; tick < 60; tick++)
        {
            double angle = tick * 6;
            drawing.DrawLine(tickPen, At(center, 156, angle), At(center, tick % 5 == 0 ? 162 : 159, angle));
        }
        Brush progress = _stage == CalibrationStage.Complete ? Done : Accent;
        DrawArc(drawing, center, outer, 0, _percent * 3.6, new Pen(progress, 5));
        if (_percent is > 0 and < 100)
            drawing.DrawEllipse(progress, null, At(center, outer, _percent * 3.6), 3.5, 3.5);

        if (_stage is CalibrationStage.Idle or CalibrationStage.Complete or CalibrationStage.Stopped) return;
        double seconds = _frames.IsEnabled ? _clock.Elapsed.TotalSeconds : 0;
        double rotation = seconds * 95 % 360;
        if (_stage is CalibrationStage.Burn or CalibrationStage.Erase or CalibrationStage.Measure)
        {
            double headRadius = 105 + 26 * Math.Sin(seconds * 0.8);
            drawing.PushOpacity(0.6);
            drawing.DrawLine(new Pen(Accent, 1), At(center, 69, rotation), At(center, 140, rotation));
            DrawArc(drawing, center, headRadius, rotation - 52, 52, new Pen(Accent, 2.5));
            drawing.Pop();
            drawing.DrawEllipse(Accent, null, At(center, headRadius, rotation), 4, 4);
        }
        else
        {
            double radius = _stage == CalibrationStage.Fit ? 79 + 12 * Math.Sin(seconds * 3) : 112;
            drawing.PushOpacity(0.65);
            for (int sector = 0; sector < 3; sector++)
                DrawArc(drawing, center, radius, rotation + sector * 120, 32, new Pen(Accent, 2));
            drawing.Pop();
        }
    }

    private static Point At(Point center, double radius, double degrees)
    {
        double radians = degrees * Math.PI / 180;
        return new Point(center.X + radius * Math.Sin(radians), center.Y - radius * Math.Cos(radians));
    }

    private static void DrawArc(DrawingContext drawing, Point center, double radius, double start, double sweep, Pen pen)
    {
        if (sweep <= 0) return;
        if (sweep >= 360)
        {
            drawing.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(At(center, radius, start), false, false);
            path.ArcTo(At(center, radius, start + sweep), new Size(radius, radius), 0,
                sweep > 180, SweepDirection.Clockwise, true, false);
        }
        drawing.DrawGeometry(null, pen, geometry);
    }
}
