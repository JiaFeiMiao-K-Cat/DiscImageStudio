using System.IO;
using System.Windows;
using System.Windows.Media;
using DiscImageStudio.Controls;
using DiscImageStudio.Core;
using DiscImageStudio.ViewModels;

internal static class MiniDiscPreviewTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mini-disc-preview-");
        try
        {
            WpfTestHost.Run(() =>
            {
                string source = Path.Combine(directory.FullName, "art.png");
                FilePlacementPreviewTests.WritePng(source, 128, Colors.Red);
                CheckFamily(OpticalDiscFamily.CompactDisc, ProjectDocument.CdFamily, source);
                CheckFamily(OpticalDiscFamily.Dvd, ProjectDocument.DvdFamily, source);
                CheckFamily(OpticalDiscFamily.BluRay, ProjectDocument.BluRayFamily, source);
            });
        }
        finally { directory.Delete(recursive: true); }
        Console.WriteLine("mini-disc-preview: passed (CD/DVD/BD, canvas, projection, color and partial capacity)");
    }

    private static void CheckFamily(OpticalDiscFamily family, string projectFamily, string source)
    {
        var shell = TonePreviewTests.CreateOfflineShell();
        try
        {
            var project = new ProjectDocument(ProjectJsonStore.CurrentSchemaVersion, "Mini", projectFamily,
                new(24, 38, 4096, UsableSectors: 4096), [],
                new(Path.ChangeExtension(source, ".iso"), false, "", "MINI", false),
                null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, ToneProfile.LegacyBinary);
            typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.CurrentProject))!.SetValue(shell, project);
            var state = shell.State;
            ProjectSession.ApplyToState(project, state);
            shell.Design.SetDiscFamily(family);
            LivePreviewViewModel preview = shell.LivePreview;
            preview.SetDiscType(family, clearResult: true);
            preview.IsCalibrationPreview = true;
            state.CdPreviewSize = state.DvdPreviewSize = state.BdPreviewSize = "256";
            state.CdImagePath = state.DvdImagePath = state.BdImagePath = source;

            CheckCanvas(shell.Design, 40, 38);
            CheckProjection(preview, 40, 38, color: false);
            if (family == OpticalDiscFamily.CompactDisc) state.CdUseRgbk = true;
            else if (family == OpticalDiscFamily.Dvd) state.DvdUseRgbk = true;
            else state.BdUseDiffraction = true;
            CheckProjection(preview, 40, 38, color: true);

            // At one quarter capacity both writable rings end below 40 mm.
            // Only the full track may select the physical size.
            state.CdUsableSectors = state.DvdUsableSectors = state.BdUsableSectors = "1024";
            shell.Design.RefreshGeometry();
            double miniLimit = shell.Design.CanvasOuterRadiusMm;
            Require(miniLimit is > 24 and < 38, "8 cm write limit");
            CheckCanvas(shell.Design, 40, miniLimit);
            CheckProjection(preview, 40, miniLimit, color: true);
            state.CdOuterRadius = state.DvdOuterRadius = state.BdOuterRadius = "58";
            shell.Design.RefreshGeometry();
            double standardLimit = shell.Design.CanvasOuterRadiusMm;
            Require(standardLimit is > 24 and < 40, "12 cm write limit");
            CheckCanvas(shell.Design, 60, standardLimit);
            CheckProjection(preview, 60, standardLimit, color: true);
        }
        finally
        {
            shell.LivePreview.OnWindowClosed();
            shell.Design.ClearLayers();
        }
    }

    private static void CheckCanvas(DesignViewModel design, double radius, double writable)
    {
        Require(design.DiscRadiusMm == radius && Near(design.CanvasOuterRadiusMm, writable),
            design.Family + " canvas dimensions");
        var canvas = new DiscDesignCanvas { DataContext = design };
        // The canvas fits with a 3 mm margin, so this gives exactly 10 px/mm.
        DrawingGroup drawing = Draw(canvas, 20 * (radius + 3));
        var circles = drawing.Children.OfType<GeometryDrawing>().Select(d => d.Geometry).OfType<EllipseGeometry>().ToArray();
        foreach (double mm in new[] { radius, 7.5, writable, 24 })
            Require(circles.Any(c => Near(c.RadiusX, mm * 10) && Near(c.RadiusY, mm * 10)),
                design.Family + " missing canvas guide at " + mm + " mm");
        canvas.DataContext = null;
    }

    private static void CheckProjection(LivePreviewViewModel preview, double radius, double writable, bool color)
    {
        var previous = preview.ResultImage;
        FilePlacementPreviewTests.RunPreview(preview);
        string context = preview.SelectedFamily + " " + (color ? "color" : "monochrome");
        Require(preview.IsColorArtworkDesignPreview == color && preview.HasResultImage &&
            preview.ResultImage is { PixelWidth: 256, PixelHeight: 256 } && !ReferenceEquals(previous, preview.ResultImage),
            context + " projection failed: " + preview.StatusText);
        Require(preview.PreviewGeometry.DiscRadiusMm == radius && Near(preview.PreviewGeometry.ImageRadiusMm, writable),
            context + " projection scale");
        var image = new DiscPreviewImage { Source = preview.ResultImage, Geometry = preview.PreviewGeometry };
        DrawingGroup drawing = Draw(image, 20 * radius);
        ImageDrawing artwork = drawing.Children.OfType<ImageDrawing>().Single();
        Require(Near(artwork.Rect.Width, 20 * writable) && Near(artwork.Rect.X, 10 * (radius - writable)),
            context + " artwork position within the physical disc");
        Require(ReferenceEquals(image.Source, preview.ResultImage), context + " displays the unmodified preview bitmap");
    }

    private static DrawingGroup Draw(FrameworkElement element, double side)
    {
        element.Measure(new Size(side, side));
        element.Arrange(new Rect(0, 0, side, side));
        element.UpdateLayout();
        return VisualTreeHelper.GetDrawing(element)!;
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.001;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
