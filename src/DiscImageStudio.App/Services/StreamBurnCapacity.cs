using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;

namespace DiscImageStudio.Services;

/// <summary>Combines an already resolved preset limit with the current medium's capacity.
/// Both inputs already exclude any reserved sectors; do not subtract them again.</summary>
internal static class StreamBurnCapacity
{
    // CD lead-out and DVD full-track capacity identify common physical sizes.
    // Never infer a diameter from free space, the image size or a user write limit.
    // Nonstandard capacities outside these bands have no reliable size indication.
    internal static int? MediaRadiusMm(OpticalBurnMediaKind kind, OpticalMediaCapacity capacity) =>
        kind switch
        {
            OpticalBurnMediaKind.CdAudio or OpticalBurnMediaKind.CdData => capacity.TotalSectors switch
            {
                >= 15 * 60 * 75 and <= 30 * 60 * 75 => 40,
                >= 60 * 60 * 75 => 60,
                _ => null,
            },
            OpticalBurnMediaKind.DvdData => capacity.TotalSectors switch
            {
                >= 600_000 and <= 850_000 => 40,
                >= 2_000_000 => 60,
                _ => null,
            },
            OpticalBurnMediaKind.BluRayData => capacity.BluRayPhysicalRadiusMm,
            _ => null,
        };

    internal static int CheckDiscSize(OpticalBurnMediaKind kind, double outerRadiusMm, OpticalMediaCapacity capacity)
    {
        static int DiameterCm(int radiusMm) => 2 * radiusMm / 10;
        int expected = (int)DiscPhysicalSize.RadiusMm(outerRadiusMm);
        if (MediaRadiusMm(kind, capacity) is int actual && actual != expected)
            throw new ArgumentException(L.Format("MiniDiscs.SizeMismatch", DiameterCm(expected), DiameterCm(actual)));
        return expected;
    }

    internal static long Resolve(long usableSectors, long writableSectors, OpticalBurnMediaKind kind)
    {
        if (usableSectors <= 0 || writableSectors <= 0)
            throw new InvalidOperationException("The medium has no available sectors for this write.");
        int alignment = kind switch
        {
            OpticalBurnMediaKind.DvdData => 16,
            OpticalBurnMediaKind.BluRayData => 32,
            _ => 1,
        };
        long limit = Math.Min(usableSectors, writableSectors);
        limit -= limit % alignment;
        if (limit == 0)
            throw new InvalidOperationException("The medium has no complete recording block available.");
        return limit;
    }
}
