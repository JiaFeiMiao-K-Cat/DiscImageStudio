using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Dvd.PostProcessing;

internal static class DiscPreview
{
    static int[] CodewordCenters(int samples)
    {
        int[] centers = new int[16 * samples];
        for (int s = 0; s < 16; s++)
            for (int j = 0; j < samples; j++)
            {
                int frame = 12 + (2 * j + 1) * 2048 / (2 * samples);
                int row = s * 12 + frame / 172;
                int recorded = (row + row / 12) * 182 + frame % 172;
                centers[s * samples + j] = recorded / 91 * 1488 + 32 + recorded % 91 * 16 + 8;
            }

        return centers;
    }

    private static void Save(string path, int size, int[] levels, int[] counts)
    {
        byte[] pixels = new byte[counts.Length];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = counts[i] == 0 ? (byte)255 : (byte)((levels[i] + counts[i] / 2) / counts[i]);
        SavePng(path, size, pixels, grayscale: true);
    }

    internal static void SavePng(string path, int size, byte[] pixels, bool grayscale)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            RasterCodec.SavePng(temporary, size, size, pixels, grayscale);
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static DvdDataReadback Render(string image, string output, string? reference, CancellationToken cancel)
    {
        const int size = 1536, samples = 32;
        output = Path.GetFullPath(output);
        string directory = Path.GetDirectoryName(output)!;
        string before = Path.Combine(directory, Path.GetFileNameWithoutExtension(output) + ".before.png");
        if (!String.Equals(Path.GetExtension(output), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use .png for the preview filename.");
        string report = Path.ChangeExtension(output, ".json");
        if (File.Exists(output) || File.Exists(report) || (reference != null && File.Exists(before)))
            throw new IOException("Choose a new preview filename.");
        using (var iso = File.OpenRead(image))
        using (var original = reference == null ? null : File.OpenRead(reference))
        {
            var g = DiscLayout.FromImage(iso);
            var root = DiscLayout.ReadRoot(iso);
            if (root.Count != 1 || !root.ContainsKey("SETUP.EXE"))
                throw new InvalidDataException("Expected only Setup.exe in the disc directory.");
            if (iso.Length != g.Sectors * 2048L || (original != null && original.Length != iso.Length))
                throw new InvalidDataException("Image sizes do not match.");
            if (g.UsesSectors)
            {
                string? difference = SectorPreview.Render(iso, original, g, output, before, report, cancel);
                return new DvdDataReadback(output, original is null ? null : before, difference);
            }

            var spiral = new SpiralMap(g);
            var centers = CodewordCenters(samples);
            byte[] data = new byte[2048 * 512], src = new byte[data.Length];
            int[] counts = new int[size * size], after = new int[counts.Length];
            int[]? prior = original == null ? null : new int[counts.Length];
            long whiteChanged = 0, unexpected = 0, innerChanged = 0, blackChanged = 0, originalWhite = 0;
            iso.Position = 0;
            for (uint start = 0; start < g.Sectors; start += 512)
            {
                cancel.ThrowIfCancellationRequested();
                int sectors = (int)Math.Min(512u, g.Sectors - start), bytes = sectors * 2048;
                WhiteCodec.ReadFully(iso, data, bytes);
                if (original != null)
                    WhiteCodec.ReadFully(original, src, bytes);
                for (int s = 0; s < sectors; s++)
                {
                    uint lba = start + (uint)s;
                    int p = s * 2048;
                    byte[] mask = WhiteCodec.Mask(lba + g.Psn);
                    if (original != null)
                    {
                        bool system = lba >= 16 && lba < g.FilesEnd;
                        for (int k = 0; k < 2048; k++)
                        {
                            byte q = (byte)(src[p + k] ^ mask[k]);
                            if (!system && q == 0x92)
                                originalWhite++;
                            if (src[p + k] == data[p + k])
                                continue;
                            if (system)
                            {
                                innerChanged++;
                                continue;
                            }

                            if (q == 0xA5)
                                blackChanged++;
                            if (lba >= g.Carrier && q == 0x92 && WhiteCodec.IsMarker((byte)(data[p + k] ^ mask[k])))
                                whiteChanged++;
                            else
                                unexpected++;
                        }
                    }

                    long baseBit = (lba & ~15u) * 38688L;
                    for (int j = 0; j < samples; j++)
                    {
                        int k = (2 * j + 1) * 2048 / (2 * samples);
                        long bit = baseBit + centers[(lba % 16) * samples + j];
                        int pixel = spiral.Pixel(bit * (g.BitNm * 1e-6), size);
                        counts[pixel]++;
                        after[pixel] += DrawingTexture.Levels[data[p + k] ^ mask[k]];
                        if (prior != null)
                            prior[pixel] += DrawingTexture.Levels[src[p + k] ^ mask[k]];
                    }
                }
            }

            Directory.CreateDirectory(directory);
            Save(output, size, after, counts);
            if (prior != null)
                Save(before, size, prior, counts);
            long pixels = 0, absSum = 0, thresholdFlips = 0;
            int[] histogram = new int[256];
            if (prior != null)
                for (int i = 0; i < counts.Length; i++)
                    if (counts[i] > 0)
                    {
                        int a = (after[i] + counts[i] / 2) / counts[i], b = (prior[i] + counts[i] / 2) / counts[i];
                        int delta = Math.Abs(a - b);
                        histogram[delta]++;
                        absSum += delta;
                        pixels++;
                        if ((a >= 128) != (b >= 128))
                            thresholdFlips++;
                    }

            int p99 = 0;
            long cumulative = 0;
            for (; p99 < 255; p99++)
            {
                cumulative += histogram[p99];
                if (cumulative >= pixels * 0.99)
                    break;
            }

            var metrics = new
            {
                sourceImage = Path.GetFullPath(image),
                referenceImage = reference == null ? null : Path.GetFullPath(reference),
                size,
                samplesPerSector = samples,
                samplesTotal = g.Sectors * (long)samples,
                model = "scrambled Q -> nominal EFMPlus transition density (2=255, 3=170, 5=0); codeword-center spiral sampling; physical ECC and optics excluded",
                metadataStartLba = 16,
                metadataEndLbaExclusive = g.FilesEnd,
                carrierStartLba = g.Carrier,
                samplingPixels = counts.Count(c => c > 0),
                comparison = original == null ? null : (object)new
                {
                    originalWhiteBytesOutsideFilesystem = originalWhite,
                    changedWhiteToMarkerBytes = whiteChanged,
                    changedBlackBytesOutsideFilesystem = blackChanged,
                    unexpectedChangedBytesOutsideFilesystem = unexpected,
                    changedBytesWithinFilesystem = innerChanged,
                    meanAbsoluteGrayDifference = (double)absSum / pixels,
                    p99AbsoluteGrayDifference = p99,
                    threshold128FlippedPixels = thresholdFlips,
                    comparedPixels = pixels
                }
            };
            string json = JsonSerializer.Serialize(metrics);
            using (var file = new StreamWriter(new FileStream(report, FileMode.CreateNew, FileAccess.Write)))
                file.WriteLine(json);
            if (unexpected != 0)
                throw new InvalidDataException("Drawing preservation check failed.");
            return new DvdDataReadback(output, original is null ? null : before, null);
        }
    }

    internal const string Usage = "dvd-pack-preview <disc.iso> <new.png> [original.iso]";

}
