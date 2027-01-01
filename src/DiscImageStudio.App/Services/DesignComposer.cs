using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using DiscImageStudio.ImageIO;
using SharpVectors.Converters;
using SharpVectors.Dom;
using SharpVectors.Renderers.Wpf;

namespace DiscImageStudio.Services;

/// <summary>One layer flattened for rendering: physical placement in millimetres relative to
/// the disc centre plus the decoded image source. <paramref name="BaseWidthMm"/>/
/// <paramref name="BaseHeightMm"/> are the layer's physical size at scale 1.</summary>
public sealed record DesignLayerRenderItem(
    ImageSource Image,
    double BaseWidthMm,
    double BaseHeightMm,
    double TranslateXMm,
    double TranslateYMm,
    double RotationDeg,
    double Scale)
{
    public string? OriginalPath { get; init; }
    public bool UseNearestNeighbor { get; init; }
}

/// <summary>Renders the layer stack into the square source picture the generation pipeline
/// consumes: the square's centre is the disc centre and its side spans
/// 2 × <c>canvasOuterRadiusMm</c>. Everything here runs on an STA thread (the caller's UI
/// thread or a StaWorker thread) because DrawingVisual/RenderTargetBitmap require one.</summary>
internal static class DesignComposer
{
    /// <summary>Maximum long side of the in-memory interaction bitmap.</summary>
    internal const int MaxDecodeWidth = 4096;

    /// <summary>Maximum long side of the layer panel's thumbnails.</summary>
    internal const int ThumbnailDecodeWidth = 96;

    private static DesignViewport Square(double canvasOuterRadiusMm, int outputSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(canvasOuterRadiusMm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputSize);
        double density = outputSize / (2 * canvasOuterRadiusMm);
        return new(outputSize, outputSize, outputSize / 2.0, outputSize / 2.0, density, density);
    }

    internal static BgraRaster RenderBgra(IReadOnlyList<DesignLayerRenderItem> layers,
        double canvasOuterRadiusMm, int outputSize, CancellationToken cancellationToken = default)
        => DesignRasterizer.RenderBgra(layers, Square(canvasOuterRadiusMm, outputSize), cancellationToken);

    internal static DesignRasterizer.BgraRegions PrepareBgraRegions(IReadOnlyList<DesignLayerRenderItem> layers,
        double canvasOuterRadiusMm, int outputSize, CancellationToken cancellationToken = default)
        => new(layers, Square(canvasOuterRadiusMm, outputSize), cancellationToken);

    // The tone panel never reopens a native bitmap. The canvas interaction pass
    // and this pass share the frozen proxy and its area-averaged mip levels.
    internal static BgraRaster RenderTone(IReadOnlyList<DesignLayerRenderItem> layers,
        double canvasOuterRadiusMm, int outputSize, CancellationToken cancellationToken = default) =>
        DesignRasterizer.RenderBgra(layers, Square(canvasOuterRadiusMm, outputSize), cancellationToken,
            interacting: true);

    internal static BgraRaster RenderInitialPreview(IReadOnlyList<DesignLayerRenderItem> layers,
        double canvasOuterRadiusMm, int outputSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (outputSize != DesignProxyCache.PreviewSize || layers.Count != 1 ||
            layers[0] is not { Image: BitmapSource { IsFrozen: true } proxy, OriginalPath: null } layer ||
            !Imports.TryGetValue(proxy, out var info) || info.SourceDigest is not { } digest)
            return RenderTone(layers, canvasOuterRadiusMm, outputSize, cancellationToken);

        byte[] key = DesignProxyCache.PreviewKey(digest, layer, canvasOuterRadiusMm, outputSize);
        if (DesignProxyCache.ReadPreview(key) is { } cached)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return cached;
        }

        var frame = RenderTone(layers, canvasOuterRadiusMm, outputSize, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        DesignProxyCache.WritePreview(key, frame);
        return frame;
    }

    public static void Render(IReadOnlyList<DesignLayerRenderItem> layers,
        double canvasOuterRadiusMm, int outputSize, string outputPath)
    {
        BitmapSource bitmap = DesignRasterizer.Render(layers, Square(canvasOuterRadiusMm, outputSize), straightAlpha: true);

        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    // The interaction bitmap can have a short side rounded to a single pixel. Always
    // fit from the original pixel dimensions, independently of DPI and WIC rounding.
    private sealed record ImportedRaster(string Path, int Width, int Height, long Length, DateTime ModifiedUtc)
    {
        public byte[]? SourceDigest;
        public byte[]? NativeDigest;
        public bool LoadedFromProxyCache;
        public volatile bool Warming;

        // A cancelled canvas frame must yield the STA to the next interaction
        // without waiting for another worker's WIC decode.
        public readonly SemaphoreSlim DecodeGate = new(1, 1);

        // Reuse a native decode across settled canvas frames without pinning
        // a 1 GiB bitmap while the canvas is idle.
        public WeakReference<BitmapSource>? Native;
        private BitmapSource? _pending;

        public void OfferFirstDecode(BitmapSource image, CancellationToken token = default)
        {
            // Proxy allocation and first paint can trigger a collection before the
            // native pass starts. Hand this one decode to the first reader, with a
            // short expiry for hidden layers and project opens that are abandoned.
            Native = new(image);
            Volatile.Write(ref NativeDigest, SourceDigest);
            _pending = image;
            _ = ExpireFirstDecodeAsync(token);
        }

        private async Task ExpireFirstDecodeAsync(CancellationToken token)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            Interlocked.Exchange(ref _pending, null);
        }

        public BitmapSource? TakeFirstDecode() => Interlocked.Exchange(ref _pending, null);
    }

    private static readonly ConditionalWeakTable<BitmapSource, ImportedRaster> Imports = new();
    private static readonly SemaphoreSlim OriginalWarmupSlot = new(1, 1);

    // Start only after the project or import is accepted. The first interactive
    // frame never needs this lock. Native consumers share the same decode below.
    internal static async Task WarmCachedOriginalAsync(BitmapSource proxy, CancellationToken token)
    {
        if (!Imports.TryGetValue(proxy, out var info) || !info.LoadedFromProxyCache ||
            Math.Max(info.Width, info.Height) > 16384)
            return;

        try
        {
            // An old WIC decode may still be returning after a project change.
            await OriginalWarmupSlot.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await StaWorker.RunAsync(() =>
                {
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    info.DecodeGate.Wait(token);
                    try
                    {
                        if (token.IsCancellationRequested || info.Native is not null)
                            return false;
                        using var guard = DesignProxyCache.TryOpenSource(info.Path);
                        if (guard is null || !Unchanged(info) || ReadSize(guard) != (info.Width, info.Height))
                            return false;
                        BitmapSource native;
                        byte[]? digest;
                        info.Warming = true;
                        try { native = DecodeAndFingerprint(info.Path, guard, out digest); }
                        finally { info.Warming = false; }
                        if (token.IsCancellationRequested || digest is null ||
                            !digest.AsSpan().SequenceEqual(info.SourceDigest))
                            return false;
                        info.OfferFirstDecode(native, token);
                        return true;
                    }
                    finally { info.DecodeGate.Release(); }
                }).ConfigureAwait(false);
            }
            finally { OriginalWarmupSlot.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsDecodeFailure(error) || error is InvalidOperationException)
        {
            // Optional warmup. A real request retries and applies its own error policy.
        }
    }

    internal static (double Width, double Height) OriginalSize(BitmapSource image) =>
        Imports.TryGetValue(image, out var info)
            ? (info.Width, info.Height)
            : (image.PixelWidth, image.PixelHeight);

    private static bool SamePath(DesignLayerRenderItem layer, ImportedRaster info) =>
        string.IsNullOrWhiteSpace(layer.OriginalPath) ||
        string.Equals(Path.GetFullPath(layer.OriginalPath), info.Path, StringComparison.Ordinal);

    private static bool Unchanged(ImportedRaster info)
    {
        var file = new FileInfo(info.Path);
        return file.Exists && file.Length == info.Length && file.LastWriteTimeUtc == info.ModifiedUtc;
    }

    // The canvas checks metadata while panning. Before a new production frame
    // uses cached source pixels, also verify the bytes of the linked file.
    internal static bool CanReusePixels(DesignLayerRenderItem layer, byte[] digest)
    {
        if (layer.Image is not BitmapSource proxy || !Imports.TryGetValue(proxy, out var info) ||
            !SamePath(layer, info) || !Unchanged(info))
            return false;

        if (string.IsNullOrWhiteSpace(layer.OriginalPath))
            return ReferenceEquals(Volatile.Read(ref info.NativeDigest), digest);

        using var source = DesignProxyCache.TryOpenSource(info.Path);
        return source is not null && digest.AsSpan().SequenceEqual(DesignProxyCache.Fingerprint(source));
    }

    // Never label an arbitrary bitmap, a cropped buffer or a fallback proxy as
    // the original. Only the exact frozen decode registered below is eligible.
    internal static byte[]? NativeDigest(BitmapSource proxy, BitmapSource original)
    {
        if (ReferenceEquals(proxy, original) || !Imports.TryGetValue(proxy, out var info))
            return null;
        if (!info.DecodeGate.Wait(0))
            return null;
        try
        {
            return info.Native is not null && info.Native.TryGetTarget(out var decoded) &&
                ReferenceEquals(original, decoded) ? info.NativeDigest : null;
        }
        finally { info.DecodeGate.Release(); }
    }

    internal static ImageSource ResolveForRender(DesignLayerRenderItem layer, bool interacting,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (interacting || layer.Image is not BitmapSource image)
            return layer.Image;

        bool required = !string.IsNullOrWhiteSpace(layer.OriginalPath);
        if (!Imports.TryGetValue(image, out var info) || !SamePath(layer, info))
            return required ? DecodeOriginal(layer.OriginalPath!) : image;

        try
        {
            // A fast page switch can arrive several seconds before WIC finishes.
            // Verify the file while waiting, keeping our read handle until the
            // comparison so that a writer cannot replace the verified input.
            using var validation = required && info.Warming ? DesignProxyCache.TryOpenSource(info.Path) : null;
            byte[]? digest = validation is null ? null : DesignProxyCache.Fingerprint(validation);
            info.DecodeGate.Wait(token);
            try
            {
                token.ThrowIfCancellationRequested();
                if (!Unchanged(info))
                    return DecodeOriginal(info.Path, required ? FileShare.Read : FileShare.ReadWrite);

                // Native-size imports are already frozen originals. Larger layers
                // can hand off a decode from import or from the settled canvas.
                var existing = info.TakeFirstDecode();
                if (existing is null)
                    info.Native?.TryGetTarget(out existing);
                if (!required && existing is not null)
                    return existing;

                using var source = validation is null ? DesignProxyCache.TryOpenSource(info.Path) : null;
                var guard = validation ?? source;
                if (guard is null)
                    return DecodeOriginal(info.Path, required ? FileShare.Read : FileShare.ReadWrite);

                if (existing is not null)
                {
                    digest ??= DesignProxyCache.Fingerprint(guard);
                    if (digest is not null && digest.AsSpan().SequenceEqual(info.NativeDigest))
                        return existing;
                }
                BitmapSource original = digest is null
                    ? DecodeAndFingerprint(info.Path, guard, out digest)
                    : DecodeOriginal(info.Path);

                info.Native = new(original);
                Volatile.Write(ref info.NativeDigest, digest);
                return original;
            }
            finally { info.DecodeGate.Release(); }
        }
        catch (Exception exception) when (!required && IsDecodeFailure(exception))
        {
            // Only display may fall back to a proxy for an unavailable original.
            return image;
        }
    }

    // Buffer the small reads made by WIC, including across PNG chunk boundaries.
    // Use one bounded buffer for all raster formats. WIC still owns the codec,
    // colour management and transparency handling.
    internal const int LargeReadBufferSize = 1024 * 1024;

    private static BufferedStream OpenRaster(string path, FileShare sharing)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, sharing, bufferSize: 1);
        return new BufferedStream(file, file.Length >= LargeReadBufferSize ? LargeReadBufferSize : 256 * 1024);
    }

    private static BitmapSource DecodeOriginal(string path, FileShare sharing = FileShare.Read)
    {
        using var stream = OpenRaster(path, sharing);
        return DecodeRaster(stream, 0, 0);
    }

    // Keep the read guard open until both WIC and the content check finish.
    private static BitmapSource DecodeAndFingerprint(string path, Stream guard, out byte[]? digest)
    {
        var fingerprint = Task.Run(() => DesignProxyCache.Fingerprint(guard));
        try { return DecodeOriginal(path); }
        finally { digest = fingerprint.GetAwaiter().GetResult(); }
    }

    private static (int Width, int Height) ReadSize(Stream stream)
    {
        BitmapFrame frame = BitmapDecoder.Create(stream,
            BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnDemand).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    private static (int Width, int Height) FitSize(int width, int height, double limit)
    {
        int longest = Math.Max(width, height);
        int side = (int)Math.Clamp(limit, 1, longest);
        return (Math.Max(1, (int)((long)width * side / longest)),
                Math.Max(1, (int)((long)height * side / longest)));
    }

    private static BitmapImage DecodeRaster(Stream stream, int width, int height)
    {
        stream.Position = 0;
        BitmapImage bitmap = new();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.DecodePixelWidth = width;
        bitmap.DecodePixelHeight = height;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static bool IsDecodeFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or NotSupportedException
            or OutOfMemoryException or ArgumentException or FileFormatException;

    /// <summary>Upper bound on imported SVG file size to guard XML parsing memory.</summary>
    internal const long MaxSvgFileBytes = 32L * 1024 * 1024;

    /// <summary>Maximum XML element nesting depth allowed in SVG inputs to guard against
    /// recursive DOM/drawing-group traversal stack overflows.</summary>
    internal const int MaxSvgElementDepth = 256;

    /// <summary>Maximum XML element count allowed in SVG inputs to bound drawing-tree
    /// expansion from many tiny elements (the file-size cap alone does not).</summary>
    internal const int MaxSvgElementCount = 100_000;

    internal static bool IsSupportedImagePath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" or ".gif" or ".svg";

    internal static bool IsSvgPath(string path) =>
        string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Decodes an image frozen for cross-thread reads. Raster inputs are capped at
    /// <see cref="MaxDecodeWidth"/>; SVG inputs decode to a frozen vector <see cref="DrawingImage"/>
    /// without pre-rasterizing. Any decode failure returns null; WPF reports damaged
    /// image data as OutOfMemoryException, so that is caught on purpose.</summary>
    public static ImageSource? DecodeFrozenImage(string path, bool warmOriginal = false)
    {
        if (IsSvgPath(path))
        {
            return DecodeFrozenSvg(path);
        }

        try
        {
            string fullPath = Path.GetFullPath(path);
            using var stream = OpenRaster(fullPath, FileShare.ReadWrite);
            var (width, height) = ReadSize(stream);
            var size = FitSize(width, height, MaxDecodeWidth);
            var info = new ImportedRaster(fullPath, width, height, stream.Length,
                File.GetLastWriteTimeUtc(fullPath));
            BitmapSource bitmap;
            // PNG has no cheap reduced decode. For a single large image within
            // the 16K pixel budget, derive the proxy from one native decode and
            // make that decode available to the first settled canvas frame.
            if (warmOriginal && (width != size.Width || height != size.Height) &&
                (long)width * height <= 16384L * 16384 &&
                Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                using var cacheSource = DesignProxyCache.TryOpenSource(fullPath);
                string? cachePath = cacheSource is not null && (long)width * height >= 8192L * 8192
                    ? DesignProxyCache.GetPath(fullPath, info.Length, info.ModifiedUtc) : null;
                if (cacheSource is not null && cachePath is not null &&
                    DesignProxyCache.Read(cachePath, cacheSource, size, out info.SourceDigest) is { } cached)
                {
                    info.LoadedFromProxyCache = true;
                    Imports.Add(cached, info);
                    return cached;
                }

                try
                {
                    var fingerprint = cacheSource is null || info.SourceDigest is not null ? null :
                        Task.Run(() => DesignProxyCache.Fingerprint(cacheSource));
                    var native = DecodeRaster(stream, 0, 0);
                    bitmap = ResizeFrozen(native, size);
                    info.SourceDigest ??= fingerprint?.GetAwaiter().GetResult();
                    info.OfferFirstDecode(native);
                    if (cachePath is null)
                        info.SourceDigest = null; // No persistent interaction or tone cache for smaller images.
                    if (cachePath is not null && info.SourceDigest is { } digest)
                    {
                        var proxy = bitmap;
                        _ = Task.Run(() => DesignProxyCache.Write(cachePath, digest, proxy));
                    }
                }
                catch (Exception exception) when (IsDecodeFailure(exception) || exception is InvalidOperationException)
                {
                    // Keep the lower-memory import path available under pressure.
                    bitmap = DecodeRaster(stream, size.Width, size.Height);
                }
            }
            else if (size.Width == width && size.Height == height)
            {
                using var guard = DesignProxyCache.TryOpenSource(fullPath);
                bitmap = DecodeRaster(stream, 0, 0);
                info.Native = new(bitmap);
                if (guard is not null)
                    info.NativeDigest = DesignProxyCache.Fingerprint(guard);
            }
            else
                bitmap = DecodeRaster(stream, size.Width, size.Height);
            Imports.Add(bitmap, info);
            return bitmap;
        }
        catch (Exception exception) when (IsDecodeFailure(exception))
        {
            return null;
        }
    }

    private static BitmapSource ResizeFrozen(BitmapSource source, (int Width, int Height) size)
    {
        var scale = new ScaleTransform((double)size.Width / source.PixelWidth,
            (double)size.Height / source.PixelHeight);
        // Copy the scaled result so the proxy does not root the native image.
        var resized = new WriteableBitmap(new TransformedBitmap(source, scale));
        resized.Freeze();
        return resized;
    }

    /// <summary>Derive the list row from the frozen interaction image. Even a 96 px
    /// decode from a large PNG would inflate the entire file a second time.</summary>
    public static ImageSource? CreateThumbnail(ImageSource? image)
    {
        if (image is not BitmapSource source ||
            Math.Max(source.PixelWidth, source.PixelHeight) <= ThumbnailDecodeWidth)
            return image;

        try
        {
            return ResizeFrozen(source, FitSize(source.PixelWidth, source.PixelHeight, ThumbnailDecodeWidth));
        }
        catch (Exception exception) when (IsDecodeFailure(exception) || exception is InvalidOperationException)
        {
            // A thumbnail failure must not prevent importing a valid layer.
            return null;
        }
    }

    private static DrawingImage? DecodeFrozenSvg(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length <= 0 || stream.Length > MaxSvgFileBytes)
            {
                return null;
            }

            XmlReaderSettings xmlSettings = new()
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = MaxSvgFileBytes,
            };

            WpfDrawingSettings drawingSettings = new()
            {
                IncludeRuntime = false,
                TextAsGeometry = true,
                EnsureViewboxSize = true,
                ExternalResourcesAccessMode = ExternalResourcesAccessModes.Ignore,
                OptimizePath = true,
            };

            using (XmlReader depthProbe = XmlReader.Create(stream, xmlSettings, string.Empty))
            {
                int elementCount = 0;
                while (depthProbe.Read())
                {
                    if (depthProbe.NodeType == XmlNodeType.Element)
                    {
                        elementCount++;
                        if (depthProbe.Depth > MaxSvgElementDepth || elementCount > MaxSvgElementCount)
                        {
                            return null;
                        }
                    }
                }
            }

            stream.Position = 0;

            using XmlReader xmlReader = XmlReader.Create(stream, xmlSettings, string.Empty);
            using FileSvgReader reader = new(drawingSettings);
            DrawingGroup? drawing = reader.Read(xmlReader);
            if (drawing is null)
            {
                return null;
            }

            Rect bounds = drawing.Bounds;
            if (bounds.IsEmpty
                || bounds.Width <= 0
                || bounds.Height <= 0
                || !double.IsFinite(bounds.Width)
                || !double.IsFinite(bounds.Height)
                || !HasVisibleDrawing(drawing))
            {
                return null;
            }

            DrawingImage image = new(drawing);
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            // SharpVectors can throw a wide surface of internal exceptions on malformed or edge-case
            // SVGs; treat any decode failure cleanly at this boundary so the caller reports a toast.
            return null;
        }
    }

    // EnsureViewboxSize emits a transparent bounds spacer even when an SVG has no rendered geometry,
    // so filter for at least one non-transparent drawing primitive before accepting the file.
    private static bool HasVisibleDrawing(Drawing drawing) => drawing switch
    {
        DrawingGroup group => group.Children.Any(HasVisibleDrawing),
        GeometryDrawing geometry =>
            geometry.Brush is not (null or SolidColorBrush { Color.A: 0 })
            || geometry.Pen is { Brush: not (null or SolidColorBrush { Color.A: 0 }) },
        GlyphRunDrawing or ImageDrawing => true,
        _ => false,
    };
}
