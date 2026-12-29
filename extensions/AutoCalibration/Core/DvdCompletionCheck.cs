// SPDX-License-Identifier: GPL-3.0-or-later
using DiscImageStudio.Core.Calibration;

namespace DiscImageStudio.AutoCalibration;

public sealed record DvdCompletionMatch(int OffsetSectors, TimedGeometry Geometry, double RmsDegrees)
{
    public double SeparationDegrees { get; init; }
}

public static class DvdCompletionCheck
{
    private const double MaximumRmsDegrees = 4;
    private const double MinimumSeparationDegrees = 3;

    public static IReadOnlyList<int> Offsets { get; } = Array.AsReadOnly(new[] { 0, 16, -16, 32, -32 });

    public static CalibrationParameters Parameters(TimedGeometry geometry, uint? usableSectors) =>
        new(CalibrationDiscKind.Dvd, geometry.InnerRadiusMm, geometry.OuterRadiusMm, geometry.TotalSectors,
            133.3, geometry.PitchLinear, geometry.PitchQuadratic, geometry.PitchCubic, UsableSectors: usableSectors);

    public static CalibrationTarget CreateTarget(DvdOffsetRecord record) =>
        CalibrationTarget.Create(Parameters(record.Measurement.Geometry, record.UsableSectors),
            artwork: CalibrationArtwork.ReferenceCross);

    public static DvdCompletionMatch? Match(TimingMeasurement measurement, uint? usableSectors,
        CalibrationSession checkDisc, CancellationToken cancellationToken = default)
    {
        if (checkDisc.Photo is not { RectificationConfirmed: true, Traces.Count: 1 } photo)
            throw new TimingCalibrationException("OffsetNeedTrace");
        return Match(measurement, usableSectors, checkDisc.Target, photo.Traces[0].Points, cancellationToken);
    }

    public static DvdCompletionMatch? Match(TimingMeasurement measurement, uint? usableSectors,
        CalibrationTarget target, IReadOnlyList<CalibrationPoint> trace, CancellationToken cancellationToken = default)
    {
        measurement.ValidateDvd();
        if (target.Artwork != CalibrationArtwork.ReferenceCross
            || target.Parameters != Parameters(measurement.Geometry, usableSectors))
            throw new TimingCalibrationException("OffsetWrongTarget");

        // Give the inner, middle and outer bands equal weight even if one part has more clicks.
        double start = target.DrawingInnerRadiusMm;
        double width = target.DrawingOuterRadiusMm - start;
        var bands = trace.Select(point =>
                (Point: point, Position: (Math.Sqrt(point.X * point.X + point.Y * point.Y) - start) / width))
            .Where(sample => sample.Position is >= 0.02 and <= 0.98)
            .GroupBy(sample => (int)(sample.Position * 3))
            .Select(band => band.OrderBy(sample => sample.Position).ToArray()).ToArray();
        if (bands.Length != 3 || bands.Any(band => band.Length < 2 || band[^1].Position - band[0].Position < 0.03)
            || bands.SelectMany(band => band).Max(x => x.Position) - bands.SelectMany(band => band).Min(x => x.Position) < 0.5)
            throw new TimingCalibrationException("OffsetNeedTrace");

        var candidates = new List<DvdCompletionMatch>(Offsets.Count);
        foreach (int offset in Offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimedGeometry geometry;
            try { geometry = TimingCalibrator.RefitDvd(measurement, offset, cancellationToken); }
            catch (TimingCalibrationException ex) when (ex.Reason is "SuspectFit" or "InvalidGeometry") { continue; }

            var map = target.CreateInverseMapping(Parameters(geometry, usableSectors));
            var angles = new List<(double Angle, double Weight)>();
            foreach (var band in bands)
            {
                foreach (var sample in band)
                {
                    if (map(sample.Point) is { } point)
                        angles.Add((Math.Atan2(point.Y, point.X), 1.0 / band.Length));
                }
            }
            if (angles.Count != bands.Sum(band => band.Length)) continue;
            // The disc can be rotated in the photo. Fit one rotation, then score the remaining twist.
            double rotation = Math.Atan2(angles.Sum(a => a.Weight * Math.Sin(a.Angle)),
                angles.Sum(a => a.Weight * Math.Cos(a.Angle)));
            double rms = Math.Sqrt(angles.Sum(a => a.Weight
                * Math.Pow(PhaseTiming.Wrap((a.Angle - rotation) * 180 / Math.PI), 2)) / bands.Length);
            candidates.Add(new(offset, geometry, rms));
        }

        DvdCompletionMatch[] ranked = candidates.OrderBy(candidate => candidate.RmsDegrees).Take(2).ToArray();
        if (ranked.Length < 2 || ranked[0].RmsDegrees > MaximumRmsDegrees) return null;
        double gap = ranked[1].RmsDegrees - ranked[0].RmsDegrees;
        return gap >= MinimumSeparationDegrees ? ranked[0] with { SeparationDegrees = gap } : null;
    }
}
