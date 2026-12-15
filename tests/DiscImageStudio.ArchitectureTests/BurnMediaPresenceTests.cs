using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;

/// <summary>An empty or spinning-up drive is a state the burn page explains, not a speed-read
/// failure; genuine failures keep the conservative fallback. No hardware is touched.</summary>
internal static class BurnMediaPresenceTests
{
    internal static void Run()
    {
        CheckClassification();
        WpfTestHost.Run(CheckBurnPage);
        WpfTestHost.Run(CheckDriveCardRefresh);
        Console.WriteLine("burn-media-presence: empty drive, becoming ready, fallback and insert/eject refresh passed (no hardware)");
    }

    private static void CheckClassification()
    {
        Require(OpticalMediaAvailability.Classify(new COMException("no media", unchecked((int)0xC0AA0202)))
            == OpticalMediaUnavailableReason.NoMedia, "E_IMAPI_RECORDER_MEDIA_NO_MEDIA is an empty drive");
        foreach (int hresult in new[] { unchecked((int)0xC0AA0205), unchecked((int)0xC0AA0206), unchecked((int)0xC0AA0207) })
        {
            Require(OpticalMediaAvailability.Classify(new COMException("not ready", hresult))
                == OpticalMediaUnavailableReason.BecomingReady, $"0x{hresult:X8} is a drive still getting ready");
        }
        Require(OpticalMediaAvailability.Classify(new COMException("incompatible", unchecked((int)0xC0AA0203))) is null,
            "an incompatible disc stays a genuine failure");
        Require(OpticalMediaAvailability.Classify(new COMException("other", unchecked((int)0x80004005))) is null,
            "an unrelated COM failure stays a genuine failure");
        Require(OpticalMediaAvailability.Classify(new IOException("io")) is null,
            "an unrelated I/O failure stays a genuine failure");

        Require(OpticalMediaAvailability.Classify(Mmc(2, 0x3a, 0)) == OpticalMediaUnavailableReason.NoMedia,
            "MMC sense 02/3A (medium not present) is an empty drive");
        Require(OpticalMediaAvailability.Classify(Mmc(2, 0x04, 0x01)) == OpticalMediaUnavailableReason.BecomingReady,
            "MMC sense 02/04/01 (becoming ready) is a drive still getting ready");
        Require(OpticalMediaAvailability.Classify(Mmc(5, 0x24, 0)) is null,
            "other MMC sense data stays a genuine failure");
        Require(OpticalMediaAvailability.Classify(MmcWithoutSense(unchecked((int)0xC0AA0202)))
            == OpticalMediaUnavailableReason.NoMedia, "an MMC failure with only the no-media HRESULT is an empty drive");
        Require(OpticalMediaAvailability.Classify(MmcWithoutSense(unchecked((int)0xC0AA0205)))
            == OpticalMediaUnavailableReason.BecomingReady, "an MMC failure with only a becoming-ready HRESULT waits");
        Require(OpticalMediaAvailability.Classify(MmcWithoutSense(unchecked((int)0x80004005))) is null,
            "an MMC failure with an unrelated HRESULT and no sense stays a genuine failure");

        var wrapped = new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.NoMedia);
        Require(wrapped is InvalidOperationException,
            "callers that only know InvalidOperationException still catch the media state");
    }

    private static void CheckBurnPage()
    {
        string previousLanguage = L.CurrentLanguage;
        var burner = new ScriptedRecorder();
        var shell = new ShellViewModel(Dispatcher.CurrentDispatcher, burner, burner);
        BurnViewModel burn = shell.Burn;
        try
        {
            L.Initialize(L.English);
            string insert = L.T("Burn.InsertBlankDisc");
            string becomingReady = L.T("Burn.MediaBecomingReady");
            string fallback = L.T("未能读取当前盘片速度，将使用刻录接口的保守回退设置：");
            Require(insert == "Insert a blank disc to detect available write speeds.", "the empty-drive hint is localized");

            // Empty drive.
            burner.SpeedResults.Enqueue(() => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.NoMedia));
            burn.SelectedDevice = burner.Device;
            Pump();
            burn.ConfirmChecked = true;
            Require(burn.SpeedStatusText == insert, "an empty drive asks for a blank disc");
            Require(!burn.SpeedStatusText.Contains(fallback.TrimEnd(), StringComparison.Ordinal),
                "an empty drive does not show the conservative fallback warning");
            Require(!burn.IsSpeedComboEnabled, "an empty drive disables the write-speed selector");
            Require(burn.IsSpeedRefreshEnabled, "an empty drive keeps the speed refresh button available");
            Require(!burn.StartBurnCommand.CanExecute(null), "an empty drive disables Burn even after confirmation");
            Require(burn.StartBurnDisabledReason == insert, "the disabled Burn button explains the missing disc");

            L.SetLanguage(L.Chinese);
            burn.Relocalize();
            Require(burn.SpeedStatusText == L.T("Burn.InsertBlankDisc") && burn.SpeedStatusText != insert,
                "a language switch re-words the empty-drive hint");
            L.SetLanguage(L.English);
            burn.Relocalize();
            Require(burn.SpeedStatusText == insert, "switching back restores the English hint");

            // Genuine failure with a disc present keeps the existing fallback.
            burner.SpeedResults.Enqueue(() => throw new InvalidOperationException("speed boom"));
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            burn.ConfirmChecked = true;
            Require(burn.SpeedStatusText == fallback + "speed boom", "a genuine failure keeps the fallback warning");
            Require(burn.IsSpeedComboEnabled, "a genuine failure leaves the automatic speed selectable");
            Require(burn.StartBurnCommand.CanExecute(null), "a genuine failure does not block the burn");

            // Drive spinning up: distinct text, Burn blocked, then a retry reads the speeds.
            burn.MediaReadyRetryDelay = TimeSpan.FromMilliseconds(20);
            int callsBefore = burner.SpeedCalls;
            burner.SpeedResults.Enqueue(() => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.BecomingReady));
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            burn.ConfirmChecked = true;
            Require(burn.SpeedStatusText == becomingReady && becomingReady != insert,
                "a drive that is getting ready is told apart from an empty drive");
            Require(!burn.StartBurnCommand.CanExecute(null) && !burn.IsSpeedComboEnabled,
                "Burn and the selector wait for the disc to become ready");
            PumpUntil(() => burn.Speeds.Count == burner.Supported.Count + 1, "the becoming-ready retry reads the speeds");
            Require(burner.SpeedCalls == callsBefore + 2, "exactly one retry follows a becoming-ready answer");
            Require(burn.IsSpeedComboEnabled && burn.SpeedStatusText != becomingReady,
                "once ready, the speeds are selectable and the waiting text is gone");

            // A newer refresh supersedes a pending retry.
            burner.SpeedResults.Enqueue(() => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.BecomingReady));
            burn.MediaReadyRetryDelay = TimeSpan.FromMilliseconds(200);
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            burner.SpeedResults.Enqueue(() => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.NoMedia));
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            int callsAfterSupersede = burner.SpeedCalls;
            Thread.Sleep(300);
            Pump();
            Require(burner.SpeedCalls == callsAfterSupersede && burn.SpeedStatusText == insert,
                "a superseded becoming-ready retry does not query the drive again");

            // A running burn owns the recorder: media-change notices are ignored.
            burn.IsBurnRunning = true;
            int callsDuringBurn = burner.SpeedCalls;
            burn.OnDriveMediaChanged(burner.Device.Id);
            Require(burner.SpeedCalls == callsDuringBurn, "a media change during a burn does not query the drive");
            burn.IsBurnRunning = false;

            // Review 3: the media gate stays closed while a probe re-checks an empty drive.
            burner.SpeedResults.Enqueue(() => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.NoMedia));
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            burn.ConfirmChecked = true;
            var probe = new TaskCompletionSource<IReadOnlyList<OpticalWriteSpeed>>();
            burner.Pending = probe;
            Task refreshing = burn.RefreshWriteSpeedsAsync();
            burn.ConfirmChecked = true;
            Require(!refreshing.IsCompleted, "the probe is still running");
            Require(!burn.StartBurnCommand.CanExecute(null),
                "Burn stays disabled while a probe re-checks a drive that had no disc");
            Require(burn.StartBurnDisabledReason == L.T("正在读取当前盘片支持的刻录速度…"),
                "the disabled Burn button says the disc is being read");
            burner.Pending = null;
            probe.SetResult(burner.Supported);
            PumpUntil(() => refreshing.IsCompleted, "the held probe completes");
            burn.ConfirmChecked = true;
            Require(burn.StartBurnCommand.CanExecute(null), "a disc found by the probe opens the gate");

            // Review 1: a retry that meets a busy shell resumes once the shell is idle.
            burn.MediaReadyRetryDelay = TimeSpan.FromMilliseconds(20);
            burner.SpeedResults.Enqueue(() => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.BecomingReady));
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            int callsBeforeBusy = burner.SpeedCalls;
            shell.SetBusy(true);
            Thread.Sleep(100);
            Pump();
            Require(burner.SpeedCalls == callsBeforeBusy && burn.SpeedStatusText == becomingReady,
                "a busy shell holds the retry back without dropping the waiting state");
            shell.SetBusy(false);
            PumpUntil(() => burn.Speeds.Count == burner.Supported.Count + 1,
                "the held retry reads the speeds once the shell is idle");
            Require(burner.SpeedCalls == callsBeforeBusy + 1, "the idle shell runs the held retry once");

            // Review 2: after the last retry the text stops promising an automatic read.
            string stillNotReady = L.T("Burn.MediaStillNotReady");
            Require(stillNotReady != becomingReady, "the exhausted state has its own text");
            burner.DefaultSpeedResult = () => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.BecomingReady);
            int callsBeforeExhaust = burner.SpeedCalls;
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            PumpUntil(() => burn.SpeedStatusText == stillNotReady, "the retries run out");
            Require(burner.SpeedCalls == callsBeforeExhaust + 11, "ten retries follow the first becoming-ready answer");
            Thread.Sleep(100);
            Pump();
            Require(burner.SpeedCalls == callsBeforeExhaust + 11, "no retry follows the last one");
            Require(!burn.StartBurnCommand.CanExecute(null) && burn.IsSpeedRefreshEnabled,
                "Burn stays disabled and Read disc stays available after the retries run out");
            L.SetLanguage(L.Chinese);
            burn.Relocalize();
            Require(burn.SpeedStatusText == L.T("Burn.MediaStillNotReady"), "the exhausted text survives a language switch");
            L.SetLanguage(L.English);
            burn.Relocalize();
            burner.DefaultSpeedResult = null;
            burner.SpeedResults.Enqueue(() => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.BecomingReady));
            burn.RefreshWriteSpeedsAsync().GetAwaiter().GetResult();
            Require(burn.SpeedStatusText == becomingReady, "a manual read starts a fresh round of retries");
            PumpUntil(() => burn.Speeds.Count == burner.Supported.Count + 1, "the fresh round reads the speeds");

            Require(burner.BurnCalls == 0, "no check starts a device write");
        }
        finally
        {
            shell.Drive.OnWindowClosed();
            L.Initialize(previousLanguage);
        }
    }

    private static void CheckDriveCardRefresh()
    {
        string previousLanguage = L.CurrentLanguage;
        var recorder = new ScriptedRecorder();
        var shell = new ShellViewModel(Dispatcher.CurrentDispatcher, recorder, recorder);
        BurnViewModel burn = shell.Burn;
        try
        {
            L.Initialize(L.English);
            string insert = L.T("Burn.InsertBlankDisc");
            recorder.DefaultSpeedResult = () => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.NoMedia);
            burn.SelectedDevice = recorder.Device;
            shell.SelectWorkspace(Workspace.Burn);
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Pump();
            Require(shell.Drive.HasDrive && !shell.Drive.HasMedia, "the drive card shows the empty drive");
            Require(burn.SpeedStatusText == insert, "the burn page starts in the empty-drive state");

            int calls = recorder.SpeedCalls;
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Require(recorder.SpeedCalls == calls, "an unchanged empty drive does not re-read speeds");

            // Insert a disc.
            recorder.Media = BlankDvd("disc-a");
            recorder.DefaultSpeedResult = () => recorder.Supported;
            burn.ConfirmChecked = true;
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Pump();
            Require(recorder.SpeedCalls == calls + 1, "inserting a disc re-reads speeds once");
            Require(burn.Speeds.Count == recorder.Supported.Count + 1 && burn.IsSpeedComboEnabled,
                "the inserted disc's speeds become selectable");
            Require(!burn.ConfirmChecked, "a newly inserted disc needs its own confirmation");

            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Require(recorder.SpeedCalls == calls + 1, "the same disc on the next poll does not re-read speeds");

            // Swap for a different disc without an empty poll in between.
            recorder.Media = BlankDvd("disc-b");
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Pump();
            Require(recorder.SpeedCalls == calls + 2, "a different disc re-reads speeds");

            // Eject.
            recorder.Media = null;
            recorder.DefaultSpeedResult = () => throw new OpticalMediaUnavailableException(OpticalMediaUnavailableReason.NoMedia);
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Pump();
            Require(recorder.SpeedCalls == calls + 3 && burn.SpeedStatusText == insert
                && !burn.IsSpeedComboEnabled && !burn.StartBurnCommand.CanExecute(null),
                "ejecting returns the burn page to the empty-drive state");

            // Review 4: a drive that returns after being unplugged is reported to the burn page.
            recorder.DriveConnected = false;
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Require(!shell.Drive.HasDrive && recorder.SpeedCalls == calls + 3,
                "an unplugged drive collapses the card without a speed read");
            recorder.DriveConnected = true;
            recorder.Media = BlankDvd("disc-c");
            recorder.DefaultSpeedResult = () => recorder.Supported;
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Pump();
            Require(recorder.SpeedCalls == calls + 4 && burn.IsSpeedComboEnabled,
                "a replugged drive with a disc re-reads speeds");

            // Same media ID but a different recorded layout is a different disc.
            recorder.Media = BlankDvd("disc-c") with
            {
                State = OpticalDiscState.Incomplete, FreeSectors = 1000000, NextWritableAddress = 1295104,
            };
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Pump();
            Require(recorder.SpeedCalls == calls + 5, "a used disc with the same media ID re-reads speeds");
            recorder.Media = recorder.Media with { FreeSectors = 900000 };
            shell.Drive.RefreshAsync().GetAwaiter().GetResult();
            Pump();
            Require(recorder.SpeedCalls == calls + 6, "a different free space alone marks a different disc");

            // A notice about another drive is ignored.
            burn.OnDriveMediaChanged("another-drive");
            Require(recorder.SpeedCalls == calls + 6, "a media change in another drive leaves this page alone");
        }
        finally
        {
            shell.Drive.OnWindowClosed();
            L.Initialize(previousLanguage);
        }
    }

    private static OpticalDriveMediaInfo BlankDvd(string mediaId)
        => new(0x1b, "DVD+R", OpticalDriveMediaFamily.Dvd, OpticalDiscState.Blank, false, 1, mediaId, null,
            null, 2295104, 2295104, 2295104, 0, [], [11080]);

    private static MmcCommandException Mmc(int key, int asc, int ascq)
    {
        byte[] sense = new byte[18];
        sense[0] = 0x70;
        sense[2] = (byte)key;
        sense[12] = (byte)asc;
        sense[13] = (byte)ascq;
        return new MmcCommandException(0x46, new MmcCommandResult(unchecked((int)0xC0AA0002), sense, []));
    }

    private static MmcCommandException MmcWithoutSense(int hresult)
        => new(0x46, new MmcCommandResult(hresult, [], []));

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void PumpUntil(Func<bool> done, string message)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!done())
        {
            if (DateTime.UtcNow > deadline)
                throw new InvalidOperationException("Burn media presence: timed out: " + message);
            Thread.Sleep(10);
            Pump();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Burn media presence: " + message);
    }

    private sealed class ScriptedRecorder : IOpticalDiscBurner, IOpticalDriveProbe
    {
        internal OpticalBurnDevice Device { get; } = new("presence-test", "Test recorder", ["F:\\"]);
        internal IReadOnlyList<OpticalWriteSpeed> Supported { get; } = [new(300, false), new(600, false)];
        internal Queue<Func<IReadOnlyList<OpticalWriteSpeed>>> SpeedResults { get; } = new();
        internal Func<IReadOnlyList<OpticalWriteSpeed>>? DefaultSpeedResult { get; set; }
        internal OpticalDriveMediaInfo? Media { get; set; }
        internal bool DriveConnected { get; set; } = true;
        internal TaskCompletionSource<IReadOnlyList<OpticalWriteSpeed>>? Pending { get; set; }
        internal int SpeedCalls { get; private set; }
        internal int BurnCalls { get; private set; }

        public Task<OpticalDriveProbeResult> ProbeAsync(string? preferredDeviceId = null,
            CancellationToken cancellationToken = default)
        {
            if (!DriveConnected)
                return Task.FromResult(new OpticalDriveProbeResult([], null, null));
            OpticalDriveInfo drive = new(Device.Id, "Apple", "SuperDrive", "2.03", Device.VolumePaths);
            return Task.FromResult(new OpticalDriveProbeResult([drive], drive, Media));
        }

        public Task<IReadOnlyList<OpticalBurnDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpticalBurnDevice>>([Device]);

        public Task<long> GetMediaSectorCountAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => Task.FromResult(64L);

        public Task<OpticalMediaCapacity> GetMediaCapacityAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => Task.FromResult(new OpticalMediaCapacity(64, 64));

        public Task<IReadOnlyList<OpticalWriteSpeed>> GetSupportedWriteSpeedsAsync(string deviceId,
            OpticalBurnMediaKind mediaKind, CancellationToken cancellationToken = default)
        {
            SpeedCalls++;
            if (Pending is { } pending)
                return pending.Task;
            Func<IReadOnlyList<OpticalWriteSpeed>> next = SpeedResults.Count > 0
                ? SpeedResults.Dequeue()
                : DefaultSpeedResult ?? (() => Supported);
            try
            {
                return Task.FromResult(next());
            }
            catch (Exception exception)
            {
                return Task.FromException<IReadOnlyList<OpticalWriteSpeed>>(exception);
            }
        }

        public Task<OpticalBurnResult> BurnAsync(OpticalBurnRequest request,
            IProgress<OpticalBurnProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            BurnCalls++;
            throw new InvalidOperationException("The media presence test must not start a burn.");
        }
    }
}
