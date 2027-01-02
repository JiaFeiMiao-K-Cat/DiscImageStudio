using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using DiscImageStudio;
using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

internal static class DriveElevationTests
{
    internal static void Run()
    {
        Task run = Task.CompletedTask;
        WpfTestHost.Run(() => run = CheckRestartAsync());
        run.GetAwaiter().GetResult();
        Console.WriteLine("drive-elevation: private pipe, unsaved edits, calibration drafts and frozen target passed");
    }

    private static async Task CheckRestartAsync()
    {
        await CheckWindowHandoffAsync();
        var recorder = new OfflineRecorder();
        ShellViewModel NewShell() => new(Dispatcher.CurrentDispatcher, recorder, new SnapshotOpticalDriveProbe("none"));
        var original = NewShell();
        var copy = NewShell();
        var standalone = NewShell();
        var missing = NewShell();
        var directory = Directory.CreateTempSubdirectory("disc-restart-");
        try
        {
            original.SelectWorkspace(Workspace.Calibration);
            original.Calibration.SelectedDiscType = "DVD";
            original.Calibration.Parameters.DvdPitchLinear = "-1.2e";
            var setup = original.CaptureElevationSnapshot();
            await CheckPeerAsync(setup);
            await TransferAsync(setup, standalone);
            Require(!standalone.IsProjectOpen && standalone.Calibration.Target is null
                && standalone.Calibration.IsDvdSetup && standalone.Calibration.Parameters.DvdPitchLinear == "-1.2e",
                "setup before target creation accepts unfinished text");

            // Seed a project without registering test files in the real recent list.
            string asset = Path.Combine(FindRoot(), "src", "DiscImageStudio.App", "Assets", "DiscImageStudio-256.png");
            var doc = new ProjectDocument(2, "Unsaved", "dvd", new(24, 58, 2295104),
                [new("1", "Logo", asset, true, 1, -2, 5, .7)], new("original.iso", false, "", "DISC", false),
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            string path = Path.Combine(directory.FullName, "resume.discproj");
            ProjectJsonStore.Save(path, doc);
            byte[] baseline = File.ReadAllBytes(path);
            var draft = new ProjectDraft(doc, DiscInputSnapshot.Capture(original.State), false, 0,
                doc.Outputs.OutputPath, "", "1200", "4", "24", "58", "0", "0", "0", path);
            await original.RestoreElevationSnapshotAsync(setup with { Project = draft, Workspace = Workspace.Design });
            Require(original.ProjectFilePath == path && !original.IsDirty, "clean project and original path");
            original.Design.Layers[0].RotationDeg = 67;
            original.State.DvdPitchCubic = "-1.2e";
            original.State.DvdOutputPath = "";
            original.State.DvdActualOuterRadius = "56.987";
            original.State.ToneBrightness = 20;
            var model = original.Calibration;
            model.Parameters.SelectedDvdPreset = model.Parameters.DvdPresets.Single(p => p.Id == "dvd-5-80mm");
            model.SelectFineModeCommand.Execute(null);
            model.CreateTargetCommand.Execute(null);
            var target = model.Target ?? throw new InvalidOperationException(model.LastStatusMessage);
            model.Parameters.DvdOuterRadius = "37.123";
            model.SelectedDiscType = "BD";
            model.OutputPath = "next.iso";
            original.NavigateTo(Workspace.CalibrationBurn);
            original.CalibrationBurn.AllowRewritableOverwrite = original.CalibrationBurn.ConfirmChecked = true;
            var state = original.CaptureElevationSnapshot();
            await TransferAsync(state, copy);
            Require(copy.IsElevatedRestart && copy.IsDirty && copy.ProjectFilePath == path
                && copy.Design.SelectedLayer?.Id == "1" && copy.State.DvdPitchCubic == "-1.2e"
                && copy.CurrentWorkspace == Workspace.CalibrationBurn && copy.Design.SelectedLayer?.RotationDeg == 67
                && copy.State.DvdOutputPath == "" && copy.State.DvdActualOuterRadius == "56.987"
                && copy.State.ToneBrightness == 20, "unsaved layer, draft outputs, tone, preview and page restored");
            Require(copy.Calibration.IsBluRaySetup && copy.Calibration.IsFineMode
                && copy.Calibration.Target?.Id == target.Id && copy.Calibration.OutputPath == "next.iso"
                && copy.Calibration.Parameters.DvdOuterRadius == "37.123", "live setup is separate from the frozen target");
            Require(!copy.CalibrationBurn.AllowRewritableOverwrite && !copy.CalibrationBurn.ConfirmChecked
                && !copy.Burn.ConfirmChecked && !copy.Burn.IsBurnRunning, "write permissions are never transferred");
            Require(File.ReadAllBytes(path).SequenceEqual(baseline), "restoring never writes the original file");
            copy.ReturnFromCalibrationCommand.Execute(null);
            Require(copy.CurrentWorkspace == Workspace.Design, "return page survives restart");

            var bad = state.Project! with { Document = doc with { Layers = [doc.Layers[0] with { ImagePath = asset + ".missing" }] } };
            await CheckFailedRestoreAsync(state with { Project = bad }, missing);
            Require(original.IsDirty && original.Design.HasLayers && !missing.IsProjectOpen,
                "missing assets leave the original intact");
        }
        finally
        {
            directory.Delete(recursive: true);
            foreach (var shell in new[] { original, copy, standalone, missing })
            {
                shell.Drive.OnWindowClosed();
                shell.Design.OnWindowClosed();
                shell.Calibration.OnWindowClosed();
                shell.LivePreview.OnWindowClosed();
            }
        }
    }

    private static async Task CheckFailedRestoreAsync(ElevationSnapshot state, ShellViewModel replacement)
    {
        Guid id = Guid.NewGuid();
        using var server = DriveElevation.CreateServer(id);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sent = DriveElevation.SendAsync(server, Environment.ProcessId, state, timeout.Token);
        try
        {
            await DriveElevation.ReceiveAsync(id, replacement.RestoreElevationSnapshotAsync);
            throw new InvalidOperationException("An incomplete design must not reach the burner.");
        }
        catch (FileNotFoundException) { }
        try
        {
            await sent;
            throw new InvalidOperationException("The original must not exit on a failed restore.");
        }
        catch (InvalidDataException) { }
    }

    private static async Task CheckWindowHandoffAsync()
    {
        // No Show(), real drive access, or operating system elevation in this test.
        var handoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(new AppSettings(), new AppSettingsStore(),
            new SnapshotOpticalDriveProbe("none"), _ => handoff.Task);
        var shell = (ShellViewModel)window.DataContext;
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        shell.ConfirmHandler = (_, _, _) => Task.FromResult(true);
        shell.SelectWorkspace(Workspace.Calibration);
        shell.Calibration.Parameters.DvdPitchLinear = "-1.2e";
        shell.Calibration.ShowDriveElevation = true;
        try
        {
            foreach (Exception? result in new Exception?[] { new Win32Exception(1223), new IOException(), null })
            {
                handoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task restart = shell.OpenElevatedCommand.ExecuteAsync(null);
                Require(!window.IsEnabled && !closed && !restart.IsCompleted, "wait for administrator acknowledgement");
                window.Close();
                Require(!closed, "reject premature close during handoff");
                if (result is not null) handoff.SetException(result);
                else handoff.SetResult();
                await restart;
                if (result is not null)
                    Require(!closed && window.IsEnabled && shell.OpenElevatedCommand.CanExecute(null)
                        && shell.Calibration.Parameters.DvdPitchLinear == "-1.2e", "cancel or failure unlocks the editor");
                else Require(closed, "successful handoff closes the old window");
            }
        }
        finally
        {
            handoff.TrySetException(new IOException());
            if (!closed) window.Close();
        }
    }

    // Exercise the Windows pipe and process checks across a real process boundary
    // with the test host on both ends. Never start the product or request elevation.
    private static async Task CheckPeerAsync(ElevationSnapshot state)
    {
        Guid id = Guid.NewGuid();
        using var server = DriveElevation.CreateServer(id);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileName(start.FileName).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(DriveElevationTests).Assembly.Location);
        start.ArgumentList.Add("--test-restart-receiver");
        start.ArgumentList.Add(id.ToString("N"));
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await DriveElevation.SendAsync(server, child.Id, state, timeout.Token);
        await child.WaitForExitAsync(timeout.Token);
        Require(child.ExitCode == 0, "cross-process handoff");
    }

    internal static void Receive(Guid id) => DriveElevation.ReceiveAsync(id, state =>
    {
        Require(state.Workspace == Workspace.Calibration && state.Project is null
            && state.Calibration.Inputs.Dvd.Linear == "-1.2e", "child received calibration draft");
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();

    private static async Task TransferAsync(ElevationSnapshot state, ShellViewModel destination)
    {
        Guid id = Guid.NewGuid();
        var info = DriveElevation.StartInfo(id);
        Require(info.FileName == Environment.ProcessPath && info.UseShellExecute && info.Verb == "runas"
            && info.ArgumentList.SequenceEqual([DriveElevation.Argument, id.ToString("N")]), "fixed executable and opaque argument");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var server = DriveElevation.CreateServer(id);
        var sent = DriveElevation.SendAsync(server, Environment.ProcessId, state, timeout.Token);
        try { await DriveElevation.ReceiveAsync(id, destination.RestoreElevationSnapshotAsync); }
        finally { timeout.CancelAfter(TimeSpan.FromSeconds(2)); }
        await sent;
    }

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "DiscImageStudio.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException();
    }

    private static void Require(bool value, string description)
    {
        if (!value) throw new InvalidOperationException("Administrator restart: " + description);
    }

    private sealed class OfflineRecorder : IOpticalDiscBurner
    {
        public Task<IReadOnlyList<OpticalBurnDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpticalBurnDevice>>([]);
        public Task<long> GetMediaSectorCountAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OpticalWriteSpeed>> GetSupportedWriteSpeedsAsync(string deviceId,
            OpticalBurnMediaKind mediaKind, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OpticalBurnResult> BurnAsync(OpticalBurnRequest request, IProgress<OpticalBurnProgress>? progress = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
