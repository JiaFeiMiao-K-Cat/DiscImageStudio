using System.Windows.Controls;
using DiscImageStudio.ViewModels;

namespace DiscImageStudio.Views;

public partial class DvdDataReplacementView : UserControl
{
    public DvdDataReplacementView(DvdDataReplacementViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void ComparisonScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.OriginalSource) || (e.HorizontalChange == 0 && e.VerticalChange == 0))
            return;
        ScrollViewer? peer = ReferenceEquals(sender, BeforeScroll) ? AfterScroll : BeforeScroll;
        if (peer is null)
            return;
        if (peer.HorizontalOffset != e.HorizontalOffset)
            peer.ScrollToHorizontalOffset(e.HorizontalOffset);
        if (peer.VerticalOffset != e.VerticalOffset)
            peer.ScrollToVerticalOffset(e.VerticalOffset);
    }
}
