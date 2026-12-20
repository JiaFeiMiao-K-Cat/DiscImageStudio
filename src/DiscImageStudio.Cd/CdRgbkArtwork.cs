using System.Buffers.Binary;
using System.Numerics;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Cd;

internal sealed class CdRgbkArtwork
{
    private const int ArchivedMaxSide = 4096;
    private const int Components = 4;
    private const int SampleCacheBits = 8;
    [ThreadStatic]
    private static ColorCacheEntry[]? _sampleCache;

    private readonly int _side;
    private readonly byte[]? _pixels;
    private readonly Areas[]? _archivedPixels;

    // CIE XYZ area fit and white mix from the 20° reference replays.
    private static readonly ColorFit OptimizedFit = new(
        new(.1751405894756317f, -.025092093273997307f, -.002048492431640625f),
        new(.018589956685900688f, .4440496563911438f, .005360392853617668f),
        new(.0314568392932415f, .13052724301815033f, .22201591730117798f),
        new(.19541104137897491f, .7675625085830688f, .03702647238969803f),
        new(.148f, .468f, .384f));

    // Calibration used by the archived custom-palette reference waveform.
    private static readonly ColorFit ArchivedFit = new(
        new(.23859646916389465f, .012350603006780148f, .007424348965287209f),
        new(.021912453696131706f, .437953919172287f, .005651014391332865f),
        new(.03001898154616356f, .044011179357767105f, .20208102464675903f),
        new(.216783344745636f, .7244606018066406f, .0587560310959816f),
        new(.25837141275405884f, .46551740169525146f, .2761111855506897f));

    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(value =>
    {
        float normalized = value / 255f;
        return normalized <= .04045f ? normalized / 12.92f : MathF.Pow((normalized + .055f) / 1.055f, 2.4f);
    }).ToArray();

    private CdRgbkArtwork(BgraRaster source)
    {
        _side = source.Width;
        _pixels = source.Pixels;
    }

    private CdRgbkArtwork(int side, Areas[] archivedPixels)
    {
        _side = side;
        _archivedPixels = archivedPixels;
    }

    internal double Center => _side / 2.0;

    internal readonly record struct Areas(ushort Red, ushort Green, ushort Blue)
    {
        internal byte Classify(ushort threshold)
            => threshold < Red ? (byte)0 : threshold < Green ? (byte)1 : threshold < Blue ? (byte)2 : (byte)3;

        internal void WritePreviewPixel(Span<byte> pixel)
        {
            double r = Red / 65536.0;
            double g = (Green - Red) / 65536.0;
            double b = (Blue - Green) / 65536.0;
            double k = 1 - Blue / 65536.0;

            // 20° D65 groove model, adapted to display white and written as BGRA.
            pixel[0] = ToSrgb(.30424967980725454 * r - .05031822866929904 * g
                + 2.548229163563395 * b + .6341908980495522 * k);
            pixel[1] = ToSrgb(-.17478980772958133 * r + 2.1702398974876536 * g
                + .02655320812151832 * b + .02691198926514448 * k);
            pixel[2] = ToSrgb(5.172653704307102 * r + .24859714783821765 * g
                + .3075623445003893 * b + .19082931436946746 * k);
            pixel[3] = 255;
        }
    }

    internal static CdRgbkArtwork Load(string path, CancellationToken token, bool useArchivedFit = false)
    {
        token.ThrowIfCancellationRequested();
        BgraRaster source = RasterCodec.LoadBgra32(path);
        if (source.Width != source.Height)
            throw new ArgumentException("CD RGBK requires a square disc composite.", nameof(path));

        token.ThrowIfCancellationRequested();
        if (!useArchivedFit)
            return new CdRgbkArtwork(source);

        // Reproduce the BOX reduction used by the archived custom-palette recording.
        int edge = Math.Min(source.Width, ArchivedMaxSide);
        var areas = new Areas[edge * edge];
        BoxInterval[] intervals = CreateBoxIntervals(source.Width, edge);
        Parallel.For(0, edge, new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = CdBlockPipeline.WorkerCount
        }, y =>
        {
            for (int x = 0; x < edge; x++)
            {
                uint color = source.Width == edge
                    ? BinaryPrimitives.ReadUInt32LittleEndian(source.Pixels.AsSpan((y * edge + x) * Components))
                    : BoxPixel(source, intervals[x], intervals[y]);
                areas[y * edge + x] = Mix((byte)(color >> 16), (byte)(color >> 8), (byte)color, (byte)(color >> 24), ArchivedFit);
            }
        });
        return new CdRgbkArtwork(edge, areas);
    }

    internal Areas Sample(double pixelX, double pixelY)
    {
        int x = Math.Clamp((int)Math.Floor(Center + pixelX), 0, _side - 1);
        int y = Math.Clamp((int)Math.Floor(Center + pixelY), 0, _side - 1);
        int index = y * _side + x;
        if (_archivedPixels is not null)
            return _archivedPixels[index];

        uint color = BinaryPrimitives.ReadUInt32LittleEndian(_pixels!.AsSpan(index * Components));
        if (color >> 24 == 0)
            return default;

        // The calibrated fit depends only on the straight BGRA value.
        ColorCacheEntry[] cache = _sampleCache ??= new ColorCacheEntry[1 << SampleCacheBits];
        uint cacheIndex = unchecked(color * 2654435761u) >> (32 - SampleCacheBits);
        ref ColorCacheEntry entry = ref cache[cacheIndex];
        if (entry.Bgra != color)
            entry = new ColorCacheEntry(color,
                Mix((byte)(color >> 16), (byte)(color >> 8), (byte)color, (byte)(color >> 24), OptimizedFit));
        return entry.Areas;
    }

    private readonly record struct ColorCacheEntry(uint Bgra, Areas Areas);

    private readonly record struct BoxInterval(int Start, int Count);

    private static BoxInterval[] CreateBoxIntervals(int inputSide, int outputSide)
    {
        var result = new BoxInterval[outputSide];
        double scale = (double)inputSide / outputSide;
        for (int index = 0; index < result.Length; index++)
        {
            int first = (int)(index * scale + 0.5);
            int end = (int)((index + 1) * scale + 0.5);
            result[index] = new BoxInterval(first, end - first);
        }

        return result;
    }

    private static uint BoxPixel(BgraRaster source, BoxInterval columns, BoxInterval rows)
    {
        int blue = 0, green = 0, red = 0, alpha = 0;
        for (int row = 0; row < rows.Count; row++)
        {
            int lineBlue = 0, lineGreen = 0, lineRed = 0, lineAlpha = 0;
            int offset = ((rows.Start + row) * source.Width + columns.Start) * Components;
            for (int column = 0; column < columns.Count; column++, offset += Components)
            {
                byte opacity = source.Pixels[offset + 3];
                lineBlue += (source.Pixels[offset] * opacity + 127) / 255;
                lineGreen += (source.Pixels[offset + 1] * opacity + 127) / 255;
                lineRed += (source.Pixels[offset + 2] * opacity + 127) / 255;
                lineAlpha += opacity;
            }

            // The calibrated BOX filter averages premultiplied bytes and rounds each pass.
            int round = columns.Count / 2;
            blue += (lineBlue + round) / columns.Count;
            green += (lineGreen + round) / columns.Count;
            red += (lineRed + round) / columns.Count;
            alpha += (lineAlpha + round) / columns.Count;
        }

        int roundRows = rows.Count / 2;
        int outputAlpha = (alpha + roundRows) / rows.Count;
        if (outputAlpha == 0)
            return 0;

        int outputBlue = Math.Min(255, (blue + roundRows) / rows.Count * 255 / outputAlpha);
        int outputGreen = Math.Min(255, (green + roundRows) / rows.Count * 255 / outputAlpha);
        int outputRed = Math.Min(255, (red + roundRows) / rows.Count * 255 / outputAlpha);
        return (uint)outputBlue | (uint)outputGreen << 8 | (uint)outputRed << 16 | (uint)outputAlpha << 24;
    }

    private sealed record ColorFit(Vector3 Red, Vector3 Green, Vector3 Blue, Vector3 Luma, Vector3 White);

    private static Areas Mix(byte red, byte green, byte blue, byte alpha, ColorFit fit)
    {
        if (alpha == 0)
            return default;

        float opacity = alpha / 255f;
        float r = Linear[red] * opacity;
        float g = Linear[green] * opacity;
        float b = Linear[blue] * opacity;

        float redArea = Area(r, g, b, fit.Red);
        float greenArea = Area(r, g, b, fit.Green);
        float blueArea = Area(r, g, b, fit.Blue);
        float luma = r * fit.Luma.X + g * fit.Luma.Y + b * fit.Luma.Z;
        float neutralRed = luma * fit.White.X;
        float neutralGreen = luma * fit.White.Y;
        float neutralBlue = luma * fit.White.Z;
        float redChroma = redArea - neutralRed;
        float greenChroma = greenArea - neutralGreen;
        float blueChroma = blueArea - neutralBlue;
        float chroma = (redChroma + greenChroma) + blueChroma;
        float neutral = (neutralRed + neutralGreen) + neutralBlue;
        // Follow the same-luminance chroma ray until an area reaches zero or their sum reaches one.
        float keep = Math.Min(ChromaLimit(neutralRed, redChroma),
            Math.Min(ChromaLimit(neutralGreen, greenChroma), ChromaLimit(neutralBlue, blueChroma)));
        if (chroma > 0)
            keep = Math.Min(keep, (1f - neutral) / chroma);
        keep = Math.Clamp(keep, 0f, 1f);
        redArea = Math.Clamp(neutralRed + redChroma * keep, 0f, 1f);
        greenArea = Math.Clamp(neutralGreen + greenChroma * keep, 0f, 1f);
        blueArea = Math.Clamp(neutralBlue + blueChroma * keep, 0f, 1f);
        return new Areas(Threshold(redArea), Threshold(redArea + greenArea), Threshold((redArea + greenArea) + blueArea));
    }

    // Match the single-precision batched matrix multiply of the calibration map.
    private static float Area(float red, float green, float blue, Vector3 weights)
        => MathF.FusedMultiplyAdd(blue, weights.Z, MathF.FusedMultiplyAdd(green, weights.Y, red * weights.X));

    private static float ChromaLimit(float neutral, float chroma)
        => chroma < 0 ? neutral / -chroma : 1f;

    // This integer count preserves the original test (n + .5) / 65536 < cumulative.
    // The 43480 layout has fewer than 65,536 turns, so the reversed value 65535 is unused.
    private static ushort Threshold(float cumulative)
        => (ushort)Math.Clamp((int)Math.Ceiling(cumulative * 65536.0 - .5), 0, ushort.MaxValue);

    private static byte ToSrgb(double linear)
    {
        double value = Math.Clamp(linear, 0, 1);
        double srgb = value <= .0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - .055;
        return (byte)Math.Round(srgb * 255);
    }
}
