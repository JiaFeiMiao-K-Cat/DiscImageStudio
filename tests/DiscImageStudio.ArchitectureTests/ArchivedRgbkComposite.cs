using System.IO;
using System.Security.Cryptography;
using DiscImageStudio.ImageIO;

/// <summary>Reconstructs the straight-alpha input to the color fit for a recorded RGBK burn.</summary>
internal sealed class ArchivedRgbkComposite : IDisposable
{
    private const int SourceSide = 8192;
    private const int Components = 4;
    private readonly string _directory;

    private ArchivedRgbkComposite(string directory)
    {
        _directory = directory;
        PngPath = Path.Combine(directory, "historical-box.png");
    }

    internal string PngPath { get; }

    internal static ArchivedRgbkComposite Create(string sourcePath, string expectedSha256, int outputSide)
    {
        using FileStream original = File.OpenRead(sourcePath);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(original));
        if (sha256 != expectedSha256)
            throw new InvalidDataException($"Expected the original RGBK composite PNG at {sourcePath}, got SHA-256 {sha256}.");

        BgraRaster source = RasterCodec.LoadBgra32(sourcePath);
        if (source.Width != SourceSide || source.Height != SourceSide)
            throw new InvalidDataException($"Expected the archived {SourceSide} × {SourceSide} RGBK composite at {sourcePath}.");

        byte[] reduced = Reduce(source, outputSide);
        var result = new ArchivedRgbkComposite(Directory.CreateTempSubdirectory("rgbk-archive-parity-").FullName);
        try
        {
            RasterCodec.SavePng(result.PngPath, outputSide, outputSide, reduced, grayscale: false);
            BgraRaster saved = RasterCodec.LoadBgra32(result.PngPath);
            if (saved.Width != outputSide || saved.Height != outputSide || !reduced.AsSpan().SequenceEqual(saved.Pixels))
                throw new InvalidDataException("PNG round trip changed the historical straight-alpha BGRA pixels.");
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static byte[] Reduce(BgraRaster source, int outputSide)
    {
        if (outputSide <= 0 || outputSide >= SourceSide || SourceSide % outputSide != 0)
            throw new ArgumentOutOfRangeException(nameof(outputSide));

        int factor = SourceSide / outputSide;
        int stride = source.Width * Components;
        byte[] pixels = new byte[checked(outputSide * outputSide * Components)];
        Parallel.For(0, outputSide, y =>
        {
            for (int x = 0; x < outputSide; x++)
            {
                int sourceOffset = (y * factor * source.Width + x * factor) * Components;
                ReducePixel(source.Pixels, sourceOffset, stride, factor, pixels.AsSpan((y * outputSide + x) * Components, Components));
            }
        });
        return pixels;
    }

    private static void ReducePixel(byte[] source, int start, int stride, int factor, Span<byte> result)
    {
        int blue = 0, green = 0, red = 0, alpha = 0;
        int round = factor / 2;
        for (int row = 0; row < factor; row++)
        {
            int rowBlue = 0, rowGreen = 0, rowRed = 0, rowAlpha = 0;
            int offset = start + row * stride;
            for (int column = 0; column < factor; column++, offset += Components)
            {
                byte opacity = source[offset + 3];
                rowBlue += (source[offset] * opacity + 127) / 255;
                rowGreen += (source[offset + 1] * opacity + 127) / 255;
                rowRed += (source[offset + 2] * opacity + 127) / 255;
                rowAlpha += opacity;
            }

            // The burn used two separable BOX passes, each rounded to a byte.
            blue += (rowBlue + round) / factor;
            green += (rowGreen + round) / factor;
            red += (rowRed + round) / factor;
            alpha += (rowAlpha + round) / factor;
        }

        int outputAlpha = (alpha + round) / factor;
        if (outputAlpha == 0)
            return;

        result[0] = (byte)Math.Min(255, (blue + round) / factor * 255 / outputAlpha);
        result[1] = (byte)Math.Min(255, (green + round) / factor * 255 / outputAlpha);
        result[2] = (byte)Math.Min(255, (red + round) / factor * 255 / outputAlpha);
        result[3] = (byte)outputAlpha;
    }

    public void Dispose()
    {
        File.Delete(PngPath);
        Directory.Delete(_directory);
    }
}
