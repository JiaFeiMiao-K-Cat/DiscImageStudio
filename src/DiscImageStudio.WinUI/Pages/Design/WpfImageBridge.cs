using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Wpf = System.Windows.Media;
using WpfImaging = System.Windows.Media.Imaging;

namespace DiscImageStudio.WinUI.Pages.Design;

/// <summary>The shared design view model decodes layer images as frozen WPF image sources (the
/// exporter composites from the very same objects). The WinUI canvas shows them as
/// premultiplied BGRA WriteableBitmaps copied from those pixels, once per source object.
/// Vector images (DrawingImage, e.g. SVG) are rasterised at <see cref="VectorSide"/>.</summary>
internal static class WpfImageBridge
{
    private const int MaxSide = 4096;
    private const int VectorSide = 2048;

    private static readonly ConditionalWeakTable<Wpf.ImageSource, WriteableBitmap> Cache = new();

    internal static WriteableBitmap? ToWinUI(Wpf.ImageSource? source)
    {
        if (source is null) return null;
        if (Cache.TryGetValue(source, out WriteableBitmap? cached)) return cached;
        WriteableBitmap? converted = null;
        try { converted = Convert(source); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException
            or System.Runtime.InteropServices.COMException or OutOfMemoryException) { }
        if (converted is not null) Cache.AddOrUpdate(source, converted);
        return converted;
    }

    private static WriteableBitmap? Convert(Wpf.ImageSource source)
    {
        WpfImaging.BitmapSource? bitmap = source as WpfImaging.BitmapSource ?? Rasterise(source);
        if (bitmap is null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0) return null;

        int longest = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        if (longest > MaxSide)
        {
            double factor = (double)MaxSide / longest;
            bitmap = new WpfImaging.TransformedBitmap(bitmap, new Wpf.ScaleTransform(factor, factor));
        }
        if (bitmap.Format != Wpf.PixelFormats.Pbgra32)
            bitmap = new WpfImaging.FormatConvertedBitmap(bitmap, Wpf.PixelFormats.Pbgra32, null, 0);

        int width = bitmap.PixelWidth, height = bitmap.PixelHeight, stride = width * 4;
        byte[] pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);
        var target = new WriteableBitmap(width, height);
        using (var stream = target.PixelBuffer.AsStream())
            stream.Write(pixels, 0, pixels.Length);
        target.Invalidate();
        return target;
    }

    private static WpfImaging.BitmapSource? Rasterise(Wpf.ImageSource source)
    {
        double width = source.Width, height = source.Height;
        if (!(width > 0) || !(height > 0) || !double.IsFinite(width) || !double.IsFinite(height)) return null;
        double factor = VectorSide / Math.Max(width, height);
        int pixelWidth = Math.Max(1, (int)Math.Round(width * factor));
        int pixelHeight = Math.Max(1, (int)Math.Round(height * factor));
        var visual = new Wpf.DrawingVisual();
        using (Wpf.DrawingContext context = visual.RenderOpen())
            context.DrawImage(source, new System.Windows.Rect(0, 0, pixelWidth, pixelHeight));
        var target = new WpfImaging.RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, Wpf.PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }
}
