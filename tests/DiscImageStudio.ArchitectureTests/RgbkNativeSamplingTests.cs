using System.IO;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.ImageIO;

internal static class RgbkNativeSamplingTests
{
    private const int PreviewSide = 251;

    internal static void Run(string directory)
    {
        // Every 17 source columns became 16 CD columns or 8 DVD columns. Both
        // BOX reductions averaged columns 7 and 8 into the same output pixel.
        string first = WriteStripes(directory, 7);
        string shifted = WriteStripes(directory, 8);
        var cd = new CdDiscParameters(24, 58, 512);
        var preset = DiscPresetJsonStore.LoadBuiltIn().DvdPresets.Single(p => p.Id == DvdRgbkStreamingGenerator.PresetId);
        var dvd = new DvdStreamingOptions(preset.TotalSectors, preset.InnerRadiusMm, preset.OuterRadiusMm,
            preset.ChannelBitLengthNm, PitchLinear: preset.PitchLinear, PitchQuadratic: preset.PitchQuadratic,
            PitchCubic: preset.PitchCubic, UsableSectors: preset.UsableSectors);

        string preview = Path.Combine(directory, "native-preview.png");
        CdRgbkStreamingGenerator.RenderPreview(first, preview, cd, PreviewSide);
        // Pixel centers at x=47 and x=50 sample source columns 823 and 875.
        CheckStripe(preview, "CD", brightX: 47, darkX: 50);
        DvdRgbkStreamingGenerator.RenderPreview(first, preview, dvd, PreviewSide);
        // DVD aligns its first and last pixels, so x=18 and x=20 map to 313 and 348.
        CheckStripe(preview, "DVD", brightX: 18, darkX: 20);

        using var track = new MemoryStream();
        using var shiftedTrack = new MemoryStream();
        CdRgbkStreamingGenerator.Generate(first, track, cd);
        CdRgbkStreamingGenerator.Generate(shifted, shiftedTrack, cd);
        if (track.Length != cd.TotalBytes || shiftedTrack.Length != cd.TotalBytes
            || track.ToArray().AsSpan().SequenceEqual(shiftedTrack.ToArray()))
            throw new InvalidDataException("CD RGBK did not encode the one-pixel shift on the native grid.");

        if (DvdPrefix(first, dvd).AsSpan().SequenceEqual(DvdPrefix(shifted, dvd)))
            throw new InvalidDataException("DVD RGBK did not encode the one-pixel shift on the native grid.");
        Console.WriteLine("rgbk-native-sampling: passed (CD and DVD previews and one-pixel stripe shifts)");
    }

    private static string WriteStripes(string directory, int column)
    {
        const int side = 17 * 256;
        byte[] pixels = new byte[side * side];
        for (int i = column; i < pixels.Length; i += 17)
            pixels[i] = 255;
        string path = Path.Combine(directory, $"stripes-{column}.png");
        RasterCodec.SavePng(path, side, side, pixels, grayscale: true);
        return path;
    }

    private static void CheckStripe(string path, string medium, int brightX, int darkX)
    {
        BgraRaster image = RasterCodec.LoadBgra32(path);
        int green = PreviewSide / 2 * PreviewSide * 4 + 1;
        if (image.Width != PreviewSide || image.Height != PreviewSide
            || image.Pixels[green + brightX * 4] <= image.Pixels[green + darkX * 4])
            throw new InvalidDataException($"{medium} RGBK preview lost the native stripe.");
    }

    private static byte[] DvdPrefix(string path, DvdStreamingOptions options)
    {
        // Use the calibrated full-disc geometry and stop at the first progress update.
        using var stop = new CancellationTokenSource();
        using var output = new MemoryStream();
        try
        {
            DvdRgbkStreamingGenerator.Generate(path, output, options,
                progress => { if (progress.CompletedBytes > 0) stop.Cancel(); }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && output.Length > 0)
        {
            return output.ToArray();
        }
        throw new InvalidOperationException("DVD RGBK did not stop after producing the first payload window.");
    }
}
