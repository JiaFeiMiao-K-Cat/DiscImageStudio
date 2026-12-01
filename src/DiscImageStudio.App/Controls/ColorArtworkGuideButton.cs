using System.Windows;
using System.Windows.Controls;
using DiscImageStudio.Core;

namespace DiscImageStudio.Controls;

public sealed class ColorArtworkGuideButton : Button
{
    public OpticalDiscFamily Family { get; set; }

    protected override void OnClick()
    {
        base.OnClick();
        Window? owner = Window.GetWindow(this);
        new ColorArtworkGuideWindow(Family)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        }.ShowDialog();
    }
}
