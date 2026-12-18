using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DiscImageStudio.Controls;

internal static class MotionTransitionTests
{
    public static void Run() => WpfTestHost.Run(CheckTransitions);

    private static void CheckTransitions()
    {
        AnimationSettlementTests.Check();
        Require(((Freezable)Motion.EaseOut).IsFrozen && ((Freezable)Motion.EaseIn).IsFrozen,
            "shared easing curves are safe across UI threads");
        RevealPanel reveal = new()
        {
            Content = new Border { Height = 180 },
            VerticalAlignment = VerticalAlignment.Top,
        };
        ConfirmModal modal = new();
        Grid layout = new();
        layout.Children.Add(reveal);
        layout.Children.Add(modal);
        Window window = new()
        {
            Width = 640,
            Height = 480,
            ShowInTaskbar = false,
            ShowActivated = false,
            Content = layout,
        };
        try
        {
            window.Show();
            Pump(20);
            if (!Motion.Enabled)
            {
                reveal.IsExpanded = true;
                Require(double.IsNaN(reveal.Height) && reveal.Opacity == 1,
                    "reduced motion opens the panel immediately");
                reveal.UpdateLayout();
            }
            else
            {
                // A fixed wait races the animation on a slow machine (seen on the ARM64 runner):
                // watch the rendered frames for one that shows the panel part-way open, then for
                // a reversal frame still in flight. A long hitch can skip a whole animation, so
                // the sequence gets three attempts.
                bool reversalInFlight = false;
                for (int attempt = 0; attempt < 3 && !reversalInFlight; attempt++)
                {
                    if (attempt > 0) { reveal.IsExpanded = false; Pump(350); }
                    bool partWayOpen = false;
                    for (int expandAttempt = 0; expandAttempt < 3 && !partWayOpen; expandAttempt++)
                    {
                        if (expandAttempt > 0) { reveal.IsExpanded = false; Pump(350); }
                        reveal.IsExpanded = true;
                        partWayOpen = SeesFrame(() => reveal.Height > 0 && reveal.Height < 180,
                            () => double.IsNaN(reveal.Height));
                    }
                    Require(partWayOpen, "SizeChanged does not cancel the panel's own height animation");
                    double interrupted = reveal.Height;
                    reveal.IsExpanded = false;
                    double firstFrame = AnimationSettlementTests.ReadNextRenderedValue(() => reveal.Height);
                    reversalInFlight = firstFrame > 0 && firstFrame <= interrupted + 1;
                }
                Require(reversalInFlight,
                    "reversing an expansion continues from the displayed height on its first rendered frame");
                Pump(20);
            }
            reveal.IsExpanded = true;
            WaitUntil(() => double.IsNaN(reveal.Height) && reveal.Opacity == 1 && reveal.ActualHeight >= 180,
                "panel expansion");
            Require(double.IsNaN(reveal.Height) && reveal.Opacity == 1 && reveal.ActualHeight >= 180,
                "an expanded panel returns to automatic layout");
            ((Border)reveal.Content).Height = 210;
            reveal.UpdateLayout();
            Require(reveal.ActualHeight >= 210, "an open panel follows content size changes");
            reveal.IsExpanded = false;
            WaitUntil(() => reveal.Height == 0 && reveal.Opacity == 0, "panel collapse");
            Require(reveal.Height == 0 && reveal.Opacity == 0,
                "collapse settles at zero height and opacity");

            Task<bool> confirmed = modal.ShowAsync("Delete", "Temporary test only", "Confirm");
            Button confirm = (Button)modal.FindName("ConfirmButton");
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => confirmed.IsCompleted, "confirmation exit");
            Console.WriteLine($"confirmation exit: completed={confirmed.IsCompletedSuccessfully}, result={(confirmed.IsCompletedSuccessfully ? confirmed.Result : null)}, open={modal.IsOpen}");
            Require(confirmed.IsCompletedSuccessfully && confirmed.Result && !modal.IsOpen,
                "repeated clicks complete a confirmation once after its exit");

            Task<bool> cancelled = modal.ShowPrimaryAsync("Cancel", "Temporary test only", "Continue");
            if (Motion.Enabled) confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            modal.CancelPending();
            Require(cancelled.IsCompletedSuccessfully && !cancelled.Result,
                "window shutdown cancels an in-flight confirmation immediately");
            Task<bool?> next = modal.ShowThreeWayAsync("Save", "Temporary test only", "Save", "Discard");
            Pump(240);
            Require(!next.IsCompleted, "an old exit callback cannot close the next confirmation");
            Require(modal.HandleKeyDown(System.Windows.Input.Key.Escape), "Escape is handled by the modal");
            WaitUntil(() => next.IsCompleted, "Escape exit");
            Require(next.IsCompletedSuccessfully && next.Result is null && !modal.IsOpen,
                "Escape preserves the three-way cancellation result");

            Task<bool> closing = modal.ShowAsync("Close", "Temporary test only", "Confirm");
            Pump(50);
            if (Motion.Enabled) confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Close();
            WaitUntil(() => closing.IsCompleted, "host shutdown");
            Require(closing.IsCompletedSuccessfully && !closing.Result && !modal.IsOpen,
                "unloading the host cancels the confirmation even during its exit");
        }
        finally
        {
            modal.CancelPending();
            if (window.IsVisible) window.Close();
        }
        Console.WriteLine("motion-transitions: panel reversal, final layout and modal completion checks passed");
    }

    private static void Pump(int milliseconds)
    {
        DispatcherFrame frame = new();
        DispatcherTimer timer = new(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds),
        };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Watches rendered frames until one satisfies <paramref name="wanted"/> (true) or
    /// <paramref name="over"/> says the moment has passed (false); gives up after two seconds.</summary>
    private static bool SeesFrame(Func<bool> wanted, Func<bool> over)
    {
        DispatcherFrame frame = new();
        bool seen = false;
        EventHandler handler = (_, _) =>
        {
            if (wanted()) { seen = true; frame.Continue = false; }
            else if (over()) frame.Continue = false;
        };
        DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => frame.Continue = false;
        CompositionTarget.Rendering += handler;
        timeout.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timeout.Stop(); CompositionTarget.Rendering -= handler; }
        return seen;
    }

    private static void WaitUntil(Func<bool> condition, string operation)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(10)) Pump(30);
        Require(condition(), operation + " completed within the deadline");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Motion check failed: " + description);
    }
}
