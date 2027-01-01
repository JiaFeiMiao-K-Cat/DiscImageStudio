using DiscImageStudio.BluRay;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Services;

/// <summary>Loads an image as Gray8 without choosing a Blu-ray intensity-to-byte mapping.</summary>
public static class BluRayImageLoader
{
    private const long MaxFileBytes = 256L * 1024 * 1024;
    private const long MaxPixels = 64L * 1024 * 1024;

    public static BluRayDiffractionArtwork LoadDiffraction(RasterSource path, BluRayDiscParameters disc,
        double imageOuterRadiusMm, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path.Path);
        cancellationToken.ThrowIfCancellationRequested();
        BgraRaster frame = path.LoadBgra32(MaxFileBytes, MaxPixels);
        cancellationToken.ThrowIfCancellationRequested();
        return BluRayDiffractionArtwork.FromBgra32(disc, frame.Width, frame.Height, frame.Pixels, imageOuterRadiusMm: imageOuterRadiusMm);
    }

    /// <summary>Uses encoded-space Rec. 709 weights and composites straight alpha over
    /// white. Without a tone profile the conversion preserves source dimensions and performs
    /// no thresholding, dithering, ICC conversion or optical-reflectance calibration.
    /// A tone profile uses the same global image-pixel index as Blu-ray export.</summary>
    public static BluRayGray8Raster Load(string path, CancellationToken cancellationToken = default)
        => Load(path, tone: null, cancellationToken);

    public static BluRayGray8Raster Load(RasterSource path, ToneProfile? tone,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path.Path);
        cancellationToken.ThrowIfCancellationRequested();
        BgraRaster frame = path.LoadBgra32(MaxFileBytes, MaxPixels);
        return ConsumeGray8(frame, tone, cancellationToken, preservePixels: path.InMemory);
    }

    internal static BluRayGray8Raster ConsumeGray8(BgraRaster frame, ToneProfile? tone,
        CancellationToken cancellationToken, bool preservePixels = false)
    {
        int width = frame.Width, height = frame.Height;
        byte[] bgra = frame.Pixels;
        // Private file decodes can be packed in place. Memory composites can be
        // shared with a concurrent colour preview or a subsequent export.
        int count = checked(width * height);
        Memory<byte> buffer = preservePixels ? new byte[count] : bgra.AsMemory(0, count);
        Span<byte> gray = buffer.Span;
        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int pixel = y * width + x;
                int offset = pixel * 4;
                int weighted = 2126 * bgra[offset + 2] + 7152 * bgra[offset + 1] + 722 * bgra[offset];
                int alpha = bgra[offset + 3];
                gray[pixel] = (byte)((weighted * alpha + 2_550_000 * (255 - alpha) + 1_275_000) / 2_550_000);
            }
        }

        if (tone is { } profile)
            BluRayToneMapping.ApplyInPlace(buffer, width, profile, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        return new(width, height, gray);
    }

    /// <summary>Checks file size and first-frame dimensions without copying or decoding
    /// the pixel buffer, so preprocessing cannot bypass the source resource limits.</summary>
    public static void ValidateSource(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        RasterCodec.ValidateSource(path, MaxFileBytes, MaxPixels);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public static BluRayImagePayloadMapping CreateMapping(string path, BluRayDiscParameters disc,
        IBluRayLuminanceMapping mapping, CancellationToken cancellationToken = default,
        ToneProfile? tone = null)
    {
        // Validate the unresolved strategy before loading any source file.
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(disc);
        disc.Validate();
        return new(disc, Load(path, tone, cancellationToken), mapping);
    }
}
