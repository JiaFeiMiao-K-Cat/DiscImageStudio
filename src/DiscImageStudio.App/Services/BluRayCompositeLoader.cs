using System.Buffers.Binary;
using DiscImageStudio.BluRay;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Imaging;

namespace DiscImageStudio.Services;

/// <summary>Only for design composites shared by preview, export and burn. User images and CLI
/// input retain the smaller limits enforced by BluRayImageLoader.</summary>
internal static class BluRayCompositeLoader
{
    private const long MaxPixels = (long)RingImageQuality.HighResolutionGenerationSize
        * RingImageQuality.HighResolutionGenerationSize;
    // Allow PNG framing and deflate overhead beyond four uncompressed bytes per pixel.
    private const long MaxFileBytes = MaxPixels * 5;

    internal static BluRayGray8Raster Load(RasterSource path, CancellationToken cancellationToken)
        => Load(path, null, cancellationToken);

    internal static BluRayGray8Raster Load(RasterSource path, ToneProfile? tone, CancellationToken cancellationToken)
        => BluRayImageLoader.ConsumeGray8(Decode(path, cancellationToken), tone, cancellationToken, preservePixels: path.InMemory);

    internal static BluRayDiffractionArtwork LoadDiffraction(RasterSource path, BluRayDiscParameters disc,
        double imageOuterRadiusMm, CancellationToken cancellationToken)
    {
        BgraRaster frame = Decode(path, cancellationToken);
        // Keep the shared input buffer alive for parallel artwork sampling.
        uint ReadPixel(int x, int y) => BinaryPrimitives.ReadUInt32LittleEndian(
            frame.Pixels.AsSpan((y * frame.Width + x) * 4, 4));
        return BluRayDiffractionArtwork.FromPixelSource(disc, frame.Width, frame.Height, ReadPixel, imageOuterRadiusMm);
    }

    private static BgraRaster Decode(RasterSource path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path.Path);
        cancellationToken.ThrowIfCancellationRequested();
        BgraRaster frame = path.LoadBgra32(MaxFileBytes, MaxPixels);
        cancellationToken.ThrowIfCancellationRequested();
        return frame;
    }
}
