using DiscImageStudio.BluRay;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Services;

internal static class BluRayTiledToneTests
{
    // Cross the parallel threshold and leave partial tiles on both axes.
    private const int Width = 1537, Height = 1027;

    internal static void Run()
    {
        byte[] bgra = new byte[Width * Height * 4];
        new Random(478).NextBytes(bgra);
        byte[] original = (byte[])bgra.Clone();
        var input = new RasterSource("tiled-tone.bgra", new BgraRaster(Width, Height, bgra));

        // Composite each straight colour channel over white before weighting.
        // Keep the common denominator until the final Gray8 rounding.
        byte[] gray = new byte[Width * Height];
        for (int i = 0; i < gray.Length; ++i)
        {
            int p = i * 4, alpha = original[p + 3], white = (255 - alpha) * 255;
            int b = original[p] * alpha + white;
            int g = original[p + 1] * alpha + white;
            int r = original[p + 2] * alpha + white;
            gray[i] = (byte)((2126 * r + 7152 * g + 722 * b + 1_275_000) / 2_550_000);
        }

        var source = new BluRayGray8Raster(Width, Height, gray);
        Check(BluRayCompositeLoader.Load(input, CancellationToken.None), gray, "untreated BGRA");
        ToneProfile[] profiles =
        [
            ToneProfile.LegacyBinary, new(0, 2, -19), new(0, 2, 0, SrgbLinearization: true),
            ToneProfile.Photo, new(1, 2, 13, SrgbLinearization: true),
        ];
        byte[] expected = new byte[gray.Length];
        foreach (var tone in profiles)
        {
            // The dither phase is indexed across the entire image, including row and tile boundaries.
            for (int i = 0; i < gray.Length; ++i)
                expected[i] = tone == ToneProfile.LegacyBinary ? gray[i]
                    : tone.UseWhite(gray[i], i) ? (byte)255 : (byte)0;
            Check(BluRayToneMapping.Apply(source, tone), expected, $"Gray8 {tone}");
            Check(BluRayCompositeLoader.Load(input, tone, CancellationToken.None), expected, $"BGRA {tone}");
        }

        var canceled = new CancellationToken(canceled: true);
        ExpectCancellation(() => BluRayToneMapping.Apply(source, ToneProfile.Photo, canceled));
        ExpectCancellation(() => BluRayCompositeLoader.Load(input, ToneProfile.Photo, canceled));
        if (!source.Pixels.SequenceEqual(gray) || !bgra.AsSpan().SequenceEqual(original))
            throw new InvalidOperationException("BD tone processing changed shared input pixels.");
        Console.WriteLine("blu-ray-tiled-tone: passed (global dither phase, alpha, brightness, gamma, cancellation)");
    }

    private static void Check(BluRayGray8Raster actual, byte[] expected, string label)
    {
        if (actual.Width != Width || actual.Height != Height)
            throw new InvalidOperationException($"{label} changed the raster dimensions.");
        int i = actual.Pixels.CommonPrefixLength(expected);
        if (i < expected.Length)
            throw new InvalidOperationException($"{label} at ({i % Width},{i / Width}) expected {expected[i]}, got {actual.Pixels[i]}.");
    }

    private static void ExpectCancellation(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("BD tone processing ignored cancellation.");
    }
}
