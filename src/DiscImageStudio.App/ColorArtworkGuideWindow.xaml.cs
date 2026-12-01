using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DiscImageStudio.BluRay;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.Localization;

namespace DiscImageStudio;

public partial class ColorArtworkGuideWindow : Window
{
    private const double ExampleHeightCm = 30;
    private readonly double _offsetCm;

    internal ColorArtworkGuideWindow(OpticalDiscFamily family)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowCorners.Apply(this);

        var (medium, degrees) = family switch
        {
            OpticalDiscFamily.CompactDisc => ("CD", CdRgbkStreamingGenerator.ReferenceIncidenceDegrees),
            OpticalDiscFamily.Dvd => ("DVD", DvdRgbkStreamingGenerator.ReferenceIncidenceDegrees),
            OpticalDiscFamily.BluRay => ("BD", BluRayDiffractionArtwork.ReferenceIncidenceDegrees),
            _ => throw new ArgumentOutOfRangeException(nameof(family)),
        };
        double angle = degrees * Math.PI / 180;
        _offsetCm = ExampleHeightCm * Math.Tan(angle);
        AngleText.Text = degrees.ToString("0.#", CultureInfo.CurrentCulture) + "°";
        MediaTitle.Text = $"{medium} · {AngleText.Text}";
        SetSideDiagram(angle);
        UpdateExample();
        L.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => L.LanguageChanged -= OnLanguageChanged;
    }

    private void SetSideDiagram(double angle)
    {
        const double targetX = 129;
        const double targetY = 165;
        const double lampY = 49;
        const double radius = 52;
        double lampX = targetX + (targetY - lampY) * Math.Tan(angle);
        LampRay.X1 = lampX;
        LampRay.Y1 = lampY;
        Canvas.SetLeft(SideLamp, lampX - SideLamp.Width / 2);
        Canvas.SetTop(SideLamp, lampY - SideLamp.Height / 2);
        var arcEnd = new Point(targetX + radius * Math.Sin(angle), targetY - radius * Math.Cos(angle));
        Canvas.SetLeft(AngleText, arcEnd.X + 8);
        Canvas.SetTop(AngleText, arcEnd.Y - 9);
        var arc = new PathFigure { StartPoint = new(targetX, targetY - radius) };
        arc.Segments.Add(new ArcSegment(arcEnd, new(radius, radius), 0, false, SweepDirection.Clockwise, true));
        AngleArc.Data = new PathGeometry([arc]);
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => UpdateExample();

    private void UpdateExample() => ExampleText.Text = L.Format("ColorArtwork.Guide.Example", ExampleHeightCm, _offsetCm);
}
