using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiscImageStudio.Controls;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

internal static class DesignComposerTests
{
    /// <summary>The design page's composite must come out as the square, alpha-carrying
    /// picture the generation engines already accept: side = output size, layers painted
    /// bottom-up, and the mm→px mapping centred on the disc.</summary>
    internal static void Run()
    {
        Exception? error = null;
        Thread thread = new(() =>
        {
            try
            {
                RunOnSta();
            }
            catch (Exception exception) { error = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
        Console.WriteLine("design-composer: passed (area sampling, bilinear and nearest enlargement, tiled monochrome and colour, in-memory preview and export, PNG parity)");
    }

    private static void RunOnSta()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"disc-composer-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string layerPath = Path.Combine(directory, "layer.png");
            WritePng(layerPath, 100, 60, (_, _) => Color.FromArgb(200, 200, 40, 40));

            var layer = Decode(layerPath);
            Require(layer is not null, "layer decodes");

            // One layer, scale 1: the fitted base spans 2 × canvasOuterRadius on its larger
            // side, so at translate 0 the image centre sits on the disc centre.
            var items = new List<DesignLayerRenderItem>
            {
                new(layer!, BaseWidthMm: 115.0, BaseHeightMm: 69.0, TranslateXMm: 0, TranslateYMm: 0,
                    RotationDeg: 0, Scale: 1.0),
            };
            string compositePath = Path.Combine(directory, "composite.png");
            DesignComposer.Render(items, 57.5, 512, compositePath);

            var composite = Decode(compositePath);
            Require(composite is not null, "composite decodes");
            Require(composite!.PixelWidth == 512 && composite.PixelHeight == 512, "composite is square at output size");
            Require(HasAlpha(composite), "composite keeps alpha");

            // Centre pixel: the layer covers it, so it must carry the layer colour.
            Color center = Sample(composite, 256, 256);
            Require(center.R > 150 && center.G < 100 && center.B < 100, "layer painted at disc centre");

            // Rotation: 90° turns the wide footprint tall, so a point right of the centre
            // (inside the unrotated footprint, outside the rotated one) turns transparent
            // while the point above the centre stays covered.
            var rotated = new List<DesignLayerRenderItem>
            {
                new(layer!, 115.0, 69.0, 0, 0, 90, 1.0),
            };
            string rotatedPath = Path.Combine(directory, "rotated.png");
            DesignComposer.Render(rotated, 57.5, 512, rotatedPath);
            var rotatedBitmap = Decode(rotatedPath);
            Require(rotatedBitmap is not null, "rotated composite decodes");
            Require(Sample(rotatedBitmap!, 456, 256).A < 32, "rotation moves the footprint");
            // The source layer is alpha 200; premultiplied output keeps that alpha inside
            // the rotated footprint.
            Require(Sample(rotatedBitmap!, 256, 216).A > 150, "rotation keeps the covered centre");
            VerifyTiledComposites(directory);
            VerifyRotatedSprite(directory);
            VerifyBufferedRasterDecode(directory);
            VerifyIntegerAreaSampling();
            VerifyInteractionCache(directory);
            VerifyGenerationBitmapDecode(directory);
            VerifyProgressiveCanvas(directory);
            VerifyLiveCanvas(directory, colour: false);
            VerifyLiveCanvas(directory, colour: true);
            VerifyUsableCapacityRoundtrip(directory, layerPath);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    // The worker receives a global rectangle and a reusable local BGRA buffer.
    // Compare with an independent whole frame, including short final rows and columns.
    private static void VerifyRegions(DesignLayerRenderItem[] layers, DesignViewport viewport)
    {
        var regions = new DesignRasterizer.BgraRegions(layers, viewport);
        var expected = DesignRasterizer.RenderBgra(layers, viewport, default);
        const int tile = 61;
        byte[] pixels = new byte[tile * tile * 4];
        for (int y = 0; y < viewport.Height; y += tile)
        for (int x = 0; x < viewport.Width; x += tile)
        {
            Int32Rect part = new(x, y, Math.Min(tile, viewport.Width - x), Math.Min(tile, viewport.Height - y));
            Array.Fill(pixels, (byte)0xA5);
            regions.Render(part, pixels);
            int stride = part.Width * 4;
            for (int i = 0; i < part.Height; ++i)
                Require(pixels.AsSpan(i * stride, stride).SequenceEqual(
                    expected.Pixels.AsSpan(((y + i) * viewport.Width + x) * 4, stride)),
                    "independent region agrees with full BGRA frame");
            Require(pixels.AsSpan(stride * part.Height).IndexOfAnyExcept((byte)0xA5) == -1,
                "region leaves unused buffer capacity untouched");
        }
    }

    private static void VerifyLargeCanvas(DesignLayerRenderItem[] layers)
    {
        const int size = 65536, extent = 263;
        const int start = size - extent;
        // Move the same 263px scene to the bottom right of a 64K canvas.
        var moved = layers.Select(layer => layer with
        {
            TranslateXMm = layer.TranslateXMm + start / 2.0,
            TranslateYMm = layer.TranslateYMm + start / 2.0
        }).ToArray();
        var plan = DesignComposer.PrepareBgraRegions(moved, size / 2.0, size);
        var expected = DesignComposer.RenderBgra(layers, extent / 2.0, extent);
        Parallel.For(0, extent, i =>
        {
            int y = extent - i - 1;
            byte[] row = new byte[extent * 4];
            plan.Render(new(start, start + y, extent, 1), row);
            Require(row.AsSpan().SequenceEqual(expected.Pixels.AsSpan(y * extent * 4, extent * 4)),
                "concurrent 64K edge requests preserve global coordinates and layer order");
        });
        byte[] pixel = new byte[4];
        plan.Render(new(size - 1, size - 1, 1, 1), pixel);
        Require(pixel.AsSpan().SequenceEqual(expected.Pixels.AsSpan(expected.Pixels.Length - 4)),
            "last 64K pixel fits in a four-byte destination");
        try
        {
            plan.Render(new(size - 1, size - 1, 2, 1), new byte[8]);
            throw new InvalidOperationException("region crossed right edge");
        }
        catch (ArgumentOutOfRangeException) { }
        try
        {
            plan.Render(new(0, 0, 1, 1), pixel, new CancellationToken(canceled: true));
            throw new InvalidOperationException("cancelled region rendered");
        }
        catch (OperationCanceledException) { }
    }

    private static void VerifyTiledComposites(string directory)
    {
        static BitmapSource Stripes(uint left, uint right)
        {
            // Unequal image DPI must not change the layer's physical placement.
            var image = BitmapSource.Create(2, 2, 144, 72, PixelFormats.Pbgra32, null,
                new uint[] { left, right, left, right }, 8);
            image.Freeze();
            return image;
        }

        static byte[] Pixels(BitmapSource image)
        {
            byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
            image.CopyPixels(pixels, image.PixelWidth * 4, 0);
            return pixels;
        }

        static BitmapSource CheckTiles(DesignLayerRenderItem[] layers, DesignViewport viewport)
        {
            var whole = DesignRasterizer.Render(layers, viewport, Math.Max(viewport.Width, viewport.Height));
            Require(whole.IsFrozen && whole.Format == PixelFormats.Pbgra32 &&
                whole.PixelWidth == viewport.Width && whole.PixelHeight == viewport.Height, "frozen viewport pixels");
            VerifyRegions(layers, viewport);
            byte[] expected = Pixels(whole);
            foreach (int tileSize in new[] { 31, 128 })
                Require(expected.AsSpan().SequenceEqual(Pixels(DesignRasterizer.Render(layers, viewport, tileSize))),
                    $"{tileSize}px tiles match the single tile including partial edge tiles");
            return whole;
        }

        static BitmapSource CheckArea(DesignLayerRenderItem layer, DesignViewport view)
        {
            var result = CheckTiles([layer], view);
            var nearest = CheckTiles([layer with { UseNearestNeighbor = true }], view);
            Require(Pixels(result).AsSpan().SequenceEqual(Pixels(nearest)),
                $"area sampling is independent of the enlargement setting at {layer.RotationDeg}°");
            return result;
        }

        var stripes = Stripes(0xfcfc0000, 0x80000080);
        var native = new DesignLayerRenderItem(stripes, 2, 2, 0, 0, 0, 1);
        Require(Pixels(CheckArea(native, new(2, 2, 1, 1, 1, 1))).AsSpan().SequenceEqual(Pixels(stripes)),
            "aligned native-size pixels pass through unchanged");
        var average = CheckArea(native with { Scale = 0.5 }, new(1, 1, 0.5, 0.5, 1, 1));
        Require(Sample(average, 0, 0) == Color.FromArgb(190, 126, 0, 64),
            "the mean uses premultiplied red and blue at their respective opacities");
        var shifted = CheckArea(native with { TranslateXMm = 0.25 }, new(3, 2, 1, 1, 1, 1));
        Require(Sample(shifted, 0, 0) == Color.FromArgb(189, 189, 0, 0)
            && Sample(shifted, 1, 0) == Color.FromArgb(159, 63, 0, 96)
            && Sample(shifted, 2, 0) == Color.FromArgb(32, 0, 0, 32),
            "a quarter-pixel shift counts uncovered edge area as transparent");
        var singleAxis = CheckArea(native with { BaseWidthMm = 4, TranslateXMm = 0.25 }, new(5, 2, 2, 1, 1, 1));
        Require(Sample(singleAxis, 2, 0) == Color.FromArgb(159, 63, 0, 96),
            "enlargement on only one axis still uses area coverage");
        var mixed = CheckArea(native, new(1, 4, 0.5, 2, 0.5, 2));
        Require(Sample(mixed, 0, 0) == Sample(average, 0, 0),
            "a reduced horizontal axis still averages both columns when the vertical axis grows");

        // The rotated unit square covers 2√2−2 of its centre pixel and shares
        // the remaining area equally between its four axial neighbours.
        var white = native with { Image = Stripes(0xffffffff, 0xffffffff), RotationDeg = 45 };
        var diamond = CheckArea(white with { Scale = 0.5 }, new(3, 3, 1.5, 1.5, 1, 1));
        Require(Sample(diamond, 1, 1).A == 211 && Sample(diamond, 1, 0).A == 11
            && Sample(diamond, 0, 0).A == 0, "rotated unit square has analytical area coverage");

        // Pixel-centre hits alone cannot make a vanishingly thin diagonal opaque.
        var line = white with { BaseWidthMm = 80, BaseHeightMm = 1.0 / 4096 };
        var anisotropic = new DesignViewport(259, 195, 121.5, 89.5, 2, 3);
        Require(Pixels(CheckArea(line, anisotropic)).All(value => value == 0),
            "coverage below half an alpha unit rounds to zero");
        var visible = CheckArea(line with { BaseHeightMm = 0.125 }, anisotropic);
        int alpha = Pixels(visible).Where((_, i) => i % 4 == 3).Sum(value => (int)value);
        Require(Math.Abs(alpha / 255.0 - 80 * 0.125 * 2 * 3) < 1 && Sample(visible, 121, 89).A is > 0 and < 255,
            "the subpixel line preserves its projected area within byte rounding");

        // Nonuniform pixels span many whole tiles and both partial edges.
        uint[] pattern = new uint[521 * 353];
        for (int i = 0; i < pattern.Length; ++i)
            pattern[i] = (i % 521 / 7 + i / 521 / 5) % 2 == 0 ? 0x80800000u : 0xff00ffffu;
        var texture = BitmapSource.Create(521, 353, 96, 96, PixelFormats.Pbgra32, null, pattern, 521 * 4);
        texture.Freeze();
        foreach (double angle in new[] { 23.7, 45.0 })
        foreach (double scale in new[] { 1.0, 0.5 })
        {
            var rotated = CheckArea(new(texture, 521, 353, -3.125, 4.375, angle, scale),
                new(259, 219, 129.5, 109.5, 1, 1));
            Require(Sample(rotated, 129, 109).A >= 128, "the rotated pattern covers the viewport centre");
        }

        // Exercise cached area reductions with odd sizes. Repeated interaction
        // must not substitute the temporary image for the native one on idle.
        var proxy = BitmapSource.Create(1043, 731, 96, 96, PixelFormats.Pbgra32, null,
            Enumerable.Range(0, 1043 * 731).Select(i => pattern[i % pattern.Length]).ToArray(), 1043 * 4);
        proxy.Freeze();
        var moving = new DesignLayerRenderItem(proxy, 1043, 731, -3.125, 4.375, 23.7, 0.21);
        var viewport = new DesignViewport(259, 219, 129.5, 109.5, 1, 1);
        byte[] final = Pixels(DesignRasterizer.Render([moving], viewport));
        var transient = DesignRasterizer.Render([moving], viewport, 31, interacting: true);
        var repeated = DesignRasterizer.Render([moving with { UseNearestNeighbor = true }], viewport, 128, interacting: true);
        Require(Sample(transient, 129, 109).A >= 128 && Pixels(transient).AsSpan().SequenceEqual(Pixels(repeated)),
            "cached interaction reductions are independent of tile size and enlargement setting");
        Require(final.AsSpan().SequenceEqual(Pixels(DesignRasterizer.Render([moving], viewport))),
            "the settled frame uses the native source after temporary reductions");

        foreach (bool colour in new[] { false, true })
        {
            uint foreground = colour ? 0x80800000u : 0x80808080u;
            uint background = colour ? 0x80000080u : 0x80000000u;
            DesignLayerRenderItem[] layers =
            [
                new(Stripes(foreground, 0), 160, 80, 0, 0, Math.Atan2(3, 4) * 180 / Math.PI, 1),
                new(Stripes(background, background), 240, 240, 0, 0, 0, 1),
            ];
            VerifyLargeCanvas(layers);
            var whole = CheckTiles(layers, new(263, 263, 131.5, 131.5, 1, 1));
            // A 3:4:5 rotation moves the stripe centres by ±(32,24). The top layer
            // contributes alpha 128, 64 and 0 over a constant 128-alpha background.
            Require(Sample(whole, 99, 107) == (colour ? Color.FromArgb(192, 128, 0, 64) : Color.FromArgb(192, 128, 128, 128))
                && Sample(whole, 131, 131) == (colour ? Color.FromArgb(160, 64, 0, 96) : Color.FromArgb(160, 64, 64, 64))
                && Sample(whole, 163, 155) == (colour ? Color.FromArgb(128, 0, 0, 128) : Color.FromArgb(128, 0, 0, 0)),
                "rotated stripes preserve premultiplied colour, bilinear interpolation and stacking order");
            var nearest = CheckTiles(layers.Select(layer => layer with { UseNearestNeighbor = true }).ToArray(),
                new(263, 263, 131.5, 131.5, 1, 1));
            Require(!Pixels(whole).AsSpan().SequenceEqual(Pixels(nearest))
                && Sample(nearest, 130, 131) == Sample(whole, 99, 107)
                && Sample(nearest, 132, 131) == Sample(whole, 163, 155),
                "rotated nearest samples jump directly between the two premultiplied source-over colours");
            var edge = CheckTiles([layers[1] with { TranslateXMm = 0.25, UseNearestNeighbor = true }],
                new(263, 263, 131.5, 131.5, 1, 1));
            Require(Sample(edge, 11, 131).A == 0 && Sample(edge, 12, 131).A == 128
                && Sample(edge, 251, 131).A == 128 && Sample(edge, 252, 131).A == 0,
                "nearest has no transparent fringe or negative-coordinate bleed");
            string path = Path.Combine(directory, colour ? "colour.png" : "monochrome.png");
            DesignComposer.Render(layers, 131.5, 263, path);
            var decoded = new FormatConvertedBitmap(Decode(path)!, PixelFormats.Pbgra32, null, 0);
            Require(Pixels(whole).AsSpan().SequenceEqual(Pixels(decoded)), "PNG roundtrip matches the canvas pixels");
            BgraRaster memory = DesignComposer.RenderBgra(layers, 131.5, 263);
            RasterSource file = path;
            RasterSource buffer = new("no-file.bgra", () => memory);
            byte[] reference = file.WithFullPath().LoadBgra32().Pixels;
            Require(ReferenceEquals(buffer.WithFullPath().LoadBgra32().Pixels, memory.Pixels)
                && reference.AsSpan().SequenceEqual(memory.Pixels), "direct straight BGRA matches all decoded PNG bytes");
            var cdImage = DiscImageStudio.Cd.RasterImage.Load(buffer);
            var cdFile = DiscImageStudio.Cd.RasterImage.Load(file);
            var dvdImage = DiscImageStudio.Dvd.DvdRgbkColorMap.Open(buffer, 131.5, default);
            var dvdFile = DiscImageStudio.Dvd.DvdRgbkColorMap.Open(file, 131.5, default);
            foreach (var (x, y) in new[] { (99, 107), (131, 131), (163, 155) })
            {
                Require(cdImage.GrayAtPixel(x, y, 255) == cdFile.GrayAtPixel(x, y, 255)
                    && dvdImage.ReadPixel(x - 131, y - 131) == dvdFile.ReadPixel(x - 131, y - 131),
                    "CD grayscale and DVD colour loaders accept the same in-memory source");
            }
            var gray = BluRayCompositeLoader.Load(buffer, default);
            Require(gray.Pixels.SequenceEqual(BluRayCompositeLoader.Load(file, default).Pixels)
                && reference.AsSpan().SequenceEqual(buffer.LoadBgra32().Pixels),
                "grayscale conversion leaves the shared colour source intact");
            try
            {
                buffer.LoadBgra32(maxPixels: 263 * 263 - 1);
                throw new InvalidOperationException("oversized memory source accepted");
            }
            catch (ArgumentException) { }
        }
    }

    private static void VerifyRotatedSprite(string directory)
    {
        // #478: keep a real 4096 px input alongside the native sprite. Merely
        // avoiding the importer's former 256× upscaling would hide the overflow.
        string path = Path.Combine(directory, "sprite.png");
        WritePng(path, 16, 15, (x, y) => y < 4 || x is 0 or 15
            ? Color.FromArgb(0, 0, 0, 0) : x < 8 ? Colors.Red : Colors.Blue);
        const int size = 512;
        const double radius = 56.8;
        const double scale = 0.1021;
        const double centerX = size / 2 + 31 * size / (2 * radius);
        const double width = size * scale;
        var image = (BitmapSource)DesignComposer.DecodeFrozenImage(path)!;
        Require(image.PixelWidth == 16 && image.PixelHeight == 15, "small sprites keep their native resolution");
        var large = new TransformedBitmap(image, new ScaleTransform(256, 256));
        large.Freeze();
        Require(large.PixelWidth == 4096 && large.PixelHeight == 3840,
            "large sprite exercises the original out-of-range transform");
        string output = Path.Combine(directory, "rotated-sprite.png");
        var sprite = new DesignLayerRenderItem(image, 2 * radius, 2 * radius * 15 / 16, 31, 0, 0, scale);
        foreach (var item in new[] { sprite, sprite with { OriginalPath = path }, sprite with { Image = large } })
        foreach (bool nearest in new[] { false, true })
        foreach (int angle in new[] { 0, 33, 90, 135, 180, 270, -90 })
        {
            if (ReferenceEquals(item.Image, large) && angle is not (0 or 90 or 180 or 270))
                continue;
            DesignComposer.Render([item with { RotationDeg = angle, UseNearestNeighbor = nearest }], radius, size, output);
            var result = new FormatConvertedBitmap(Decode(output)!, PixelFormats.Bgra32, null, 0);
            string origin = item.OriginalPath is null ? "preview" : "export";
            string context = $"{origin} {((BitmapSource)item.Image).PixelWidth}px at {angle}° (nearest={nearest})";
            CheckSprite(centerX, size / 2, width, angle, context, (x, y) => Sample(result, x, y));
        }

        // #478 on the 43438: use the writable radius, not the full track radius.
        // Probe the original 2048px coordinates without allocating four square frames.
        var cd = DiscPresetJsonStore.LoadBuiltIn().CdPresets.Single(p => p.Id == "verbatim-azo-43438");
        double outer = new DiscImageStudio.Cd.CdDiscParameters(cd.InnerRadiusMm, cd.OuterRadiusMm,
            cd.Sectors, UsableSectors: cd.UsableSectors).OutputOuterRadiusMm;
        const int side = 2048;
        byte[] pixel = new byte[4];
        foreach (var source in new[] { image, large })
        foreach (var (offset, angle) in new[] { (31.0, 180), (31.666323, 90) })
        {
            var layer = new DesignLayerRenderItem(source, 2 * outer, 2 * outer * 15 / 16, offset, 0, angle, scale);
            var regions = DesignComposer.PrepareBgraRegions([layer], outer, side);
            CheckSprite(side / 2 + offset * side / (2 * outer), side / 2, side * scale, angle,
                $"43438 {source.PixelWidth}px at {offset}mm {angle}°", (x, y) =>
                {
                    regions.Render(new(x, y, 1, 1), pixel);
                    return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
                });
        }

        static void CheckSprite(double cx, double cy, double span, int angle, string context, Func<int, int, Color> read)
        {
            var rotation = new RotateTransform(angle);
            Color At(double x, double y)
            {
                Point p = rotation.Transform(new Point(x * span, y * span));
                return read((int)(cx + p.X), (int)(cy + p.Y));
            }

            Require(At(-0.25, 0) is { A: > 240, R: > 240, B: < 15 }, context + " preserves red");
            Require(At(0.25, 0) is { A: > 240, B: > 240, R: < 15 }, context + " preserves blue");
            Require(At(0, -0.35).A < 15, context + " preserves transparency");
        }
    }

    private static void VerifyInteractionCache(string directory)
    {
        string previous = TempFiles.LivePreviewDirectory;
        string root = Path.Combine(directory, "interaction-cache");
        try
        {
            Require(TempFiles.TryConfigureCacheDirectory(root) == root, "select isolated cache");
            using var stream = new MemoryStream([1, 2, 3, 4]);
            string path = DesignProxyCache.GetPath("image", stream.Length, DateTime.UnixEpoch);
            byte[] digest = System.Security.Cryptography.SHA256.HashData(stream.ToArray());

            uint[] colours = [0u, 0xff00ff00u, 0x80402010u, 0x01000001u];
            var source = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Pbgra32, null, colours, 8);
            source.Freeze();
            DesignProxyCache.Write(path, digest, source);
            var proxy = DesignProxyCache.Read(path, stream, (2, 2));
            Require(proxy is { IsFrozen: true } && proxy.Format == PixelFormats.Pbgra32,
                "cached interaction bitmap is frozen and premultiplied");
            uint[] actual = new uint[4];
            proxy!.CopyPixels(actual, 8, 0);
            Require(colours.SequenceEqual(actual), "cache preserves transparency and colour");
            Require(DesignProxyCache.Read(path, stream, (1, 2)) is null, "wrong proxy length is ignored");
            stream.Position = 0;
            stream.WriteByte(5);
            Require(DesignProxyCache.Read(path, stream, (2, 2)) is null, "equal-length replacements invalidate proxy");
            stream.Position = 0;
            stream.WriteByte(1);
            byte[] corrupt = File.ReadAllBytes(path);
            corrupt[^1] ^= 1;
            File.WriteAllBytes(path, corrupt);
            Require(DesignProxyCache.Read(path, stream, (2, 2)) is null, "corrupt proxy is ignored");
            DesignProxyCache.Write(path, digest, source);
            Require(DesignProxyCache.Read(path, stream, (2, 2)) is not null, "repair corrupt proxy");
            string unrelated = Path.Combine(root, "design-proxy-v1-personal.pbgra");
            File.WriteAllBytes(unrelated, [42]);
            for (int i = 0; i < 6; i++)
            {
                string other = DesignProxyCache.GetPath("image" + i, stream.Length, DateTime.UnixEpoch);
                DesignProxyCache.Write(other, digest, source);
            }
            Require(TempFiles.GetCacheSize() == 4L * corrupt.Length, "bounded preview cache");
            Require(TempFiles.ClearCache() == 4 && File.Exists(unrelated), "clear only managed proxies");
        }
        finally
        {
            TempFiles.TryConfigureCacheDirectory(previous);
        }
    }

    private static void VerifyIntegerAreaSampling()
    {
        foreach (int side in new[] { 1, 2, 4, 8, 16 })
        {
            // White, exact half-white ties, transparent, then premultiplied colour.
            // One extra row and column leave the last footprints partly uncovered.
            int w = 4 * side + 1, h = side + 1;
            uint[] input = new uint[w * h];
            for (int i = 0; i < input.Length; i++)
            {
                int x = i % w;
                input[i] = (x / side) switch
                {
                    0 => uint.MaxValue,
                    1 => (x & 1) == 0 ? uint.MaxValue : 0u,
                    2 => 0u,
                    _ => (i & 1) == 0 ? 0xf0d00184u : 0x4717233bu,
                };
            }
            var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, input, w * 4);
            bitmap.Freeze();
            var layer = new DesignLayerRenderItem(bitmap, (double)w / side, (double)h / side, 0, 0, 0, 1);
            foreach (int shift in new[] { 0, 2, 1 }) // zero, one texel, half a texel
            {
                int span = 2 * side, count = span * span;
                var view = new DesignViewport(5, 2, (w + shift) / (double)span, (h + shift) / (double)span, 1, 1);
                uint[] actual = new uint[10];
                DesignRasterizer.Render([layer], view, tileSize: 2).CopyPixels(actual, 5 * 4, 0);

                // Independent half-texel grid. Out-of-bounds samples contribute zero.
                for (int i = 0; i < actual.Length; i++)
                for (int channel = 0; channel < 32; channel += 8)
                {
                    int sum = 0;
                    for (int dy = 0; dy < span; dy++)
                    for (int dx = 0; dx < span; dx++)
                    {
                        int x = (i % 5 * span + dx - shift) >> 1;
                        int y = (i / 5 * span + dy - shift) >> 1;
                        if ((uint)x < w && (uint)y < h)
                            sum += (int)((input[y * w + x] >> channel) & 255);
                    }
                    Require(((actual[i] >> channel) & 255) == (sum + count / 2) / count,
                        $"area {side}x{side}, shift {shift}/2, pixel {i}, channel {channel / 8}");
                }
            }
        }
    }

    private static void VerifyBufferedRasterDecode(string directory)
    {
        static byte[] Bgra(BitmapSource bitmap)
        {
            int stride = bitmap.PixelWidth * 4;
            byte[] bytes = new byte[stride * bitmap.PixelHeight];
            new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(bytes, stride, 0);
            return bytes;
        }

        (string Extension, BitmapEncoder Encoder)[] formats =
        [
            ("png", new PngBitmapEncoder()), ("jpg", new JpegBitmapEncoder()),
            ("bmp", new BmpBitmapEncoder()), ("gif", new GifBitmapEncoder()), ("tiff", new TiffBitmapEncoder()),
        ];
        foreach (var (extension, encoder) in formats)
        {
            string path = Path.Combine(directory, "buffered." + extension);
            int side = extension == "png" ? 577 : 37;
            byte[] pixels = new byte[side * side * 4];
            new Random(478).NextBytes(pixels);
            var source = encoder is GifBitmapEncoder
                ? BitmapSource.Create(side, side, 96, 96, PixelFormats.Indexed8, BitmapPalettes.Gray256, pixels, side)
                : BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var output = File.Create(path))
                encoder.Save(output);
            if (extension == "png")
                Require(new FileInfo(path).Length > DesignComposer.LargeReadBufferSize, "PNG spans multiple read buffers");

            var expected = Decode(path)!; // Direct WIC BitmapImage on a FileStream.
            var imported = (BitmapSource)DesignComposer.DecodeFrozenImage(path)!;
            var item = new DesignLayerRenderItem(imported, 1, 1, 0, 0, 0, 1) { OriginalPath = path };
            var native = (BitmapSource)DesignComposer.ResolveForRender(item, interacting: false);
            Require(ReferenceEquals(imported, native), $"{extension} reuses its native-size import");
            using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            byte[] reference = Bgra(expected);
            foreach (var image in new[] { imported, native })
                Require(image is { IsFrozen: true } && image.PixelWidth == side && image.PixelHeight == side
                    && reference.AsSpan().SequenceEqual(Bgra(image)), $"{extension} import and native pixels match direct WIC");
        }
    }

    private static void VerifyGenerationBitmapDecode(string directory)
    {
        const double radiusMm = 64;
        string wide = Path.Combine(directory, "wide-rgba.png");
        string tall = Path.Combine(directory, "tall-rgba.png");
        string small = Path.Combine(directory, "small-rgba.png");
        string sixToOne = Path.Combine(directory, "wide-six-to-one.png");
        WritePng(wide, 12288, 48, (x, _) => Color.FromArgb((byte)(x < 4096 ? 0 : x < 8192 ? 127 : 255), 0, 0, 0));
        WritePng(tall, 48, 12288, (_, _) => Colors.Blue);
        WritePng(small, 71, 5, (_, _) => Color.FromArgb(127, 0, 63, 0));
        WritePng(sixToOne, 1500, 250, (_, _) => Colors.White);

        var preview = (BitmapSource)DesignComposer.DecodeFrozenImage(wide)!;
        Require(preview.PixelWidth == 4096, "the interaction bitmap keeps its long-side cap");
        var single = (BitmapSource)DesignComposer.DecodeFrozenImage(wide, warmOriginal: true)!;
        Require(single is { PixelWidth: 4096, PixelHeight: 16, IsFrozen: true },
            "single-file preload preserves the frozen interaction size");
        using (File.Open(wide, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Require(DesignComposer.CreateThumbnail(single) is BitmapSource { PixelWidth: 96, IsFrozen: true },
                "the layer thumbnail does not reopen a large original");
        }
        var shared = new DesignLayerRenderItem(single, 64, 0.25, 0, 0, 0, 1);
        var original = DesignComposer.ResolveForRender(shared, interacting: false);
        Require(original is BitmapSource { PixelWidth: 12288, PixelHeight: 48, IsFrozen: true }
            && ReferenceEquals(original, DesignComposer.ResolveForRender(shared, interacting: false)),
            "concurrent canvas and preview readers can reuse the same native decode");
        Require(ReferenceEquals(original,
            DesignComposer.ResolveForRender(shared with { OriginalPath = wide }, interacting: false)),
            "export reuses the verified original without another decode");
        string narrow = Path.Combine(directory, "narrow.png");
        WritePng(narrow, 7, 8193, (_, _) => Colors.Blue);
        var imported = new DesignLayerViewModel { ImagePath = narrow };
        Require(imported.LoadImage(radiusMm) && imported.Image is BitmapSource { PixelHeight: 4096 }
            && Math.Abs(imported.BaseWidthMm / imported.BaseHeightMm - 7.0 / 8193) < 1e-12,
            "the physical aspect uses original dimensions even when the preview's short side rounds down");
        DesignLayerRenderItem layer = new(preview, 64, 0.25, 0, 0, 0, 1) { OriginalPath = wide };

        BitmapSource CheckSize(DesignLayerRenderItem item, int width, int height)
        {
            var bitmap = (BitmapSource)DesignComposer.ResolveForRender(item, interacting: false);
            Require(bitmap.PixelWidth == width && bitmap.PixelHeight == height,
                $"{Path.GetFileName(item.OriginalPath)}: expected {width}×{height}, got {bitmap.PixelWidth}×{bitmap.PixelHeight}");
            Require(bitmap.IsFrozen, "generation decode is safe to share across threads");
            return bitmap;
        }

        DesignLayerRenderItem smallLayer = layer with { OriginalPath = small, BaseWidthMm = 71, BaseHeightMm = 5 };
        foreach (bool nearest in new[] { false, true })
        {
            var input = layer with { UseNearestNeighbor = nearest };
            Require(DesignComposer.ResolveForRender(input with { OriginalPath = null }, interacting: false)
                is BitmapSource { PixelWidth: 12288, PixelHeight: 48, IsFrozen: true },
                "a settled canvas recovers the original raster from the interaction bitmap");
            CheckSize(input, 12288, 48);
            CheckSize(input with { Scale = 1.0 / 8192 }, 12288, 48);
            CheckSize(input with { OriginalPath = sixToOne, BaseWidthMm = 7.828125, BaseHeightMm = 1.3046875 },
                1500, 250);
            CheckSize(input with { BaseWidthMm = 0.25, BaseHeightMm = 64, OriginalPath = tall, RotationDeg = 90 },
                48, 12288);
            CheckSize(smallLayer with { UseNearestNeighbor = nearest }, 71, 5);
        }

        // Every 4×4 footprint contains twelve white and four black texels.
        // Both modes should yield round(255 × 3/4) even with an interaction proxy.
        string bars = Path.Combine(directory, "bars.png");
        WritePng(bars, 8192, 16, (x, _) => x % 4 == 2 ? Colors.Black : Colors.White);
        var barsLayer = new DesignLayerRenderItem(DesignComposer.DecodeFrozenImage(bars)!,
            2048, 4, 0, 0, 0, 1);
        foreach (var input in new[] { barsLayer, barsLayer with { OriginalPath = bars } })
        foreach (bool nearest in new[] { false, true })
        {
            var sample = DesignRasterizer.Render([input with { UseNearestNeighbor = nearest }],
                new(2048, 4, 1024, 2, 1, 1));
            uint[] pixels = new uint[2048 * 4];
            sample.CopyPixels(pixels, 2048 * 4, 0);
            Require(pixels.All(pixel => pixel == 0xffbfbfbf),
                "downsampling original stripes averages full footprints in preview and export");
        }
        var decoded = CheckSize(layer with { RotationDeg = 37.25, TranslateXMm = 3.5 }, 12288, 48);
        using (File.Open(wide, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var rgba = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
            Require(Sample(rgba, 100, 15).A == 0 && Sample(rgba, 6000, 15).A == 127
                && Sample(rgba, 11000, 15).A == 255, "WIC retains transparent, translucent and opaque pixels after closing the file");
        }

        var memory = Decode(small)!;
        Require(ReferenceEquals(DesignComposer.ResolveForRender(smallLayer with { OriginalPath = null, Image = memory },
            interacting: false), memory),
            "an in-memory layer remains available without a source file");

        string svg = Path.Combine(directory, "generation-vector.svg");
        File.WriteAllText(svg, """<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><circle cx="16" cy="16" r="12" fill="red"/></svg>""");
        var vector = DesignComposer.DecodeFrozenImage(svg);
        Require(vector is DrawingImage && ReferenceEquals(vector, DesignComposer.ResolveForRender(
            layer with { Image = vector, OriginalPath = svg }, interacting: false)), "SVG stays vector through output preparation");

        // Supply a preview with different pixels so skipping the original-file decode cannot pass.
        string exported = Path.Combine(directory, "export-original.png");
        DesignComposer.Render([smallLayer], radiusMm, 128, exported);
        Color exportCenter = Sample(new FormatConvertedBitmap(Decode(exported)!, PixelFormats.Bgra32, null, 0), 64, 64);
        Require(exportCenter.A == 127 && exportCenter.G > 100, "the composite uses the green source file");
    }

    private sealed class TestCanvas : DiscDesignCanvas
    {
        // Read the actual artwork before the WPF mask, guide circles and selection.
        public BitmapSource? Artwork()
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
                OnRender(dc);
            return group.Children.OfType<ImageDrawing>().SingleOrDefault()?.ImageSource as BitmapSource;
        }
    }

    private static void VerifyProgressiveCanvas(string directory)
    {
        var shell = TonePreviewTests.CreateOfflineShell();
        shell.LivePreview.OnWindowClosed();
        var design = shell.Design;
        design.OnWindowClosed(); // Keep the canvas active without scheduling preview work.
        var canvas = new TestCanvas { DataContext = design };
        canvas.Measure(new Size(256, 256));
        canvas.Arrange(new Rect(0, 0, 256, 256));
        try
        {
            Check("first", Colors.Red, Colors.Blue);
            Check("replacement", Colors.Lime, Colors.Yellow);
        }
        finally
        {
            canvas.DataContext = null;
        }

        void Check(string name, Color cached, Color original)
        {
            // Give the interaction bitmap and native decode distinct colours without
            // relying on a particular decoder's filtering or how long a decode takes.
            string path = Path.Combine(directory, name + ".png");
            WritePng(path, 8192, 192, (_, _) => cached);
            design.LoadLayers([new ProjectLayer(name, name, path, true, 0, 0, 0, 1)]);
            WritePng(path, 8192, 192, (_, _) => original);

            List<Color?> frames = [];
            void Observe()
            {
                var image = canvas.Artwork();
                Color? colour = image is null ? null : Sample(image, image.PixelWidth / 2, image.PixelHeight / 2);
                if (frames.Count == 0 ? colour.HasValue : colour != frames[^1])
                    frames.Add(colour);
            }

            // Both callbacks can be queued before the dispatcher wakes up. Observe
            // each one so a fast machine cannot skip the temporary frame in the test.
            void Published(object? sender, DispatcherHookEventArgs e)
            {
                if (e.Operation.Priority == DispatcherPriority.Render && canvas.Dispatcher.CheckAccess())
                    Observe();
            }

            var dispatcher = canvas.Dispatcher;
            dispatcher.Hooks.OperationCompleted += Published;
            try
            {
                Observe();
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                while (!frames.Contains(original) && timeout.Elapsed < TimeSpan.FromSeconds(5))
                {
                    dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                    Observe();
                    Thread.Sleep(5);
                }
            }
            finally
            {
                dispatcher.Hooks.OperationCompleted -= Published;
            }
            Require(frames.SequenceEqual(new Color?[] { cached, original }),
                $"{name} layer shows its own cached frame, keeps it visible and settles to native pixels");
        }
    }

    private static void VerifyLiveCanvas(string directory, bool colour)
    {
        string path = Path.Combine(directory, "canvas.png");
        Color dark = colour ? Color.FromArgb(157, 35, 122, 48) : Colors.Black;
        Color light = colour ? Colors.OrangeRed : Colors.White;
        WritePng(path, 623, 407, (x, y) => (x / 9 + y / 13) % 2 == 0 ? dark : light);
        var shell = TonePreviewTests.CreateOfflineShell();
        var design = shell.Design;
        var canvas = new TestCanvas();
        try
        {
            // Disable downstream work. Exercise only the canvas and its input pixels.
            shell.LivePreview.OnWindowClosed();
            design.Tone.OnWindowClosed();
            design.LoadLayers([new ProjectLayer("art", "Art", path, true, 0, 0, 0, 1)]);
            VerifyMemoryFeed(design, shell.State);
            if (!colour)
                VerifyPreviewDestination(shell, directory, path);
            design.OnWindowClosed();
            VisualTreeHelper.SetRootDpi(canvas, new DpiScale(1.25, 1.25));
            canvas.DataContext = design;
            canvas.Measure(new Size(256, 256));
            canvas.Arrange(new Rect(0, 0, 256, 256));
            for (int n = 0; n < 25; n++)
            {
                canvas.ZoomFactor = 1 + n / 32.0;
                design.Layers[0].TranslateXMm = n * 0.5;
                design.Layers[0].RotationDeg = n * 3.75;
                canvas.Artwork();
            }

            double radius = (design.DiscRadiusMm + 3) / canvas.ZoomFactor;
            byte[] Composite(bool export)
            {
                string output = Path.Combine(directory, export ? "export.png" : "preview.png");
                DesignComposer.Render(design.BuildRenderItems(export), radius, 320, output);
                var pixels = new byte[320 * 320 * 4];
                new FormatConvertedBitmap(Decode(output)!, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, 320 * 4, 0);
                return pixels;
            }

            // The 623×407 image still shrinks on both axes at the final zoom.
            byte[] reduced = Composite(false);
            foreach (bool nearest in new[] { false, true, false })
            {
                shell.State.UseNearestNeighbor = nearest;
                Require(RenderOptions.GetBitmapScalingMode(canvas) != BitmapScalingMode.NearestNeighbor,
                    "the enlargement option cannot force nearest on the entire viewport");
                byte[] expected = Composite(false);
                Require(reduced.AsSpan().SequenceEqual(expected),
                    "changing the enlargement option leaves the reduced frame unchanged");
                VerifySettledFrame(expected);
            }

            void VerifySettledFrame(byte[] expected)
            {
                Require(expected.Any(value => value != 0) && expected.SequenceEqual(Composite(true)),
                    "preview and export match at equal density");
                var actual = new byte[expected.Length];
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                while (timeout.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                    if (canvas.Artwork() is { PixelWidth: 320, PixelHeight: 320 } image)
                    {
                        image.CopyPixels(actual, 320 * 4, 0);
                        if (expected.AsSpan().SequenceEqual(actual))
                            break;
                    }
                    Thread.Sleep(5);
                }

                Require(expected.AsSpan().SequenceEqual(actual), "latest drag and zoom settle to the same full-DPI pixels");
            }
            design.Layers[0].RotationDeg = 27.5;
            design.Layers[0].Scale = 6;
            byte[] enlarged = Composite(false);
            VerifySettledFrame(enlarged);
            shell.State.UseNearestNeighbor = true;
            byte[] nearestZoom = Composite(false);
            Require(!enlarged.AsSpan().SequenceEqual(nearestZoom),
                "switching to nearest changes the enlarged frame without a geometry edit");
            VerifySettledFrame(nearestZoom);
            shell.State.UseNearestNeighbor = false;
            design.Layers[0].IsVisible = false;
            Require(canvas.Artwork() is null, "hiding the final layer clears the displayed frame immediately");
        }
        finally
        {
            canvas.DataContext = null;
        }
    }

    private static void VerifyPreviewDestination(ShellViewModel shell, string directory, string path)
    {
        // Publish a fixture directly so no media-specific projection or encoding runs.
        string? name = null;
        shell.Design.CompositeRendered += input => name = input;
        shell.Design.RenderPreviewCompositeAsync().GetAwaiter().GetResult();
        shell.State.CdImagePath = name!;
        shell.State.CdOutputPath = Path.Combine(directory, "unsaved.bin");
        var preview = shell.LivePreview;
        typeof(LivePreviewViewModel).GetMethod("PublishPreview",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(preview, [path, name, "预览 - CD", new DiscPreviewGeometry(58, 58), false]);

        void CheckDownload(string file)
        {
            Require(preview.DownloadPreviewCommand.CanExecute(null), "preview has a valid download destination");
            preview.DownloadPreviewCommand.Execute(null);
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(directory, file))),
                "preview download preserves the published image at " + file);
        }

        CheckDownload("unsaved-preview.png");
        typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.ProjectFilePath))!
            .SetValue(shell, Path.Combine(directory, "saved.discproj"));
        CheckDownload("saved-preview.png");
        shell.State.CdImagePath = path;
        CheckDownload("canvas-preview.png");
    }

    private static void VerifyMemoryFeed(DesignViewModel design, DiscParametersState state)
    {
        state.GenerationCanvasSize = 2048;
        string? previewName = null;
        design.CompositeRendered += name => previewName = name;
        design.RenderPreviewCompositeAsync().GetAwaiter().GetResult();
        RasterSource preview = design.EnsurePreviewCompositeAsync(previewName!).GetAwaiter().GetResult();
        RasterSource export = design.EnsureExportCompositeAsync().GetAwaiter().GetResult();
        Require(preview.InMemory && export.InMemory && !File.Exists(preview.Path) && !File.Exists(export.Path),
            "preview and export have no intermediate file");
        BgraRaster original = export.LoadBgra32();
        Require(original.Pixels.AsSpan().SequenceEqual(preview.LoadBgra32().Pixels),
            "preview and export feed identical pixels at equal resolution");
        Require(ReferenceEquals(original, design.EnsureExportCompositeAsync().GetAwaiter().GetResult().LoadBgra32()),
            "an unchanged live export is reused");
        long revision = design.CompositeRevision;
        state.UseNearestNeighbor = true;
        Require(design.CompositeRevision > revision && design.BuildRenderItems().Single().UseNearestNeighbor,
            "a sampling change invalidates the composite without a geometry edit");
        design.RenderPreviewCompositeAsync().GetAwaiter().GetResult();
        var nearest = design.EnsureExportCompositeAsync().GetAwaiter().GetResult().LoadBgra32();
        Require(!original.Pixels.AsSpan().SequenceEqual(nearest.Pixels)
            && nearest.Pixels.AsSpan().SequenceEqual(design.EnsurePreviewCompositeAsync(previewName!).GetAwaiter().GetResult().LoadBgra32().Pixels),
            "nearest preview and export share the new sampling mode");
        state.UseNearestNeighbor = false;
        Require(original.Pixels.AsSpan().SequenceEqual(
                design.EnsureExportCompositeAsync().GetAwaiter().GetResult().LoadBgra32().Pixels),
            "restoring bilinear sampling reproduces the original frame");
        design.Layers[0].TranslateXMm = 5;
        var moved = design.EnsureExportCompositeAsync().GetAwaiter().GetResult().LoadBgra32();
        Require(!original.Pixels.AsSpan().SequenceEqual(moved.Pixels) &&
            original.Pixels.AsSpan().SequenceEqual(preview.LoadBgra32().Pixels),
            "editing invalidates export without modifying a captured preview");
        design.Layers[0].TranslateXMm = 0;
    }

    private static void VerifyUsableCapacityRoundtrip(string directory, string widePath)
    {
        string tallPath = Path.Combine(directory, "tall-layer.png");
        WritePng(tallPath, 60, 100, (x, y) => Color.FromArgb(180, (byte)(x * 3), (byte)(y * 2), 220));
        ShellViewModel shell = new(Dispatcher.CurrentDispatcher);
        try
        {
            foreach (OpticalDiscFamily family in new[]
                { OpticalDiscFamily.CompactDisc, OpticalDiscFamily.Dvd, OpticalDiscFamily.BluRay })
            {
                DiscParametersState state = shell.State;
                state.CdInnerRadius = state.DvdInnerRadius = state.BdInnerRadius = "24.5";
                state.CdOuterRadius = state.DvdOuterRadius = state.BdOuterRadius = "59.5";
                state.CdSectors = state.DvdTotalSectors = state.BdTotalSectors = "256";
                state.CdUsableSectors = state.DvdUsableSectors = state.BdUsableSectors = "256";
                DesignViewModel design = shell.Design;
                design.SetDiscFamily(family);
                design.LoadLayers([
                    new ProjectLayer("wide", "Wide", widePath, true, -2.5, 1.25, 19, .625),
                    new ProjectLayer("tall", "Tall", tallPath, true, 5.5, -3.75, -11, .375),
                ]);
                var dimensions = design.Layers.ToDictionary(layer => layer.Name,
                    layer => (Width: layer.BaseWidthMm * layer.Scale, Height: layer.BaseHeightMm * layer.Scale));
                double originalCanvas = design.ContentOuterRadiusMm;
                switch (family)
                {
                    case OpticalDiscFamily.Dvd: state.DvdUsableSectors = "128"; break;
                    case OpticalDiscFamily.BluRay: state.BdUsableSectors = "128"; break;
                    default: state.CdUsableSectors = "128"; break;
                }
                design.RefreshGeometry();
                Require(design.ContentOuterRadiusMm < originalCanvas, family + " usable count shrinks the canvas");
                byte[] expected = RenderLayers(design, Path.Combine(directory, family + "-before.png"));
                IReadOnlyList<ProjectLayer> saved = design.CaptureLayers();
                double[] scales = saved.Select(layer => layer.Scale).ToArray();
                for (int round = 0; round < 3; round++)
                {
                    design.LoadLayers(saved);
                    foreach (DesignLayerViewModel layer in design.Layers)
                    {
                        var original = dimensions[layer.Name];
                        Require(Math.Abs(layer.BaseWidthMm * layer.Scale - original.Width) < 1e-9
                            && Math.Abs(layer.BaseHeightMm * layer.Scale - original.Height) < 1e-9,
                            family + " reload preserves the layer's physical dimensions");
                    }
                    byte[] actual = RenderLayers(design, Path.Combine(directory, family + "-after.png"));
                    Require(expected.SequenceEqual(actual), family + " reload preserves every composite pixel");
                    saved = design.CaptureLayers();
                    Require(scales.SequenceEqual(saved.Select(layer => layer.Scale)),
                        family + " repeated save/load does not accumulate scale changes");
                }
                design.ClearLayers();
            }
        }
        finally { shell.LivePreview.OnWindowClosed(); }
    }

    private static byte[] RenderLayers(DesignViewModel design, string path)
    {
        DesignComposer.Render(design.Layers.Select(layer => new DesignLayerRenderItem(
            layer.Image!, layer.BaseWidthMm, layer.BaseHeightMm, layer.TranslateXMm,
            layer.TranslateYMm, layer.RotationDeg, layer.Scale)).ToArray(),
            design.CanvasOuterRadiusMm, 512, path);
        BitmapSource bitmap = Decode(path)!;
        byte[] pixels = new byte[512 * 512 * 4];
        bitmap.CopyPixels(pixels, 512 * 4, 0);
        return pixels;
    }

    private static BitmapSource? Decode(string path)
    {
        try
        {
            BitmapImage bitmap = new();
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool HasAlpha(BitmapSource bitmap)
    {
        int stride = bitmap.PixelWidth * 4;
        byte[] pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels.AsEnumerable().Any(value => value < 255);
    }

    private static Color Sample(BitmapSource bitmap, int x, int y)
    {
        byte[] pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void WritePng(string path, int width, int height, Func<int, int, Color> paint)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Color color = paint(x, y);
                int offset = y * stride + x * 4;
                pixels[offset] = color.B;
                pixels[offset + 1] = color.G;
                pixels[offset + 2] = color.R;
                pixels[offset + 3] = color.A;
            }
        }

        BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("DesignComposer: " + message);
        }
    }
}
