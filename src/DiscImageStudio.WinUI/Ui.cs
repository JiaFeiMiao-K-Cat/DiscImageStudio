using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace DiscImageStudio.WinUI;

/// <summary>Small builders shared by the pages: theme brushes and text styles from the WinUI
/// resources, the WPF app's Lucide icons drawn from the same path data, and image decoding.</summary>
internal static class Ui
{
    internal static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>The colour of a theme brush (for colour animations).</summary>
    internal static Windows.UI.Color Color(string key) => Brush(key) is SolidColorBrush solid ? solid.Color : Microsoft.UI.Colors.Transparent;

    internal static Style Text(string key) => (Style)Application.Current.Resources[key];

    internal static Style ButtonStyle(string key) => (Style)Application.Current.Resources[key];

    internal static TextBlock Label(string text, string style = "BodyTextBlockStyle", Brush? foreground = null)
    {
        var block = new TextBlock { Text = text, Style = Text(style), TextWrapping = TextWrapping.Wrap };
        if (foreground is not null) block.Foreground = foreground;
        return block;
    }

    private static readonly Dictionary<PackIconLucideKind, string> IconData = new();

    /// <summary>The Lucide icon the WPF app shows for <paramref name="kind"/>, as a filled path.</summary>
    internal static FrameworkElement Icon(PackIconLucideKind kind, double size, Brush? foreground = null)
    {
        if (!IconData.TryGetValue(kind, out string? data))
        {
            PackIconDataFactory<PackIconLucideKind>.DataIndex.Value.TryGetValue(kind, out data);
            IconData[kind] = data = FlipVertically(data ?? string.Empty);
        }
        if (data.Length == 0) return new Border { Width = size, Height = size };
        var path = (Path)XamlReader.Load(
            "<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Stretch='Uniform' Data='"
            + System.Security.SecurityElement.Escape(data) + "'/>");
        path.Fill = foreground ?? Brush("TextFillColorPrimaryBrush");
        path.Width = size;
        path.Height = size;
        path.IsHitTestVisible = false;
        return path;
    }

    /// <summary>The Lucide pack stores its paths in font coordinates (y up); the WPF
    /// PackIconLucide flips them with ScaleY = -1. The data uses only absolute M, C and L
    /// commands, so every second number is a y coordinate: negating it flips the icon the same
    /// way, in the geometry itself, so callers stay free to rotate the returned path.</summary>
    internal static string FlipVertically(string data)
    {
        int index = 0;
        return System.Text.RegularExpressions.Regex.Replace(data, @"-?(?:\d+\.?\d*|\.\d+)", match =>
        {
            if (index++ % 2 == 0) return match.Value;
            return match.Value.StartsWith('-') ? match.Value[1..] : "-" + match.Value;
        });
    }

    /// <summary>An icon followed by text, the content of the WPF app's icon buttons.</summary>
    internal static StackPanel IconText(PackIconLucideKind kind, string text, Brush? iconBrush = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        FrameworkElement icon = Icon(kind, 16, iconBrush);
        icon.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    /// <summary>Decodes a PNG kept as base64 (recent-project thumbnails). Null on any failure.</summary>
    internal static async Task<BitmapImage?> DecodePngAsync(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        try
        {
            byte[] bytes = Convert.FromBase64String(base64);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var image = new BitmapImage();
            await image.SetSourceAsync(stream);
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static BitmapImage AppIcon()
        => new(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DiscImageStudio-256.png")));
}
