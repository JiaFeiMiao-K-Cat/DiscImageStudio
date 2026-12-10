using System;
using DiscImageStudio.Core;

namespace DiscImageStudio.Dvd.PostProcessing;

internal sealed class SpiralMap(GameIndex index)
{
    private readonly DvdTrackGeometry _geometry = DvdTrackGeometry.Create(index.Inner, index.Outer,
        index.Sectors * 38688.0 * index.BitNm * 1e-6, index.Linear, index.Quadratic, index.Cubic);

    internal int Pixel(double length, int size)
    {
        (double radius, double angle) = _geometry.AtArcLengthFast(length);
        if (index.Clockwise) angle = -angle;
        double centre = (size - 1) * 0.5;
        double r = centre * radius / _geometry.OuterRadiusMm;
        int x = (int)Math.Round(centre + r * Math.Cos(angle));
        int y = (int)Math.Round(centre - r * Math.Sin(angle));
        return y * size + x;
    }
}

internal static class DrawingTexture
{
    // DVD RGBK uses four repeating row motifs, independently selected for each sync frame.
    static readonly byte[][] Motifs =
    {
        new byte[]
        {
            0xC7,
            0x82,
            0x71,
            0xB9,
            0xD8
        },
        new byte[]
        {
            0xFD,
            0xB7,
            0xB0,
            0x97,
            0x5C,
            0x9A,
            0x98,
            0x66
        },
        new byte[]
        {
            0x6F,
            0x94,
            0xBF,
            0xCE,
            0x67,
            0x98,
            0xBB,
            0xC6,
            0x66
        },
        new byte[]
        {
            0x9E,
            0xEE
        }
    };
    internal const int Frames = 24;
    internal static readonly int[] FrameStart = new int[Frames + 1];
    static readonly byte[][][] Templates = new byte[Frames][][];
    static DrawingTexture()
    {
        FrameStart[Frames] = 2048;
        for (int f = 0; f < Frames; f++)
        {
            int start = f == 0 ? 12 : f % 2 == 0 ? 0 : 91;
            int end = f == Frames - 1 ? 168 : f % 2 == 0 ? 91 : 172;
            FrameStart[f] = f / 2 * 172 + start - 12;
            Templates[f] = new byte[4][];
            for (int m = 0; m < 4; m++)
            {
                var template = new byte[end - start];
                for (int i = 0; i < template.Length; i++)
                    template[i] = Motifs[m][(start + i) % Motifs[m].Length];
                Templates[f][m] = template;
            }
        }
    }

    internal static int RgbkFrame(byte[] data, int offset, byte[] mask, int frame)
    {
        int at = FrameStart[frame];
        int first = data[offset + at] ^ mask[at];
        for (int m = 0; m < 4; m++)
        {
            var template = Templates[frame][m];
            if (first != template[0])
                continue;
            for (int i = 1; i < template.Length; i++)
                if ((data[offset + at + i] ^ mask[at + i]) != template[i])
                    return -1;
            return m;
        }

        return -1;
    }

    // Compare four along-track windows. Each stores nominal EFMPlus brightness and
    // short-lag contrast as a texture proxy. This is not a DVD optical simulation.
    internal static ulong Describe(byte[] data, int offset, byte[] mask)
    {
        ulong result = 0;
        for (int q = 0; q < 4; q++)
        {
            int sum = 0, contrast = 0;
            for (int s = 0; s < 16; s++)
            {
                int at = q * 512 + s * 32 + 11;
                int a = Levels[data[offset + at] ^ mask[at]];
                int b = Levels[data[offset + at + 1] ^ mask[at + 1]];
                int c = Levels[data[offset + at + 5] ^ mask[at + 5]];
                sum += a + b + c;
                contrast += Math.Abs(a - b) + Math.Abs(a - c);
            }

            result |= (ulong)((sum + 24) / 48) << (q * 16);
            result |= (ulong)((contrast + 16) / 32) << (q * 16 + 8);
        }

        return result;
    }

    internal static int Distance(ulong a, ulong b)
    {
        int result = 0;
        for (int i = 0; i < 4; i++)
        {
            result += 2 * Math.Abs((byte)a - (byte)b);
            result += Math.Abs((byte)(a >> 8) - (byte)(b >> 8));
            a >>= 16;
            b >>= 16;
        }

        return result;
    }

    internal static int Protect(byte[] data, int offset, byte[] mask, byte mode)
    {
        if (mode == 0)
            return 0;
        int changes = 0;
        if (mode == 1)
        {
            for (int i = 0; i < 2048; i += 16)
                if ((data[offset + i] ^ mask[i]) == 0x92)
                {
                    data[offset + i] = (byte)(0x9B ^ mask[i]);
                    changes++;
                }

            return changes;
        }

        int run = 0;
        while (run < 2048)
        {
            if ((data[offset + run] ^ mask[run]) != 0x92)
            {
                run++;
                continue;
            }

            int first = run++;
            while (run < 2048 && (data[offset + run] ^ mask[run]) == 0x92)
                run++;
            if (first == 0 || run - first > 16)
            {
                data[offset + first] = (byte)(0x9B ^ mask[first]);
                changes++;
            }
        }

        return changes;
    }

    // round(85 * (5 - mean transitions)), using the upstream ECMA-267 main and substitution
    // codewords for each Q. Thus A5=0, 92=255 and the 28 fixed three-transition symbols=170.
    internal static readonly byte[] Levels =
    {
        170, 170, 170, 191, 181, 191, 170, 202, 149, 128, 149, 170, 149, 149, 149, 106,
        138, 170, 149, 149, 149, 159, 149, 149, 149, 170, 170, 170, 181, 138, 170, 149,
        170, 149, 149, 159, 191, 191, 149, 149, 138, 149, 191, 128, 149, 149, 106, 106,
        149, 106, 117, 85, 85, 85, 64, 117, 170, 149, 106, 85, 64, 106, 128, 128,
        170, 128, 170, 170, 149, 191, 170, 170, 159, 159, 170, 149, 170, 170, 149, 170,
        170, 149, 128, 149, 106, 128, 106, 138, 85, 128, 128, 85, 170, 128, 128, 106,
        106, 85, 42, 42, 85, 42, 85, 42, 85, 128, 128, 128, 85, 128, 128, 85,
        0, 85, 128, 85, 42, 42, 85, 85, 128, 128, 170, 85, 170, 128, 85, 128,
        128, 128, 128, 170, 85, 170, 170, 170, 170, 128, 170, 170, 128, 212, 170, 170,
        170, 170, 255, 212, 170, 212, 212, 212, 170, 128, 212, 85, 42, 170, 106, 85,
        85, 170, 42, 64, 85, 0, 85, 42, 42, 85, 85, 128, 85, 85, 85, 85,
        128, 42, 170, 128, 42, 128, 42, 85, 85, 170, 85, 128, 85, 170, 106, 149,
        149, 128, 85, 85, 85, 170, 85, 128, 128, 128, 128, 170, 128, 170, 128, 128,
        128, 170, 191, 106, 170, 212, 170, 212, 170, 128, 170, 170, 128, 85, 128, 85,
        170, 42, 85, 128, 85, 170, 128, 21, 85, 128, 170, 64, 85, 106, 42, 128,
        85, 128, 170, 85, 85, 128, 85, 128, 42, 128, 128, 170, 85, 85, 128, 128,
    };
}
