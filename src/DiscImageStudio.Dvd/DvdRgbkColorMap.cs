using System.Buffers.Binary;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Dvd;

internal static class DvdRgbkColorMap
{
    private const int Side = 2048;
    internal const double Center = (Side - 1) / 2.0;
    private const uint Dark = 0xFF000000;
    private const int Components = 4;

    private static readonly double[] Linear = Enumerable.Range(0, 256).Select(srgbByte =>
    {
        double value = srgbByte / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }).ToArray();

    internal static byte[] Load(string path, int parallelism, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        BgraRaster source = RasterCodec.LoadBgra32(path);
        int shortSide = Math.Min(source.Width, source.Height);
        int startX = (source.Width - shortSide) / 2;
        int startY = (source.Height - shortSide) / 2;
        BoxInterval[] intervals = CreateBoxIntervals(shortSide);
        byte[] result = GC.AllocateUninitializedArray<byte>(Side * Side * Components);
        Parallel.For(0, Side, new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = parallelism == 0 ? -1 : parallelism,
        }, y =>
        {
            BoxInterval rows = intervals[y];
            for (int x = 0; x < Side; x++)
            {
                uint color = shortSide == Side
                    ? BinaryPrimitives.ReadUInt32LittleEndian(source.Pixels.AsSpan(
                        ((startY + y) * source.Width + startX + x) * Components))
                    : BoxPixel(source, startX, startY, intervals[x], rows);
                uint weights = Mix((byte)(color >> 16), (byte)(color >> 8), (byte)color, (byte)(color >> 24));
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan((y * Side + x) * Components), weights);
            }
        });
        return result;
    }

    internal static uint Sample(byte[] weights, double xMm, double yMm, double scale)
    {
        int x = (int)Math.Round(Center + xMm * scale);
        int y = (int)Math.Round(Center + yMm * scale);
        if ((uint)x >= Side || (uint)y >= Side)
        {
            return Dark;
        }
        return BinaryPrimitives.ReadUInt32LittleEndian(weights.AsSpan((y * Side + x) * Components));
    }

    private readonly record struct BoxInterval(int Start, int Count);

    private static BoxInterval[] CreateBoxIntervals(int sourceSide)
    {
        double scale = (double)sourceSide / Side;
        var intervals = new BoxInterval[Side];
        for (int i = 0; i < Side; i++)
        {
            if (sourceSide < Side)
            {
                intervals[i] = new BoxInterval((int)((i + 0.5) * scale), 1);
            }
            else
            {
                int first = (int)(i * scale + 0.5);
                int end = (int)((i + 1) * scale + 0.5);
                intervals[i] = new BoxInterval(first, end - first);
            }
        }
        return intervals;
    }

    private static uint BoxPixel(BgraRaster source, int startX, int startY, BoxInterval columns, BoxInterval rows)
    {
        int blue = 0, green = 0, red = 0, alpha = 0;
        for (int row = 0; row < rows.Count; row++)
        {
            int lineBlue = 0, lineGreen = 0, lineRed = 0, lineAlpha = 0;
            int offset = ((startY + rows.Start + row) * source.Width + startX + columns.Start) * Components;
            for (int column = 0; column < columns.Count; column++, offset += Components)
            {
                byte a = source.Pixels[offset + 3];
                lineBlue += (source.Pixels[offset] * a + 127) / 255;
                lineGreen += (source.Pixels[offset + 1] * a + 127) / 255;
                lineRed += (source.Pixels[offset + 2] * a + 127) / 255;
                lineAlpha += a;
            }

            // Round each pass to bytes, as in the two-pass BOX filter used for the 43284 trial.
            int round = columns.Count / 2;
            blue += (lineBlue + round) / columns.Count;
            green += (lineGreen + round) / columns.Count;
            red += (lineRed + round) / columns.Count;
            alpha += (lineAlpha + round) / columns.Count;
        }

        int roundRows = rows.Count / 2;
        int opacity = (alpha + roundRows) / rows.Count;
        if (opacity == 0)
        {
            return 0;
        }
        int outputBlue = Math.Min(255, (blue + roundRows) / rows.Count * 255 / opacity);
        int outputGreen = Math.Min(255, (green + roundRows) / rows.Count * 255 / opacity);
        int outputRed = Math.Min(255, (red + roundRows) / rows.Count * 255 / opacity);
        return (uint)outputBlue | (uint)outputGreen << 8 | (uint)outputRed << 16 | (uint)opacity << 24;
    }

    // RayInk Mixer, gamma=1, using the XYZ responses of the selected DVD-RW RGBK recipes
    // in the local k=0.40 model. The matrix folds in Bradford adaptation to the 6500 K
    // model illuminant and RayInk's scale that fits the brightest sRGB cube corner.
    private static uint Mix(byte red, byte green, byte blue, byte alpha)
    {
        if (alpha == 0)
        {
            return Dark;
        }

        double r = Linear[red];
        double g = Linear[green];
        double b = Linear[blue];
        (double rArea, double gArea, double bArea) = LinearAreas(r, g, b);
        if (rArea < 0 || gArea < 0 || bArea < 0)
        {
            double luma = r * 0.2126729 + g * 0.7151522 + b * 0.0721750;
            (double rGrey, double gGrey, double bGrey) = LinearAreas(luma, luma, luma);
            double saturation = LimitSaturation(rArea, rGrey, 1);
            saturation = LimitSaturation(gArea, gGrey, saturation);
            saturation = LimitSaturation(bArea, bGrey, saturation);
            rArea = rGrey + (rArea - rGrey) * saturation;
            gArea = gGrey + (gArea - gGrey) * saturation;
            bArea = bGrey + (bArea - bGrey) * saturation;
        }

        rArea = Math.Max(0, rArea);
        gArea = Math.Max(0, gArea);
        bArea = Math.Max(0, bArea);
        double normalization = Math.Max(1, rArea + gArea + bArea);
        double opacity = alpha / 255.0;
        double dark = 1 - (rArea + gArea + bArea) / normalization;
        return Quantize(rArea / normalization * opacity, gArea / normalization * opacity,
            bArea / normalization * opacity, dark * opacity + 1 - opacity);
    }

    private static (double R, double G, double B) LinearAreas(double r, double g, double b)
        => (r * 0.2259880192712185 + g * 0.04988440412547183 - b * 0.011237467933737165,
            -r * 0.00341908048922558 + g * 0.3449041071950167 + b * 0.030476358497485225,
            r * 0.006430636199680516 + g * 0.03373692979005969 + b * 0.32323609334403025);

    private static double LimitSaturation(double area, double grey, double maximum)
        => area < grey ? Math.Min(maximum, grey / (grey - area)) : maximum;

    private static uint Quantize(double r, double g, double b, double k)
    {
        Span<double> areas = [r, g, b, Math.Max(0, k)];
        Span<int> weights = stackalloc int[Components];
        double sum = areas[0] + areas[1] + (areas[2] + areas[3]);
        int remainder = 255;
        for (int index = 0; index < areas.Length; index++)
        {
            double value = areas[index] / sum * 255;
            weights[index] = (int)value;
            areas[index] = value - weights[index];
            remainder -= weights[index];
        }
        while (remainder-- > 0)
        {
            int largest = 0;
            for (int index = 1; index < areas.Length; index++)
            {
                if (areas[index] > areas[largest]) largest = index;
            }
            weights[largest]++;
            areas[largest] = -1;
        }
        return (uint)weights[0] | (uint)weights[1] << 8 | (uint)weights[2] << 16 | (uint)weights[3] << 24;
    }

    internal static void WritePreviewPixel(uint weights, Span<byte> pixel)
    {
        double r = (weights & 255) / 255.0;
        double g = ((weights >> 8) & 255) / 255.0;
        double b = ((weights >> 16) & 255) / 255.0;
        pixel[0] = SrgbByte(0.1081221519072886 - 0.09313408540118062 * r - 0.29151439181935046 * g
            + 3.1179615351351133 * b);
        pixel[1] = SrgbByte(0.055692117095070284 + 0.05193569063969151 * r + 2.918585150838209 * g
            - 0.27337362232674145 * b);
        pixel[2] = SrgbByte(0.0372687395719805 + 4.408917919341469 * r - 0.6587418450295988 * g
            + 0.21538784746230694 * b);
        pixel[3] = 255;
    }

    private static byte SrgbByte(double linear)
    {
        double value = Math.Clamp(linear, 0, 1);
        double srgb = value <= 0.0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;
        return (byte)Math.Round(srgb * 255);
    }
}
