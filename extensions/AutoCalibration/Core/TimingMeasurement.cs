// SPDX-License-Identifier: GPL-3.0-or-later
namespace DiscImageStudio.AutoCalibration;

public readonly record struct TimingPhasePoint(uint Sector, double AngleDegrees, double SigmaDegrees);

public sealed record TimingMeasurement(TimedDiscFamily Family, int CompletionOffsetSectors, uint ReferenceSector,
    TimedGeometry Geometry, IReadOnlyList<TimingPhasePoint> FitPoints, IReadOnlyList<TimingPhasePoint> VerificationPoints)
{
    public void ValidateDvd()
    {
        if (Family != TimedDiscFamily.Dvd || Geometry is null || Geometry.Rotation is null
            || FitPoints is null || VerificationPoints is null || FitPoints.Count is < 12 or > 72
            || VerificationPoints.Count != 3 || FitPoints.Count != Geometry.Points)
            throw new TimingCalibrationException("InvalidTimingRecord");

        var layout = new TimedDiscLayout(Family, Geometry.TotalSectors, CompletionOffsetSectors);
        layout.ValidateCompletionOffset();
        if (layout.Sectors < layout.MinimumSectors || layout.Sectors % layout.Block != 0 || !ValidSector(ReferenceSector)
            || FitPoints.Concat(VerificationPoints).Any(point => !ValidSector(point.Sector)
                || point.Sector == ReferenceSector || !double.IsFinite(point.AngleDegrees)
                || Math.Abs(point.AngleDegrees) > 1e9 || !double.IsFinite(point.SigmaDegrees)
                || point.SigmaDegrees is <= 0 or > 10)
            || FitPoints.Concat(VerificationPoints).Select(point => point.Sector).Distinct().Count() != FitPoints.Count + 3)
            throw new TimingCalibrationException("InvalidTimingRecord");

        bool ValidSector(uint sector) => sector >= TimedDiscLayout.MaximumCompletionOffset
            && sector < layout.Sectors - TimedDiscLayout.MaximumCompletionOffset && sector % layout.Block == 0;
    }
}
