using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Dvd;

internal sealed class DvdRgbkColorMap
{
    private const uint Dark = 0xFF000000;
    private const int Components = 4;

    private static readonly double[] Linear = Enumerable.Range(0, 256).Select(srgbByte =>
    {
        double value = srgbByte / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }).ToArray();

    private readonly BgraRaster _source;
    private readonly int _side;
    private readonly int _left;
    private readonly int _top;
    private readonly double _center;
    private readonly double _scale;
    private readonly double _outerRadiusMm;

    internal DvdRgbkColorMap(BgraRaster source, double outerRadiusMm)
    {
        _source = source;
        _side = Math.Min(source.Width, source.Height);
        _left = (source.Width - _side) / 2;
        _top = (source.Height - _side) / 2;
        _center = (_side - 1) / 2.0;
        _scale = _center / outerRadiusMm;
        _outerRadiusMm = outerRadiusMm;
    }

    internal static DvdRgbkColorMap Open(string path, double outerRadiusMm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        BgraRaster source = RasterCodec.LoadBgra32(path);
        token.ThrowIfCancellationRequested();
        return new DvdRgbkColorMap(source, outerRadiusMm);
    }

    internal double PixelsPerMm => _scale;

    internal uint Sample(double xMm, double yMm) => MixPixel(ReadPixel(xMm, yMm));

    internal uint ReadPixel(double xMm, double yMm)
    {
        if (_side == 1 && (Math.Abs(xMm) > _outerRadiusMm || Math.Abs(yMm) > _outerRadiusMm))
            return 0;

        int x = (int)Math.Round(_center + xMm * _scale);
        int y = (int)Math.Round(_center + yMm * _scale);
        return PixelAt(x, y);
    }

    // Return a raw BGRA value only when the entire positional uncertainty
    // fits in the same nearest-neighbour pixel. Ties use the exact spiral.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadNear(double xMm, double yMm, double safeDistance, out uint pixel)
    {
        double u = _center + xMm * _scale, v = _center + yMm * _scale;
        double x = Math.Round(u), y = Math.Round(v);
        if (Math.Abs(u - x) < safeDistance && Math.Abs(v - y) < safeDistance)
        {
            pixel = PixelAt((int)x, (int)y);
            return true;
        }
        pixel = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint PixelAt(int x, int y)
    {
        if ((uint)x >= (uint)_side || (uint)y >= (uint)_side)
            return 0;

        int offset = ((_top + y) * _source.Width + _left + x) * Components;
        return BinaryPrimitives.ReadUInt32LittleEndian(_source.Pixels.AsSpan(offset));
    }

    internal static uint MixPixel(uint color)
        => Mix((byte)(color >> 16), (byte)(color >> 8), (byte)color, (byte)(color >> 24));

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
