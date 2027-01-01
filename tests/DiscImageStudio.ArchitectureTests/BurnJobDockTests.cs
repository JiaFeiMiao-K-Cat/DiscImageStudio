using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

internal static class BurnJobDockTests
{
    internal static void Run()
    {
        Exception? error = null;
        Thread thread = new(() =>
        {
            try { RunOnSta(); }
            catch (Exception exception) { error = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
        Console.WriteLine("burn-job-dock: passed (standalone telemetry, navigation, cancellation, failure, output isolation, late callbacks, artwork preparation, CD/DVD color capacity, 8/12 cm artwork checks and CD-RW erase confirmation; no device access)");
    }

    private static void RunOnSta()
    {
        string directory = Path.Combine(Path.GetTempPath(), "burn-job-dock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ShellViewModel? shell = null;
        using ControlledBurner burner = new();
        try
        {
            shell = new ShellViewModel(Dispatcher.CurrentDispatcher, burner, burner);
            shell.NavigateTo(Workspace.Calibration);
            Require(!shell.IsProjectOpen && shell.IsJobDockVisible, "standalone calibration has the shared dock");
            shell.Calibration.Parameters.BdTotalSectors = "64";
            shell.Calibration.Parameters.BdUsableSectors = "64";
            shell.Calibration.SelectedDiscType = "BD";
            shell.Calibration.SelectFineModeCommand.Execute(null);
            shell.Calibration.EnsureTarget();
            shell.Calibration.SaveSessionTo(Path.Combine(directory, "target.calibration.json"));
            shell.NavigateTo(Workspace.CalibrationBurn);
            shell.ConfirmHandler = (_, _, _) => Task.FromResult(true);

            string previousOutput = Path.Combine(directory, "previous.iso");
            shell.RegisterOutput(previousOutput);
            Require(shell.ResultActionsVisibility == Visibility.Visible, "a generated file has output actions");
            BurnViewModel burn = shell.CalibrationBurn;
            Require(!burn.EjectOnSuccess && !shell.Burn.EjectOnSuccess, "ejecting is off by default on both streaming burn pages");
            burn.EjectOnSuccess = true;
            Task successful = Start(burn);
            Require(burner.EjectOnSuccess, "an enabled eject option reaches the streaming burn request");
            Require(shell.IsBusy && shell.IsJobRunning && burn.IsBurnRunning && !shell.Burn.IsBurnRunning,
                "the calibration burn occupies the shell independently of project burning");
            Require(shell.IsBurnTelemetryVisible && shell.JobProgressValue == 0
                && shell.ResultActionsVisibility == Visibility.Collapsed
                && shell.CancelJobCommand.CanExecute(null) && shell.CancelJobVisibility == Visibility.Visible,
                "the shared dock owns progress and cancellation without claiming the previous file");

            burner.Report("transfer", "producer transferred all bytes", burner.TotalBytes);
            DrainDispatcher();
            Require(shell.JobProgressValue == 0, "producer transfer cannot advance device-written progress");
            burner.Report("write", "device acknowledged one quarter", burner.TotalBytes / 4, 9_000_000);
            DrainDispatcher();
            Require(shell.JobProgressValue == 25 && shell.BurnMultiplierText == "2.0×"
                && shell.LogText.Contains("device acknowledged one quarter", StringComparison.Ordinal),
                "device measurements and diagnostic logs reach the shared dock");
            foreach (string stage in new[] { "finalize", "write-complete", "verify", "flush", "close-track", "close-disc", "release" })
            {
                string message = "recorder phase: " + stage;
                burner.Report(stage, message, burner.TotalBytes);
                DrainDispatcher();
                Require(shell.IsBusy && shell.IsJobRunning && burn.IsBurnRunning && !shell.JobHasResult
                    && shell.JobProgressValue == 25 && shell.BurnMultiplierText == "—×"
                    && shell.JobStatusText == message && shell.LogText.Contains(message, StringComparison.Ordinal),
                    stage + " updates the dock and log without prematurely completing the burn");
            }
            burner.Report("diagnostic", "release result and last written LBA", burner.TotalBytes);
            DrainDispatcher();
            Require(shell.LogText.Contains("release result and last written LBA", StringComparison.Ordinal),
                "final diagnostics remain visible after the write-complete event");
            shell.NavigateTo(Workspace.Home);
            Require(shell.IsJobDockVisible && shell.CancelJobCommand.CanExecute(null),
                "returning Home cannot hide an active burn or its cancel action");
            IProgress<OpticalBurnProgress> oldProgress = burner.Progress!;
            burner.Succeed();
            Wait(successful);
            Require(!shell.IsBusy && !shell.IsJobDockVisible && shell.JobHasResult
                && shell.JobProgressValue == 100 && !shell.CancelJobCommand.CanExecute(null),
                "successful completion releases the shell and hides the idle Home dock");
            Require(shell.ResultActionsVisibility == Visibility.Collapsed
                && shell.CanPreviewLastOutput && shell.OpenOutputEnabled
                && (string?)typeof(ShellViewModel).GetField("_lastOutputPath", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(shell) == previousOutput,
                "burning preserves the prior file without advertising it as a new output");
            string completedLog = shell.LogText;
            string completedStatus = shell.JobStatusText;
            oldProgress.Report(new("diagnostic", "late completed callback", 1, burner.TotalBytes));
            DrainDispatcher();
            Require(shell.LogText == completedLog && shell.JobStatusText == completedStatus && shell.JobProgressValue == 100,
                "callbacks arriving after completion cannot alter the recorded outcome");

            shell.RegisterOutput(Path.Combine(directory, "newly-exported.iso"));
            Require(!shell.IsBurnTelemetryVisible && shell.ResultActionsVisibility == Visibility.Visible
                && shell.JobStatusText.Contains("newly-exported.iso", StringComparison.Ordinal),
                "registering a new file replaces the completed burn telemetry and restores file result actions");

            shell.NavigateTo(Workspace.CalibrationBurn);
            Require(shell.IsJobDockVisible, "returning to calibration exposes the completed burn log");
            burner.DelayCancellation = true;
            burn.EjectOnSuccess = false;
            Task cancelled = Start(burn);
            Require(!burner.EjectOnSuccess, "turning off eject updates the next streaming burn request");
            oldProgress.Report(new("write", "callback from previous burn", burner.TotalBytes, burner.TotalBytes));
            DrainDispatcher();
            Require(shell.JobProgressValue == 0 && !shell.LogText.Contains("callback from previous burn", StringComparison.Ordinal),
                "callbacks from an earlier burn cannot update a later burn");
            burner.Report("write", "device acknowledged half", burner.TotalBytes / 2, 9_000_000);
            DrainDispatcher();
            string writingStatus = shell.JobStatusText;
            shell.CancelJobCommand.Execute(null);
            string cancellationStatus = shell.JobStatusText;
            Require(burner.CancellationRequested && shell.IsBusy && !cancelled.IsCompleted
                && cancellationStatus != writingStatus,
                "a cancellation request remains active until the recorder actually stops");
            burner.Report("write", "device continues writing while stopping", burner.TotalBytes * 3 / 4, 9_000_000);
            DrainDispatcher();
            Require(shell.JobProgressValue == 75 && shell.JobStatusText == cancellationStatus,
                "device progress continues after cancellation without replacing the stopping message");
            burner.Report("finalize", "device finishes closing after cancellation", burner.TotalBytes * 3 / 4);
            DrainDispatcher();
            Require(shell.JobProgressValue == 75 && shell.JobStatusText == cancellationStatus,
                "late finalization keeps the cancellation message until the recorder exits");
            burner.Report("release", "device releases after cancellation", burner.TotalBytes * 3 / 4);
            DrainDispatcher();
            Require(shell.JobStatusText == cancellationStatus
                && shell.LogText.Contains("device releases after cancellation", StringComparison.Ordinal),
                "release diagnostics stay visible without replacing the stopping message");
            shell.SetLastOutputPath(Path.Combine(directory, "preview-during-burn.png"));
            Require(shell.IsBurnTelemetryVisible && shell.JobProgressValue == 75
                && shell.JobStatusText == cancellationStatus && !shell.HasJobOutput
                && shell.ResultActionsVisibility == Visibility.Collapsed,
                "exporting a preview cannot replace an active burn's telemetry or cancellation status");
            burner.FinishCancellation();
            Wait(cancelled);
            Require(burner.CancellationRequested && !shell.IsBusy && !burn.IsBurnRunning
                && !shell.JobHasResult && shell.JobProgressValue == 75
                && shell.CancelJobVisibility == Visibility.Collapsed,
                "the dock cancels the active calibration recorder and preserves the last device-written count");
            Require(shell.LogText.Contains("OperationCanceledException", StringComparison.Ordinal)
                && shell.LogText.Contains("HRESULT=", StringComparison.Ordinal)
                && shell.LogText.Contains("Burn.CancellationContext", StringComparison.Ordinal)
                && shell.LogText.Contains("release context preserved", StringComparison.Ordinal),
                "cancellation retains the exception type, HRESULT, inner details and attached recorder context");

            shell.IsJobDockExpanded = false;
            burner.DelayCancellation = false;
            Task failed = Start(burn);
            COMException recorderError = new("feature page is not current", unchecked((int)0xC0AA020B));
            recorderError.Data["Burn.LastWrittenLba"] = 12345;
            IOException writeError = new("memory recorder failed", recorderError);
            writeError.Data["Burn.Operation"] = "IDiscFormat2Data.Write";
            burner.Fail(writeError);
            Wait(failed);
            Require(!shell.IsBusy && !shell.JobHasResult && shell.IsJobDockExpanded
                && shell.LogText.Contains("memory recorder failed", StringComparison.Ordinal),
                "a failed recording releases the shell and expands its shared error log");
            Require(shell.LogText.Contains("0xC0AA020B", StringComparison.Ordinal)
                && shell.LogText.Contains("feature page is not current", StringComparison.Ordinal)
                && shell.LogText.Contains("Burn.LastWrittenLba: 12345", StringComparison.Ordinal)
                && shell.LogText.Contains("Burn.Operation: IDiscFormat2Data.Write", StringComparison.Ordinal)
                && shell.LogText.Contains("ControlledBurner.Fail", StringComparison.Ordinal),
                "the shared failure log retains inner HRESULTs, captured context and the throwing stack frame");
            Require(!shell.Toasts[^1].Message.Contains("0xC0AA020B", StringComparison.Ordinal)
                && !shell.Toasts[^1].Message.Contains("ControlledBurner", StringComparison.Ordinal),
                "full diagnostics remain in the task log rather than the brief failure toast");

            shell.Calibration.Parameters.CdSectors = "64";
            shell.Calibration.Parameters.CdUsableSectors = "64";
            shell.Calibration.SelectedDiscType = "CD";
            shell.Calibration.SelectFineModeCommand.Execute(null);
            shell.Calibration.CreateTargetCommand.Execute(null);
            shell.Calibration.SaveSessionTo(Path.Combine(directory, "cd-rw.calibration.json"));
            burner.RequiresErase = true;
            List<string> confirmations = [];
            shell.ConfirmHandler = (_, message, _) =>
            {
                confirmations.Add(message);
                return Task.FromResult(confirmations.Count == 1);
            };
            Task cdRw = Start(burn);
            Require(burner.Request is { MediaKind: OpticalBurnMediaKind.CdAudio, ConfirmCdRwErase: not null, ConfirmDvdDataLoss: null }
                && confirmations.Count == 1 && confirmations[0].Contains("擦除已有数据前会另行确认", StringComparison.Ordinal),
                "a used CD-RW carries a separate erase confirmation after the normal burn confirmation");
            Task<bool> eraseDecision = Task.Run(burner.Request.ConfirmCdRwErase!);
            Wait(eraseDecision);
            Require(!eraseDecision.Result && confirmations.Count == 2
                && confirmations[1].Contains("CD-RW", StringComparison.Ordinal)
                && confirmations[1].Contains("Memory recorder", StringComparison.Ordinal),
                "the erase dialog identifies the disc and recorder and relays a refusal to the worker");
            burner.Fail(new OperationCanceledException("Erase declined by user."));
            Wait(cdRw);
            Require(!shell.IsBusy && !shell.JobHasResult, "declining erase ends the recording as canceled");

            TestArtworkBurn(shell, burner, directory);

            shell.BeginDockJob("new calibration calculation", determinate: false);
            Require(!shell.IsBurnTelemetryVisible && shell.JobProgressValue == 0
                && shell.ResultActionsVisibility == Visibility.Collapsed,
                "a subsequent calibration task replaces stale burn telemetry without exposing a stale file");
        }
        finally
        {
            shell?.Calibration.OnWindowClosed();
            shell?.LivePreview.OnWindowClosed();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            CultureInfo.CurrentCulture = previousCulture;
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void TestArtworkBurn(ShellViewModel shell, ControlledBurner burner, string directory)
    {
        string previousCache = TempFiles.LivePreviewDirectory;
        bool sawArtwork = false;
        bool cancelArtwork = false;
        void ObserveDock(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(ShellViewModel.JobStatusText) || shell.JobStatusText != L.T("Burn.PreparingArtwork")) return;
            sawArtwork = shell.IsJobProgressIndeterminate && shell.IsJobRunning && shell.CancelJobCommand.CanExecute(null);
            if (sawArtwork && cancelArtwork) shell.CancelJobCommand.Execute(null);
        }

        shell.PropertyChanged += ObserveDock;
        try
        {
            string cache = Path.Combine(directory, "artwork-cache");
            Require(TempFiles.TryConfigureCacheDirectory(cache) == cache, "artwork fixture has a private cache");
            string image = Path.Combine(directory, "layer.png");
            RasterCodec.SavePng(image, 2, 2, [0, 255, 255, 0], grayscale: true);
            shell.State.GenerationCanvasSize = 64;
            shell.Design.LoadLayers([new("layer", "Artwork", image, true, 0, 0, 0, 1)]);
            shell.NavigateTo(Workspace.Burn);
            string composite = TempFiles.GetCacheFilePath("design-composite-cd-export-64.png");
            int writes = 0, prompts = 0;
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            burner.WriteStarted = () => { writes++; started.TrySetResult(); };
            TaskCompletionSource queried = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<OpticalMediaCapacity> capacity = new(TaskCreationOptions.RunContinuationsAsynchronously);
            burner.CapacityQuery = _ => { queried.TrySetResult(); return capacity.Task; };
            TaskCompletionSource prompted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
            shell.ConfirmHandler = (_, _, _) => { prompts++; prompted.TrySetResult(); return decision.Task; };
            bool StillIdle() => writes == 0 && !shell.Design.HasCachedArtwork && !File.Exists(composite)
                && !sawArtwork && !shell.IsJobRunning;

            Task declined = Start(shell.Burn);
            Wait(queried.Task);
            Require(prompts == 0 && StillIdle(), "a pending capacity query leaves the artwork and recorder idle");
            capacity.SetResult(new(64, 64));
            Wait(prompted.Task);
            Require(prompts == 1 && StillIdle(), "the recorder's capacity is known before confirming or preparing artwork");
            decision.SetResult(false);
            Wait(declined);
            Require(StillIdle(), "declining the burn leaves the recorder, artwork and job dock idle");

            shell.ConfirmHandler = (_, _, _) => { prompts++; return Task.FromResult(true); };
            Task accepted = Start(shell.Burn);
            Wait(started.Task);
            Require(prompts == 2 && sawArtwork && writes == 1
                && !File.Exists(composite) && shell.Design.HasCachedArtwork
                && shell.Design.EnsureExportCompositeAsync().GetAwaiter().GetResult().LoadBgra32() is { Width: 64, Height: 64 },
                "the confirmed burn shows cancellable indeterminate artwork preparation and submits one write");
            burner.Succeed();
            Wait(accepted);

            shell.Design.Layers[0].TranslateXMm = 1;
            sawArtwork = false;
            cancelArtwork = true;
            Task canceled = Start(shell.Burn);
            Wait(canceled);
            Require(prompts == 3 && sawArtwork && writes == 1 && !File.Exists(composite) && !shell.IsBusy && !shell.JobHasResult,
                "canceling from the artwork preparation status prevents compositing and writing");

            cancelArtwork = false;
            TestColorBurnCapacity(shell, burner, directory);
        }
        finally
        {
            shell.PropertyChanged -= ObserveDock;
            burner.CapacityQuery = null;
            burner.WriteStarted = null;
            shell.Design.OnWindowClosed();
            Wait(shell.Design.WaitForPendingWorkAsync());
            TempFiles.TryConfigureCacheDirectory(previousCache);
        }
    }

    private static void TestColorBurnCapacity(ShellViewModel shell, ControlledBurner burner, string directory)
    {
        string confirmation = string.Empty;
        shell.ConfirmHandler = (_, message, _) => { confirmation = message; return Task.FromResult(true); };
        var presets = DiscPresetJsonStore.LoadBuiltIn();
        var dvd = presets.DvdPresets.Single(p => p.Id == "ritek-dvd-r-e-series");
        UseProject(ProjectDocument.DvdFamily, new(dvd.InnerRadiusMm, dvd.OuterRadiusMm, dvd.TotalSectors,
            dvd.PitchLinear, dvd.PitchQuadratic, dvd.PitchCubic, dvd.UsableSectors));
        foreach (var (total, free) in new[] { (2_298_496, 2_298_496), (2_298_496, 2_297_888), (2_297_888, 2_297_888) })
        {
            OpticalBurnRequest request = Record(new(total, free));
            Require(request is { MediaKind: OpticalBurnMediaKind.DvdData, RequireBlankDvdR: true, RequiredDvdRwMediaId: null }
                && request.ContentLength == 2_297_888L * 2048,
                "all DVD-R capacity reports in #452 preserve the geometry and fixed RGBK payload");
        }
        RejectDisc(new(2_298_496, 2_297_887));

        var rw = presets.DvdPresets.Single(p => p.Id == "verbatim-dvd-rw-43284-43285");
        UseProject(ProjectDocument.DvdFamily, new(rw.InnerRadiusMm, rw.OuterRadiusMm, rw.TotalSectors,
            rw.PitchLinear, rw.PitchQuadratic, rw.PitchCubic, rw.UsableSectors));
        var rewrite = Record(WindowsImapiBurner.ReadDvdMediaCapacity(0xA, 0x4000, 2_297_888, 0, requiresErase: true));
        Require(rewrite is { RequireBlankDvdR: false, RequiredDvdRwMediaId: "MCC 01RW4X", ConfirmDvdDataLoss: not null },
            "a finalized DVD-RW in #466 reaches the recorder with MID and erase confirmation checks");

        var mini = presets.DvdPresets.Single(p => p.Id == "dvd-5-80mm");
        UseProject(ProjectDocument.DvdFamily, new(mini.InnerRadiusMm, mini.OuterRadiusMm, mini.TotalSectors,
            UsableSectors: mini.UsableSectors));
        shell.State.DvdUseRgbk = false;
        Require(shell.Export.CanEditDvdRgbkMode && shell.Burn.CanEditDvdRgbkMode,
            "the 8 cm DVD preset allows enabling color in both workspaces");
        shell.Export.State.DvdUseRgbk = true;
        Require(shell.Export.GenerateCommand.CanExecute(null) && shell.Burn.IsDvdRgbk
            && shell.LivePreview.IsDvdRgbkDesignPreview && !shell.Burn.CanEditDvdReadCompatibility,
            "8 cm color mode is shared by export, burn and design projection and excludes read compatibility");
        var blank = Record(WindowsImapiBurner.ReadDvdMediaCapacity(0x6, 0x2, 714_544, 713_936));
        Require(blank is { MediaKind: OpticalBurnMediaKind.DvdData, RequireBlankDvdR: false, RequiredDvdRwMediaId: null,
                OverwriteRewritableMedia: false, ConfirmDvdDataLoss: null } && blank.ContentLength == 713_936L * 2048,
            "a blank 8 cm DVD+R accepts the complete RGBK output without a measured media requirement");
        RejectDisc(WindowsImapiBurner.ReadDvdMediaCapacity(0x6, 0x2, 714_544, 713_935));

        // A new measurement must not inherit the original preset's DVD-RW media ID.
        UseProject(ProjectDocument.DvdFamily, new(rw.InnerRadiusMm, rw.OuterRadiusMm - .01, rw.TotalSectors,
            rw.PitchLinear, rw.PitchQuadratic, rw.PitchCubic, rw.UsableSectors));
        foreach (int mediaType in new[] { 0x7, 0xA }) // DVD+RW and DVD-RW
        {
            var used = Record(WindowsImapiBurner.ReadDvdMediaCapacity(mediaType, 0x1, 2_297_888, 0, requiresErase: true));
            Require(used is { RequireBlankDvdR: false, RequiredDvdRwMediaId: null,
                    OverwriteRewritableMedia: false, ConfirmDvdDataLoss: not null } && used.ContentLength == 2_297_888L * 2048,
                "custom DVD RGBK retains the output length and requires separate confirmation for used DVD±RW media");
        }

        var cd = presets.CdPresets.Single(p => p.Id == "verbatim-azo-43438");
        UseProject(ProjectDocument.CdFamily, new(cd.InnerRadiusMm, cd.OuterRadiusMm, cd.Sectors,
            cd.PitchLinear, cd.PitchQuadratic, cd.PitchCubic, cd.UsableSectors));
        foreach (var (leadOut, total, output) in new[] { ("79m59s74f", 359_849, 359_846), ("79m59s72f", 359_847, 359_845) })
        {
            CdAtipInfo actual = new("97m34s23f", leadOut, total, IsRewritable: false);
            OpticalBurnRequest request = Record(new(total, total - 2) { CdAtip = actual });
            Require(request.MediaKind == OpticalBurnMediaKind.CdAudio && request.RequiredCdAtip == actual
                && request.ContentLength == output * 2352L,
                "CD RGBK locks the loaded ATIP and respects both the preset and medium limits");
            Require(confirmation.Contains(L.Format("CdRgbk.CapacityDifference", cd.Sectors, total), StringComparison.Ordinal)
                && confirmation.Contains(L.T("CdRgbk.OuterEdgeClipped"), StringComparison.Ordinal) == (output < cd.UsableSectors),
                "the confirmation reports the capacity difference and warns of cropping only for shortened artwork");
        }

        foreach (var sample in BurnDiameterCase.All())
        foreach (bool color in new[] { false, true })
        {
            // A partial write on a 12 cm disc can fit on a mini disc. Reject that
            // mismatch by diameter even when the RGBK capacity check would pass.
            ProjectGeometry geometry = sample.Mini ? sample.Geometry
                : sample.Geometry with { UsableSectors = 65_536 };
            UseProject(sample.Family, geometry, color);
            string context = sample.Name + (color ? " color" : " monochrome");
            Require((shell.Burn.IsCdRgbk || shell.Burn.IsDvdRgbk || shell.Burn.UseBluRayDiffraction) == color,
                context + " uses the selected drawing mode");
            RejectDisc(sample.WrongSize, context + " wrong-size disc rejected before confirmation");
            var accepted = Record(sample.MatchingSize);
            Require(accepted.MediaKind == sample.Kind && accepted.ContentLength == geometry.UsableSectors * sample.SectorBytes
                && accepted.ExpectedMediaTotalSectors == sample.MatchingSize.TotalSectors,
                context + " same-size disc preserves the requested length");
        }

        void UseProject(string family, ProjectGeometry geometry, bool color = true)
        {
            bool cdProject = family == ProjectDocument.CdFamily;
            ProjectDocument project = new(ProjectJsonStore.CurrentSchemaVersion, "RGBK", family, geometry, [],
                new(Path.Combine(directory, cdProject ? "color.wav" : "color.iso"), cdProject, "", "RGBK", cdProject,
                    DvdUseRgbk: color && family == ProjectDocument.DvdFamily, CdUseRgbk: color && cdProject),
                null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
                BluRay: family == ProjectDocument.BluRayFamily ? new(UseDiffraction: color) : null);
            // Keep the existing tiny artwork and avoid adding the fixture to recent projects.
            typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.CurrentProject))!.SetValue(shell, project);
            shell.IsProjectOpen = true;
            shell.Design.SetDiscFamily(project.Family);
            shell.LivePreview.SetDiscType(project.Family, clearResult: true);
            ProjectSession.ApplyToState(project, shell.State);
        }

        void RejectDisc(OpticalMediaCapacity capacity, string reason = "a one-sector shortage prevents confirmation and writing")
        {
            OpticalBurnRequest previous = burner.Request;
            confirmation = string.Empty;
            burner.CapacityQuery = _ => Task.FromResult(capacity);
            Wait(Start(shell.Burn));
            Require(ReferenceEquals(previous, burner.Request) && confirmation.Length == 0, reason);
        }

        OpticalBurnRequest Record(OpticalMediaCapacity capacity)
        {
            confirmation = string.Empty;
            OpticalBurnRequest previous = burner.Request;
            burner.CapacityQuery = _ => Task.FromResult(capacity);
            burner.WriteStarted = burner.Succeed;
            Wait(Start(shell.Burn));
            Require(!ReferenceEquals(previous, burner.Request) && shell.JobHasResult, "the memory recorder accepted the artwork request");
            Require(ProjectSession.CaptureGeometry(shell.CurrentProject!, shell.State) == shell.CurrentProject!.Geometry,
                "the loaded medium does not change project geometry or its saved output limit");
            return burner.Request;
        }
    }

    private static Task Start(BurnViewModel burn)
    {
        burn.ConfirmChecked = true;
        Require(burn.StartBurnCommand.CanExecute(null), "the prepared recorder is ready to start");
        return burn.StartBurnCommand.ExecuteAsync(null);
    }

    private static void DrainDispatcher()
    {
        DispatcherFrame frame = new();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void Wait(Task task)
    {
        DispatcherFrame frame = new();
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => frame.Continue = false;
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        timeout.Start();
        try { if (!task.IsCompleted) Dispatcher.PushFrame(frame); }
        finally { timeout.Stop(); }
        Require(task.IsCompleted, "the recorder continuation completed within the test timeout");
        task.GetAwaiter().GetResult();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Burn job dock: " + message);
    }

    private sealed class ControlledBurner : IOpticalDiscBurner, IOpticalDriveProbe, IDisposable
    {
        private TaskCompletionSource<OpticalBurnResult>? _completion;
        private CancellationTokenRegistration _cancellationRegistration;
        private CancellationToken _cancellationToken;
        private OpticalBurnRequest? _request;
        internal IProgress<OpticalBurnProgress>? Progress { get; private set; }
        internal bool CancellationRequested { get; private set; }
        internal bool DelayCancellation { get; set; }
        internal bool RequiresErase { get; set; }
        internal Func<CancellationToken, Task<OpticalMediaCapacity>>? CapacityQuery { get; set; }
        internal Action? WriteStarted { get; set; }
        internal OpticalBurnRequest Request => _request!;
        internal long TotalBytes => _request!.ContentLength;
        internal bool EjectOnSuccess => _request!.EjectOnSuccess;

        public Task<OpticalDriveProbeResult> ProbeAsync(string? preferredDeviceId = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new OpticalDriveProbeResult([], null, null));

        public Task<IReadOnlyList<OpticalBurnDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpticalBurnDevice>>([new("memory-only", "Memory recorder", [])]);

        public Task<long> GetMediaSectorCountAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OpticalMediaCapacity> GetMediaCapacityAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default)
            => CapacityQuery?.Invoke(cancellationToken)
                ?? Task.FromResult(new OpticalMediaCapacity(64, 64) { RequiresErase = RequiresErase });

        public Task<IReadOnlyList<OpticalWriteSpeed>> GetSupportedWriteSpeedsAsync(string deviceId,
            OpticalBurnMediaKind mediaKind, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpticalWriteSpeed>>([new(4500, false)]);

        public Task<OpticalBurnResult> BurnAsync(OpticalBurnRequest request,
            IProgress<OpticalBurnProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            request.Validate();
            _request = request;
            Progress = progress;
            CancellationRequested = false;
            _cancellationToken = cancellationToken;
            _cancellationRegistration.Dispose();
            TaskCompletionSource<OpticalBurnResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _completion = completion;
            _cancellationRegistration = cancellationToken.Register(() =>
            {
                CancellationRequested = true;
                if (!DelayCancellation) completion.TrySetCanceled(cancellationToken);
            });
            WriteStarted?.Invoke();
            return completion.Task;
        }

        internal void Report(string stage, string message, long completedBytes, double? rate = null)
            => Progress!.Report(new(stage, message, completedBytes, TotalBytes, rate));

        internal void Succeed() => _completion!.SetResult(new OpticalBurnResult(
            _request!.DeviceId, _request.MediaKind, TotalBytes, TimeSpan.FromSeconds(1)));

        internal void Fail(Exception exception)
        {
            try { throw exception; }
            catch (Exception captured) { _completion!.SetException(captured); }
        }

        internal void FinishCancellation()
        {
            OperationCanceledException exception = new("recorder stopped", new IOException("release context preserved"), _cancellationToken);
            exception.Data["Burn.CancellationContext"] = "release";
            Fail(exception);
        }

        public void Dispose() => _cancellationRegistration.Dispose();
    }
}
