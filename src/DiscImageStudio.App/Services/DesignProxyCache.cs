using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Services;

/// <summary>
/// Separate caches for an imported PNG's interaction bitmap and the tone panel's
/// straight-alpha composite. Neither supplies the full-resolution preview or export.
/// </summary>
internal static class DesignProxyCache
{
    private const string Prefix = "design-proxy-v1-";
    private const string Extension = ".pbgra";
    private const string PreviewPrefix = "design-preview-v1-";
    private const string PreviewExtension = ".bgra";
    internal const int PreviewSize = 2048;
    private const int MaxEntries = 4; // Per format: 4 x 64 MiB proxies and 4 x 16 MiB previews.
    private const int DigestSize = SHA256.HashSizeInBytes;

    internal static bool IsCacheFile(string name) =>
        Matches(name, Prefix, Extension) || Matches(name, PreviewPrefix, PreviewExtension);

    private static bool Matches(string name, string prefix, string extension) =>
        name.Length == prefix.Length + DigestSize * 2 + extension.Length &&
        name.StartsWith(prefix, StringComparison.Ordinal) &&
        name.EndsWith(extension, StringComparison.Ordinal) &&
        name.AsSpan(prefix.Length, DigestSize * 2).IndexOfAnyExcept("0123456789ABCDEF") < 0;

    // Metadata identifies a candidate, never a hit. Even a replacement with
    // the same length and date must match the source digest stored in the file.
    internal static string GetPath(string sourcePath, long length, DateTime modifiedUtc)
    {
        string identity = FormattableString.Invariant($"{sourcePath}|{length}|{modifiedUtc.Ticks}");
        string key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(TempFiles.LivePreviewDirectory, Prefix + key + Extension);
    }

    // Store the exact double bits. A subpixel change can affect area sampling.
    // Bump PreviewPrefix whenever the rasterizer's output semantics change.
    internal static byte[] PreviewKey(byte[] sourceDigest, DesignLayerRenderItem layer, double radius, int size)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(PreviewPrefix);
        // Invalidate native composites from .7 while retaining the same cleanup pattern.
        writer.Write("interaction-v1");
        writer.Write(DesignComposer.MaxDecodeWidth);
        writer.Write(sourceDigest);
        writer.Write(layer.BaseWidthMm);
        writer.Write(layer.BaseHeightMm);
        writer.Write(layer.TranslateXMm);
        writer.Write(layer.TranslateYMm);
        writer.Write(layer.RotationDeg);
        writer.Write(layer.Scale);
        writer.Write(layer.UseNearestNeighbor);
        writer.Write(radius);
        writer.Write(size);
        return SHA256.HashData(data.ToArray());
    }

    private static string PreviewPath(byte[] key) =>
        Path.Combine(TempFiles.LivePreviewDirectory, PreviewPrefix + Convert.ToHexString(key) + PreviewExtension);

    internal static BgraRaster? ReadPreview(byte[] key)
    {
        try
        {
            using var file = OpenCache(PreviewPath(key));
            var pixels = ReadPixels(file, key, PreviewSize * PreviewSize * 4);
            return pixels is null ? null : new BgraRaster(PreviewSize, PreviewSize, pixels);
        }
        catch (Exception error) when (IsCacheFailure(error)) { return null; }
    }

    internal static void WritePreview(byte[] key, BgraRaster frame)
    {
        if (frame.Width == PreviewSize && frame.Height == PreviewSize &&
            frame.Pixels.Length == PreviewSize * PreviewSize * 4)
            WritePixels(PreviewPath(key), key, frame.Pixels, PreviewPrefix, PreviewExtension);
    }

    // Fingerprint the same file while WIC is inflating it. Holding a shared read
    // handle from before decode until after hashing prevents a replacement from
    // being paired with pixels from the previous file. Writers keep the original
    // uncached import path if this handle cannot be opened.
    internal static FileStream? TryOpenSource(string path)
    {
        try
        {
            // Batch the small reads requested by SHA256.HashData(Stream).
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: DesignComposer.LargeReadBufferSize, options: FileOptions.SequentialScan);
        }
        catch (Exception error) when (IsCacheFailure(error)) { return null; }
    }

    internal static byte[]? Fingerprint(Stream source)
    {
        try
        {
            source.Position = 0;
            return SHA256.HashData(source);
        }
        catch (Exception error) when (IsCacheFailure(error)) { return null; }
    }

    private static FileStream OpenCache(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static byte[]? ReadPixels(FileStream file, byte[] key, int length)
    {
        if (file.Length != length + 2 * DigestSize)
            return null;
        Span<byte> digest = stackalloc byte[DigestSize];
        file.ReadExactly(digest);
        if (!digest.SequenceEqual(key))
            return null;
        file.ReadExactly(digest);
        var pixels = GC.AllocateUninitializedArray<byte>(length);
        file.ReadExactly(pixels);
        return digest.SequenceEqual(SHA256.HashData(pixels)) ? pixels : null;
    }

    internal static BitmapSource? Read(string path, Stream source, (int Width, int Height) size) =>
        Read(path, source, size, out _);

    internal static BitmapSource? Read(string path, Stream source, (int Width, int Height) size,
        out byte[]? sourceDigest)
    {
        sourceDigest = null;
        try
        {
            // Dimensions come from the original, never from the cache. A raw row
            // copy preserves every premultiplied channel without a second codec.
            int stride = checked(size.Width * 4);
            int length = checked(stride * size.Height);
            using var file = OpenCache(path);
            sourceDigest = Fingerprint(source);
            if (sourceDigest is null || ReadPixels(file, sourceDigest, length) is not { } pixels)
                return null;

            var proxy = BitmapSource.Create(size.Width, size.Height, 96, 96,
                PixelFormats.Pbgra32, null, pixels, stride);
            proxy.Freeze();
            return proxy;
        }
        catch (Exception error) when (IsCacheFailure(error))
        {
            return null;
        }
    }

    internal static void Write(string path, byte[] sourceDigest, BitmapSource proxy)
    {
        try
        {
            int stride = checked(proxy.PixelWidth * 4);
            var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * proxy.PixelHeight));
            BitmapSource converted = proxy.Format == PixelFormats.Pbgra32 ? proxy :
                new FormatConvertedBitmap(proxy, PixelFormats.Pbgra32, null, 0);
            converted.CopyPixels(pixels, stride, 0);
            WritePixels(path, sourceDigest, pixels, Prefix, Extension);
        }
        catch (Exception error) when (IsCacheFailure(error)) { }
    }

    private static void WritePixels(string path, byte[] key, byte[] pixels, string prefix, string extension)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(key);
                file.Write(SHA256.HashData(pixels));
                file.Write(pixels);
            }
            File.Move(temporary, path, overwrite: true);
            var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
            foreach (var old in directory.EnumerateFiles(prefix + "*" + extension)
                .Where(file => Matches(file.Name, prefix, extension))
                .OrderByDescending(file => file.LastWriteTimeUtc).Skip(MaxEntries))
                TempFiles.TryDeleteTemporaryFile(old.FullName);
        }
        catch (Exception error) when (IsCacheFailure(error))
        {
            // Disk space and access to an optional cache must never block import.
            TempFiles.TryDeleteTemporaryFile(temporary);
        }
    }

    private static bool IsCacheFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Security.SecurityException or
            ArgumentException or NotSupportedException or InvalidOperationException or OutOfMemoryException;
}
