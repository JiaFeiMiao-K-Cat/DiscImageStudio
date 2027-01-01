using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

/// <summary>Preview workers capture a versioned memory snapshot. Publishing a new composite,
/// clearing the design or closing the window must leave existing readers usable.</summary>
internal static class DesignCompositeConcurrencyTests
{
    internal static void Run()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try { RunOnSta(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Console.WriteLine("design-composite-concurrency: passed (versioned memory snapshots, concurrent readers, ClearLayers timer stop, mid-render OnWindowClosed drain, canceled failure guard)");
    }

    private static void RunOnSta()
    {
        string root = Path.Combine(Path.GetTempPath(), "design-composite-race-" + Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(root, "data");
        string cacheDir = Path.Combine(root, "cache");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(Path.Combine(dataDir, "payload.txt"), "payload");

        string previousCache = TempFiles.LivePreviewDirectory;
        Require(TempFiles.TryConfigureCacheDirectory(cacheDir) == cacheDir, "fixture selects private cache directory");

        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        NoRecorder recorder = new();
        ShellViewModel shell = new(Dispatcher.CurrentDispatcher, recorder, recorder);
        try
        {
            string sourcePath = Path.Combine(root, "artwork.png");
            WriteTestPng(sourcePath);

            string projectPath = Path.Combine(root, "test.discproj");
            ProjectDocument document = new(
                ProjectJsonStore.CurrentSchemaVersion,
                "composite-concurrency-test",
                ProjectDocument.DvdFamily,
                new ProjectGeometry(24.0, 58.0, 2_297_888, 0, 0, 0, 2_297_280),
                [new ProjectLayer("layer-1", "Artwork", sourcePath, Visible: true, 0, 0, 0, 0.85)],
                new ProjectOutputs(Path.Combine(root, "out.iso"), WriteCue: false, dataDir, "DISC_IMAGE", Interleave: false,
                    FilesAtOuterRing: true, OuterRingBleed: true),
                CalibrationSessionPath: null,
                ThumbnailPngBase64: null,
                CreatedUtc: DateTimeOffset.UnixEpoch,
                ModifiedUtc: DateTimeOffset.UnixEpoch,
                Tone: ToneProfile.Photo,
                BluRay: null);
            ProjectJsonStore.Save(projectPath, document);

            shell.OpenProjectForSnapshot(projectPath);
            shell.MarkWindowLoaded();
            shell.State.GenerationCanvasSize = 512;
            shell.State.DvdPreviewSize = "256";
            shell.State.DvdSamplesPerSector = "1";
            StopTimers(shell);
            shell.ClearLog();

            // 1. Move the opaque layer off the centre and back. A reader that has captured
            // a snapshot must continue seeing its own pixels across multiple publications.
            Wait(shell.Design.RenderPreviewCompositeAsync());
            RasterSource first = CurrentSnapshot(shell);
            Require(CenterAlpha(first) == 255, "first snapshot covers the centre");

            shell.Design.Layers[0].TranslateXMm = shell.Design.CanvasOuterRadiusMm;
            StopTimers(shell);
            Wait(shell.Design.RenderPreviewCompositeAsync());
            RasterSource second = CurrentSnapshot(shell);
            Require(second.Path != first.Path && CenterAlpha(second) == 0,
                "moving the layer publishes a distinct snapshot with a transparent centre");

            shell.Design.Layers[0].TranslateXMm = 0;
            StopTimers(shell);
            Wait(shell.Design.RenderPreviewCompositeAsync());
            RasterSource third = CurrentSnapshot(shell);
            Require(third.Path != first.Path && third.Path != second.Path && CenterAlpha(third) == 255,
                "restoring the layer publishes a new version even when pixels match the first");
            Require(!shell.Design.PreviewSource(first.Path).InMemory && !shell.Design.PreviewSource(second.Path).InMemory,
                "retired names no longer resolve to the current snapshot");
            Wait(Task.Run(() => Require(CenterAlpha(first) == 255 && CenterAlpha(second) == 0,
                "a worker holding retired snapshots still sees each version's original pixels")));
            Require(!Directory.EnumerateFiles(cacheDir, "design-composite-*", SearchOption.AllDirectories).Any(),
                "publishing snapshots creates no composite files");
            StopTimers(shell);

            // 2. Toggle DvdOuterRingBleed while DVD calibration reads a captured snapshot.
            MethodInfo refreshDvdCalibration = typeof(LivePreviewViewModel).GetMethod(
                "RefreshDvdCalibrationAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo livePreviewRevisionField = typeof(LivePreviewViewModel).GetField(
                "_livePreviewRevision", BindingFlags.Instance | BindingFlags.NonPublic)!;

            for (int iteration = 0; iteration < 3; iteration++)
            {
                shell.State.DvdOuterRingBleed = iteration % 2 == 0;
                StopTimers(shell);
                int previewRevision = (int)livePreviewRevisionField.GetValue(shell.LivePreview)! + 1;
                livePreviewRevisionField.SetValue(shell.LivePreview, previewRevision);

                Task readTask = (Task)refreshDvdCalibration.Invoke(
                    shell.LivePreview, [previewRevision, CancellationToken.None])!;
                RasterSource captured = CurrentSnapshot(shell);
                Task writeTask1 = shell.Design.RenderPreviewCompositeAsync();
                Task writeTask2 = shell.Design.RenderPreviewCompositeAsync();
                Wait(Task.WhenAll(readTask, writeTask1, writeTask2));

                Require(CurrentSnapshot(shell).Path != captured.Path && CenterAlpha(captured) == 255,
                    $"overlapping renders publish a new snapshot and preserve reader {iteration}");
                Require(!shell.LogText.Contains("[ERROR]", StringComparison.Ordinal)
                    && !shell.LogText.Contains("IOException", StringComparison.Ordinal),
                    $"concurrent preview read + composite write iteration {iteration} stays free of IOException/errors: {shell.LogText}");
                Require(shell.Toasts.All(toast => toast.Kind != ToastKind.Error),
                    $"concurrent iteration {iteration} raises no error toast");
            }

            // A layer edit changes the source and starts projection only on the preview page.
            shell.NavigateTo(Workspace.Preview);
            string compositeBeforeTimer = shell.State.DvdImagePath;
            shell.Design.Layers[0].TranslateXMm += 0.1;
            WaitUntil(() => !string.Equals(shell.State.DvdImagePath, compositeBeforeTimer, StringComparison.Ordinal)
                && shell.LivePreview.HasResultImage
                && shell.LivePreview.StatusText.StartsWith("已实时更新", StringComparison.Ordinal),
                "natural dual 450ms timers update the snapshot and live preview");
            Require(!shell.LogText.Contains("[ERROR]", StringComparison.Ordinal)
                && !shell.LogText.Contains("IOException", StringComparison.Ordinal),
                $"natural timer flow stays error-free: {shell.LogText}");

            // Final clean preview against the latest published composite settles cleanly.
            StopTimers(shell);
            int finalRevision = (int)livePreviewRevisionField.GetValue(shell.LivePreview)! + 1;
            livePreviewRevisionField.SetValue(shell.LivePreview, finalRevision);
            Wait((Task)refreshDvdCalibration.Invoke(shell.LivePreview, [finalRevision, CancellationToken.None])!);
            Require(shell.LivePreview.HasResultImage && !shell.LogText.Contains("[ERROR]", StringComparison.Ordinal),
                "final DVD calibration preview renders from versioned composite cleanly");

            RasterSource beforeClear = CurrentSnapshot(shell);
            // 3. Canceled live preview task encountering missing file does not log error or show failure.
            shell.ClearLog();
            shell.State.DvdImagePath = Path.Combine(root, "deleted-mid-cancel.png");
            StopTimers(shell);
            int canceledRevision = (int)livePreviewRevisionField.GetValue(shell.LivePreview)!;
            using CancellationTokenSource canceled = new();
            canceled.Cancel();
            Wait((Task)refreshDvdCalibration.Invoke(shell.LivePreview, [canceledRevision, canceled.Token])!);
            Require(!shell.LogText.Contains("[ERROR]", StringComparison.Ordinal),
                "canceled preview worker does not log stale error diagnostics");

            // 4. Clearing drops the published source while previously captured readers survive.
            DispatcherTimer compositeTimer = (DispatcherTimer)typeof(DesignViewModel)
                .GetField("_compositeTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(shell.Design)!;
            shell.Design.ScheduleComposite();
            Require(compositeTimer.IsEnabled, "ScheduleComposite enables _compositeTimer");

            shell.Design.ClearLayers();
            Require(!compositeTimer.IsEnabled, "ClearLayers stops pending _compositeTimer");
            Require(shell.State.DvdImagePath.Length == 0 && !shell.Design.PreviewSource(beforeClear.Path).InMemory,
                "ClearLayers clears the state and releases the published snapshot");
            Require(CenterAlpha(beforeClear) == 255, "clearing does not invalidate a captured source");

            shell.LivePreview.OnWindowClosed();
            shell.Design.OnWindowClosed();
            shell.Calibration.OnWindowClosed();
            Wait(Task.WhenAll(shell.Design.WaitForPendingWorkAsync(), shell.LivePreview.WaitForPendingRefreshesAsync()));
            shell.Design.OnWindowClosed();
            Require(!shell.Design.PreviewSource(beforeClear.Path).InMemory && shell.State.DvdImagePath.Length == 0,
                "draining workers after close does not republish the cleared snapshot");

            // Cache files live under the per-process session directory, so enumerate recursively
            // and count only app-managed artifacts (the session lease lock is not one).
            string[] drainedLeftovers = Directory.EnumerateFiles(cacheDir, "*", SearchOption.AllDirectories)
                .Where(TempFiles.IsManagedCacheFile)
                .ToArray();
            Require(drainedLeftovers.Length == 0,
                $"closing and draining background workers removes all composite, tone, and live-preview files (remaining: {string.Join(", ", drainedLeftovers.Select(Path.GetFileName))})");

            // 5. Closing the window directly while preview composite, tone, and live preview work is in flight
            // invalidates publication and leaves zero stale cache files after background tasks finish.
            ShellViewModel midCloseShell = new(Dispatcher.CurrentDispatcher, recorder, recorder);
            try
            {
                midCloseShell.OpenProjectForSnapshot(projectPath);
                midCloseShell.MarkWindowLoaded();
                StopTimers(midCloseShell);
                midCloseShell.State.GenerationCanvasSize = 512;
                midCloseShell.State.DvdPreviewSize = "256";
                midCloseShell.State.DvdSamplesPerSector = "1";

                Wait(midCloseShell.Design.RenderPreviewCompositeAsync());
                StopTimers(midCloseShell);
                RasterSource beforeClose = CurrentSnapshot(midCloseShell);
                Task inFlightComposite = midCloseShell.Design.RenderPreviewCompositeAsync();
                midCloseShell.LivePreview.RefreshNow();
                midCloseShell.LivePreview.OnWindowClosed();
                int publications = 0;
                midCloseShell.Design.CompositeRendered += _ => publications++;
                midCloseShell.Design.OnWindowClosed();
                midCloseShell.Calibration.OnWindowClosed();
                Require(!midCloseShell.Design.PreviewSource(beforeClose.Path).InMemory,
                    "closing releases the published snapshot immediately");

                Wait(Task.WhenAll(
                    inFlightComposite,
                    midCloseShell.Design.WaitForPendingWorkAsync(),
                    midCloseShell.LivePreview.WaitForPendingRefreshesAsync()));
                Require(publications == 0 && !midCloseShell.Design.PreviewSource(beforeClose.Path).InMemory,
                    "late renders cannot publish after the window closes");
                Require(CenterAlpha(beforeClose) == 255, "a worker can finish using its snapshot after close");
                midCloseShell.Design.OnWindowClosed();
                string[] midCloseLeftovers = Directory.EnumerateFiles(cacheDir, "*", SearchOption.AllDirectories)
                    .Where(TempFiles.IsManagedCacheFile)
                    .ToArray();
                Require(midCloseLeftovers.Length == 0,
                    $"mid-render OnWindowClosed prevents post-close cache leaks (remaining: {string.Join(", ", midCloseLeftovers.Select(Path.GetFileName))})");
            }
            finally
            {
                midCloseShell.LivePreview.OnWindowClosed();
                midCloseShell.Design.OnWindowClosed();
                midCloseShell.Calibration.OnWindowClosed();
                Wait(Task.WhenAll(midCloseShell.Design.WaitForPendingWorkAsync(), midCloseShell.LivePreview.WaitForPendingRefreshesAsync()));
                foreach (ToastItem toast in midCloseShell.Toasts.ToArray()) toast.Close();
            }
        }
        finally
        {
            shell.LivePreview.OnWindowClosed();
            shell.Design.OnWindowClosed();
            shell.Calibration.OnWindowClosed();
            Wait(Task.WhenAll(shell.Design.WaitForPendingWorkAsync(), shell.LivePreview.WaitForPendingRefreshesAsync()));
            shell.Design.OnWindowClosed();
            foreach (ToastItem toast in shell.Toasts.ToArray()) toast.Close();
            TempFiles.TryConfigureCacheDirectory(previousCache);
            SynchronizationContext.SetSynchronizationContext(previousContext);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static RasterSource CurrentSnapshot(ShellViewModel shell)
    {
        string path = shell.State.DvdImagePath;
        RasterSource source = shell.Design.PreviewSource(path);
        Require(source.Path == path && path.StartsWith("design-composite-dvd-", StringComparison.Ordinal)
            && source.InMemory && source.Exists && !File.Exists(path),
            $"the current DVD source resolves to an in-memory snapshot ({path})");
        return source;
    }

    private static byte CenterAlpha(RasterSource source)
    {
        BgraRaster frame = source.LoadBgra32();
        return frame.Pixels[((frame.Height / 2) * frame.Width + frame.Width / 2) * 4 + 3];
    }

    private static void StopTimers(ShellViewModel shell)
    {
        (typeof(DesignViewModel).GetField("_compositeTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(shell.Design) as DispatcherTimer)?.Stop();
        (typeof(DesignViewModel).GetField("_dataRegionTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(shell.Design) as DispatcherTimer)?.Stop();
        (typeof(LivePreviewViewModel).GetField("_livePreviewTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(shell.LivePreview) as DispatcherTimer)?.Stop();
    }

    private static void WaitUntil(Func<bool> condition, string description)
    {
        DispatcherFrame frame = new();
        DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(25) };
        DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(15) };
        poll.Tick += (_, _) =>
        {
            if (condition())
            {
                frame.Continue = false;
            }
        };
        timeout.Tick += (_, _) => frame.Continue = false;
        poll.Start();
        timeout.Start();
        try { if (!condition()) Dispatcher.PushFrame(frame); }
        finally { poll.Stop(); timeout.Stop(); }
        Require(condition(), description);
        Drain();
    }

    private static void WriteTestPng(string path)
    {
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(
            64, 64, 96, 96, PixelFormats.Gray8, null, new byte[64 * 64], 64)));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Wait(Task task)
    {
        DispatcherFrame frame = new();
        DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(30) };
        timeout.Tick += (_, _) => frame.Continue = false;
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
        timeout.Start();
        try { if (!task.IsCompleted) Dispatcher.PushFrame(frame); }
        finally { timeout.Stop(); }
        Require(task.IsCompleted, "task completed within timeout");
        task.GetAwaiter().GetResult();
        Drain();
    }

    private static void Drain()
    {
        DispatcherFrame frame = new();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Design composite concurrency: " + message);
    }

    private sealed class NoRecorder : IOpticalDiscBurner, IOpticalDriveProbe
    {
        public Task<OpticalDriveProbeResult> ProbeAsync(string? preferredDeviceId = null,
            CancellationToken cancellationToken = default) => Task.FromResult(new OpticalDriveProbeResult([], null, null));
        public Task<IReadOnlyList<OpticalBurnDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpticalBurnDevice>>([]);
        public Task<long> GetMediaSectorCountAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("No recorder access.");
        public Task<IReadOnlyList<OpticalWriteSpeed>> GetSupportedWriteSpeedsAsync(string deviceId,
            OpticalBurnMediaKind mediaKind, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("No recorder access.");
        public Task<OpticalBurnResult> BurnAsync(OpticalBurnRequest request, IProgress<OpticalBurnProgress>? progress = null,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("No recorder access.");
    }
}
