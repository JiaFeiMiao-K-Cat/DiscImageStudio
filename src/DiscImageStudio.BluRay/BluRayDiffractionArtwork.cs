using System.Numerics;
using System.Runtime.Intrinsics;
using DiscImageStudio.BluRay.Encoding;

namespace DiscImageStudio.BluRay;

public enum BluRayDiffractionPattern : byte
{
    Red,
    Green,
    Blue,
    Dark,
    Yellow,
}

/// <summary>Samples calibrated disc geometry and assigns tangential diffraction patterns along the track.</summary>
public sealed class BluRayDiffractionArtwork
{
    private const int AzimuthCells = 4096;
    private const double ViewingFactor = 0.60;
    private const double ChannelBitsPerSector = (double)BluRayDiscParameters.ChannelBitsPerRecordingUnit
        / BluRayDiscParameters.SectorsPerCluster;
    private const int FrameBits = BluRayRecordingFrameEncoder.ChannelBitsPerFrame;
    private const int BlocksPerFrame = BluRayRecordingFrameEncoder.DcControlBitsPerFrame;
    private const int BlockBits = BluRayDiffractionTrellis.ChannelBitsPerBlock;
    private const int FirstFrameMidpoint = BluRayRecordingUnitEncoder.RunInChannelBits + FrameBits / 2;
    private const double YellowRedEquivalent = 0.6583066666;
    private const double YellowGreenEquivalent = 0.6999338233;
    private const double YellowBlueEquivalent = -0.0405927396;

    public static double ReferenceIncidenceDegrees => Math.Asin(ViewingFactor) * 180 / Math.PI;

    private static readonly double[] LinearSrgb = Enumerable.Range(0, 256).Select(value =>
    {
        double srgb = value / 255.0;
        return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
    }).ToArray();
    private static readonly Matrix4x4 PreviewRgb = CreatePreviewRgb();

    private readonly BluRayTrackGeometry _geometry;
    private readonly Func<double, double, (byte Red, byte Green, byte Blue)> _sampleSrgb;
    private readonly double _startAngle;
    private readonly double _halfWidth, _halfHeight, _rasterScale;
    private readonly (double OffsetMm, double MarginPixels)[]? _rasterBlocks;

    /// <param name="disc">The disc preset with the physical layout used for recording.</param>
    /// <param name="sampleSrgb">Samples sRGB triples in millimetres with positive X right and positive Y up.</param>
    /// <param name="allowParallelSampling">Opt in only when the callback is thread-safe.</param>
    public BluRayDiffractionArtwork(BluRayDiscParameters disc,
        Func<double, double, (byte Red, byte Green, byte Blue)> sampleSrgb, bool allowParallelSampling = false)
    {
        ArgumentNullException.ThrowIfNull(disc);
        ArgumentNullException.ThrowIfNull(sampleSrgb);
        Disc = disc;
        _geometry = new(disc);
        _sampleSrgb = sampleSrgb;
        _startAngle = (disc.StartAngleDegrees % 360) * Math.PI / 180;
        CanSampleInParallel = allowParallelSampling;
    }

    private BluRayDiffractionArtwork(BluRayDiscParameters disc,
        Func<double, double, (byte Red, byte Green, byte Blue)> sampleSrgb,
        int width, int height, double scale) : this(disc, sampleSrgb, allowParallelSampling: true)
    {
        // Only nearest-neighbour rasters can use a bounded position estimate.
        // Keep the original path when most samples would need an exact lookup.
        if (!_geometry.SupportsPixelReuse) return;
        double margin = _geometry.PixelReuseSafetyMarginMm;
        if (margin * scale >= 0.125) return;

        _halfWidth = width / 2.0;
        _halfHeight = height / 2.0;
        _rasterScale = scale;
        _rasterBlocks = new (double, double)[BlocksPerFrame];
        for (int block = 0; block < BlocksPerFrame; block++)
        {
            double offset = BlockOffsetBits(block) * _geometry.MillimetresPerChannelBit;
            _rasterBlocks[block] = (offset, _geometry.TangentErrorPixels(offset, scale, Math.Max(width, height)));
        }
    }

    public BluRayDiscParameters Disc { get; }
    internal bool CanSampleInParallel { get; }

    /// <summary>Models the local area mixture at the reference viewing geometry, with the dark pattern as display black.</summary>
    public (byte Red, byte Green, byte Blue) PreviewColorAt(double xMm, double yMm)
    {
        var (red, green, blue) = _sampleSrgb(xMm, yMm);
        var (r, g, b, y) = MixLinearSrgb(LinearSrgb[red], LinearSrgb[green], LinearSrgb[blue]);
        Vector3 areas = new((float)(r + y * YellowRedEquivalent), (float)(g + y * YellowGreenEquivalent),
            (float)(b + y * YellowBlueEquivalent));
        Vector3 rgb = Vector3.TransformNormal(areas, PreviewRgb);
        return (SrgbByte(rgb.X), SrgbByte(rgb.Y), SrgbByte(rgb.Z));
    }

    /// <summary>Nominal tangential grating period for the reference viewing geometry.</summary>
    public static double PeriodChannelBits(BluRayDiffractionPattern pattern)
    {
        const double wavelengthPerChannelBit = ViewingFactor * BluRayDiscParameters.ChannelBitLengthNm;
        return pattern switch
        {
            BluRayDiffractionPattern.Red => 620 / wavelengthPerChannelBit,
            BluRayDiffractionPattern.Green => 535 / wavelengthPerChannelBit,
            BluRayDiffractionPattern.Blue => 458 / wavelengthPerChannelBit,
            BluRayDiffractionPattern.Yellow => 570 / wavelengthPerChannelBit,
            // A balanced 3T/3T target keeps the main order in the UV and
            // gave less visible leakage than the seven-channel-bit target.
            BluRayDiffractionPattern.Dark => 6,
            _ => throw new ArgumentOutOfRangeException(nameof(pattern)),
        };
    }

    /// <summary>Creates immutable artwork from straight-alpha BGRA8888 pixels. The longest raster
    /// dimension spans twice the fit radius. Transparent pixels blend toward white as in the
    /// grayscale source loader, and the area outside the raster uses the dark pattern.</summary>
    public static BluRayDiffractionArtwork FromBgra32(BluRayDiscParameters disc, int width, int height,
        ReadOnlySpan<byte> bgra, double? imageOuterRadiusMm = null)
    {
        ArgumentNullException.ThrowIfNull(disc);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        long pixelCount = (long)width * height;
        if (pixelCount > int.MaxValue / 4 || bgra.Length != 4 * pixelCount)
            throw new ArgumentException("BGRA32 requires exactly four bytes per pixel.", nameof(bgra));
        double scale = RasterScale(disc, width, height, imageOuterRadiusMm);
        byte[] pixels = bgra.ToArray();
        return new(disc, (xMm, yMm) =>
        {
            int index = RasterIndex(xMm, yMm, width, height, scale);
            if (index < 0) return default;
            int offset = index * 4;
            byte alpha = pixels[offset + 3];
            if (alpha == 255) return (pixels[offset + 2], pixels[offset + 1], pixels[offset]);
            return (OverWhite(pixels[offset + 2], alpha), OverWhite(pixels[offset + 1], alpha),
                OverWhite(pixels[offset], alpha));
        }, width, height, scale);
    }

    /// <summary>The caller owns the thread-safe straight-alpha BGRA source during generation.</summary>
    public static BluRayDiffractionArtwork FromPixelSource(BluRayDiscParameters disc, int width, int height,
        Func<int, int, uint> readPixel, double imageOuterRadiusMm)
    {
        ArgumentNullException.ThrowIfNull(disc);
        ArgumentNullException.ThrowIfNull(readPixel);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        double scale = RasterScale(disc, width, height, imageOuterRadiusMm);
        return new(disc, (xMm, yMm) =>
        {
            double x = width / 2.0 + xMm * scale;
            double y = height / 2.0 - yMm * scale;
            if (!(x >= 0 && y >= 0 && x < width && y < height)) return default;
            uint pixel = readPixel((int)x, (int)y);
            byte alpha = (byte)(pixel >> 24);
            byte red = (byte)(pixel >> 16), green = (byte)(pixel >> 8), blue = (byte)pixel;
            if (alpha == 255) return (red, green, blue);
            return (OverWhite(red, alpha), OverWhite(green, alpha), OverWhite(blue, alpha));
        }, width, height, scale);
    }

    /// <summary>Uses a Gray8 source as neutral sRGB artwork with the same disc fit as the color raster.</summary>
    public static BluRayDiffractionArtwork FromGray8(BluRayDiscParameters disc,
        BluRayGray8Raster raster, double? imageOuterRadiusMm = null)
    {
        ArgumentNullException.ThrowIfNull(disc);
        ArgumentNullException.ThrowIfNull(raster);
        double scale = RasterScale(disc, raster.Width, raster.Height, imageOuterRadiusMm);
        return new(disc, (xMm, yMm) =>
        {
            int index = RasterIndex(xMm, yMm, raster.Width, raster.Height, scale);
            byte gray = index < 0 ? (byte)0 : raster.Pixels[index];
            return (gray, gray, gray);
        }, raster.Width, raster.Height, scale);
    }

    /// <summary>Samples frame centres for callers requesting one uniform pattern per recording frame.</summary>
    public void FillClusterPatterns(uint firstSector, Span<BluRayDiffractionPattern> patterns,
        CancellationToken cancellationToken = default)
        => FillPatterns(firstSector, patterns, 1, cancellationToken);

    /// <summary>One pattern per DC block, in recording order. Keep one dither threshold per frame
    /// so flat colours retain the original continuous gratings and calibrated area distribution.</summary>
    internal void FillClusterBlockPatterns(uint firstSector, Span<BluRayDiffractionPattern> patterns,
        CancellationToken cancellationToken = default)
        => FillPatterns(firstSector, patterns, BlocksPerFrame, cancellationToken);

    private void FillPatterns(uint firstSector, Span<BluRayDiffractionPattern> patterns, int stride,
        CancellationToken cancellationToken)
    {
        if (firstSector % BluRayDiscParameters.SectorsPerCluster != 0 || firstSector >= Disc.OutputSectors)
            throw new ArgumentOutOfRangeException(nameof(firstSector));
        int frameCount = patterns.Length / stride;
        if (patterns.IsEmpty || patterns.Length % stride != 0 || frameCount > BluRayEccEncoder.RecordingFrames)
            throw new ArgumentOutOfRangeException(nameof(patterns));

        long firstChannelBit = (long)(firstSector / BluRayDiscParameters.SectorsPerCluster)
            * BluRayDiscParameters.ChannelBitsPerRecordingUnit + FirstFrameMidpoint;
        cancellationToken.ThrowIfCancellationRequested();
        int frame = 0;
        if (_geometry.SupportsFourPointSampling)
        {
            Vector256<double> lanes = Vector256.Create(0.0, FrameBits, 2 * FrameBits, 3 * FrameBits);
            Vector256<double> bitsPerSector = Vector256.Create(ChannelBitsPerSector);
            for (; frame <= frameCount - 4; frame += 4)
            {
                if ((frame & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                long channelBit = firstChannelBit + frame * FrameBits;
                var (radii, angles) = _geometry.AtSectorsFour((Vector256.Create((double)channelBit) + lanes) / bitsPerSector);
                for (int lane = 0; lane < 4; lane++)
                    SampleFrame(channelBit + lane * FrameBits, radii.GetElement(lane), angles.GetElement(lane),
                        patterns.Slice((frame + lane) * stride, stride));
            }
        }

        for (; frame < frameCount; frame++)
        {
            if ((frame & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            long channelBit = firstChannelBit + frame * FrameBits;
            BluRayTrackPoint point = _geometry.AtSector(channelBit / ChannelBitsPerSector);
            SampleFrame(channelBit, point.RadiusMm, point.AngleRadians, patterns.Slice(frame * stride, stride));
        }
    }

    private void SampleFrame(long midpoint, double radius, double angle, Span<BluRayDiffractionPattern> targets)
    {
        double turns = (_startAngle - angle) / Math.Tau;
        double track = Math.Floor(turns);
        double cell = Math.Floor((turns - track) * AzimuthCells);
        // Use a deterministic low-discrepancy sequence across both the radial
        // tracks and azimuthal cells, independent of worker scheduling.
        double dither = 0.754877666246693 * track + 0.569840290998053 * cell;
        dither -= Math.Floor(dither);
        if (targets.Length == 1)
        {
            targets[0] = SelectAt(radius, angle, dither);
            return;
        }

        if (_rasterBlocks is not null)
        {
            // Estimate along the tangent in both directions from the frame centre.
            // The entire error interval must be inside one pixel on both axes.
            // Near a pixel or image edge evaluate the original spiral instead.
            var (sin, cos) = Math.SinCos(angle);
            double x = radius * cos, y = radius * sin;
            var (tx, ty) = _geometry.UnitTangent(x, y, radius);
            for (int block = 0; block < BlocksPerFrame; block++)
            {
                var (offset, margin) = _rasterBlocks[block];
                double xp = x + tx * offset, yp = y + ty * offset;
                double u = _halfWidth + xp * _rasterScale, v = _halfHeight - yp * _rasterScale;
                if (Math.Abs(u - Math.Round(u)) > margin && Math.Abs(v - Math.Round(v)) > margin)
                    targets[block] = SelectPixel(xp, yp, dither);
                else
                    targets[block] = SelectBlock(midpoint, block, dither);
            }
            return;
        }

        double first = midpoint - FrameBits / 2 + BlockBits / 2.0;
        if (_geometry.SupportsFourPointSampling)
        {
            Vector256<double> offsets = Vector256.Create(BluRayDiffractionTrellis.SyncBits / 2.0,
                BlockBits, 2 * BlockBits, 3 * BlockBits);
            for (int block = 0; block < BlocksPerFrame; block += 4)
            {
                var sectors = (Vector256.Create(first + block * BlockBits) + offsets) / Vector256.Create(ChannelBitsPerSector);
                var (radii, angles) = _geometry.AtSectorsFour(sectors);
                for (int lane = 0; lane < 4; lane++)
                    targets[block + lane] = SelectAt(radii.GetElement(lane), angles.GetElement(lane), dither);
                offsets = offsets.WithElement(0, 0);
            }
            return;
        }
        for (int block = 0; block < BlocksPerFrame; block++)
            targets[block] = SelectBlock(midpoint, block, dither);
    }

    // Block zero starts with 30 fixed sync bits. Sample the centre of its
    // writable portion, then the centres of the remaining 69T blocks.
    private static double BlockOffsetBits(int block)
        => (block + 0.5) * BlockBits - FrameBits / 2
            + (block == 0 ? BluRayDiffractionTrellis.SyncBits / 2.0 : 0);

    private BluRayDiffractionPattern SelectBlock(long midpoint, int block, double dither)
    {
        BluRayTrackPoint point = _geometry.AtSector((midpoint + BlockOffsetBits(block)) / ChannelBitsPerSector);
        return SelectAt(point.RadiusMm, point.AngleRadians, dither);
    }

    private BluRayDiffractionPattern SelectAt(double radius, double angle, double dither)
    {
        var (sin, cos) = Math.SinCos(angle);
        return SelectPixel(radius * cos, radius * sin, dither);
    }

    private BluRayDiffractionPattern SelectPixel(double x, double y, double dither)
    {
        var (red, green, blue) = _sampleSrgb(x, y);
        if ((red | green | blue) == 0) return BluRayDiffractionPattern.Dark;
        var (redArea, greenArea, blueArea, yellowArea) = MixLinearSrgb(LinearSrgb[red], LinearSrgb[green], LinearSrgb[blue]);
        if (dither < redArea) return BluRayDiffractionPattern.Red;
        if (dither < redArea + greenArea) return BluRayDiffractionPattern.Green;
        double rgbArea = redArea + greenArea + blueArea;
        if (dither < rgbArea) return BluRayDiffractionPattern.Blue;
        return dither < rgbArea + yellowArea ? BluRayDiffractionPattern.Yellow : BluRayDiffractionPattern.Dark;
    }

    internal static (double Red, double Green, double Blue, double Yellow) MixLinearSrgb(double red, double green, double blue)
    {
        var (redArea, greenArea, blueArea) = EstimateAreas(red, green, blue);
        if (redArea < 0 || greenArea < 0 || blueArea < 0)
        {
            // Reproduce the luminance of out-of-gamut targets by moving far enough
            // toward an equal-luminance neutral to obtain nonnegative areas.
            double luminance = 0.2126729 * red + 0.7151522 * green + 0.0721750 * blue;
            var (grayRed, grayGreen, grayBlue) = EstimateAreas(luminance, luminance, luminance);
            double saturation = 1;
            if (redArea < 0) saturation = Math.Min(saturation, grayRed / (grayRed - redArea));
            if (greenArea < 0) saturation = Math.Min(saturation, grayGreen / (grayGreen - greenArea));
            if (blueArea < 0) saturation = Math.Min(saturation, grayBlue / (grayBlue - blueArea));
            redArea = Math.Max(0, grayRed + saturation * (redArea - grayRed));
            greenArea = Math.Max(0, grayGreen + saturation * (greenArea - grayGreen));
            blueArea = Math.Max(0, grayBlue + saturation * (blueArea - grayBlue));
        }

        // Yellow supplies the same modeled excess XYZ as its signed RGB
        // equivalents. Substitute as much as the clipped color permits to
        // reduce the total area required without moving its color.
        double yellowArea = Math.Min(redArea / YellowRedEquivalent, greenArea / YellowGreenEquivalent);
        redArea = Math.Max(0, redArea - yellowArea * YellowRedEquivalent);
        greenArea = Math.Max(0, greenArea - yellowArea * YellowGreenEquivalent);
        blueArea -= yellowArea * YellowBlueEquivalent;

        double total = redArea + greenArea + blueArea + yellowArea;
        return total > 1 ? (redArea / total, greenArea / total, blueArea / total, yellowArea / total)
            : (redArea, greenArea, blueArea, yellowArea);
    }

    // Model calibration at K=0.60 under a 6500 K illuminant. The columns are
    // fitted to full-RUB spectra of the current template bank, including BIS,
    // parity and linking. In the five-pattern mixture, zero visible-pattern
    // area means the dark pattern with its modeled residual spectrum.
    private static (double Red, double Green, double Blue) EstimateAreas(double red, double green, double blue)
        => (0.2894195857 * red + 0.1047486155 * green - 0.0039150127 * blue,
            -0.0084761748 * red + 0.4104243252 * green + 0.0058750680 * blue,
            -0.0013636840 * red + 0.0086160646 * green + 0.3797517494 * blue);

    private static Matrix4x4 CreatePreviewRgb()
    {
        var red = EstimateAreas(1, 0, 0);
        var green = EstimateAreas(0, 1, 0);
        var blue = EstimateAreas(0, 0, 1);
        Matrix4x4 areaModel = new(
            (float)red.Red, (float)red.Green, (float)red.Blue, 0,
            (float)green.Red, (float)green.Green, (float)green.Blue, 0,
            (float)blue.Red, (float)blue.Green, (float)blue.Blue, 0,
            0, 0, 0, 1);
        if (!Matrix4x4.Invert(areaModel, out Matrix4x4 rgb))
            throw new InvalidOperationException("The BD color model must span three independent primaries.");
        return rgb;
    }

    private static byte SrgbByte(float linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        double srgb = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        return (byte)Math.Round(srgb * 255);
    }

    private static byte OverWhite(byte value, byte alpha) => (byte)((value * alpha + 255 * (255 - alpha) + 127) / 255);

    private static double RasterScale(BluRayDiscParameters disc, int width, int height, double? imageOuterRadiusMm)
    {
        double radius = imageOuterRadiusMm ?? disc.OutputOuterRadiusMm;
        if (!double.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(imageOuterRadiusMm));
        return Math.Max(width, height) / (2 * radius);
    }

    private static int RasterIndex(double xMm, double yMm, int width, int height, double scale)
    {
        double x = width / 2.0 + xMm * scale;
        double y = height / 2.0 - yMm * scale;
        return x >= 0 && y >= 0 && x < width && y < height ? (int)y * width + (int)x : -1;
    }
}
