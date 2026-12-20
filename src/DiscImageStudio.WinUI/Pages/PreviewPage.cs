using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Pages.Common;
using DiscImageStudio.WinUI.Pages.Design;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>WinUI port of the WPF LivePreviewView on the same LivePreviewViewModel: the input
/// switch (design projection / output read-back) over the inspector card with its pinned
/// refresh footer on the left, the result monitor on the right.</summary>
internal sealed class PreviewPage : UserControl
{
    private const double SidePanelWidth = 224;
    private readonly Binder _bind = new();

    internal PreviewPage(LivePreviewViewModel vm)
    {
        PreviewInspectorViewModel inspector = vm.Inspector;
        var root = new Grid { Padding = PageChrome.PagePadding };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        Button next = PageChrome.CommandButton(L.T("Xaml.NextExport"), vm.NavigateCommand, Workspace.Export);
        Header = PageChrome.PageHeader(_bind, L.T("Xaml.Preview"), L.T("Xaml.DesignProjectionQuicklyMapsTheSourceImageUsingProject"),
            vm.NavigateCommand, () => Workspace.Preview, () => true, next,
            vm, () => vm.DiscFamilyLabel, nameof(LivePreviewViewModel.DiscFamilyLabel), nameof(LivePreviewViewModel.SelectedFamily));
        root.Children.Add(Header);

        var work = new Grid();
        work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidePanelWidth) });
        work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(work, 1);
        root.Children.Add(work);

        // Left: input switch over the inspector; the card takes the remaining height so its
        // footer stays pinned.
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        FrameworkElement mode = PageChrome.Segmented(_bind, L.T("Xaml.DesignProjection"), L.T("Xaml.OutputReadback"), vm,
            () => vm.IsReadbackPreview, v => vm.IsReadbackPreview = v,
            nameof(LivePreviewViewModel.IsReadbackPreview), nameof(LivePreviewViewModel.IsCalibrationPreview));
        mode.Margin = new Thickness(0, 0, 0, 16);
        left.Children.Add(mode);

        var panel = new StackPanel { Margin = new Thickness(18, 18, 18, 12) };
        panel.Children.Add(ProjectionInputs(vm, inspector));
        panel.Children.Add(ReadbackInputs(vm, inspector));
        var inspectorGrid = new Grid();
        inspectorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inspectorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inspectorGrid.Children.Add(new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Button refresh = PageChrome.CommandButton(L.T("Xaml.RefreshPreview"), vm.RefreshCommand);
        RefreshButton = refresh;
        refresh.HorizontalAlignment = HorizontalAlignment.Stretch;
        refresh.Margin = new Thickness(18, 0, 18, 0);
        Border footer = PageChrome.Band(refresh, top: true, new Thickness(0, 8, 0, 8));
        Grid.SetRow(footer, 1);
        inspectorGrid.Children.Add(footer);
        Border inspectorCard = PageChrome.Card(inspectorGrid, 0);
        Grid.SetRow(inspectorCard, 1);
        left.Children.Add(inspectorCard);
        work.Children.Add(left);

        Border monitor = Monitor(vm);
        Grid.SetColumn(monitor, 2);
        work.Children.Add(monitor);

        Content = root;
    }

    internal Grid Header { get; }

    internal Button RefreshButton { get; }

    internal Image ResultImage { get; private set; } = null!;

    private StackPanel ProjectionInputs(LivePreviewViewModel vm, PreviewInspectorViewModel inspector)
    {
        var panel = new StackPanel();
        _bind.On(vm, () => PageChrome.Show(panel, vm.IsCalibrationPreview), nameof(LivePreviewViewModel.IsCalibrationPreview));
        TextBlock title = PanelTitle(L.T("Xaml.SourceImage"));
        panel.Children.Add(title);
        Border chip = PageChrome.SourceChip(_bind, vm, () => string.Empty, "__none__", null);
        chip.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(chip);
        Border geometry = PageChrome.GeometrySummary(L.T("Xaml.ProjectParameters"), vm.EditGeometryCommand, out _, out _);
        geometry.Margin = new Thickness(0, 0, 0, 16);
        panel.Children.Add(geometry);

        // Expert rows: folded until someone is comparing.
        var advanced = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        Grid radii = PageChrome.Columns(12,
            Field(L.T("Xaml.InnerRadiusMm"), inspector, nameof(PreviewInspectorViewModel.MeasuredInnerRadius), () => inspector.MeasuredInnerRadius, v => inspector.MeasuredInnerRadius = v),
            Field(L.T("Xaml.OuterRadiusMm"), inspector, nameof(PreviewInspectorViewModel.MeasuredOuterRadius), () => inspector.MeasuredOuterRadius, v => inspector.MeasuredOuterRadius = v));
        radii.Margin = new Thickness(0, 0, 0, 12);
        advanced.Children.Add(radii);
        Grid pitch = PageChrome.Columns(10,
            Field(L.T("Xaml.LinearTerm"), inspector, nameof(PreviewInspectorViewModel.MeasuredPitchLinear), () => inspector.MeasuredPitchLinear, v => inspector.MeasuredPitchLinear = v),
            Field(L.T("Xaml.QuadraticTerm"), inspector, nameof(PreviewInspectorViewModel.MeasuredPitchQuadratic), () => inspector.MeasuredPitchQuadratic, v => inspector.MeasuredPitchQuadratic = v),
            Field(L.T("Xaml.CubicTerm"), inspector, nameof(PreviewInspectorViewModel.MeasuredPitchCubic), () => inspector.MeasuredPitchCubic, v => inspector.MeasuredPitchCubic = v));
        pitch.Margin = new Thickness(0, 0, 0, 12);
        advanced.Children.Add(pitch);
        TextBlock pitchSummary = PageChrome.Hint(string.Empty);
        pitchSummary.Margin = new Thickness(0, 0, 0, 12);
        _bind.On(inspector, () => pitchSummary.Text = inspector.MeasuredPitchSummary,
            nameof(PreviewInspectorViewModel.MeasuredPitchSummary), nameof(PreviewInspectorViewModel.MeasuredPitchLinear),
            nameof(PreviewInspectorViewModel.MeasuredPitchQuadratic), nameof(PreviewInspectorViewModel.MeasuredPitchCubic));
        advanced.Children.Add(pitchSummary);
        advanced.Children.Add(PanelTitle(L.T("Xaml.PreviewQuality")));
        StackPanel samples = Field(L.T("Xaml.SamplesPerSector"), inspector, nameof(PreviewInspectorViewModel.SamplesPerSector), () => inspector.SamplesPerSector, v => inspector.SamplesPerSector = v);
        _bind.On(inspector, () => PageChrome.Show(samples, inspector.HasSamplesPerSector), nameof(PreviewInspectorViewModel.HasSamplesPerSector));
        Grid quality = PageChrome.Columns(12,
            Field(L.T("Xaml.OutputSizePx"), inspector, nameof(PreviewInspectorViewModel.PreviewSize), () => inspector.PreviewSize, v => inspector.PreviewSize = v),
            samples);
        quality.Margin = new Thickness(0, 0, 0, 4);
        advanced.Children.Add(quality);
        TextBlock qualityHint = PageChrome.Hint(L.T("Xaml.LargerSizesShowMoreDetailButTakeLongerTo"));
        qualityHint.Margin = new Thickness(0, 0, 0, 8);
        advanced.Children.Add(qualityHint);
        var expander = PageChrome.AutoScroll(new Expander
        {
            Header = L.T("Xaml.MeasurementsAndQualityAdvanced"),
            Content = advanced,
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });
        panel.Children.Add(expander);
        var color = new StackPanel { Spacing = 8 };
        TextBlock hint = PageChrome.Hint(string.Empty);
        color.Children.Add(hint);
        color.Children.Add(ColorArtworkControls.Guide(() => vm.SelectedFamily));
        color.Children.Add(Field(L.T("Xaml.OutputSizePx"), inspector, nameof(PreviewInspectorViewModel.PreviewSize),
            () => inspector.PreviewSize, v => inspector.PreviewSize = v));
        panel.Children.Add(color);
        _bind.On(vm, () =>
        {
            PageChrome.Show(expander, vm.ShowProjectionAdvancedOptions);
            PageChrome.Show(color, vm.IsColorArtworkDesignPreview);
            if (vm.IsColorArtworkDesignPreview) hint.Text = vm.ColorArtworkDesignHint;
        }, nameof(vm.IsColorArtworkDesignPreview), nameof(vm.ColorArtworkDesignHint), nameof(vm.ShowProjectionAdvancedOptions));
        return panel;
    }

    private StackPanel ReadbackInputs(LivePreviewViewModel vm, PreviewInspectorViewModel inspector)
    {
        var panel = new StackPanel();
        _bind.On(vm, () => PageChrome.Show(panel, vm.IsReadbackPreview), nameof(LivePreviewViewModel.IsReadbackPreview), nameof(LivePreviewViewModel.IsCalibrationPreview));
        TextBlock title = PanelTitle(string.Empty);
        _bind.On(inspector, () => title.Text = inspector.ArtifactLabel, nameof(PreviewInspectorViewModel.ArtifactLabel));
        panel.Children.Add(title);
        StackPanel path = PageChrome.PathField(_bind, inspector, nameof(PreviewInspectorViewModel.ArtifactPath),
            () => inspector.ArtifactPath, v => inspector.ArtifactPath = v, () => string.Empty, () => inspector.ArtifactHint,
            L.T("Xaml.Browse"), () => { if (inspector.BrowseArtifactCommand.CanExecute(null)) inspector.BrowseArtifactCommand.Execute(null); },
            nameof(PreviewInspectorViewModel.ArtifactHint));
        path.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(path);
        panel.Children.Add(PageChrome.GeometrySummary(L.T("Xaml.ProjectParameters"), vm.EditGeometryCommand, out _, out _));
        // External tracks carry no interleave metadata, so the read-back asks here.
        DiscParametersState state = inspector.State;
        StackPanel deinterleave = PageChrome.InterleaveToggle(_bind, state, nameof(DiscParametersState.CdInterleave),
            () => state.CdInterleave, v => state.CdInterleave = v,
            label: L.T("Xaml.Deinterleave"), hint: L.T("Xaml.EnableThisIfTheAudioTrackWasGeneratedWith"));
        deinterleave.Margin = new Thickness(0, 12, 0, 0);
        _bind.On(inspector, () => PageChrome.Show(deinterleave, inspector.IsCdAudioArtifact),
            nameof(PreviewInspectorViewModel.IsCdAudioArtifact), nameof(PreviewInspectorViewModel.ArtifactPath));
        panel.Children.Add(deinterleave);
        return panel;
    }

    /// <summary>The result monitor: title, artifact path and the export action in the header,
    /// the image (or the empty state with its jump) in the body, legends and status below.</summary>
    private Border Monitor(LivePreviewViewModel vm)
    {
        var download = new Button
        {
            Content = Ui.Icon(PackIconLucideKind.Download, 16, Ui.Brush("TextFillColorPrimaryBrush")),
            Padding = new Thickness(6),
            MinWidth = 0,
            MinHeight = 0,
            Background = PageChrome.Transparent,
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(download, L.T("Xaml.ExportPreview"));
        ToolTipService.SetToolTip(download, L.T("Xaml.ExportTheCurrentPreviewToTheInputSourceFolder"));
        download.Click += (_, _) => { if (vm.DownloadPreviewCommand.CanExecute(null)) vm.DownloadPreviewCommand.Execute(null); };
        download.IsEnabled = vm.DownloadPreviewCommand.CanExecute(null);
        vm.DownloadPreviewCommand.CanExecuteChanged += (_, _) => download.IsEnabled = vm.DownloadPreviewCommand.CanExecute(null);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var image = new Image { Margin = new Thickness(18), Stretch = Stretch.Uniform };
        ResultImage = image;
        body.Children.Add(image);
        StackPanel empty = PageChrome.EmptyState(PackIconLucideKind.Disc, out _, out TextBlock description, out Button action);
        action.Click += (_, _) => { if (vm.EmptyStateActionWorkspace is { } target) vm.NavigateCommand.Execute(target); };
        body.Children.Add(empty);
        _bind.On(vm, () =>
        {
            image.Source = vm.HasResultImage ? WpfImageBridge.ToWinUI(vm.ResultImage) : null;
            PageChrome.Show(image, vm.HasResultImage);
            PageChrome.Show(empty, !vm.HasResultImage);
        }, nameof(LivePreviewViewModel.ResultImage), nameof(LivePreviewViewModel.HasResultImage));
        _bind.On(vm, () =>
        {
            description.Text = vm.ResultPreviewPlaceholderText;
            PageChrome.Show(description, !string.IsNullOrWhiteSpace(description.Text));
            action.Content = vm.EmptyStateActionLabel;
            PageChrome.Show(action, vm.EmptyStateActionWorkspace is not null && !string.IsNullOrWhiteSpace(vm.EmptyStateActionLabel));
        }, nameof(LivePreviewViewModel.ResultPreviewPlaceholderText), nameof(LivePreviewViewModel.EmptyStateActionLabel),
            nameof(LivePreviewViewModel.EmptyStateActionWorkspace));

        var legends = new StackPanel { Orientation = Orientation.Horizontal };
        StackPanel fileLegend = LegendRow((0xFF3385FF, L.T("Xaml.FileAreaIncludingFilesystem")));
        _bind.On(vm, () => PageChrome.Show(fileLegend, vm.HasFileRegionOverlay), nameof(LivePreviewViewModel.HasFileRegionOverlay));
        legends.Children.Add(fileLegend);
        Grid.SetRow(legends, 1);
        body.Children.Add(legends);

        Border card = PageChrome.MonitorCard(out TextBlock title, out TextBlock subtitle, out TextBlock status, out Border statusBand, body, download);
        _bind.On(vm, () =>
        {
            title.Text = vm.ResultPreviewTitle;
            subtitle.Text = vm.ResultPreviewPath;
            PageChrome.Show(subtitle, !string.IsNullOrWhiteSpace(vm.ResultPreviewPath));
            ToolTipService.SetToolTip(subtitle, string.IsNullOrWhiteSpace(vm.ResultPreviewPath) ? null : vm.ResultPreviewPath);
            status.Text = vm.StatusText;
            PageChrome.Show(statusBand, !string.IsNullOrWhiteSpace(vm.StatusText));
        }, nameof(LivePreviewViewModel.ResultPreviewTitle), nameof(LivePreviewViewModel.ResultPreviewPath), nameof(LivePreviewViewModel.StatusText));
        return card;
    }

    private static StackPanel LegendRow(params (uint Color, string Text)[] entries)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 18, 14) };
        for (int i = 0; i < entries.Length; i++)
        {
            (uint c, string text) = entries[i];
            row.Children.Add(new Rectangle
            {
                Width = 12,
                Height = 12,
                RadiusX = 2,
                RadiusY = 2,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c)),
            });
            row.Children.Add(new TextBlock
            {
                Text = text,
                Margin = new Thickness(0, 0, i < entries.Length - 1 ? 12 : 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Ui.Brush("TextFillColorSecondaryBrush"),
            });
        }
        return row;
    }

    private static TextBlock PanelTitle(string text) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(0, 0, 0, 10),
    };

    private StackPanel Field(string label, System.ComponentModel.INotifyPropertyChanged source, string property, System.Func<string> get, System.Action<string> set)
        => PageChrome.LabeledBox(_bind, label, source, property, get, set);
}
