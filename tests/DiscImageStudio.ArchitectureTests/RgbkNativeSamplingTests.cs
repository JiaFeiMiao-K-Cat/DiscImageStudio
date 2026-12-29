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
        DvdRgbkSegmentTests.Run();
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
        CheckMiniDvd(first, preview);

        using var track = new MemoryStream();
        using var shiftedTrack = new MemoryStream();
        CdRgbkStreamingGenerator.Generate(first, track, cd);
        CdRgbkStreamingGenerator.Generate(shifted, shiftedTrack, cd);
        if (track.Length != cd.TotalBytes || shiftedTrack.Length != cd.TotalBytes
            || track.ToArray().AsSpan().SequenceEqual(shiftedTrack.ToArray()))
            throw new InvalidDataException("CD RGBK did not encode the one-pixel shift on the native grid.");

        byte[] prefix = DvdPrefix(first, dvd with { FastParallelism = 3 });
        if (!prefix.AsSpan().SequenceEqual(DvdPrefix(first, dvd with { FastParallelism = 1 })))
            throw new InvalidDataException("DVD RGBK chunk order differs between single and multiple workers.");
        if (prefix.AsSpan().SequenceEqual(DvdPrefix(shifted, dvd)))
            throw new InvalidDataException("DVD RGBK did not encode the one-pixel shift on the native grid.");

        string files = Directory.CreateDirectory(Path.Combine(directory, "dvd-rgbk-data")).FullName;
        File.WriteAllText(Path.Combine(files, "small.txt"), "RGBK");
        foreach (bool outer in new[] { false, true })
        {
            var plan = DvdStreamingGenerator.PrepareHybrid(files, dvd, filesAtOuterRing: outer);
            int start = checked((int)plan.DrawingStartLba * 2048);
            byte[] hybrid = DvdPrefix(first, dvd, plan);
            if (!prefix.AsSpan(start).SequenceEqual(hybrid.AsSpan(start, prefix.Length - start)))
                throw new InvalidDataException("DVD RGBK hybrid drawing did not preserve physical addresses.");
        }
        Console.WriteLine("rgbk-native-sampling: passed (CD and DVD previews and one-pixel stripe shifts)");
    }

    private static void CheckMiniDvd(string source, string preview)
    {
        var mini = DiscPresetJsonStore.LoadBuiltIn().DvdPresets.Single(p => p.Id == "dvd-5-80mm");
        var options = new DvdStreamingOptions(mini.TotalSectors, mini.InnerRadiusMm, mini.OuterRadiusMm,
            UsableSectors: mini.UsableSectors);
        DvdRgbkStreamingGenerator.RenderPreview(source, preview, options, PreviewSide);
        CheckStripe(preview, "8 cm DVD", brightX: 18, darkX: 20);
        // At x=50 the radius is 60% of the outer radius, inside the hole for this geometry.
        var image = RasterCodec.LoadBgra32(preview);
        if (image.Pixels[(PreviewSide / 2 * PreviewSide + 50) * 4 + 3] != 0)
            throw new InvalidDataException("Mini DVD preview drew inside its inner radius.");

        // Finish a short stream including an incomplete final chunk, without creating a full ISO.
        var custom = options with { OuterRadiusMm = 37.995, PitchLinear = 0.00012, UsableSectors = 272 };
        using var output = new MemoryStream();
        var result = DvdRgbkStreamingGenerator.Generate(source, output, custom);
        if (result.Sectors != 272 || result.BytesWritten != 272 * 2048 || output.Length != result.BytesWritten)
            throw new InvalidDataException("Custom DVD RGBK output ignored the shortened writable region.");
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

    private static byte[] DvdPrefix(string path, DvdStreamingOptions options, DvdHybridStreamingPlan? plan = null)
    {
        // Stop at the first drawing progress update, after any filesystem prefix.
        long start = (plan?.DrawingStartLba ?? 0) * 2048L;
        long end = start + 128 * 32768;
        using var stop = new CancellationTokenSource();
        using var output = new MemoryStream();
        try
        {
            int caller = Environment.CurrentManagedThreadId;
            void CheckProgress(DvdStreamingProgress progress)
            {
                if (progress.CompletedBytes == start) return;
                if (Environment.CurrentManagedThreadId != caller || progress.CompletedBytes != output.Length
                    || output.Length != end)
                    throw new InvalidDataException("Unexpected DVD RGBK progress or output order.");
                stop.Cancel();
            }
            if (plan is null)
                DvdRgbkStreamingGenerator.Generate(path, output, options, CheckProgress, stop.Token);
            else
                DvdRgbkStreamingGenerator.GenerateHybrid(path, output, options, plan, CheckProgress, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && output.Length == end)
        {
            return output.ToArray();
        }
        throw new InvalidOperationException("DVD RGBK did not stop after producing the first payload window.");
    }
}
