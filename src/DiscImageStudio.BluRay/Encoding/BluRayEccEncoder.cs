using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace DiscImageStudio.BluRay.Encoding;

/// <summary>BD-R user-data cluster through ECC multiplexing (ISO/IEC 30190:2021, 13.2..13.14).</summary>
/// <remarks>The returned bytes precede dc-control, 17PP and RUB framing; they are not a burnable disc image.</remarks>
public static class BluRayEccEncoder
{
    public const int SectorsPerCluster = 32;
    public const int PayloadBytes = SectorsPerCluster * BluRayEdc.UserDataBytes;
    public const int RecordingFrames = 496;
    public const int EccBytesPerFrame = 155;
    public const int EccClusterBytes = RecordingFrames * EccBytesPerFrame;
    public const int LdcClusterBytes = RecordingFrames * 152;
    public const int BisClusterBytes = RecordingFrames * 3;
    public const int UserControlBytes = SectorsPerCluster * 18;
    private const int LdcRowBytes = 152;
    private const int LdcColumns = 2 * LdcRowBytes;
    private const int LdcDataRows = 216;
    private const int LdcParityRows = 32;
    private const int LdcCodewordRows = LdcDataRows + LdcParityRows;
    private static readonly int[] LdcColumnPositions = BuildLdcColumnPositions();

    public static byte[] Encode(ReadOnlySpan<byte> userData, uint firstPhysicalSectorNumber,
        ReadOnlySpan<byte> addressFlags = default, ReadOnlySpan<byte> userControlData = default)
    {
        byte[] ldc = EncodeLdcCluster(userData, firstPhysicalSectorNumber);
        byte[] bis = EncodeBisCluster(firstPhysicalSectorNumber, addressFlags, userControlData);
        byte[] ecc = new byte[EccClusterBytes];
        for (int row = 0; row < RecordingFrames; row++)
        {
            for (int group = 0; group < 4; group++)
            {
                ldc.AsSpan(row * 152 + group * 38, 38).CopyTo(ecc.AsSpan(row * 155 + group * 39));
                if (group < 3) ecc[row * 155 + group * 39 + 38] = bis[row * 3 + group];
            }
        }
        return ecc;
    }

    /// <summary>Returns 496 rows of 152 LDC bytes in recording order.</summary>
    public static byte[] EncodeLdcCluster(ReadOnlySpan<byte> userData, uint firstPhysicalSectorNumber)
    {
        ValidatePsn(firstPhysicalSectorNumber);
        if (userData.Length != PayloadBytes)
            throw new ArgumentException("A BD cluster contains 65536 user-data bytes.", nameof(userData));
        byte[] dataBlock = new byte[32 * BluRayEdc.DataFrameBytes];
        ReadOnlySpan<byte> mask = BluRayScrambler.GetMask(firstPhysicalSectorNumber);
        for (int sector = 0; sector < SectorsPerCluster; sector++)
        {
            Span<byte> frame = dataBlock.AsSpan(sector * BluRayEdc.DataFrameBytes, BluRayEdc.DataFrameBytes);
            BluRayEdc.WriteDataFrame(userData.Slice(sector * BluRayEdc.UserDataBytes, BluRayEdc.UserDataBytes), frame);
            for (int i = 0; i < frame.Length; i++) frame[i] ^= mask[i];
        }

        byte[] cluster = new byte[LdcClusterBytes];
        Span<byte> codeword = stackalloc byte[248];
        for (int column = 0; column < 304; column++)
        {
            dataBlock.AsSpan(column * 216, 216).CopyTo(codeword);
            BluRayReedSolomon.ComputeParity(codeword[..216], codeword[216..]);
            for (int row = 0; row < 248; row++)
                cluster[LdcColumnPositions[column * 248 + row]] = codeword[row];
        }
        return cluster;
    }

    // The inverse artwork solver already holds the 432 systematic rows in recording order.
    internal static void CompleteLdcParity(Span<byte> cluster)
    {
        if (Vector256.IsHardwareAccelerated && cluster.Length >= LdcClusterBytes)
        {
            CompleteLdcParityByRow(cluster);
            return;
        }

        Span<byte> codeword = stackalloc byte[248];
        for (int column = 0; column < 304; column++)
        {
            ReadOnlySpan<int> positions = LdcColumnPositions.AsSpan(column * 248, 248);
            for (int row = 0; row < 216; row++) codeword[row] = cluster[positions[row]];
            BluRayReedSolomon.ComputeParity(codeword[..216], codeword[216..]);
            for (int row = 216; row < 248; row++) cluster[positions[row]] = codeword[row];
        }
    }

    private static void CompleteLdcParityByRow(Span<byte> cluster)
    {
        Span<Vector256<byte>> sums = stackalloc Vector256<byte>[LdcColumns];
        sums.Clear();
        ref byte first = ref MemoryMarshal.GetReference(cluster);
        ref var even = ref MemoryMarshal.GetReference(sums);
        ref var odd = ref Unsafe.Add(ref even, LdcRowBytes);
        ref var table = ref MemoryMarshal.GetReference(BluRayReedSolomon.LdcPositionProducts);
        // One RS row is two consecutive recording frames. Undo the column rotation as they are read.
        int rotation = 0;
        for (int row = 0; row < LdcDataRows; row++)
        {
            ref var products = ref Unsafe.Add(ref table, row * 256);
            ref byte evenInput = ref Unsafe.Add(ref first, row * LdcColumns);
            ref byte oddInput = ref Unsafe.Add(ref evenInput, LdcRowBytes);
            int split = LdcRowBytes - rotation;
            AddParityRun(ref evenInput, ref oddInput, ref Unsafe.Add(ref even, rotation), ref Unsafe.Add(ref odd, rotation),
                ref products, split);
            AddParityRun(ref Unsafe.Add(ref evenInput, split), ref Unsafe.Add(ref oddInput, split), ref even, ref odd,
                ref products, rotation);
            rotation += 3;
            if (rotation >= LdcRowBytes) rotation -= LdcRowBytes;
        }

        // Serialize consecutive frame rows, applying the same column rotation
        // as the systematic symbols. Avoid a position-table read for every byte.
        ref byte evenParity = ref MemoryMarshal.GetReference(MemoryMarshal.AsBytes(sums));
        ref byte oddParity = ref Unsafe.Add(ref evenParity, LdcRowBytes * LdcParityRows);
        rotation = LdcDataRows * 3 % LdcRowBytes;
        for (int row = 0; row < LdcParityRows; row++)
        {
            ref byte evenOutput = ref Unsafe.Add(ref first, (LdcDataRows + row) * LdcColumns);
            ref byte oddOutput = ref Unsafe.Add(ref evenOutput, LdcRowBytes);
            int split = LdcRowBytes - rotation;
            int parityIndex = rotation * LdcParityRows + row;
            WriteParityRun(ref Unsafe.Add(ref evenParity, parityIndex), ref Unsafe.Add(ref oddParity, parityIndex),
                ref evenOutput, ref oddOutput, split);
            WriteParityRun(ref Unsafe.Add(ref evenParity, row), ref Unsafe.Add(ref oddParity, row),
                ref Unsafe.Add(ref evenOutput, split), ref Unsafe.Add(ref oddOutput, split), rotation);
            rotation += 3;
            if (rotation >= LdcRowBytes) rotation -= LdcRowBytes;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteParityRun(ref byte evenParity, ref byte oddParity, ref byte evenOutput,
        ref byte oddOutput, int length)
    {
        for (int column = 0; column < length; column++)
        {
            Unsafe.Add(ref evenOutput, column) = Unsafe.Add(ref evenParity, column * LdcParityRows);
            Unsafe.Add(ref oddOutput, column) = Unsafe.Add(ref oddParity, column * LdcParityRows);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddParityRun(ref byte evenInput, ref byte oddInput, ref Vector256<byte> even,
        ref Vector256<byte> odd, ref Vector256<byte> products, int length)
    {
        for (int i = 0; i < length; i++)
        {
            Unsafe.Add(ref even, i) ^= Unsafe.Add(ref products, Unsafe.Add(ref evenInput, i));
            Unsafe.Add(ref odd, i) ^= Unsafe.Add(ref products, Unsafe.Add(ref oddInput, i));
        }
    }

    internal static int LdcRecordingPosition(int column, int row) => LdcColumnPositions[column * 248 + row];

    private static int[] BuildLdcColumnPositions()
    {
        var positions = new int[LdcClusterBytes];
        for (int column = 0; column < 304; column++)
        for (int row = 0; row < 248; row++)
        {
            int frame = row * 2 + column % 2;
            int index = (column / 2 + 152 - row * 3 % 152) % 152;
            positions[column * 248 + row] = frame * 152 + index;
        }
        return positions;
    }

    /// <summary>Returns 496 rows of 3 BIS bytes. Empty optional spans mean all-zero flags/control.</summary>
    public static byte[] EncodeBisCluster(uint firstPhysicalSectorNumber,
        ReadOnlySpan<byte> addressFlags = default, ReadOnlySpan<byte> userControlData = default)
    {
        ValidatePsn(firstPhysicalSectorNumber);
        if (!addressFlags.IsEmpty && addressFlags.Length != 16)
            throw new ArgumentException("Supply one flag byte for each of the 16 address units.", nameof(addressFlags));
        if (!userControlData.IsEmpty && userControlData.Length != UserControlBytes)
            throw new ArgumentException("Supply 18 control bytes for each of the 32 sectors.", nameof(userControlData));

        // Keep the access block column-major so each shortened RS word is contiguous.
        const int columns = 24;
        const int rows = 30;
        const int addressRows = 6;
        const int parityRows = 32;
        bool zeroControl = userControlData.IsEmpty && Vector256.IsHardwareAccelerated;
        int accessRows = zeroControl ? addressRows : rows;
        Span<byte> access = stackalloc byte[columns * accessRows];
        access.Clear();
        Span<byte> address = stackalloc byte[9];
        for (int unit = 0; unit < 16; unit++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(address, firstPhysicalSectorNumber + (uint)(unit * 2));
            address[4] = addressFlags.IsEmpty ? (byte)0 : addressFlags[unit];
            BluRayReedSolomon.ComputeParity(address[..5], address[5..]);
            for (int x = 0; x < 9; x++)
            {
                int row = 2 * (x / 3) + unit / 8;
                int column = 3 * ((x / 3 + 16 - unit) % 8) + (x - x / 3) % 3;
                access[column * accessRows + row] = address[x];
            }
        }
        for (int i = 0; i < userControlData.Length; i++)
            access[(i / columns) * rows + addressRows + i % columns] = userControlData[i];

        byte[] cluster = new byte[BisClusterBytes];
        Span<byte> codeword = stackalloc byte[rows + parityRows];
        codeword[..rows].Clear();
        for (int column = 0; column < columns; column++)
        {
            access.Slice(column * accessRows, accessRows).CopyTo(codeword);
            if (zeroControl)
                BluRayReedSolomon.ComputeBisParityWithoutUserControl(codeword[..addressRows], codeword[rows..]);
            else
                BluRayReedSolomon.ComputeParity(codeword[..rows], codeword[rows..]);
            for (int row = 0; row < codeword.Length; row++)
            {
                int unit = (row / 2 + 8 - column / 3) % 8 + 8 * (row % 2);
                int unitRow = row / 2;
                int outputColumn = (column + unitRow) % 3;
                cluster[(unit * 31 + unitRow) * 3 + outputColumn] = codeword[row];
            }
        }
        return cluster;
    }

    private static void ValidatePsn(uint firstPhysicalSectorNumber)
    {
        if ((firstPhysicalSectorNumber & 31) != 0 || firstPhysicalSectorNumber > 0x07ffffe0)
            throw new ArgumentOutOfRangeException(nameof(firstPhysicalSectorNumber),
                "A cluster PSN must be a multiple of 32 with reserved bits 31..27 clear.");
    }
}
