using System.Buffers.Binary;
using System.Runtime.Intrinsics;

namespace DiscImageStudio.Cd;

internal sealed partial class CdImageSampler
{
    private const int ArcSize = 16;
    private readonly double _shortArcGuard;
    internal bool SupportsShortArcs => _shortArcGuard > 0;

    private double GetShortArcGuard(RasterImage image)
    {
        const double epsilon = 2.2204460492503131e-16;
        double inner = _parameters.InnerRadiusMm;
        double outer = _parameters.OuterRadiusMm;
        double angleOffset = Math.Abs(_parameters.StartAngleRadians);
        double scale = image.Width * .5 / _imageOuterRadius;
        if (!SupportsSimd || _parameters.GeometryBytes > (1L << 53)
            || !(scale > 0 && image.Width * .5 + outer * scale < int.MaxValue - 2))
            return 0;

        double positionError, acceleration;
        if (_geometry is { } geometry)
        {
            if (!(angleOffset + geometry.TotalAngleRadians < 1_000_000)
                || !geometry.TryGetFastSamplingBounds(out positionError, out _, out acceleration))
                return 0;
            positionError += 16 * epsilon * outer * (1 + angleOffset);
        }
        else
        {
            double growth = 1 / _angleScale;
            double angleMagnitude = angleOffset + _angleScale * (outer - inner);
            if (!(inner >= 10 && outer <= 80 && growth is >= 1e-6 and <= 1e-3 && angleMagnitude < 1_000_000))
                return 0;

            // r(s) = sqrt(ri² + 2 b s), theta = (r - ri) / b. Bound the sum of
            // radial (1/r + b²/r³) and tangential (b/r²) accelerations at ri.
            double ratio = growth / inner;
            acceleration = (1 + ratio + ratio * ratio) / inner * (1 + 64 * epsilon);
            positionError = 512 * epsilon * (1 + outer * (1 + angleMagnitude + _angleScale * outer));
        }

        // A chord of length h in arc coordinates deviates by at most max|p''| h² / 8.
        double h = (ArcSize - 1) * _parameters.LinearVelocityMmPerSecond / (75.0 * CdDiscParameters.BytesPerSector);
        double guard = (positionError + acceleration * h * h / 8) * scale
            + 2 * Math.Max(image.Width, image.Height) * 1e-10;
        return guard > 0 && guard < .125 ? guard : 0;
    }

    // Both audio blocks and the Mode 1 physical span contain whole four-byte groups.
    internal void SampleArcs(long firstByte, Span<byte> pixels, CancellationToken token)
    {
        RasterImage image = _source!;
        var centre = Vector256.Create(.5 * image.Width);
        var lanes = Vector256.Create(0.0, 1.0, 2.0, 3.0);
        var anchors = Vector256.Create(0.0, ArcSize - 1.0, ArcSize, 2 * ArcSize - 1.0);
        var threshold = Vector256.Create(.5 - _shortArcGuard);
        int i = 0;
        for (; i <= pixels.Length - 2 * ArcSize; i += 2 * ArcSize)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var (radii, angles) = PolarFour(Vector256.Create((double)(firstByte + i)) + anchors);
            var (sin, cos) = Vector256.SinCos(angles);
            var radiiPx = centre * radii / Vector256.Create(_imageOuterRadius);
            var xEnds = centre + radiiPx * cos;
            var yEnds = centre + radiiPx * sin;
            for (int pair = 0; pair < 4; pair += 2)
            {
                double x = xEnds.GetElement(pair), y = yEnds.GetElement(pair);
                var dx = Vector256.Create((xEnds.GetElement(pair + 1) - x) / (ArcSize - 1));
                var dy = Vector256.Create((yEnds.GetElement(pair + 1) - y) / (ArcSize - 1));
                int start = i + pair / 2 * ArcSize;
                for (int j = 0; j < ArcSize; j += 4)
                {
                    var t = Vector256.Create((double)j) + lanes;
                    var px = Vector256.Create(x) + dx * t;
                    var py = Vector256.Create(y) + dy * t;
                    var rx = Vector256.Round(px);
                    var ry = Vector256.Round(py);
                    var certain = Vector256.LessThan(Vector256.Abs(px - rx), threshold)
                                & Vector256.LessThan(Vector256.Abs(py - ry), threshold);
                    // Near a nearest-even tie, replay the original four physical samples.
                    if (certain.ExtractMostSignificantBits() != 15)
                        BinaryPrimitives.WriteUInt32LittleEndian(pixels[(start + j)..], SampleFour(firstByte + start + j));
                    else
                        for (int lane = 0; lane < 4; lane++)
                            pixels[start + j + lane] = image.GrayAtPixel((int)rx.GetElement(lane), (int)ry.GetElement(lane), 255);
                }
            }
        }
        for (; i < pixels.Length; i += 4)
            BinaryPrimitives.WriteUInt32LittleEndian(pixels[i..], SampleFour(firstByte + i));
    }
}
