using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace DiscImageStudio.Services;

internal static partial class DesignRasterizer
{
    private static bool Magnifies(Matrix placement, double width, double height)
    {
        // Both principal scales of the texel-to-display transform must exceed 1.
        // Test that J^T J - I is positive definite, allowing for roundoff at 1:1.
        const double unit = 1 + 1e-12;
        double ax = placement.M11 * width, ay = placement.M12 * width;
        double bx = placement.M21 * height, by = placement.M22 * height;
        double a = ax * ax + ay * ay - unit, b = bx * bx + by * by - unit;
        double dot = ax * bx + ay * by;
        return a > 0 && b > 0 && a * b > dot * dot;
    }

    /// <summary>
    /// A destination pixel maps to a parallelogram in source coordinates. Split it
    /// horizontally at its two intermediate corners. Each of the resulting three
    /// trapezoids has linear left and right edges, so intersections with texel
    /// squares can be integrated exactly without a supersampling grid.
    /// </summary>
    private sealed class AreaSampler
    {
        private readonly bool _axisAligned;
        private readonly int _blockSide, _areaShift;
        private readonly double _halfWidth, _halfHeight, _inverseArea;
        private readonly Band _upper, _middle, _lower;

        public AreaSampler(Matrix inverse, bool axisAligned)
        {
            _axisAligned = axisAligned;
            _halfWidth = (Math.Abs(inverse.M11) + Math.Abs(inverse.M21)) * 0.5;
            _halfHeight = (Math.Abs(inverse.M12) + Math.Abs(inverse.M22)) * 0.5;
            _inverseArea = 1 / Math.Abs(inverse.Determinant);
            if (axisAligned)
            {
                // Only exact grid alignment guarantees unit weight for every
                // covered texel. Never snap a nearly integral transform.
                if (inverse.M12 == 0 && inverse.M21 == 0 && inverse.M11 == inverse.M22 &&
                    inverse.M11 is 1 or 2 or 4 or 8 or 16 &&
                    double.IsInteger(inverse.OffsetX) && double.IsInteger(inverse.OffsetY))
                {
                    _blockSide = (int)inverse.M11;
                    _areaShift = System.Numerics.BitOperations.Log2((uint)(_blockSide * _blockSide));
                }
                return;
            }

            // Orient both edges downwards from the uppermost vertex. Coordinates
            // relative to the centre are shared by every tile in this layer.
            Vector a = new(inverse.M11, inverse.M12), b = new(inverse.M21, inverse.M22);
            if (a.Y < 0) a = -a;
            if (b.Y < 0) b = -b;
            if (a.Y > b.Y) (a, b) = (b, a);
            double top = -(a.X + b.X) * 0.5;
            double corner = top + a.X;
            double opposite = top + b.X * (a.Y / b.Y);
            double left = Math.Min(corner, opposite), right = Math.Max(corner, opposite);
            double dy = (b.Y - a.Y) * 0.5;
            _upper = new Band(-_halfHeight, -dy, top, top, left, right);
            _middle = new Band(-dy, dy, left, right, -right, -left);
            _lower = new Band(dy, _halfHeight, -right, -left, -top, -top);
        }

        public uint Sample(Pixels source, Point p)
        {
            double x = p.X - source.Left, y = p.Y - source.Top;
            if (x <= -_halfWidth || x >= source.Width + _halfWidth ||
                y <= -_halfHeight || y >= source.Height + _halfHeight)
                return 0;

            Accumulator sum = default;
            if (_axisAligned)
            {
                if (_blockSide != 0)
                    return SampleBlock(source, (int)(x - _halfWidth), (int)(y - _halfHeight));

                double left = Math.Max(0, x - _halfWidth), right = Math.Min(source.Width, x + _halfWidth);
                double top = Math.Max(0, y - _halfHeight), bottom = Math.Min(source.Height, y + _halfHeight);
                for (int iy = (int)top; iy < bottom; iy++)
                {
                    double h = Math.Min(iy + 1, bottom) - Math.Max(iy, top);
                    for (int ix = (int)left; ix < right; ix++)
                    {
                        double w = Math.Min(ix + 1, right) - Math.Max(ix, left);
                        sum.Add(source.Get(ix, iy), w * h);
                    }
                }
            }
            else
            {
                _upper.Integrate(source, x, y, ref sum);
                _middle.Integrate(source, x, y, ref sum);
                _lower.Integrate(source, x, y, ref sum);
            }

            // Normalize by the entire footprint, even where the image ended.
            // Out-of-bounds area contributes transparent black.
            return sum.Pack(_inverseArea);
        }

        private uint SampleBlock(Pixels source, int left, int top)
        {
            if (_blockSide == 1)
                return source.Get(left, top);

            // Two independent 16-bit sums per word. Include half the area
            // for round-to-nearest, with no carry even at 16² × 255 + 128.
            const uint mask = 0x00ff00ff;
            uint br = 0x00010001u << (_areaShift - 1), ga = br;
            for (int y = 0; y < _blockSide; y++)
            for (int x = 0; x < _blockSide; x++)
            {
                uint pixel = source.Get(left + x, top + y);
                br += pixel & mask;
                ga += (pixel >> 8) & mask;
            }
            return ((br >> _areaShift) & mask) | (((ga >> _areaShift) & mask) << 8);
        }

        private readonly struct Band(double top, double bottom, double left0, double right0,
            double left1, double right1)
        {
            public void Integrate(Pixels source, double x, double y, ref Accumulator sum)
            {
                double begin = y + top, end = y + bottom;
                double first = Math.Max(0, begin), limit = Math.Min(source.Height, end);
                if (first >= limit)
                    return;

                double l = x + left0, r = x + right0;
                if (first > begin)
                {
                    double t = (first - begin) / (bottom - top);
                    l += (left1 - left0) * t;
                    r += (right1 - right0) * t;
                }
                for (int row = (int)first; first < limit; row++)
                {
                    double last = Math.Min(row + 1, limit);
                    double nextL = x + left1, nextR = x + right1;
                    if (last < end)
                    {
                        double t = (last - begin) / (bottom - top);
                        nextL = x + left0 + (left1 - left0) * t;
                        nextR = x + right0 + (right1 - right0) * t;
                    }

                    int from = (int)Math.Clamp(Math.Min(l, nextL), 0, source.Width);
                    double to = Math.Min(source.Width, Math.Max(r, nextR));
                    for (int col = from; col < to; col++)
                    {
                        double width = MeanClipped(r - col, nextR - col) - MeanClipped(l - col, nextL - col);
                        if (width > 0)
                            sum.Add(source.Get(col, row), width * (last - first));
                    }
                    first = last;
                    l = nextL;
                    r = nextR;
                }
            }

            // Integral over t in [0,1] of clamp(a + (b-a)*t, 0, 1).
            // Horizontal clipping leaves a triangle, trapezoid or full column.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static double MeanClipped(double a, double b)
            {
                if (a > b) (a, b) = (b, a);
                if (a >= 1) return 1;
                if (b <= 0) return 0;
                if (a < 0)
                    return b > 1 ? (b - 0.5) / (b - a) : 0.5 * b * b / (b - a);
                if (b > 1)
                    return 1 - 0.5 * (1 - a) * (1 - a) / (b - a);
                return (a + b) * 0.5;
            }
        }

        private struct Accumulator
        {
            private double _b, _g, _r, _a;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Add(uint pixel, double area)
            {
                _b += (byte)pixel * area;
                _g += (byte)(pixel >> 8) * area;
                _r += (byte)(pixel >> 16) * area;
                _a += (pixel >> 24) * area;
            }

            public readonly uint Pack(double k) =>
                Round(_b * k) | Round(_g * k) << 8 | Round(_r * k) << 16 | Round(_a * k) << 24;

            // Keep exact half-byte ties stable across rotations and source crops.
            private static uint Round(double value) => (uint)Math.Clamp(value + 0.5 + 1e-9, 0, 255);
        }
    }
}
