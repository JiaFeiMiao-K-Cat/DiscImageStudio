using DiscImageStudio.BluRay;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;

namespace DiscImageStudio.Services;

/// <summary>The full track identifies the physical disc. The bitmap can represent
/// a smaller write range or a legacy CD image with its own coordinate scale.</summary>
public readonly record struct DiscPreviewGeometry(double TrackOuterRadiusMm, double ImageRadiusMm)
{
    public double DiscRadiusMm => DiscPhysicalSize.RadiusMm(TrackOuterRadiusMm);

    internal static DiscPreviewGeometry From(CdDiscParameters disc) =>
        new(disc.OuterRadiusMm, disc.PreviewImageOuterRadiusMm);

    internal static DiscPreviewGeometry From(DvdStreamingOptions disc) =>
        new(disc.OuterRadiusMm, disc.OutputOuterRadiusMm);

    internal static DiscPreviewGeometry From(BluRayDiscParameters disc) =>
        new(disc.OuterRadiusMm, disc.OutputOuterRadiusMm);
}
