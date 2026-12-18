using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DiscImageStudio.WinUI.Motion;

/// <summary>
/// A surface that opens out of a source element
/// and closes back into it. One number (progress) drives scale, offset, opacity and the
/// backdrop; 0 is "folded into the source", 1 is "at rest".
/// <list type="bullet">
/// <item>Reversing mid-flight continues from the displayed value (no restart, no jump).</item>
/// <item>Closing returns into the source element that opened the surface, looked up again at
/// close time, so a resized or scrolled window still closes onto the button.</item>
/// <item>Without client-area animation or in high contrast the surface lands directly.</item>
/// </list>
/// </summary>
internal sealed class ConnectedSurface : ContentControl
{
    private readonly ScaleTransform _scale = new() { ScaleX = 1, ScaleY = 1 };
    private readonly TranslateTransform _shift = new();
    private readonly FrameClock _clock;
    private Func<FrameworkElement?>? _source;
    private bool _target;

    internal ConnectedSurface()
    {
        var group = new TransformGroup();
        group.Children.Add(_scale);
        group.Children.Add(_shift);
        RenderTransform = group;
        RenderTransformOrigin = new Point(0, 0);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Visibility = Visibility.Collapsed;
        Opacity = 0;
        IsTabStop = false;
        _clock = new FrameClock(0, _ => ApplyProgress());
        SizeChanged += (_, _) => ApplyProgress();
    }

    /// <summary>Total open time; closing uses <see cref="CloseDuration"/>. Both are scaled by
    /// the remaining distance so an interrupted transition never slows down.</summary>
    internal TimeSpan OpenDuration { get; set; } = TimeSpan.FromMilliseconds(300);

    internal TimeSpan CloseDuration { get; set; } = TimeSpan.FromMilliseconds(220);

    /// <summary>Optional dimming layer faded together with the surface.</summary>
    internal UIElement? Backdrop { get; set; }

    internal event EventHandler? Folded;

    internal event EventHandler? Unfolded;

    internal bool IsOpen => _target;

    internal bool IsShown => Visibility == Visibility.Visible;

    internal bool IsTransitioning => _clock.IsRunning;

    internal double DisplayedProgress => _clock.Value;

    internal void Open(Func<FrameworkElement?> source)
    {
        _source = source;
        Transition(true);
    }

    internal void Close()
    {
        if (_target) Transition(false);
    }

    internal void Toggle(Func<FrameworkElement?> source)
    {
        if (_target) Close();
        else Open(source);
    }

    /// <summary>Lands at either end without a transition (snapshots, reduced motion).</summary>
    internal void Snap(bool open, Func<FrameworkElement?>? source = null)
    {
        if (source is not null) _source = source;
        _target = open;
        IsHitTestVisible = false;
        if (open) Visibility = Visibility.Visible;
        _clock.Snap(open ? 1 : 0);
        Settle();
    }

    private void Transition(bool open)
    {
        double to = open ? 1 : 0;
        _target = open;
        if (open) Visibility = Visibility.Visible;
        // While it travels the surface lies over its source; it only takes clicks once it rests
        // open, so a second click on the source during the opening reverses the transition.
        IsHitTestVisible = false;
        if (!IsLoaded && !open)
        {
            _clock.Snap(to);
            Settle();
            return;
        }
        TimeSpan full = open ? OpenDuration : CloseDuration;
        double distance = Math.Abs(to - _clock.Value);
        TimeSpan duration = TimeSpan.FromMilliseconds(Math.Max(90, full.TotalMilliseconds * distance));
        _clock.Run(to, duration, open ? StudioTiming.EaseOut : StudioTiming.EaseIn, Settle);
    }

    private void Settle()
    {
        if (_target)
        {
            IsHitTestVisible = true;
            ApplyProgress();
            Unfolded?.Invoke(this, EventArgs.Empty);
            return;
        }
        Visibility = Visibility.Collapsed;
        ApplyProgress();
        Folded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Maps progress onto the source rectangle → final rectangle path.</summary>
    private void ApplyProgress()
    {
        double p = Math.Clamp(_clock.Value, 0, 1);
        if (Backdrop is { } backdrop)
        {
            backdrop.Opacity = p;
            backdrop.Visibility = p > 0 || _target ? Visibility.Visible : Visibility.Collapsed;
            backdrop.IsHitTestVisible = _target;
        }
        // Content fades in over the first 60 % of the open and out over the last 60 % of the
        // close, so the surface reads as growing out of the source, not cross-fading.
        Opacity = Math.Clamp(p / 0.6, 0, 1);
        if (p >= 1 || ActualWidth <= 0 || ActualHeight <= 0)
        {
            _scale.ScaleX = _scale.ScaleY = 1;
            _shift.X = _shift.Y = 0;
            return;
        }
        Rect from = SourceRect();
        double startScaleX = Math.Clamp(from.Width / ActualWidth, 0.04, 1);
        double startScaleY = Math.Clamp(from.Height / ActualHeight, 0.04, 1);
        _scale.ScaleX = StudioTiming.Lerp(startScaleX, 1, p);
        _scale.ScaleY = StudioTiming.Lerp(startScaleY, 1, p);
        _shift.X = StudioTiming.Lerp(from.X, 0, p);
        _shift.Y = StudioTiming.Lerp(from.Y, 0, p);
    }

    /// <summary>The source element's bounds in this surface's untransformed layout space. Falls
    /// back to the surface centre when the source is gone, so a close still converges.</summary>
    private Rect SourceRect()
    {
        FrameworkElement? source = _source?.Invoke();
        if (source is { IsLoaded: true, Visibility: Visibility.Visible } && IsLoaded
            && source.XamlRoot is not null && source.XamlRoot == XamlRoot)
        {
            try
            {
                // Both measured against the root, so this surface's own transform is not involved.
                UIElement root = XamlRoot.Content;
                Rect sourceBounds = source.TransformToVisual(root)
                    .TransformBounds(new Rect(0, 0, source.ActualWidth, source.ActualHeight));
                // The scale's origin is (0,0) and the shift comes after it, so the resting
                // top-left is the displayed top-left minus the current shift.
                Point shown = TransformToVisual(root).TransformPoint(new Point(0, 0));
                return new Rect(sourceBounds.X - (shown.X - _shift.X), sourceBounds.Y - (shown.Y - _shift.Y),
                    sourceBounds.Width, sourceBounds.Height);
            }
            catch (ArgumentException)
            {
                // Not in a common visual tree any more; fall through.
            }
        }
        return new Rect(ActualWidth / 2 - 8, ActualHeight / 2 - 8, 16, 16);
    }

}
