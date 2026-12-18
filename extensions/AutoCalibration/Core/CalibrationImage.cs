// SPDX-License-Identifier: GPL-3.0-or-later
// The disc-probe volume label and Discratcher 0.3.6 sector fill are retained
// for compatibility with calibration discs that have already been burned.
using System.Buffers.Binary;

namespace DiscImageStudio.AutoCalibration;

public static class CalibrationImage
{
    public const int SectorBytes = 2048;
    private const int LastDescriptor = 19;
    private static ReadOnlySpan<byte> Label => "DISCPROBE_RANDOM"u8;

    public static uint ReadDeclaredSectors(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length != SectorBytes || descriptor[0] != 1 || !descriptor[1..6].SequenceEqual("CD001"u8))
            return 0;
        if (!descriptor.Slice(40, Label.Length).SequenceEqual(Label) ||
            descriptor[(40 + Label.Length)..72].ContainsAnyExcept((byte)0x20, (byte)0))
            return 0;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[80..84]);
        return count == BinaryPrimitives.ReadUInt32BigEndian(descriptor[84..88]) ? count : 0;
    }

    public static void Produce(Stream output, uint sectors, CancellationToken cancel)
    {
        if (sectors < 32) throw new ArgumentOutOfRangeException(nameof(sectors));
        const int batchSectors = 512;
        byte[] batch = new byte[batchSectors * SectorBytes];
        for (uint first = 0; first < sectors;)
        {
            cancel.ThrowIfCancellationRequested();
            int count = (int)Math.Min(batchSectors, sectors - first);
            for (int index = 0; index < count; index++)
                FillSector(first + (uint)index, sectors, batch.AsSpan(index * SectorBytes, SectorBytes));
            output.Write(batch.AsSpan(0, count * SectorBytes));
            first += (uint)count;
        }
    }

    public static uint[] CheckAddresses(uint sectors)
    {
        if (sectors < 32) throw new ArgumentOutOfRangeException(nameof(sectors));
        return Enumerable.Range(0, 32).Select(index =>
            (uint)(LastDescriptor + 1 + (ulong)(sectors - LastDescriptor - 2) * (uint)index / 31)).ToArray();
    }

    public static void FillSector(uint sector, uint sectors, Span<byte> bytes)
    {
        if (bytes.Length != SectorBytes) throw new ArgumentException("Expected one ISO sector.", nameof(bytes));
        if (sector < 16 || sector > LastDescriptor)
        {
            ulong state = 0x2026_1104_0000_0000UL ^ sector;
            for (int offset = 0; offset < bytes.Length; offset += 8)
            {
                unchecked
                {
                    state += 0x9E3779B97F4A7C15;
                    ulong value = (state ^ (state >> 30)) * 0xBF58476D1CE4E5B9;
                    value = (value ^ (value >> 27)) * 0x94D049BB133111EB;
                    BinaryPrimitives.WriteUInt64LittleEndian(bytes[offset..], value ^ (value >> 31));
                }
            }
            return;
        }
        bytes.Clear();
        switch (sector)
        {
            case 16:
                WritePrimaryDescriptor(bytes, sectors);
                break;
            case 17:
                WriteDescriptorTag(bytes, 255);
                break;
            case 18:
                bytes[0] = 1;
                BinaryPrimitives.WriteUInt32LittleEndian(bytes[2..], LastDescriptor);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes[6..], 1);
                break;
            case LastDescriptor:
                WriteDirectory(bytes[..34], 0);
                WriteDirectory(bytes[34..68], 1);
                break;
        }
    }

    private static void WritePrimaryDescriptor(Span<byte> bytes, uint sectors)
    {
        WriteDescriptorTag(bytes, 1);
        bytes[8..72].Fill(0x20);
        Label.CopyTo(bytes[40..72]);
        Both32(bytes[80..88], sectors);
        Both16(bytes[120..124], 1);
        Both16(bytes[124..128], 1);
        Both16(bytes[128..132], SectorBytes);
        Both32(bytes[132..140], 10);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[140..144], 18);
        WriteDirectory(bytes[156..190], 0);
        bytes[190..813].Fill(0x20);
        for (int offset = 813; offset < 881; offset += 17)
            bytes.Slice(offset, 16).Fill((byte)'0');
        bytes[881] = 1;
    }

    private static void WriteDescriptorTag(Span<byte> bytes, byte type)
    {
        bytes[0] = type;
        "CD001"u8.CopyTo(bytes[1..6]);
        bytes[6] = 1;
    }

    private static void WriteDirectory(Span<byte> bytes, byte name)
    {
        bytes[0] = 34;
        Both32(bytes[2..10], LastDescriptor);
        Both32(bytes[10..18], SectorBytes);
        bytes[25] = 2;
        Both16(bytes[28..32], 1);
        bytes[32] = 1;
        bytes[33] = name;
    }

    private static void Both16(Span<byte> bytes, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        BinaryPrimitives.WriteUInt16BigEndian(bytes[2..], value);
    }

    private static void Both32(Span<byte> bytes, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        BinaryPrimitives.WriteUInt32BigEndian(bytes[4..], value);
    }
}
