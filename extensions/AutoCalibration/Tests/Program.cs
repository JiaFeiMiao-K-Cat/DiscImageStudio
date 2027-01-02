using DiscImageStudio.AutoCalibration;
using DiscImageStudio.Core;
using DiscImageStudio.Core.Calibration;

CheckIso();
Run(TimedDiscFamily.Dvd, "FUA", requireHigherSpeed: false, CalibrationQuality.Standard);
Run(TimedDiscFamily.Dvd, "Flush", requireHigherSpeed: false, CalibrationQuality.Standard);
Run(TimedDiscFamily.Dvd, "Far seek", requireHigherSpeed: true, CalibrationQuality.Standard);
Run(TimedDiscFamily.Cd, "FUA", requireHigherSpeed: true, CalibrationQuality.Standard);
CheckSpindleSettles();
CheckRefusals();
foreach (int offset in new[] { 0, 16, -16, 32, -32 }) CheckDvdCompletion(offset);
Console.WriteLine("C# automatic calibration tests passed.");

static void Run(TimedDiscFamily family, string cache, bool requireHigherSpeed, CalibrationQuality quality)
{
    TimedDiscLayout layout = Layout(family);
    var simulator = new OpticalSimulator(layout, cache == "FUA", requireHigherSpeed, flush: cache == "Flush");
    List<TimingProgress> phases = [];
    var geometry = TimingCalibrator.Measure(simulator, layout, quality, phases.Add, CancellationToken.None);
    Check(geometry.Rotation.CacheMode == cache, "cache policy");
    Check(!requireHigherSpeed || simulator.Changes > 1, "reject CLV speed and continue");
    Check(phases.Any(p => p.Stage == "Timing") && phases.Any(p => p.Stage == "RepeatCheck"), "progress sequence");
    Check(geometry.TotalSectors == layout.Sectors, "same geometry extent");
    Check(Math.Abs(geometry.InnerRadiusMm - simulator.Truth.InnerRadiusMm) < 0.025, "inner geometry");
    Check(Math.Abs(geometry.OuterRadiusMm - simulator.Truth.OuterRadiusMm) < 0.040, "outer geometry");
    var fit = DvdTrackGeometry.Create(geometry.InnerRadiusMm, geometry.OuterRadiusMm,
        layout.Sectors * layout.MillimetresPerSector, geometry.PitchLinear, geometry.PitchQuadratic, geometry.PitchCubic);
    double midpoint = layout.ReadEndMillimetres(layout.Align(layout.Sectors / 2));
    double worst = 0;
    foreach (uint percentage in Enumerable.Range(5, 91).Select(i => (uint)i))
    {
        double arc = layout.ReadEndMillimetres(layout.Align(layout.Sectors * percentage / 100));
        double error = At(fit, arc, midpoint) - At(simulator.Truth, arc, midpoint);
        worst = Math.Max(worst, Math.Abs(error));
    }
    Check(worst < 1.1 && geometry.RepeatErrorDeg < 0.6, $"usable result, worst = {worst:F3}°");
    Console.WriteLine($"{family} / {geometry.Rotation.CacheMode} / {geometry.Rotation.SpeedKbps} kB/s: "
        + $"{geometry.Points} rungs, fit {geometry.FitRmsDeg:F3}°, independent {geometry.RepeatErrorDeg:F3}°, worst {worst:F3}°.");

    static double At(DvdTrackGeometry model, double arc, double reference)
        => (model.AngleAtArcLength(arc) - model.AngleAtArcLength(reference)) * 180 / Math.PI;
}

static void CheckIso()
{
    using var stream = new MemoryStream();
    CalibrationImage.Produce(stream, 600, CancellationToken.None);
    byte[] image = stream.ToArray();
    Check(image.Length == 600 * CalibrationImage.SectorBytes, "calibration image length");
    Check(CalibrationImage.ReadDeclaredSectors(image.AsSpan(16 * 2048, 2048)) == 600, "ISO signature and extent");
    byte[] sector = new byte[2048];
    foreach (uint index in CalibrationImage.CheckAddresses(600))
    {
        CalibrationImage.FillSector(index, 600, sector);
        Check(image.AsSpan((int)index * 2048, 2048).SequenceEqual(sector), "spot check reproduces sender");
    }
    byte[] damaged = image.AsSpan(16 * 2048, 2048).ToArray();
    damaged[85] ^= 1;
    Check(CalibrationImage.ReadDeclaredSectors(damaged) == 0, "invalid descriptor endian pair");
}

static void CheckSpindleSettles()
{
    TimedDiscLayout layout = Layout(TimedDiscFamily.Dvd);
    var simulator = new OpticalSimulator(layout, fua: true, firstClv: false, settleAfter: 20);
    var geometry = TimingCalibrator.Measure(simulator, layout, CalibrationQuality.Standard, null,
        CancellationToken.None);
    Check(simulator.Changes == 1, "a drive that settles should keep its first read speed");
    Check(Math.Abs(geometry.Rotation.Rpm - 60 / 0.028) < 5, "settled rotation");
    Check(geometry.RepeatErrorDeg < 0.6, "settled geometry");
    Console.WriteLine($"Spindle settles after 20 reads: {geometry.Rotation.Rpm:F0} RPM, "
        + $"independent {geometry.RepeatErrorDeg:F3}°.");
}

static void CheckRefusals()
{
    var layout = Layout(TimedDiscFamily.Dvd);
    CheckRejected(new OpticalSimulator(layout, true, true, alwaysClv: true), "CLV");
    CheckRejected(new OpticalSimulator(layout, false, false, timerOnly: true), "host timer");
    var clv = new OpticalSimulator(layout, true, true, alwaysClv: true);
    try
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        TimingCalibrator.Measure(clv, layout, CalibrationQuality.Standard, null, cancellation.Token);
        throw new Exception("Cancellation should have stopped the session.");
    }
    catch (OperationCanceledException) { }

    void CheckRejected(OpticalSimulator simulator, string reason)
    {
        try
        {
            TimingCalibrator.Measure(simulator, layout, CalibrationQuality.Fast, null, CancellationToken.None);
            throw new Exception($"{reason} should have been refused.");
        }
        catch (TimingCalibrationException error) when (error.Reason == "NoStableRotation")
        {
            if (reason == "host timer")
                Check(error.Message.Contains("timer harmonic", StringComparison.Ordinal), "host timer guard");
        }
    }
}

static TimedDiscLayout Layout(TimedDiscFamily family)
    => new(family, family == TimedDiscFamily.Dvd ? 2_295_104u : 359_779u);

static void CheckDvdCompletion(int actualOffset)
{
    TimedDiscLayout layout = Layout(TimedDiscFamily.Dvd);
    var simulator = new OpticalSimulator(layout, fua: true, firstClv: false, completionOffset: actualOffset);
    TimingMeasurement record = TimingCalibrator.MeasureWithRecord(simulator, layout, CalibrationQuality.Standard,
        null, CancellationToken.None);
    Check(record.Geometry.RepeatErrorDeg < 0.6, "repeat RMS does not identify a completion offset");
    var roundTrip = System.Text.Json.JsonSerializer.Deserialize<TimingMeasurement>(
        System.Text.Json.JsonSerializer.Serialize(record))!;
    TimedGeometry corrected = TimingCalibrator.RefitDvd(roundTrip, actualOffset);
    Check(corrected.TotalSectors == layout.Sectors && corrected.RepeatErrorDeg < 0.6, "offline corrected geometry");

    var source = DvdCompletionCheck.Parameters(record.Geometry, null);
    var truth = source with
    {
        InnerRadiusMm = simulator.Truth.InnerRadiusMm,
        OuterRadiusMm = simulator.Truth.OuterRadiusMm,
        PitchLinear = OpticalSimulator.TrueLinear,
        PitchQuadratic = OpticalSimulator.TrueQuadratic,
        PitchCubic = OpticalSimulator.TrueCubic,
    };
    var target = CalibrationTarget.Create(source, artwork: CalibrationArtwork.ReferenceCross);
    var map = target.CreateMapping(truth, rotationRadians: 0.73);
    CalibrationPoint[] trace = Enumerable.Range(0, 16).Select(index =>
    {
        double radius = source.InnerRadiusMm + (source.OuterRadiusMm - source.InnerRadiusMm) * (0.08 + index * 0.056);
        return map(new CalibrationPoint(radius, 0));
    }).ToArray();
    var photo = new CalibrationPhotoSession("AA==", Rim(500), Rim(62.5), 60, true, [new(0, trace)]);
    var session = CalibrationSessionJson.Deserialize(CalibrationSessionJson.Serialize(
        new CalibrationSession(target, [], Photo: photo)));
    DvdCompletionMatch? match = DvdCompletionCheck.Match(roundTrip, null, session);
    Check(match?.OffsetSectors == actualOffset && match.RmsDegrees < 1,
        $"offset {actualOffset:+0;-0;0}: expected a photo match, got {match}");
    Check(match!.SeparationDegrees >= 3, "DVD candidate separation");
    Console.WriteLine($"DVD completion offset {actualOffset:+0;-0;0}: photo RMS {match.RmsDegrees:F3}°, gap {match.SeparationDegrees:F3}°.");

    if (actualOffset != 16) return;
    CalibrationPoint[] distorted = trace.Select((point, index) =>
    {
        double angle = index % 2 == 0 ? 0.13 : -0.13;
        return new CalibrationPoint(point.X * Math.Cos(angle) - point.Y * Math.Sin(angle),
            point.X * Math.Sin(angle) + point.Y * Math.Cos(angle));
    }).ToArray();
    Check(DvdCompletionCheck.Match(roundTrip, null, session with { Photo = photo with { Traces = [new(0, distorted)] } }) is null,
        "a high-error photo should not select an offset");
    try
    {
        DvdCompletionCheck.Match(roundTrip, null, session with { Photo = photo with { Traces = [new(0, trace[..3])] } });
        throw new InvalidOperationException("short photo trace should be refused");
    }
    catch (TimingCalibrationException ex) when (ex.Reason == "OffsetNeedTrace") { }
    try
    {
        var other = CalibrationTarget.Create(source with { InnerRadiusMm = source.InnerRadiusMm + 0.01 },
            artwork: CalibrationArtwork.ReferenceCross);
        DvdCompletionCheck.Match(roundTrip, null, session with { Target = other });
        throw new InvalidOperationException("mismatched check disc should be refused");
    }
    catch (TimingCalibrationException ex) when (ex.Reason == "OffsetWrongTarget") { }

    static CalibrationPoint[] Rim(double radius) => Enumerable.Range(0, 8).Select(i =>
        new CalibrationPoint(600 + radius * Math.Cos(i * Math.PI / 4), 600 + radius * Math.Sin(i * Math.PI / 4))).ToArray();
}

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

internal sealed class OpticalSimulator : ITimedDisc
{
    internal const double TrueLinear = -0.0000185716, TrueQuadratic = 0.0001191945, TrueCubic = -0.0001373621;
    private readonly TimedDiscLayout _layout;
    private readonly bool _fua, _firstClv, _alwaysClv, _flush, _timerOnly;
    private readonly int _completionOffset, _settleAfter;
    private int _forcedReads;
    private readonly Random _noise = new(539);
    private double _now;
    private uint? _cached;

    internal OpticalSimulator(TimedDiscLayout layout, bool fua, bool firstClv, bool alwaysClv = false,
        bool flush = false, bool timerOnly = false, int completionOffset = 0, int settleAfter = 0)
    {
        _layout = layout;
        _fua = fua;
        _firstClv = firstClv;
        _alwaysClv = alwaysClv;
        _flush = flush;
        _timerOnly = timerOnly;
        _completionOffset = completionOffset;
        _settleAfter = settleAfter;
        double inner = layout.Family == TimedDiscFamily.Dvd ? 24.173325346 : 24.9;
        double outer = layout.Family == TimedDiscFamily.Dvd ? 57.878686008 : 58.1;
        Truth = DvdTrackGeometry.Create(inner, outer, layout.Sectors * layout.MillimetresPerSector,
            TrueLinear, TrueQuadratic, TrueCubic);
    }

    internal DvdTrackGeometry Truth { get; }
    internal int Changes { get; private set; }

    public void SetReadSpeed(int kilobytesPerSecond)
    {
        Changes++;
        _forcedReads = 0;
    }

    public void FlushReadCache(uint sector)
    {
        if (!_flush) throw new NotSupportedException();
        if (_cached == sector) _cached = null;
    }

    public void Delay(double seconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _now += seconds;
    }

    public TimedSectorRead Read(uint sector, bool forceUnitAccess)
    {
        if (forceUnitAccess && !_fua) throw new NotSupportedException();
        double began = _now;
        if (_timerOnly)
        {
            const double tick = 0.015625;
            _now = (Math.Floor(_now / tick) + 1) * tick;
            return new(_now, _now - began);
        }
        if (!forceUnitAccess && _cached == sector)
        {
            _now += 0.008;
            return new(_now, _now - began);
        }

        _cached = sector;
        double period = _alwaysClv || _firstClv && Changes == 1
            ? 0.019 + 0.009 * sector / _layout.Sectors : 0.028;
        if (forceUnitAccess && _settleAfter > 0)
        {
            _forcedReads++;
            if (_forcedReads <= _settleAfter) period = 0.0212;
            if (_forcedReads == _settleAfter) _now += 0.78;
        }
        double endpoint = _layout.ReadEndMillimetres(sector) + _completionOffset * _layout.MillimetresPerSector;
        double cycles = Truth.AngleAtArcLength(endpoint) / (2 * Math.PI);
        double phase = cycles - Math.Floor(cycles);
        double arrival = _now + 0.014;
        _now = (Math.Ceiling(arrival / period - phase) + phase) * period
            + (_noise.NextDouble() - 0.5) * period * 0.32 / 360;
        return new(_now, _now - began);
    }
}
