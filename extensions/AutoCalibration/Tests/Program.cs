using DiscImageStudio.AutoCalibration;
using DiscImageStudio.Core;

CheckIso();
Run(TimedDiscFamily.Dvd, "FUA", requireHigherSpeed: false, CalibrationQuality.Standard);
Run(TimedDiscFamily.Dvd, "Flush", requireHigherSpeed: false, CalibrationQuality.Standard);
Run(TimedDiscFamily.Dvd, "Far seek", requireHigherSpeed: true, CalibrationQuality.Standard);
Run(TimedDiscFamily.Cd, "FUA", requireHigherSpeed: true, CalibrationQuality.Standard);
CheckRefusals();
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

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

internal sealed class OpticalSimulator : ITimedDisc
{
    private readonly TimedDiscLayout _layout;
    private readonly bool _fua, _firstClv, _alwaysClv, _flush, _timerOnly;
    private readonly Random _noise = new(539);
    private double _now;
    private uint? _cached;

    internal OpticalSimulator(TimedDiscLayout layout, bool fua, bool firstClv, bool alwaysClv = false,
        bool flush = false, bool timerOnly = false)
    {
        _layout = layout;
        _fua = fua;
        _firstClv = firstClv;
        _alwaysClv = alwaysClv;
        _flush = flush;
        _timerOnly = timerOnly;
        double inner = layout.Family == TimedDiscFamily.Dvd ? 24.173325346 : 24.9;
        double outer = layout.Family == TimedDiscFamily.Dvd ? 57.878686008 : 58.1;
        Truth = DvdTrackGeometry.Create(inner, outer, layout.Sectors * layout.MillimetresPerSector,
            -0.0000185716, 0.0001191945, -0.0001373621);
    }

    internal DvdTrackGeometry Truth { get; }
    internal int Changes { get; private set; }

    public void SetReadSpeed(int kilobytesPerSecond) => Changes++;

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
        double cycles = Truth.AngleAtArcLength(_layout.ReadEndMillimetres(sector)) / (2 * Math.PI);
        double phase = cycles - Math.Floor(cycles);
        double arrival = _now + 0.014;
        _now = (Math.Ceiling(arrival / period - phase) + phase) * period
            + (_noise.NextDouble() - 0.5) * period * 0.32 / 360;
        return new(_now, _now - began);
    }
}
