using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace DiscImageStudio.WinUI.Pages.Common;

/// <summary>The WPF WrapPanel (horizontal): children flow left to right and wrap onto a new
/// line when the row is full. Collapsed children take no room.</summary>
internal sealed class WrapPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double lineWidth = 0, lineHeight = 0, width = 0, height = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(available.Width, double.PositiveInfinity));
            Size size = child.DesiredSize;
            if (size.Width <= 0 && size.Height <= 0) continue;
            if (lineWidth > 0 && lineWidth + size.Width > available.Width)
            {
                width = Math.Max(width, lineWidth);
                height += lineHeight;
                lineWidth = lineHeight = 0;
            }
            lineWidth += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
        }
        return new Size(Math.Max(width, lineWidth), height + lineHeight);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0, y = 0, lineHeight = 0;
        foreach (UIElement child in Children)
        {
            Size size = child.DesiredSize;
            if (size.Width <= 0 && size.Height <= 0)
            {
                child.Arrange(new Rect(0, 0, 0, 0));
                continue;
            }
            if (x > 0 && x + size.Width > final.Width)
            {
                x = 0;
                y += lineHeight;
                lineHeight = 0;
            }
            child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
        }
        return final;
    }
}
