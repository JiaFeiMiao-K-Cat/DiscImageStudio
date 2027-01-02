// SPDX-License-Identifier: GPL-3.0-or-later
namespace DiscImageStudio.AutoCalibration;

public static partial class TimingCalibrator
{
    public static TimedGeometry RefitDvd(TimingMeasurement measurement, int completionOffsetSectors,
        CancellationToken cancellationToken = default)
    {
        measurement.ValidateDvd();
        cancellationToken.ThrowIfCancellationRequested();
        var layout = new TimedDiscLayout(TimedDiscFamily.Dvd, measurement.Geometry.TotalSectors, completionOffsetSectors);
        layout.ValidateCompletionOffset();
        if (completionOffsetSectors == measurement.CompletionOffsetSectors) return measurement.Geometry;

        GeometrySample[] points = Map(measurement.FitPoints);
        GeometrySample[] heldOut = Map(measurement.VerificationPoints);
        double reference = layout.ReadEndMillimetres(measurement.ReferenceSector);
        ConstantFit seed = GeometryFit.Constant(points, layout, reference, previous: null, regularize: false);
        return FitGeometry(layout, reference, points, heldOut, seed, measurement.Geometry.Rotation, cancellationToken);

        GeometrySample[] Map(IReadOnlyList<TimingPhasePoint> samples) => samples.Select(point =>
            new GeometrySample(point.Sector, layout.ReadEndMillimetres(point.Sector), point.AngleDegrees,
                point.SigmaDegrees)).ToArray();
    }

    private static TimedGeometry FitGeometry(TimedDiscLayout layout, double reference,
        IReadOnlyList<GeometrySample> points, IReadOnlyList<GeometrySample> heldOut, ConstantFit seed,
        RotationCheck rotation, CancellationToken cancellationToken)
    {
        GeometryCandidate selected = GeometryFit.Fit(points, layout, reference, seed, 0);
        double holdout = HoldoutError(selected), rms = selected.Rms(points);
        foreach (int degree in new[] { 2, 3 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            GeometryCandidate candidate = GeometryFit.Fit(points, layout, reference, seed, degree);
            double candidateRms = candidate.Rms(points);
            double candidateHoldout = HoldoutError(candidate);
            // Choose the simplest model whose independent reads improve.
            if (candidateHoldout + 0.06 < holdout && candidateRms <= rms + 0.10)
            {
                selected = candidate;
                holdout = candidateHoldout;
                rms = candidateRms;
            }
        }

        double noise = points.Average(point => point.Sigma);
        double tolerance = Math.Clamp(4 * noise + 0.4, 1.2, 3.0);
        if (rms > tolerance || holdout > tolerance + 0.5)
            throw new TimingCalibrationException("SuspectFit", $"RMS {rms:F2}°, independent {holdout:F2}°.");
        CheckTrackBounds(layout, selected);
        double measuredMin = selected.Geometry.RadiusAtArcLength(points.Min(point => point.Arc));
        double measuredMax = selected.Geometry.RadiusAtArcLength(points.Max(point => point.Arc));
        return new(layout.Sectors, selected.Geometry.InnerRadiusMm, selected.Geometry.OuterRadiusMm,
            selected.Linear, selected.Quadratic, selected.Cubic, rms, holdout, measuredMin, measuredMax,
            points.Count, rotation);

        double HoldoutError(GeometryCandidate candidate) =>
            Math.Sqrt(heldOut.Average(point =>
                Math.Pow(PhaseTiming.Wrap(candidate.Predict(point.Arc) - point.Angle), 2)));
    }

    private static void CheckTrackBounds(TimedDiscLayout layout, GeometryCandidate model)
    {
        double ri = model.Geometry.InnerRadiusMm;
        double pitch = 2 * Math.PI * model.Geometry.RadialGrowthPerRadianMm;
        bool plausible = layout.Family == TimedDiscFamily.Dvd
            ? ri is >= 23.6 and <= 24.6 && pitch is >= 0.00071 and <= 0.00077
            : ri is >= 22.5 and <= 27 && pitch is >= 0.0013 and <= 0.0018;
        if (!plausible) throw new TimingCalibrationException("InvalidGeometry");
    }
}
