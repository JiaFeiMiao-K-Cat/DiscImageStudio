using System.Buffers.Binary;

namespace DiscImageStudio.Burning;

/// <summary>Single-layer physical data zone, before allocation of spare areas.</summary>
internal sealed record BluRayDataZone
{
    internal const uint StandardSectors = 12_219_392;
    internal const uint FirstPhysicalSector = 0x100000;
    internal static readonly BluRayDataZone Standard = new(60, StandardSectors);

    private BluRayDataZone(int radiusMm, uint sectors)
        => (RadiusMm, Sectors) = (radiusMm, sectors);

    internal int RadiusMm { get; }
    internal uint Sectors { get; }

    // MMC-6 lists 7.8 GB for 80 mm SL BD. This is only a sanity check.
    // Use the physical DI for the actual extent, never an estimated sector count.
    internal static bool IsMiniCandidate(uint sectors)
        => sectors % 32 == 0 && sectors * 2048UL is >= 7_700_000_000 and < 7_900_000_000;

    internal static BluRayDataZone? ParseRecordableStructure(ReadOnlySpan<byte> response)
        => response.Length >= 36 && BinaryPrimitives.ReadUInt16BigEndian(response) >= 34
            ? ParseDiscInformation(response[4..], rewritable: false)
            : null;

    internal static BluRayDataZone? ParseDiscInformation(ReadOnlySpan<byte> di, bool rewritable)
    {
        // Physical DI, layer 0. Check the recording type as well as layer
        // count, class, channel-bit length and both data-zone addresses.
        if (di.Length < 32 || !di[..2].SequenceEqual("DI"u8) || (di[3] & 7) != 0
            || !di.Slice(8, 3).SequenceEqual(rewritable ? "BDW"u8 : "BDR"u8)
            || di[4] != (rewritable ? 1 : 0) || di[12] != (rewritable ? 0x14 : 0x12)
            || (di[13] & 0x0f) != 1)
            return null;

        // ADIP-to-PSN mapping (ISO/IEC 30192:2021 §§15.8.3, 17).
        uint firstAdip = BinaryPrimitives.ReadUInt32BigEndian(di[24..]);
        uint lastAdip = BinaryPrimitives.ReadUInt32BigEndian(di[28..]);
        if (firstAdip != FirstPhysicalSector / 8 || lastAdip < firstAdip)
            return null;
        ulong sectors = 8UL * (lastAdip - firstAdip) + 16;
        return (di[11] & 0xf0) switch
        {
            0x00 when sectors == StandardSectors => Standard,
            0x40 when sectors <= uint.MaxValue && IsMiniCandidate((uint)sectors) => new(40, (uint)sectors),
            _ => null,
        };
    }
}
