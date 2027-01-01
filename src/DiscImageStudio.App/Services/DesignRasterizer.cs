using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Services;

/// <summary>Disc origin and physical scale in destination pixels, including display DPI.</summary>
internal readonly record struct DesignViewport(
    int Width, int Height, double CenterX, double CenterY, double PixelsPerMmX, double PixelsPerMmY);

/// <summary>Tiles own disjoint output pixels. They never change the sampling transform,
/// crop the input, or accumulate rounded source coordinates along a scanline.</summary>
internal static partial class DesignRasterizer
{
    private static readonly ConditionalWeakTable<BitmapSource, Lazy<Pixels>> FrozenPixels = new();

    // Concurrent consumers of a frozen full frame must not each allocate a
    // 16K Pbgra32 copy. Only materialize the winning entry in the weak table.
    private static Pixels SharedPixels(BitmapSource image) =>
        FrozenPixels.GetValue(image, static bitmap => new Lazy<Pixels>(() => new Pixels(bitmap))).Value;

    // Keep at most one full native pixel buffer across a workspace change.
    // The weak proxy key releases it with the layer. No reference here keeps
    // WIC's native bitmap alive alongside a second 1 GiB pixel array.
    private sealed record RetainedPixels(Pixels Source, byte[] Digest);
    private static ConditionalWeakTable<BitmapSource, RetainedPixels> _lastSource = new();

    private static Pixels? FindFullSource(DesignLayerRenderItem item)
    {
        if (item.Image is BitmapSource proxy &&
            Volatile.Read(ref _lastSource).TryGetValue(proxy, out var entry) &&
            DesignComposer.CanReusePixels(item, entry.Digest))
            return entry.Source;
        return null;
    }

    private static void RetainFullSource(DesignLayerRenderItem item, BitmapSource raster, Pixels source)
    {
        if (item.Image is not BitmapSource proxy || (long)source.Width * source.Height > 16384L * 16384 ||
            DesignComposer.NativeDigest(proxy, raster) is not { } digest)
            return;

        var next = new ConditionalWeakTable<BitmapSource, RetainedPixels>();
        next.Add(proxy, new(source, digest));
        Volatile.Write(ref _lastSource, next);
    }

    private sealed class Pixels
    {
        private readonly Int32Rect _area;
        private readonly uint[] _data;
        private Pixels? _half;

        public Pixels(BitmapSource source, Int32Rect? area = null)
        {
            _area = area ?? new Int32Rect(0, 0, source.PixelWidth, source.PixelHeight);
            if (source.Format != PixelFormats.Pbgra32)
                source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            _data = GC.AllocateUninitializedArray<uint>(checked(_area.Width * _area.Height));
            source.CopyPixels(_area, _data, checked(_area.Width * 4), 0);
        }

        // The interaction canvas and tone panel share these smaller area averages.
        // Match the original extent even for odd dimensions and non-square pixels.
        private Pixels(Pixels original)
        {
            _area = new Int32Rect(0, 0, original.Width / 2, original.Height / 2);
            _data = GC.AllocateUninitializedArray<uint>(Width * Height);
            double sx = (double)original.Width / Width, sy = (double)original.Height / Height;
            var sampler = new AreaSampler(new Matrix(sx, 0, 0, sy, 0, 0), axisAligned: true);
            Parallel.For(0, Height, y =>
            {
                for (int x = 0; x < Width; x++)
                    _data[y * Width + x] = sampler.Sample(original, new Point((x + 0.5) * sx, (y + 0.5) * sy));
            });
        }

        public Pixels ForInteraction(double width, double height)
        {
            Pixels current = this;
            while (current.Width * current.Height > 512 * 512 &&
                current.Width / 2 >= width && current.Height / 2 >= height)
            {
                var level = current;
                current = LazyInitializer.EnsureInitialized(ref level._half, () => new Pixels(level));
            }
            return current;
        }

        public int Width => _area.Width;
        public int Height => _area.Height;
        public int Left => _area.X;
        public int Top => _area.Y;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Get(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height
            ? _data[y * Width + x] : 0;
    }

    internal static BitmapSource Render(IReadOnlyList<DesignLayerRenderItem> layers, DesignViewport viewport,
        int tileSize = 128, CancellationToken cancellationToken = default, bool interacting = false,
        bool straightAlpha = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tileSize);
        cancellationToken.ThrowIfCancellationRequested();
        var format = straightAlpha ? PixelFormats.Bgra32 : PixelFormats.Pbgra32;
        var target = new WriteableBitmap(viewport.Width, viewport.Height, 96, 96, format, null);
        target.Lock();
        try
        {
            DrawLayers(layers, viewport, target.BackBuffer, target.BackBufferStride,
                tileSize, cancellationToken, interacting, straightAlpha);
            target.AddDirtyRect(new Int32Rect(0, 0, viewport.Width, viewport.Height));
        }
        finally
        {
            target.Unlock();
        }
        target.Freeze();
        return target;
    }

    // The 16K frame alone is 1 GiB. Render directly into the consumer's zeroed
    // array instead of allocating a WPF front/back buffer and copying the result.
    internal static BgraRaster RenderBgra(IReadOnlyList<DesignLayerRenderItem> layers,
        DesignViewport viewport, CancellationToken cancellationToken, bool interacting = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int stride = checked(viewport.Width * 4);
        var pixels = new byte[checked(stride * viewport.Height)];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            DrawLayers(layers, viewport, pinned.AddrOfPinnedObject(), stride, 128, cancellationToken,
                interacting, straightAlpha: true);
        }
        finally
        {
            pinned.Free();
        }
        return new(viewport.Width, viewport.Height, pixels);
    }

    private static void DrawLayers(IReadOnlyList<DesignLayerRenderItem> layers, DesignViewport viewport,
        IntPtr buffer, int stride, int tileSize, CancellationToken token, bool interacting, bool straightAlpha)
    {
        // Finish one layer at a time so a 16K export need not retain every full-size decode.
        for (int i = layers.Count - 1; i >= 0; --i)
        {
            token.ThrowIfCancellationRequested();
            DrawLayer(layers[i], viewport, buffer, stride, tileSize, token, interacting);
        }
        if (straightAlpha)
            Unpremultiply(buffer, stride, viewport, token);
    }

    // WIC truncates some premultiplied channels when writing a straight-alpha PNG.
    // Round to nearest in place so that reading it back restores every Pbgra32 byte.
    private static void Unpremultiply(IntPtr buffer, int stride, DesignViewport view, CancellationToken token)
    {
        Parallel.For(0, view.Height, new ParallelOptions { CancellationToken = token },
            () => ArrayPool<byte>.Shared.Rent(stride),
            (y, _, row) =>
            {
                IntPtr address = buffer + y * stride;
                Marshal.Copy(address, row, 0, stride);
                Unpremultiply(row.AsSpan(0, stride));
                Marshal.Copy(row, 0, address, stride);
                return row;
            },
            row => ArrayPool<byte>.Shared.Return(row));
    }

    private static void Unpremultiply(Span<byte> row)
    {
        for (int i = 0; i < row.Length; i += 4)
        {
            int alpha = row[i + 3];
            if (alpha is 0 or 255)
                continue;
            for (int channel = i; channel < i + 3; ++channel)
                row[channel] = (byte)((row[channel] * 255 + alpha / 2) / alpha);
        }
    }

    private sealed record PreparedLayer(Pixels Source, Matrix Inverse, bool Nearest, AreaSampler? Area,
        int Left, int Top, int Right, int Bottom)
    {
        public void Composite(Span<int> row, int y, int start, int end) =>
            CompositeRow(Source, Inverse, row, y, start, end, Nearest, Area);
    }

    private static PreparedLayer? PrepareLayer(DesignLayerRenderItem item, DesignViewport view,
        CancellationToken token, bool interacting)
    {
        double width = item.BaseWidthMm * item.Scale * view.PixelsPerMmX;
        double height = item.BaseHeightMm * item.Scale * view.PixelsPerMmX;
        if (!(width > 0 && height > 0) || !double.IsFinite(width + height))
            return null;

        // Rotate in isotropic space before accounting for non-square display pixels.
        Matrix placement = Matrix.Identity;
        placement.RotateAt(item.RotationDeg, width / 2, height / 2);
        placement.Translate(view.CenterX + item.TranslateXMm * view.PixelsPerMmX - width / 2,
            item.TranslateYMm * view.PixelsPerMmX - height / 2);
        placement.Scale(1, view.PixelsPerMmY / view.PixelsPerMmX);
        placement.Translate(0, view.CenterY);

        Rect rect = new(0, 0, width, height);
        Rect screen = new(0, 0, view.Width, view.Height);
        // Even a one-texel source can reach half a texel outside its nominal rectangle.
        if (!Rect.Transform(new Rect(-width / 2, -height / 2, 2 * width, 2 * height), placement).IntersectsWith(screen))
            return null;

        Pixels? full = interacting ? null : FindFullSource(item);
        ImageSource image = full is null ? DesignComposer.ResolveForRender(item, interacting, token) : item.Image;
        token.ThrowIfCancellationRequested();
        Pixels source;
        Matrix inverse;
        Rect bounds;
        bool nearest = false;
        AreaSampler? areaSampler = null;
        if (image is BitmapSource raster)
        {
            // Use the projected texels, never the axis-aligned bounds of a rotated layer.
            // A reduced interaction bitmap does not change the layer's native scale.
            int pixelWidth = full?.Width ?? raster.PixelWidth;
            int pixelHeight = full?.Height ?? raster.PixelHeight;
            (double Width, double Height) native = full is null
                ? DesignComposer.OriginalSize(raster)
                : (pixelWidth, pixelHeight);
            bool enlarge = Magnifies(placement, width / native.Width, height / native.Height);
            nearest = enlarge && item.UseNearestNeighbor;
            if (enlarge && !nearest)
                rect.Inflate(width / pixelWidth / 2, height / pixelHeight / 2);
            bounds = Rect.Intersect(screen, Rect.Transform(rect, placement));
            if (bounds.IsEmpty)
                return null;

            inverse = placement;
            inverse.Invert();
            inverse.Scale(pixelWidth / width, pixelHeight / height);
            if (full is not null)
                source = full;
            else if (raster.IsFrozen && string.IsNullOrEmpty(item.OriginalPath) &&
                Math.Max(raster.PixelWidth, raster.PixelHeight) <= DesignComposer.MaxDecodeWidth)
            {
                source = SharedPixels(raster);
                if (interacting && !enlarge)
                {
                    double dpi = Math.Max(1, view.PixelsPerMmY / view.PixelsPerMmX);
                    source = source.ForInteraction(width * dpi, height * dpi);
                    inverse.Scale((double)source.Width / raster.PixelWidth, (double)source.Height / raster.PixelHeight);
                }
            }
            else
            {
                // Map the entire viewport (including the outside pixel edges).
                // The extra border also covers the bilinear neighbours on zoom.
                Rect area = Rect.Transform(screen, inverse);
                area.Inflate(1, 1);
                area.Intersect(new Rect(0, 0, raster.PixelWidth, raster.PixelHeight));
                if (area.IsEmpty || area.Width <= 0 || area.Height <= 0)
                    return null;
                var crop = new Int32Rect((int)area.Left, (int)area.Top,
                    (int)Math.Ceiling(area.Right) - (int)area.Left, (int)Math.Ceiling(area.Bottom) - (int)area.Top);
                // A frozen native source can reuse the settling canvas pixel buffer.
                bool wholeOriginal = raster.IsFrozen &&
                    crop.Width == raster.PixelWidth && crop.Height == raster.PixelHeight;
                source = wholeOriginal ? SharedPixels(raster) : new Pixels(raster, crop);
                if (wholeOriginal && !interacting)
                    RetainFullSource(item, raster, source);
            }
            if (!enlarge)
                areaSampler = new AreaSampler(inverse, item.RotationDeg % 90 == 0);
        }
        else
        {
            // Preserve SVG paths until the final density. Rasterize the visible area
            // once, not once per tile (which would introduce antialiasing seams).
            bounds = Rect.Intersect(screen, Rect.Transform(rect, placement));
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                return null;
            int left = (int)bounds.Left, top = (int)bounds.Top;
            placement.Translate(-left, -top);
            var visual = new DrawingVisual();
            using (DrawingContext context = visual.RenderOpen())
            {
                context.PushTransform(new MatrixTransform(placement));
                context.DrawImage(image, rect);
                context.Pop();
            }
            var vector = new RenderTargetBitmap((int)Math.Ceiling(bounds.Right) - left,
                (int)Math.Ceiling(bounds.Bottom) - top, 96, 96, PixelFormats.Pbgra32);
            vector.Render(visual);
            source = new Pixels(vector);
            inverse = Matrix.Identity;
            inverse.Translate(-left, -top);
        }

        int x0 = (int)bounds.Left, y0 = (int)bounds.Top;
        int x1 = Math.Min(view.Width, (int)Math.Ceiling(bounds.Right));
        int y1 = Math.Min(view.Height, (int)Math.Ceiling(bounds.Bottom));
        return new(source, inverse, nearest, areaSampler, x0, y0, x1, y1);
    }

    private static void DrawLayer(DesignLayerRenderItem item, DesignViewport view, IntPtr buffer,
        int stride, int tileSize, CancellationToken token, bool interacting)
    {
        var layer = PrepareLayer(item, view, token, interacting);
        if (layer is null)
            return;
        int x0 = layer.Left, y0 = layer.Top, x1 = layer.Right, y1 = layer.Bottom;
        int columns = (x1 - x0 + tileSize - 1) / tileSize;
        int rows = (y1 - y0 + tileSize - 1) / tileSize;
        var options = new ParallelOptions { CancellationToken = token };
        Parallel.For(0, columns * rows, options,
            () => ArrayPool<int>.Shared.Rent(Math.Min(tileSize, view.Width)),
            (tile, _, row) =>
            {
                int x = x0 + tile % columns * tileSize;
                int y = y0 + tile / columns * tileSize;
                int endX = Math.Min(x + tileSize, x1), endY = Math.Min(y + tileSize, y1);
                for (; y < endY; ++y)
                {
                    if (layer.Area is not null)
                        token.ThrowIfCancellationRequested();
                    IntPtr address = buffer + y * stride + 4 * x;
                    Marshal.Copy(address, row, 0, endX - x);
                    layer.Composite(row, y, x, endX);
                    Marshal.Copy(row, 0, address, endX - x);
                }
                return row;
            },
            row => ArrayPool<int>.Shared.Return(row));
    }

    // Keep the full canvas transform but use only local offsets in the destination.
    // The caller owns the output buffers, concurrency and any eviction policy.
    internal sealed class BgraRegions
    {
        private readonly DesignViewport _view;
        private readonly List<PreparedLayer> _layers = [];

        // Prepare the bitmap sources once on the STA. A region worker only reads
        // immutable pixels, so simultaneous requests never reopen the same artwork.
        internal BgraRegions(IReadOnlyList<DesignLayerRenderItem> layers, DesignViewport view,
            CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(view.Width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(view.Height);
            _view = view;
            for (int i = layers.Count - 1; i >= 0; --i)
            {
                token.ThrowIfCancellationRequested();
                if (layers[i].Image is not BitmapSource)
                    throw new NotSupportedException("Region rendering requires bitmap layers.");
                if (PrepareLayer(layers[i], view, token, interacting: false) is { } layer)
                    _layers.Add(layer);
            }
        }

        internal void Render(Int32Rect region, Span<byte> destination, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 ||
                region.X > _view.Width - region.Width || region.Y > _view.Height - region.Height)
                throw new ArgumentOutOfRangeException(nameof(region));

            int stride = checked(region.Width * 4);
            destination = destination[..checked(stride * region.Height)];
            destination.Clear();
            foreach (var layer in _layers)
            {
                int left = Math.Max(layer.Left, region.X), right = Math.Min(layer.Right, region.X + region.Width);
                if (left >= right)
                    continue;
                int top = Math.Max(layer.Top, region.Y), bottom = Math.Min(layer.Bottom, region.Y + region.Height);
                for (int y = top; y < bottom; ++y)
                {
                    token.ThrowIfCancellationRequested();
                    int offset = (y - region.Y) * stride + (left - region.X) * 4;
                    var row = MemoryMarshal.Cast<byte, int>(destination.Slice(offset, (right - left) * 4));
                    layer.Composite(row, y, left, right);
                }
            }
            for (int offset = 0; offset < destination.Length; offset += stride)
            {
                token.ThrowIfCancellationRequested();
                Unpremultiply(destination.Slice(offset, stride));
            }
        }
    }

    private static void CompositeRow(Pixels source, Matrix inverse, Span<int> row, int y, int start, int end,
        bool nearest, AreaSampler? areaSampler)
    {
        for (int x = start; x < end; ++x)
        {
            // WPF's bitmap brush can overflow its 16.16 inverse coordinates (#478).
            // Map the absolute pixel centre, including the half-texel offset, in double.
            Point p = inverse.Transform(new Point(x + 0.5, y + 0.5));
            // p is measured from texel edges. Floor keeps negative fractions outside
            // the image and breaks exact ties toward the larger source index.
            uint pixel = areaSampler is not null ? areaSampler.Sample(source, p)
                : nearest
                ? source.Get((int)Math.Floor(p.X) - source.Left, (int)Math.Floor(p.Y) - source.Top)
                : Bilinear(source, p);
            if (pixel == 0)
                continue;

            uint dst = (uint)row[x - start];
            uint remaining = 255 - (pixel >> 24);
            if (remaining != 0 && dst != 0)
            {
                // Both samples are premultiplied. Source-over cannot overflow a channel.
                for (int shift = 0; shift < 32; shift += 8)
                    pixel += (((byte)(dst >> shift) * remaining + 127) / 255) << shift;
            }
            row[x - start] = (int)pixel;
        }
    }

    private static uint Bilinear(Pixels source, Point p)
    {
        double u = p.X - 0.5 - source.Left, v = p.Y - 0.5 - source.Top;
        if (u <= -1 || u >= source.Width || v <= -1 || v >= source.Height)
            return 0;

        int ix = (int)Math.Floor(u), iy = (int)Math.Floor(v);
        double fx = u - ix, fy = v - iy;
        uint tl = source.Get(ix, iy), tr = source.Get(ix + 1, iy);
        uint bl = source.Get(ix, iy + 1), br = source.Get(ix + 1, iy + 1);
        if ((tl | tr | bl | br) == 0)
            return 0;

        uint pixel = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            uint channel = Sample((byte)(tl >> shift), (byte)(tr >> shift),
                (byte)(bl >> shift), (byte)(br >> shift), fx, fy);
            pixel |= channel << shift;
        }
        return pixel;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Sample(uint tl, uint tr, uint bl, uint br, double fx, double fy)
    {
        double top = tl * (1 - fx) + tr * fx;
        double bottom = bl * (1 - fx) + br * fx;
        return (uint)(0.5 + top * (1 - fy) + bottom * fy);
    }
}
