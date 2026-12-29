using System.Diagnostics;
using System.IO;
using DiscImageStudio.Burning;
using DiscImageStudio.Localization;

namespace DiscImageStudio.AutoCalibration;

internal enum AutoCalibrationMode { Ready, Blank, Erase, Empty, Unsupported, Written, Unreadable }

internal sealed record AutoCalibrationDisc(OpticalBurnDevice Device, OpticalDriveMediaInfo? Media,
    AutoCalibrationMode Mode, uint ImageSectors = 0)
{
    public string Id => Device.Id;
    public string DisplayName => Device.DisplayName;
    public string MediaType => Media?.ProfileName ?? string.Empty;
}

internal sealed record AutoCalibrationResult(TimedDiscFamily Family, TimedGeometry Geometry, uint? UsableSectors,
    string Transport, TimingMeasurement? Measurement = null);

internal sealed class AutoCalibrationService(IOpticalDiscBurner burner, Func<string, string, bool> confirmErase, Action<string, string> warn)
{
    private readonly ImapiOpticalDriveProbe _probe = new();

    internal static bool IsAvailable => OperatingSystem.IsWindows();

    internal async Task<AutoCalibrationDisc[]> GetDrivesAsync(CancellationToken token)
    {
        IReadOnlyList<OpticalBurnDevice> drives = await burner.GetDevicesAsync(token);
        List<AutoCalibrationDisc> result = new(drives.Count);
        foreach (OpticalBurnDevice drive in drives)
        {
            token.ThrowIfCancellationRequested();
            try { result.Add(await InspectAsync(drive, token)); }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException
                or TimingCalibrationException { Reason: "DriveNotFound" })
            {
                result.Add(new(drive, null, AutoCalibrationMode.Unreadable));
            }
        }
        return result.ToArray();
    }

    internal async Task<AutoCalibrationResult> CalibrateAsync(AutoCalibrationDisc expected,
        CalibrationQuality quality, Action<TimingProgress> report, CancellationToken token)
    {
        try
        {
            AutoCalibrationDisc current = await InspectAsync(expected.Device, token);
            if (!Matches(expected, current)) throw new TimingCalibrationException("MediaChanged");
            TimedDiscFamily family = expected.Media?.Family switch
            {
                OpticalDriveMediaFamily.Cd => TimedDiscFamily.Cd,
                OpticalDriveMediaFamily.Dvd => TimedDiscFamily.Dvd,
                _ => throw new TimingCalibrationException("WrongDisc"),
            };
            uint? writtenSectors = null;
            if (current.Mode is AutoCalibrationMode.Blank or AutoCalibrationMode.Erase)
            {
                writtenSectors = await BurnAsync(current, family, report, token);
                current = await WaitForDiscAsync(current.Device, family, writtenSectors.Value, report, token);
            }
            if (current.Mode != AutoCalibrationMode.Ready) throw new TimingCalibrationException("WrongDisc");

            return await OpticalTimingSession.RunAsync(expected.Device, session =>
            {
                session.CleanupWarning = warn;
                session.LockTray();
                uint count = Verify(session, current.ImageSectors, family, report, token);
                TimingMeasurement measurement = TimingCalibrator.MeasureWithRecord(new TimingDrive(session), new(family, count),
                    quality, report, token);
                return new AutoCalibrationResult(family, measurement.Geometry, writtenSectors, session.Transport,
                    family == TimedDiscFamily.Dvd ? measurement : null);
            }, token);
        }
        catch (TimingCalibrationException ex)
        {
            string message = L.T($"AutoCalibration.{ex.Reason}");
            throw new InvalidOperationException(string.IsNullOrEmpty(ex.Message) ? message : $"{message}\n{ex.Message}", ex);
        }
    }

    private async Task<AutoCalibrationDisc> InspectAsync(OpticalBurnDevice device, CancellationToken token)
    {
        OpticalDriveProbeResult info = await _probe.ProbeAsync(device.Id, token);
        if (info.Drive?.Id != device.Id) throw new TimingCalibrationException("DriveNotFound");
        OpticalDriveMediaInfo? media = info.Media;
        if (media is null) return new(device, null, AutoCalibrationMode.Empty);
        bool writable = media.Profile is 0x09 or 0x11 or 0x13 or 0x14 or 0x1A or 0x1B;
        if (!writable && media.Profile is not (0x08 or 0x10))
            return new(device, media, AutoCalibrationMode.Unsupported);

        bool erasable = media.Profile is 0x13 or 0x14 or 0x1A;
        if (writable && media.State is (OpticalDiscState.Blank or OpticalDiscState.Unformatted))
            return new(device, media, AutoCalibrationMode.Blank);

        try
        {
            uint sectors = await OpticalTimingSession.RunAsync(device,
                session => CalibrationImage.ReadDeclaredSectors(session.ReadData(16)), token);
            return sectors > 0 ? new(device, media, AutoCalibrationMode.Ready, sectors)
                : new(device, media, erasable ? AutoCalibrationMode.Erase : AutoCalibrationMode.Written);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            // An unformatted overwrite-only medium can have no readable LBA 16.
            return new(device, media, erasable ? AutoCalibrationMode.Erase : AutoCalibrationMode.Unreadable);
        }
    }

    private static bool Matches(AutoCalibrationDisc expected, AutoCalibrationDisc actual)
        => expected.Id == actual.Id && expected.Mode == actual.Mode && expected.ImageSectors == actual.ImageSectors
            && expected.Media?.Profile == actual.Media?.Profile && expected.Media?.State == actual.Media?.State
            && expected.Media?.MediaId == actual.Media?.MediaId && expected.Media?.Atip == actual.Media?.Atip;

    private async Task<uint> BurnAsync(AutoCalibrationDisc disc, TimedDiscFamily family,
        Action<TimingProgress> report, CancellationToken token)
    {
        OpticalBurnMediaKind kind = family == TimedDiscFamily.Dvd ? OpticalBurnMediaKind.DvdData : OpticalBurnMediaKind.CdData;
        report(new("Image", null));
        OpticalMediaCapacity capacity = await burner.GetMediaCapacityAsync(disc.Id, kind, token);
        bool allowErase = disc.Mode == AutoCalibrationMode.Erase;
        if (capacity.RequiresErase && !allowErase) throw new TimingCalibrationException("MediaChanged");
        long limits = Math.Min(capacity.TotalSectors, capacity.WritableSectors);
        // CD-R keeps the same run-out reserve as the legacy calibration image.
        long sectors = family == TimedDiscFamily.Cd ? limits - 64 : limits / 16 * 16;
        var layout = new TimedDiscLayout(family, sectors > 0 && sectors <= uint.MaxValue ? (uint)sectors : 0);
        if (layout.Sectors < layout.MinimumSectors) throw new TimingCalibrationException("InvalidLength");

        IReadOnlyList<OpticalWriteSpeed> speeds = await burner.GetSupportedWriteSpeedsAsync(disc.Id, kind, token);
        double preferred = family == TimedDiscFamily.Dvd ? 4 : 8;
        OpticalWriteSpeed? speed = speeds.OrderBy(value => Math.Abs(preferred - value.GetMultiplier(kind))).FirstOrDefault();
        if (!Matches(disc, await InspectAsync(disc.Device, token)))
            throw new TimingCalibrationException("MediaChanged");
        token.ThrowIfCancellationRequested();
        var request = new OpticalBurnRequest(disc.Id, kind, sectors * CalibrationImage.SectorBytes,
            (output, ct) => CalibrationImage.Produce(output, layout.Sectors, ct), speed)
        {
            RequiredDvdRwMediaId = allowErase && disc.Media?.Profile is 0x13 or 0x14 ? disc.Media.MediaId : null,
            RequiredCdAtip = family == TimedDiscFamily.Cd ? capacity.CdAtip : null,
            ConfirmDvdDataLoss = allowErase ? media => !token.IsCancellationRequested
                && confirmErase(disc.DisplayName, media) && !token.IsCancellationRequested : null,
        };
        report(new("Burn", 0));
        await burner.BurnAsync(request, new BurnProgress(report), token);
        return layout.Sectors;
    }

    private async Task<AutoCalibrationDisc> WaitForDiscAsync(OpticalBurnDevice device, TimedDiscFamily family,
        uint sectors, Action<TimingProgress> report, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed.TotalSeconds < 120)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                AutoCalibrationDisc read = await InspectAsync(device, token);
                if (read.Mode == AutoCalibrationMode.Ready)
                {
                    if (read.ImageSectors != sectors || read.Media?.Family !=
                        (family == TimedDiscFamily.Dvd ? OpticalDriveMediaFamily.Dvd : OpticalDriveMediaFamily.Cd))
                        throw new TimingCalibrationException("WrongDisc");
                    return read;
                }
                if (read.Mode is AutoCalibrationMode.Written or AutoCalibrationMode.Unsupported)
                    throw new TimingCalibrationException("WrongDisc");
            }
            catch (TimingCalibrationException error) when (error.Reason == "DriveNotFound") { }
            catch (Exception error) when (error is IOException or System.Runtime.InteropServices.COMException) { }
            report(new(elapsed.Elapsed.TotalSeconds > 20 ? "Reinsert" : "Wait", null));
            await Task.Delay(1500, token);
        }
        throw new TimingCalibrationException("DiscTimeout");
    }

    private static uint Verify(OpticalTimingSession session, uint expected, TimedDiscFamily family,
        Action<TimingProgress> report, CancellationToken token)
    {
        report(new("Verify", 0));
        uint declared = CalibrationImage.ReadDeclaredSectors(session.ReadData(16));
        var layout = new TimedDiscLayout(family, declared);
        if (declared != expected || declared < layout.MinimumSectors || declared % layout.Block != 0)
            throw new TimingCalibrationException("InvalidLength");
        if (session.ReadCapacity() < declared) throw new TimingCalibrationException("IncompleteImage");
        uint[] spots = CalibrationImage.CheckAddresses(declared);
        int matched = 0, missed = 0;
        byte[] expectedData = new byte[CalibrationImage.SectorBytes];
        for (int index = 0; index < spots.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                byte[] actual = session.ReadData(spots[index]);
                CalibrationImage.FillSector(spots[index], declared, expectedData);
                if (actual.AsSpan().SequenceEqual(expectedData)) matched++;
            }
            catch (IOException) when (index < spots.Length - 1 && missed < 2)
            {
                missed++;
            }
            report(new("Verify", 100.0 * (index + 1) / spots.Length));
        }
        // Other disc-probe builds use a different pseudo-random generator. A
        // fully different but readable image with the expected label is valid.
        if (matched != 0 && matched + missed != spots.Length)
            throw new TimingCalibrationException("IncompleteImage");
        return declared;
    }

    private sealed class TimingDrive(OpticalTimingSession session) : ITimedDisc
    {
        public void SetReadSpeed(int kilobytesPerSecond) => session.SetReadSpeed(kilobytesPerSecond);
        public void FlushReadCache(uint sector) => session.FlushReadCache(sector);

        public void Delay(double seconds, CancellationToken cancellationToken)
        {
            // Use the wait only to desynchronize the reads, not as the time base.
            if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds)))
                cancellationToken.ThrowIfCancellationRequested();
        }

        public TimedSectorRead Read(uint sector, bool forceUnitAccess)
        {
            var (completed, duration) = session.ReadTimed(sector, forceUnitAccess);
            return new(completed, duration);
        }
    }

    private sealed class BurnProgress(Action<TimingProgress> report) : IProgress<OpticalBurnProgress>
    {
        public void Report(OpticalBurnProgress progress)
        {
            if (progress.Stage == "write")
                report(new("Burn", 100 * progress.Fraction));
            else if (progress.Stage == "finalize")
                report(new("Burn", null));
        }
    }
}
