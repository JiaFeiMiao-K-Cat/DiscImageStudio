using System.Buffers.Binary;

internal static class MiniBluRayFixture
{
    // Synthetic 80 mm single layer, deliberately different from the design preset.
    internal const uint Sectors = 3_801_088;
    internal const uint LastAdip = 0x93ffe;

    internal static byte[] RecordableStructure()
    {
        byte[] data = new byte[128];
        BinaryPrimitives.WriteUInt16BigEndian(data, 4098);
        Span<byte> di = data.AsSpan(4);
        "DI"u8.CopyTo(di);
        di[2] = 1;
        di[3] = 0x10;
        di[6] = 0x62;
        "BDR"u8.CopyTo(di[8..]);
        di[11] = 0x41;
        di[12] = 0x12;
        di[13] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(di[24..], 0x20000);
        BinaryPrimitives.WriteUInt32BigEndian(di[28..], LastAdip);
        return data;
    }
}
