using DiscImageStudio.Core;

namespace DiscImageStudio.BluRay;

/// <summary>Applies the shared tone profile once, at source-image resolution: sRGB
/// linearization, brightness and pixel-level dither decide each pixel's binary state before
/// the 3T/6T mapping. Payload positions are far denser than any practical raster, so this
/// is the only place a BD picture is quantized.</summary>
public static class BluRayToneMapping
{
    private const int TileSize = 128;

    public static BluRayGray8Raster Apply(BluRayGray8Raster source, ToneProfile tone,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ToneProfile effective = tone.Normalized();
        if (effective.IsLegacyBinary)
        {
            return source;
        }

        cancellationToken.ThrowIfCancellationRequested();
        byte[] pixels = source.Pixels.ToArray();
        ApplyInPlace(pixels, source.Width, effective, cancellationToken);
        return new BluRayGray8Raster(source.Width, source.Height, pixels);
    }

    /// <summary>Quantizes a private, tightly packed Gray8 buffer. The legacy profile
    /// leaves the threshold decision to the sampler. Discard the buffer on cancellation.</summary>
    public static void ApplyInPlace(Memory<byte> pixels, int width, ToneProfile tone,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        if (pixels.IsEmpty || pixels.Length % width != 0)
            throw new ArgumentException("Expected complete Gray8 rows.", nameof(pixels));

        cancellationToken.ThrowIfCancellationRequested();
        ToneProfile effective = tone.Normalized();
        if (effective.IsLegacyBinary)
            return;

        int height = pixels.Length / width;
        int columns = (width - 1) / TileSize + 1;
        int rows = (height - 1) / TileSize + 1;
        void ApplyTile(int tile)
        {
            int x = tile % columns * TileSize, y = tile / columns * TileSize;
            int endX = x + Math.Min(TileSize, width - x);
            int endY = y + Math.Min(TileSize, height - y);
            Span<byte> gray = pixels.Span;
            for (; y < endY; y++)
            {
                // The dither phase belongs to the full raster, including partial
                // edge tiles. It must never depend on a worker or tile-local index.
                int row = y * width;
                for (int index = row + x; index < row + endX; index++)
                    gray[index] = effective.UseWhite(gray[index], index) ? (byte)255 : (byte)0;
            }
        }

        if (columns * rows == 1)
            ApplyTile(0);
        else
            Parallel.For(0, columns * rows, new ParallelOptions { CancellationToken = cancellationToken }, ApplyTile);
        cancellationToken.ThrowIfCancellationRequested();
    }
}
