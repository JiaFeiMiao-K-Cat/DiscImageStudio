using System.Buffers.Binary;
using System.Runtime.Intrinsics.X86;

namespace DiscImageStudio.BluRay.Encoding;

/// <summary>BD-R data-frame EDC, ISO/IEC 30190:2021, 13.2 and 13.3.</summary>
public static partial class BluRayEdc
{
    public const int UserDataBytes = 2048;
    public const int DataFrameBytes = 2052;
    private const uint Polynomial = 0x80000011;
    private const int ChunkBytes = 8;
    private const int TableWidth = 256;
    private static readonly uint[] Table = BuildTable();

    /// <summary>MSB-first polynomial remainder; initial value and final xor are zero.</summary>
    public static uint Compute(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 128 && Pclmulqdq.IsSupported && Ssse3.IsSupported)
            return ComputeFolded(data);
        return ComputeByTable(data, 0);
    }

    private static uint ComputeByTable(ReadOnlySpan<byte> data, uint remainder)
    {
        int i = 0;
        for (; i <= data.Length - ChunkBytes; i += ChunkBytes)
        {
            uint first = BinaryPrimitives.ReadUInt32BigEndian(data[i..]) ^ remainder;
            uint second = BinaryPrimitives.ReadUInt32BigEndian(data[(i + 4)..]);
            remainder = Table[7 * TableWidth + (first >> 24)]
                ^ Table[6 * TableWidth + ((first >> 16) & 255)]
                ^ Table[5 * TableWidth + ((first >> 8) & 255)]
                ^ Table[4 * TableWidth + (first & 255)]
                ^ Table[3 * TableWidth + (second >> 24)]
                ^ Table[2 * TableWidth + ((second >> 16) & 255)]
                ^ Table[TableWidth + ((second >> 8) & 255)]
                ^ Table[second & 255];
        }
        foreach (byte value in data[i..])
            remainder = (remainder << 8) ^ Table[(remainder >> 24) ^ value];
        return remainder;
    }

    public static void WriteDataFrame(ReadOnlySpan<byte> userData, Span<byte> destination)
    {
        if (userData.Length != UserDataBytes)
            throw new ArgumentException("A BD user-data frame contains exactly 2048 bytes.", nameof(userData));
        if (destination.Length != DataFrameBytes)
            throw new ArgumentException("A BD data frame contains exactly 2052 bytes.", nameof(destination));
        uint edc = Compute(userData);
        userData.CopyTo(destination);
        BinaryPrimitives.WriteUInt32BigEndian(destination[UserDataBytes..], edc);
    }

    private static uint[] BuildTable()
    {
        uint[] table = new uint[ChunkBytes * TableWidth];
        for (uint i = 0; i < TableWidth; i++)
        {
            uint value = i << 24;
            for (int bit = 0; bit < 8; bit++)
                value = (value << 1) ^ ((value & 0x80000000) != 0 ? Polynomial : 0);
            table[i] = value;
        }
        // Each row advances the preceding byte contribution by one more zero byte.
        for (int row = 1; row < ChunkBytes; row++)
        for (int i = 0; i < TableWidth; i++)
        {
            uint value = table[(row - 1) * TableWidth + i];
            table[row * TableWidth + i] = (value << 8) ^ table[value >> 24];
        }
        return table;
    }
}
