using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DiscImageStudio.Core;
using DiscImageStudio.Services;

namespace DiscImageStudio.Controls;

/// <summary>Frames the original transparent preview at its physical scale.
/// The generated PNG and the bitmap used for downloads stay unmodified.</summary>
public sealed class DiscPreviewImage : Image
{
    public static readonly DependencyProperty GeometryProperty = DependencyProperty.Register(
        nameof(Geometry), typeof(DiscPreviewGeometry), typeof(DiscPreviewImage),
        new FrameworkPropertyMetadata(default(DiscPreviewGeometry), FrameworkPropertyMetadataOptions.AffectsRender));

    public DiscPreviewGeometry Geometry
    {
        get => (DiscPreviewGeometry)GetValue(GeometryProperty);
        set => SetValue(GeometryProperty, value);
    }

    public DiscPreviewImage()
    {
        Loaded += (_, _) => ThemeResolver.Changed += OnThemeChanged;
        Unloaded += (_, _) => ThemeResolver.Changed -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext context)
    {
        if (Source is null || Geometry.ImageRadiusMm <= 0)
        {
            base.OnRender(context);
            return;
        }

        Point center = new(ActualWidth / 2, ActualHeight / 2);
        double radius = Math.Min(center.X, center.Y);
        double pixelsPerMm = radius / Geometry.DiscRadiusMm;
        DiscRenderCore.DrawDiscBody(context, center, radius, DiscPhysicalSize.HoleRadiusMm * pixelsPerMm);
        double imageRadius = Geometry.ImageRadiusMm * pixelsPerMm;
        context.DrawImage(Source, new Rect(center.X - imageRadius, center.Y - imageRadius,
            2 * imageRadius, 2 * imageRadius));
    }
}
