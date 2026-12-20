using System;
using System.ComponentModel;
using DiscImageStudio.BluRay;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace DiscImageStudio.WinUI.Pages.Common;

internal static class ColorArtworkControls
{
    internal static StackPanel Mode(Binder bind, DiscParametersState state, OpticalDiscFamily family,
        INotifyPropertyChanged vm, Func<bool> visible, Func<bool> editable, Func<bool> showHint,
        Func<string> hint, params string[] properties)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12), Spacing = 4 };
        string label = L.T("ColorArtwork.Mode");
        CheckBox mode = family switch
        {
            OpticalDiscFamily.CompactDisc => PageChrome.Check(bind, label, state, nameof(state.CdUseRgbk),
                () => state.CdUseRgbk, value => state.CdUseRgbk = value),
            OpticalDiscFamily.Dvd => PageChrome.Check(bind, label, state, nameof(state.DvdUseRgbk),
                () => state.DvdUseRgbk, value => state.DvdUseRgbk = value),
            _ => PageChrome.Check(bind, label, state, nameof(state.BdUseDiffraction),
                () => state.BdUseDiffraction, value => state.BdUseDiffraction = value),
        };
        var text = PageChrome.Hint(string.Empty);
        var guide = Guide(() => family);
        panel.Children.Add(mode);
        panel.Children.Add(text);
        panel.Children.Add(guide);
        void Refresh()
        {
            PageChrome.Show(panel, visible());
            mode.IsEnabled = editable();
            PageChrome.Show(text, showHint());
            text.Text = hint() + (family == OpticalDiscFamily.CompactDisc && state.CdUseRgbk
                ? "\n" + L.T("ColorArtwork.CdInterleaveHint") : string.Empty);
            PageChrome.Show(guide, mode.IsChecked == true);
        }
        bind.On(vm, Refresh, properties);
        bind.On(state, Refresh, nameof(state.CdUseRgbk), nameof(state.DvdUseRgbk), nameof(state.BdUseDiffraction));
        return panel;
    }

    internal static Button Guide(Func<OpticalDiscFamily> family)
    {
        var button = new Button { Content = new TextBlock { Text = L.T("ColorArtwork.Guide.Open"),
            TextWrapping = TextWrapping.Wrap }, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => new Flyout { Content = Illustration(family()) }.ShowAt(button);
        return button;
    }

    internal static StackPanel Illustration(OpticalDiscFamily family)
    {
        var (medium, angle) = family switch
        {
            OpticalDiscFamily.CompactDisc => ("CD", CdRgbkStreamingGenerator.ReferenceIncidenceDegrees),
            OpticalDiscFamily.Dvd => ("DVD", DvdRgbkStreamingGenerator.ReferenceIncidenceDegrees),
            _ => ("BD", BluRayDiffractionArtwork.ReferenceIncidenceDegrees),
        };
        double slope = Math.Tan(angle * Math.PI / 180);
        var body = new StackPanel { Width = 286, Spacing = 8 };
        body.Children.Add(PageChrome.FieldLabel($"{L.T("ColorArtwork.Guide.Title")} · {medium} · {angle:0.#}°"));
        var side = new Canvas { Width = 272, Height = 108 };
        Brush ink = Ui.Brush("TextFillColorPrimaryBrush");
        var light = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 226, 153, 28));
        static void Segment(Canvas canvas, double x, double y, double u, double v, Brush brush, bool dashed = false)
        {
            var line = new Line { X1 = x, Y1 = y, X2 = u, Y2 = v, Stroke = brush, StrokeThickness = 2 };
            if (dashed) line.StrokeDashArray = new DoubleCollection { 3, 3 };
            canvas.Children.Add(line);
        }
        static void Dot(Canvas canvas, double x, double y, Brush brush, double radius)
        {
            var dot = new Ellipse { Width = 2 * radius, Height = 2 * radius, Fill = brush };
            Canvas.SetLeft(dot, x - radius);
            Canvas.SetTop(dot, y - radius);
            canvas.Children.Add(dot);
        }
        double lamp = 104 + 80 * slope;
        Segment(side, 12, 94, 260, 94, ink);
        Segment(side, 104, 14, 104, 94, ink, true);
        Segment(side, 104, 94, lamp, 14, light);
        Dot(side, lamp, 14, light, 7);
        Dot(side, 104, 94, ink, 4);
        var degrees = PageChrome.Hint($"{angle:0.#}°");
        Canvas.SetLeft(degrees, 62);
        Canvas.SetTop(degrees, 36);
        side.Children.Add(degrees);
        body.Children.Add(PageChrome.FieldLabel(L.T("ColorArtwork.Guide.Side")));
        body.Children.Add(side);
        body.Children.Add(PageChrome.Hint(L.T("ColorArtwork.Guide.SideHint")));
        body.Children.Add(PageChrome.Hint(L.Format("ColorArtwork.Guide.Example", 30d, 30 * slope)));
        body.Children.Add(PageChrome.FieldLabel(L.T("ColorArtwork.Guide.Top")));
        var top = new Canvas { Width = 272, Height = 108 };
        foreach (double radius in new[] { 48d, 38d, 8d })
        {
            var track = new Ellipse { Width = radius * 2, Height = radius * 2, Stroke = ink, StrokeThickness = 1 };
            Canvas.SetLeft(track, 104 - radius);
            Canvas.SetTop(track, 54 - radius);
            top.Children.Add(track);
        }
        Segment(top, 24, 16, 240, 16, light, true);
        Dot(top, 104, 16, ink, 4);
        Dot(top, 236, 16, light, 7);
        body.Children.Add(top);
        body.Children.Add(PageChrome.Hint(L.T("ColorArtwork.Guide.TopHint")));
        return body;
    }
}
