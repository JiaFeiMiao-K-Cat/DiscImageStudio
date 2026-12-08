// SPDX-License-Identifier: GPL-3.0-or-later
// The read endpoints and the default sampling geometry follow disc-probe.
namespace DiscImageStudio.AutoCalibration;

public enum TimedDiscFamily { Dvd, Cd }
public enum CalibrationQuality { Fast, Standard, Fine }

/// <summary>Sector reads share one monotonic clock for the life of a session.</summary>
public interface ITimedDisc
{
    void SetReadSpeed(int kilobytesPerSecond);
    void FlushReadCache(uint sector);
    void Delay(double seconds, CancellationToken cancellationToken);
    TimedSectorRead Read(uint sector, bool forceUnitAccess);
}

public readonly record struct TimedSectorRead(double CompletedSeconds, double DurationSeconds);

public sealed record TimedDiscLayout(TimedDiscFamily Family, uint Sectors, int CompletionOffsetSectors = 0)
{
    public const int DvdEccBlockSectors = 16;
    public const int MaximumCompletionOffset = 32;
    public int Block => Family == TimedDiscFamily.Dvd ? DvdEccBlockSectors : 1;
    public double MillimetresPerSector => Family == TimedDiscFamily.Dvd ? 38_688 * 133.3e-6 : 16.0;
    public double NominalInnerRadius => Family == TimedDiscFamily.Dvd ? 24.1 : 24.9;
    public double NominalPitch => Family == TimedDiscFamily.Dvd ? 0.00074 : 0.00150;
    public uint MinimumSectors => Family == TimedDiscFamily.Dvd ? 500_000u : 50_000u;

    public uint Align(uint sector) => sector / (uint)Block * (uint)Block;

    public double ReadEndMillimetres(uint sector)
    {
        // A DVD read completes after its ECC block. CD data has the additional
        // 108-frame CIRC delay assumed by disc-probe's timing model.
        double endSector = Align(sector) + (double)Block + CompletionOffsetSectors;
        if (Family == TimedDiscFamily.Cd) endSector += 108.0 / 98;
        return endSector * MillimetresPerSector;
    }

    internal void ValidateCompletionOffset()
    {
        if (CompletionOffsetSectors == 0) return;
        if (Family != TimedDiscFamily.Dvd || CompletionOffsetSectors % DvdEccBlockSectors != 0
            || CompletionOffsetSectors is < -MaximumCompletionOffset or > MaximumCompletionOffset)
            throw new TimingCalibrationException("InvalidCompletionOffset");
    }

    internal (double Low, double High) PeriodRange => Family == TimedDiscFamily.Dvd
        ? (60.0 / 12_000, 60.0 / 1_200) : (60.0 / 8_000, 60.0 / 400);

    internal int[] CandidateSpeeds => Family == TimedDiscFamily.Dvd
        ? [5540, 8310, 11080, 16620, 22160] : [1411, 2822, 4234, 5645, 7056];

    internal (int Rungs, int Pairs) Plan(CalibrationQuality quality) => (Family, quality) switch
    {
        (TimedDiscFamily.Dvd, CalibrationQuality.Fast) => (18, 24),
        (TimedDiscFamily.Dvd, CalibrationQuality.Standard) => (22, 36),
        (TimedDiscFamily.Dvd, _) => (56, 48),
        (TimedDiscFamily.Cd, CalibrationQuality.Fast) => (24, 24),
        (TimedDiscFamily.Cd, CalibrationQuality.Standard) => (36, 32),
        _ => (48, 48),
    };
}

public sealed record RotationCheck(int SpeedKbps, string CacheMode, double Rpm,
    double WorstJitterDeg, double PeriodSpreadPercent);

public sealed record TimedGeometry(
    uint TotalSectors, double InnerRadiusMm, double OuterRadiusMm,
    double PitchLinear, double PitchQuadratic, double PitchCubic,
    double FitRmsDeg, double RepeatErrorDeg, double MinMeasuredRadiusMm, double MaxMeasuredRadiusMm,
    int Points, RotationCheck Rotation);

public sealed record TimingProgress(string Stage, double? Percent, RotationCheck? Rotation = null);

public sealed class TimingCalibrationException(string reason, string message = "") : InvalidOperationException(message)
{
    public string Reason { get; } = reason;
}
