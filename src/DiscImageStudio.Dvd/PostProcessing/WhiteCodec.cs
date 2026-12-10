using System;
using System.IO;

namespace DiscImageStudio.Dvd.PostProcessing;

// Addresses are DVD user-data LBAs. Symbols are in the scrambled (Q) domain.
internal static class WhiteCodec
{
    internal const int Sector = 2048, Block = 4096, BlocksPerFile = 128;
    internal const int HeaderBytes = 12, HeaderSlots = HeaderBytes * 16;
    internal const uint End = uint.MaxValue;
    const byte White = 0x92, Black = 0xA5;
    // All four EFMPlus states, including substitution representations, have 3 transitions.
    static readonly byte[] Symbols =
    {
        0x90, 0x94, 0x98, 0x9D, 0x19, 0x1A, 0x1B, 0x42,
        0x46, 0x4C, 0x5C, 0x7A, 0x7C, 0x86, 0x88, 0x8A,
        0x8B, 0x8F, 0x91, 0xB2, 0xB9, 0xBD, 0xC5, 0xD4,
        0xD6, 0xDA, 0xE0, 0xFB,
    };
    static readonly byte[] Digits = MakeDigits();
    static readonly byte[][] Masks = MakeMasks();
    static readonly int[] Combinations = new int[715], Ranks = new int[8192];
    static WhiteCodec()
    {
        for (int i = 0; i < Ranks.Length; i++)
            Ranks[i] = -1;
        int rank = 0;
        for (int a = 0; a < 10; a++)
            for (int b = a + 1; b < 11; b++)
                for (int c = b + 1; c < 12; c++)
                    for (int d = c + 1; d < 13; d++)
                    {
                        int bits = (1 << a) | (1 << b) | (1 << c) | (1 << d);
                        Combinations[rank] = bits;
                        Ranks[bits] = rank++;
                    }
    }

    static byte[] MakeDigits()
    {
        byte[] table = new byte[256];
        for (int i = 0; i < table.Length; i++)
            table[i] = 255;
        for (int i = 0; i < Symbols.Length; i++)
            table[Symbols[i]] = (byte)i;
        return table;
    }

    internal static byte[] Mask(uint psn)
    {
        return Masks[(psn >> 4) & 15];
    }

    internal static bool IsMarker(byte q)
    {
        return Digits[q] != 255;
    }

    static byte[][] MakeMasks()
    {
        int[] seeds =
        {
            1,
            0x5500,
            2,
            0x2A00,
            4,
            0x5400,
            8,
            0x2800,
            0x10,
            0x5000,
            0x20,
            0x2001,
            0x40,
            0x4002,
            0x80,
            5
        };
        byte[][] masks = new byte[16][];
        for (int i = 0; i < 16; i++)
        {
            int s = seeds[i];
            masks[i] = new byte[Sector];
            for (int j = 0; j < Sector; j++)
            {
                masks[i][j] = (byte)s;
                for (int k = 0; k < 8; k++)
                    s = ((s << 1) | (((s >> 14) ^ (s >> 10)) & 1)) & 0x7fff;
            }
        }

        return masks;
    }

    // With slots supplied, also leave decoded Q bytes in the buffer on readback.
    internal static int Scan(byte[] data, int bytes, uint lba, uint psn, int[]? slots, bool readback)
    {
        int count = 0;
        for (int pos = 0; pos < bytes; pos += Sector, lba++)
        {
            byte[] mask = Masks[((lba + psn) >> 4) & 15];
            for (int k = 0; k < Sector; k++)
            {
                byte q = (byte)(data[pos + k] ^ mask[k]);
                if (readback)
                    data[pos + k] = q;
                if (q == Black)
                    continue;
                if (q != White && (!readback || Digits[q] == 255))
                    throw new InvalidDataException("Unexpected drawing symbol at LBA " + lba + ", offset " + k + ".");
                if (slots != null)
                    slots[count] = pos + k;
                count++;
            }
        }

        return count;
    }

    internal static int Capacity(int count, int mode)
    {
        int free = Math.Max(0, count - HeaderSlots);
        return mode == 0 ? free / 26 * 7 : free / mode;
    }

    internal static bool ValidMode(int m)
    {
        return m == 0 || m == 16 || m == 32 || m == 64 || m == 128 || m == 256;
    }

    // Set a formerly white symbol directly in the ISO domain, preserving its LBA mask.
    static void Mark(byte[] buf, int at, int symbol)
    {
        buf[at] ^= (byte)(White ^ Symbols[symbol]);
    }

    static int ReadDigit(byte[] buf, int at)
    {
        int d = Digits[buf[at]];
        if (d == 255)
            throw new InvalidDataException("Invalid carrier symbol.");
        return d;
    }

    static void SparseWrite(byte[] buf, int[] slots, int start, int width, int value)
    {
        Mark(buf, slots[start + value % width], value / width);
    }

    static byte SparseRead(byte[] buf, int[] slots, int start, int width)
    {
        int value = -1;
        for (int j = 0; j < width; j++)
        {
            if (buf[slots[start + j]] == White)
                continue;
            int next = ReadDigit(buf, slots[start + j]) * width + j;
            if (value >= 0 || next > 255)
                throw new InvalidDataException("Invalid white-position group.");
            value = next;
        }

        if (value < 0)
            throw new InvalidDataException("Missing white-position marker.");
        return (byte)value;
    }

    static void DenseWrite(byte[] buf, int[] slots, int start, int value)
    {
        int selection = Combinations[value % 715];
        value /= 715;
        for (int j = 0; j < 13; j++)
            if ((selection & (1 << j)) != 0)
            {
                Mark(buf, slots[start + j], value % 28);
                value /= 28;
            }
    }

    static uint DenseRead(byte[] buf, int[] slots, int start)
    {
        int selection = 0, symbols = 0;
        for (int j = 12; j >= 0; j--)
            if (buf[slots[start + j]] != White)
            {
                selection |= 1 << j;
            }

        int rank = Ranks[selection];
        if (rank < 0)
            throw new InvalidDataException("Invalid dense group.");
        for (int j = 12; j >= 0; j--)
            if ((selection & (1 << j)) != 0)
                symbols = symbols * 28 + ReadDigit(buf, slots[start + j]);
        uint value = (uint)(symbols * 715 + rank);
        if (value >= 1u << 28)
            throw new InvalidDataException("Invalid dense value.");
        return value;
    }

    internal static void Put32(byte[] b, int p, uint v)
    {
        for (int i = 0; i < 4; i++)
            b[p + i] = (byte)(v >> (8 * i));
    }

    internal static uint Get32(byte[] b, int p)
    {
        return BitConverter.ToUInt32(b, p);
    }

    internal static void WriteBlock(byte[] buf, int[] slots, int count, int mode, byte[] payload, int length, uint next)
    {
        byte[] h =
        {
            87,
            66,
            76,
            49,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0
        };
        Put32(h, 4, (uint)length);
        Put32(h, 8, next);
        for (int j = 0; j < h.Length; j++)
            SparseWrite(buf, slots, j * 16, 16, h[j]);
        Transfer(buf, slots, count, mode, payload, length, false);
    }

    internal static byte[] ReadBlock(byte[] buf, int[] slots, int count, int mode, long left, out uint next)
    {
        if (count < HeaderSlots)
            throw new InvalidDataException("Missing block header.");
        byte[] h = new byte[HeaderBytes];
        for (int j = 0; j < h.Length; j++)
            h[j] = SparseRead(buf, slots, j * 16, 16);
        uint length = Get32(h, 4);
        next = Get32(h, 8);
        if (Get32(h, 0) != 0x314c4257 || length == 0 || length > Capacity(count, mode) || length > left)
            throw new InvalidDataException("Invalid game block header or length.");
        byte[] result = new byte[length];
        Transfer(buf, slots, count, mode, result, result.Length, true);
        return result;
    }

    static void Transfer(byte[] buf, int[] slots, int count, int mode, byte[] payload, int length, bool reading)
    {
        int groups = mode == 0 ? (length + 6) / 7 : length;
        int free = count - HeaderSlots;
        // Bresenham spacing distributes groups across all white positions of the block.
        int step = free / groups, remainder = free % groups, error = 0, start = HeaderSlots;
        for (int i = 0; i < groups; i++)
        {
            if (mode != 0)
            {
                if (reading)
                    payload[i] = SparseRead(buf, slots, start, mode);
                else
                    SparseWrite(buf, slots, start, mode, payload[i]);
            }
            else
            {
                int offset = i * 7, n = Math.Min(7, length - offset);
                ulong value = 0;
                if (reading)
                {
                    value = ((ulong)DenseRead(buf, slots, start) << 28) | DenseRead(buf, slots, start + 13);
                    for (int j = 0; j < n; j++)
                        payload[offset + j] = (byte)(value >> (48 - 8 * j));
                }
                else
                {
                    for (int j = 0; j < n; j++)
                        value |= (ulong)payload[offset + j] << (48 - 8 * j);
                    DenseWrite(buf, slots, start, (int)(value >> 28));
                    DenseWrite(buf, slots, start + 13, (int)(value & 0xfffffff));
                }
            }

            start += step;
            error += remainder;
            if (error >= groups)
            {
                error -= groups;
                start++;
            }
        }
    }

    internal static void ReadFully(Stream s, byte[] data, int length)
    {
        int pos = 0;
        while (pos < length)
        {
            int n = s.Read(data, pos, length - pos);
            if (n == 0)
                throw new EndOfStreamException();
            pos += n;
        }
    }
}
