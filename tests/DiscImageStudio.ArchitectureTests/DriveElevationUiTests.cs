using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Controls;
using DiscImageStudio.ViewModels;
using DiscImageStudio.Views;

internal static class DriveElevationUiTests
{
    internal static void Run()
    {
        WpfTestHost.Run(() => CheckAccess(canElevate: false));
        WpfTestHost.Run(() => CheckAccess(canElevate: true));
        Console.WriteLine("drive-elevation: permission hints, bindings, user consent, UAC cancellation and retry passed");
    }

    private static void CheckAccess(bool canElevate)
    {
        var recorder = new Recorder();
        int confirmations = 0, launches = 0;
        bool confirm = false;
        ElevationSnapshot? copy = null;
        var ready = new TaskCompletionSource();
        Task Open(ElevationSnapshot snapshot)
        {
            if (++launches == 1) throw new Win32Exception(1223);
            copy = snapshot;
            return ready.Task;
        }
        var shell = new ShellViewModel(Dispatcher.CurrentDispatcher, recorder, recorder, canElevate ? Open : null);
        shell.ConfirmHandler = (_, _, _) => { confirmations++; return Task.FromResult(confirm); };
        var host = new Window { DataContext = shell };
        try
        {
            shell.SelectWorkspace(Workspace.Burn);
            Refresh(DriveState.Denied, canElevate);
            Require(confirmations == 0 && launches == 0, "queries never prompt or launch");
            if (!canElevate) return;

            var burn = Show(new BurnView(shell.Burn), "drive-access-burn");
            var calibration = Show(new CalibrationView(shell.Calibration), "drive-access-calibration");
            Refresh(DriveState.Disconnected, false);
            Require(burn.Visibility == Visibility.Collapsed && calibration.Visibility == Visibility.Collapsed,
                "a refresh hides both bound buttons when the drive is gone");
            Refresh(DriveState.Empty, false);
            Require(shell.Drive.HasDrive && !shell.Drive.HasMedia, "an empty tray is a normal state");
            Refresh(DriveState.MediaDenied, true);
            Refresh(DriveState.Ready, false);
            Refresh(DriveState.Denied, true);
            Require(confirmations == 0 && launches == 0, "repeated failures still wait for user action");

            shell.SelectWorkspace(Workspace.Calibration);
            shell.Calibration.Parameters.DvdOuterRadius = "57.125";
            var button = (Button)calibration.Content;
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
            shell.SetBusy(true);
            Require(!button.IsEnabled, "a running job blocks elevation");
            shell.SetBusy(false);
            Click();
            Require(confirmations == 1 && launches == 0, "declining the in-app prompt stops before UAC");
            confirm = true;
            Click();
            Require(launches == 1 && button.IsEnabled && shell.Calibration.ShowDriveElevation,
                "cancelling UAC permits retry");
            invoke.Invoke();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(!button.IsEnabled && !shell.Burn.RefreshDevicesCommand.CanExecute(null)
                && !shell.Calibration.ReadDiscSectorsCommand.CanExecute(null) && !shell.IsBusy,
                "recorder commands stay disabled during handoff");
            ready.SetResult();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(confirmations == 3 && launches == 2 && shell.Calibration.Parameters.DvdOuterRadius == "57.125"
                && shell.Burn.RefreshDevicesCommand.CanExecute(null) && shell.Calibration.ReadDiscSectorsCommand.CanExecute(null),
                "retry launches exactly once and leaves unsaved calibration edits intact");

            shell.RestoreElevationSnapshotAsync(copy ?? throw new InvalidOperationException("No elevation snapshot."))
                .GetAwaiter().GetResult();
            shell.SelectWorkspace(Workspace.Burn);
            Refresh(DriveState.Denied, false);
            Require(shell.IsElevatedRestart && !shell.OpenElevatedCommand.CanExecute(null), "no repeated elevation");

            void Click()
            {
                invoke.Invoke();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                shell.OpenElevatedCommand.ExecutionTask?.GetAwaiter().GetResult();
            }
        }
        finally
        {
            host.Close();
            shell.Drive.OnWindowClosed();
            shell.Calibration.OnWindowClosed();
            shell.LivePreview.OnWindowClosed();
        }

        void Refresh(DriveState state, bool expected)
        {
            recorder.State = state;
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            shell.Burn.RefreshDevicesAsync().GetAwaiter().GetResult();
            if (shell.Burn.SelectedDevice is not null)
                shell.Burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            shell.Calibration.ReadDiscSectorsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Require(shell.Drive.ShowDriveElevation == expected && shell.Burn.ShowDriveElevation == expected
                && shell.Calibration.ShowDriveElevation == expected, $"drive, burn and calibration agree for {state}");
        }

        VisibilityGate Show(FrameworkElement view, string name)
        {
            host.Content = view;
            view.Measure(new Size(1200, 900));
            view.Arrange(new Rect(0, 0, 1200, 900));
            view.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            var gate = Gates(view).Single(g => g.Content is Button b && ReferenceEquals(b.Command, shell.OpenElevatedCommand));
            Require(gate.Visibility == Visibility.Visible && gate.ActualWidth > 0, name);
            UiLayoutSnapshot.Save(view, name);
            return gate;
        }
    }

    private static IEnumerable<VisibilityGate> Gates(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is VisibilityGate gate) yield return gate;
            foreach (var nested in Gates(child)) yield return nested;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Drive elevation: " + message);
    }

    private enum DriveState { Denied, Disconnected, Empty, MediaDenied, Ready }

    private sealed class Recorder : IOpticalDiscBurner, IOpticalDriveProbe
    {
        internal DriveState State { get; set; }
        private static readonly OpticalDriveInfo Drive = new("test", "USB", "Recorder", "1", []);

        public Task<OpticalDriveProbeResult> ProbeAsync(string? preferredDeviceId = null,
            CancellationToken cancellationToken = default) => Task.FromResult<OpticalDriveProbeResult>(State switch
            {
                DriveState.Denied or DriveState.MediaDenied => throw new UnauthorizedAccessException(),
                DriveState.Disconnected => new([], null, null),
                _ => new([Drive], Drive, null)
            });

        public Task<IReadOnlyList<OpticalBurnDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpticalBurnDevice>>(State switch
            {
                DriveState.Denied => throw new UnauthorizedAccessException(),
                DriveState.Disconnected => [],
                _ => [new(Drive.Id, Drive.Product, [])]
            });

        private Task<T> Read<T>(T result) => State switch
        {
            DriveState.Empty => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.NoMedia),
            DriveState.MediaDenied => throw new InvalidOperationException("read", new UnauthorizedAccessException()),
            _ => Task.FromResult(result)
        };

        public Task<IReadOnlyList<OpticalWriteSpeed>> GetSupportedWriteSpeedsAsync(string deviceId,
            OpticalBurnMediaKind mediaKind, CancellationToken cancellationToken = default)
            => Read<IReadOnlyList<OpticalWriteSpeed>>([new(300, false)]);
        public Task<OpticalMediaCapacity> GetMediaCapacityAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => Read(new OpticalMediaCapacity(359845, 359843));
        public Task<long> GetMediaSectorCountAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OpticalBurnResult> BurnAsync(OpticalBurnRequest request, IProgress<OpticalBurnProgress>? progress = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
