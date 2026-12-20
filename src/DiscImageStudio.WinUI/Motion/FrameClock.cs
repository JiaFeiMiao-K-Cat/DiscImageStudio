using System;
using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace DiscImageStudio.WinUI.Motion;

/// <summary>Native WinUI timing, respecting desktop animation and high contrast settings.</summary>
internal static class StudioTiming
{
    internal static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(140);
    internal static readonly TimeSpan Base = TimeSpan.FromMilliseconds(220);
    internal static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(280);
    internal static readonly TimeSpan Exit = TimeSpan.FromMilliseconds(160);

    internal static bool Enabled => System.Windows.SystemParameters.ClientAreaAnimation
        && !System.Windows.SystemParameters.HighContrast;

    /// <summary>WPF CubicEase EaseOut.</summary>
    internal static double EaseOut(double t) { t = 1 - t; return 1 - t * t * t; }

    /// <summary>WPF QuadraticEase EaseIn.</summary>
    internal static double EaseIn(double t) => t * t;

    /// <summary>WPF SineEase EaseInOut.</summary>
    internal static double EaseInOut(double t) => -(Math.Cos(Math.PI * t) - 1) / 2;

    internal static double Lerp(double a, double b, double t) => a + (b - a) * t;
}

/// <summary>Animates one number on the UI thread, frame by frame. Starting again replaces the
/// running clock and continues from the value on screen, so a reversed transition never jumps;
/// <see cref="Value"/> is always what was last displayed, and the end value is set exactly.</summary>
internal sealed class FrameClock
{
    private readonly Action<double> _apply;
    private readonly Stopwatch _watch = new();
    private double _from, _to;
    private TimeSpan _duration;
    private Func<double, double> _ease = StudioTiming.EaseOut;
    private Action? _completed;
    private bool _running;

    internal FrameClock(double initial, Action<double> apply)
    {
        Value = initial;
        _apply = apply;
    }

    internal double Value { get; private set; }

    internal bool IsRunning => _running;

    /// <summary>Runs from the displayed value to <paramref name="to"/>. Without animations the
    /// value lands immediately and <paramref name="completed"/> runs synchronously.</summary>
    internal void Run(double to, TimeSpan duration, Func<double, double> ease, Action? completed = null)
    {
        Stop();
        _completed = completed;
        if (!StudioTiming.Enabled || duration <= TimeSpan.Zero || Value == to)
        {
            Set(to);
            Finish();
            return;
        }
        _from = Value;
        _to = to;
        _duration = duration;
        _ease = ease;
        _watch.Restart();
        _running = true;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnFrame;
    }

    /// <summary>Lands at <paramref name="value"/> without a transition; a running clock is dropped
    /// without its completion.</summary>
    internal void Snap(double value)
    {
        Stop();
        _completed = null;
        Set(value);
    }

    internal void Stop()
    {
        if (!_running) return;
        _running = false;
        _watch.Stop();
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        double t = Math.Clamp(_watch.Elapsed.TotalMilliseconds / _duration.TotalMilliseconds, 0, 1);
        if (t >= 1)
        {
            Stop();
            Set(_to);
            Finish();
            return;
        }
        Set(StudioTiming.Lerp(_from, _to, _ease(t)));
    }

    private void Set(double value)
    {
        Value = value;
        _apply(value);
    }

    private void Finish()
    {
        Action? completed = _completed;
        _completed = null;
        completed?.Invoke();
    }
}

/// <summary>Keep at most one entrance per element. Reopening a page or reversing a
/// dialog must not leave an older rendering callback writing to its opacity.</summary>
internal static class StudioMotion
{
    private sealed record Entry(FrameClock Opacity, FrameClock Shift);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, Entry> Entries = new();

    internal static void StopEntry(UIElement target)
    {
        if (!Entries.TryGetValue(target, out Entry? entry)) return;
        entry.Opacity.Stop();
        entry.Shift.Stop();
        Entries.Remove(target);
    }

    internal static void Enter(UIElement target, double travel = 6)
    {
        StopEntry(target);
        var shift = new Microsoft.UI.Xaml.Media.TranslateTransform { Y = StudioTiming.Enabled ? travel : 0 };
        target.RenderTransform = shift;
        target.Opacity = StudioTiming.Enabled ? 0 : 1;
        if (!StudioTiming.Enabled) return;
        var entry = new Entry(new FrameClock(target.Opacity, v => target.Opacity = v),
            new FrameClock(shift.Y, v => shift.Y = v));
        Entries.Add(target, entry);
        entry.Opacity.Run(1, StudioTiming.Base, StudioTiming.EaseOut);
        entry.Shift.Run(0, StudioTiming.Slow, StudioTiming.EaseOut, () => Entries.Remove(target));
    }
}
