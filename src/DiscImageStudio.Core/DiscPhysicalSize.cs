namespace DiscImageStudio.Core;

/// <summary>Disc body dimensions, independent of the amount of artwork written.</summary>
public static class DiscPhysicalSize
{
    public const double MiniRadiusMm = 40;
    public const double StandardRadiusMm = 60;
    public const double HoleRadiusMm = 7.5;

    // Use the complete calibrated data zone. A reduced write limit, reserved
    // sectors or a file region on a 12 cm disc must never shrink its body.
    public static double RadiusMm(double outerRadiusMm) =>
        outerRadiusMm is > 0 and <= MiniRadiusMm ? MiniRadiusMm : StandardRadiusMm;
}
