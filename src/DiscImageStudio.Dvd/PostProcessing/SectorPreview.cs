using System;
using System.IO;
using System.Threading;
using System.Text.Json;

namespace DiscImageStudio.Dvd.PostProcessing;

internal static class SectorPreview
{
    const int Size = 1536;
    static readonly int[] Colours =
    {
        0xFF5C21,
        0x00FF00,
        0x8900FF,
        0x36435C
    };
    static void Paint(string path, int[] counts, int[] red, int[] green, int[] blue, (int[] Red, int[] Green, int[] Blue)? reference = null)
    {
        var pixels = new byte[Size * Size * 4];
        for (int p = 0; p < counts.Length; p++)
        {
            int n = counts[p];
            int r = n == 0 ? 255 : red[p] / n;
            int g = n == 0 ? 255 : green[p] / n;
            int b = n == 0 ? 255 : blue[p] / n;
            if (reference is { } channels && n != 0)
            {
                r = Math.Abs(r - channels.Red[p] / n);
                g = Math.Abs(g - channels.Green[p] / n);
                b = Math.Abs(b - channels.Blue[p] / n);
            }
            pixels[p * 4] = (byte)b;
            pixels[p * 4 + 1] = (byte)g;
            pixels[p * 4 + 2] = (byte)r;
            pixels[p * 4 + 3] = 255;
        }
        DiscPreview.SavePng(path, Size, pixels, grayscale: false);
    }

    static int Sample(byte[] data, int offset, byte[] mask, int frame, bool rgbk, bool inspectTexture)
    {
        if (rgbk && inspectTexture)
        {
            int colour = DrawingTexture.RgbkFrame(data, offset, mask, frame);
            if (colour >= 0)
                return Colours[colour];
        }

        int start = DrawingTexture.FrameStart[frame], end = DrawingTexture.FrameStart[frame + 1];
        int q1 = start + (end - start) / 4, q2 = (start + end) / 2, q3 = end - (end - start) / 4;
        int level = (DrawingTexture.Levels[data[offset + q1] ^ mask[q1]] + DrawingTexture.Levels[data[offset + q2] ^ mask[q2]] + DrawingTexture.Levels[data[offset + q3] ^ mask[q3]]) / 3;
        return level * 0x010101;
    }

    internal static string? Render(Stream source, Stream? reference, GameIndex info, string output, string before, string report, CancellationToken cancel)
    {
        string directory = Path.GetDirectoryName(output)!;
        string difference = Path.Combine(directory, Path.GetFileNameWithoutExtension(output) + ".difference.png");
        if (reference != null && File.Exists(difference))
            throw new IOException("Choose a new difference filename.");
        SectorLocation[] map = info.ReadMap((lba, table, count) =>
        {
            source.Position = lba * 2048L;
            WhiteCodec.ReadFully(source, table, count);
        });
        source.Position = 0;
        var spiral = new SpiralMap(info);
        var counts = new int[Size * Size];
        var red = new int[counts.Length];
        var green = new int[counts.Length];
        var blue = new int[counts.Length];
        (int[] Red, int[] Green, int[] Blue)? referenceChannels = reference is null ? null
            : (new int[counts.Length], new int[counts.Length], new int[counts.Length]);
        var written = new byte[512 * 2048];
        var original = new byte[written.Length];
        int placed = 0;
        long unexpected = 0, textureDistance = 0, estimated = 0;
        double bitMm = info.BitNm * 1e-6;
        for (uint start = 0; start < info.Sectors; start += 512)
        {
            cancel.ThrowIfCancellationRequested();
            int size = (int)Math.Min(512u, info.Sectors - start);
            WhiteCodec.ReadFully(source, written, size * 2048);
            if (reference != null)
                WhiteCodec.ReadFully(reference, original, size * 2048);
            for (int i = 0; i < size; i++)
            {
                uint lba = start + (uint)i;
                int offset = i * 2048;
                bool payload = placed < map.Length && lba >= map[placed].Lba;
                if (payload && lba == map[placed].Lba + info.SectorsPerUnit - 1)
                    placed++;
                bool system = lba >= 16 && lba < info.First + info.TableSectors;
                byte[] mask = WhiteCodec.Mask(lba + info.Psn);
                if (payload || system)
                    estimated += DrawingTexture.Frames;
                if (reference != null && !system)
                {
                    if (payload)
                    {
                        if (info.Protection == 0)
                            textureDistance += DrawingTexture.Distance(DrawingTexture.Describe(written, offset, mask), DrawingTexture.Describe(original, offset, mask));
                    }
                    else if (info.Protection == 0)
                    {
                        for (int j = offset; j < offset + 2048; j++)
                            if (written[j] != original[j])
                                unexpected++;
                    }
                }

                for (int f = 0; f < DrawingTexture.Frames; f++)
                {
                    double bit = lba * 38688L + f * 1488 + 32 + 728;
                    int pixel = spiral.Pixel(bit * bitMm, Size);
                    counts[pixel]++;
                    int colour = Sample(written, offset, mask, f, info.Rgbk, !system && !payload);
                    red[pixel] += colour >> 16;
                    green[pixel] += (colour >> 8) & 255;
                    blue[pixel] += colour & 255;
                    if (referenceChannels is { } channels)
                    {
                        int prior = Sample(original, offset, mask, f, info.Rgbk, true);
                        channels.Red[pixel] += prior >> 16;
                        channels.Green[pixel] += (prior >> 8) & 255;
                        channels.Blue[pixel] += prior & 255;
                    }
                }
            }
        }

        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        Paint(output, counts, red, green, blue);
        if (referenceChannels is { } priorChannels)
        {
            Paint(before, counts, priorChannels.Red, priorChannels.Green, priorChannels.Blue);
            Paint(difference, counts, red, green, blue, priorChannels);
        }

        var summary = new
        {
            format = info.Rgbk ? "rgbk" : "binary",
            textureModel = "RGBK motif colours where recognised; nominal EFMPlus transition density for data sectors",
            size = Size,
            dataSectors = map.Length * info.SectorsPerUnit,
            fragmentBytes = info.FragmentBytes,
            crossSector = info.CrossSector,
            estimatedFrames = estimated,
            protection = info.Protection,
            meanTextureDistance = reference != null && info.Protection == 0 ? (double?)textureDistance / (map.Length * info.SectorsPerUnit) : null,
            changedBytesOutsideDataAndMetadata = reference != null && info.Protection == 0 ? (long? )unexpected : null
        };
        string json = JsonSerializer.Serialize(summary);
        using (var file = new StreamWriter(new FileStream(report, FileMode.CreateNew, FileAccess.Write)))
            file.WriteLine(json);
        if (unexpected != 0)
            throw new InvalidDataException("Bytes changed outside data and metadata sectors.");
        return reference is null ? null : difference;
    }
}
