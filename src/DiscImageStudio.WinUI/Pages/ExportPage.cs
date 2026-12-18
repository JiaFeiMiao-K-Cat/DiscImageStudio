using DiscImageStudio.Core;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Pages.Common;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>WinUI port of the WPF ExportView on the same ExportViewModel: the source
/// composite and the output file card with the
/// family's options and the generate button. Progress is reported by the window's job dock.</summary>
internal sealed class ExportPage : UserControl
{
    private readonly Binder _bind = new();

    internal ExportPage(ExportViewModel vm)
    {
        DiscParametersState state = vm.State;
        var page = new StackPanel { Margin = PageChrome.PagePadding };

        Button next = PageChrome.CommandButton(L.T("Xaml.NextBurn"), vm.NavigateCommand, Workspace.Burn);
        Header = PageChrome.PageHeader(_bind, L.T("Xaml.Export"), L.T("Xaml.ExportTheDesignCompositeAsABurnableImageAdjust"),
            vm.NavigateCommand, () => Workspace.Export, () => true, next,
            vm, () => vm.FamilyLabel, nameof(ExportViewModel.FamilyLabel));
        page.Children.Add(Header);

        // Source: the composite the design page renders.
        var source = new StackPanel();
        Button settings = PageChrome.CommandButton(L.T("Xaml.ProjectSettings"), vm.OpenProjectSettingsCommand);
        ToolTipService.SetToolTip(settings, L.T("Xaml.EditGeometryRadiiSectorsAndTrackPitchInProject"));
        source.Children.Add(PageChrome.SourceChip(_bind, vm, () => vm.SourceSummary, nameof(ExportViewModel.SourceSummary), settings));
        Button importInDesign = PageChrome.CommandButton(L.T("Xaml.ImportImagesInDesign"), vm.NavigateCommand, Workspace.Design);
        importInDesign.HorizontalAlignment = HorizontalAlignment.Left;
        importInDesign.Margin = new Thickness(0, 12, 0, 0);
        _bind.On(vm, () => PageChrome.Show(importInDesign, !vm.HasLayers), nameof(ExportViewModel.HasLayers));
        source.Children.Add(importInDesign);
        page.Children.Add(PageChrome.Section(L.T("Xaml.SourceImage"), PackIconLucideKind.Image, source));

        // Output file.
        var output = new StackPanel();
        output.Children.Add(CdOutput(vm, state));
        output.Children.Add(DvdOutput(vm, state));
        output.Children.Add(BluRayOutput(vm, state));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        Button generate = PageChrome.CommandButton(string.Empty, vm.GenerateCommand, style: "AccentButtonStyle");
        _bind.On(vm, () => generate.Content = vm.GenerateButtonText, nameof(ExportViewModel.GenerateButtonText));
        actions.Children.Add(generate);
        TextBlock safe = PageChrome.Hint(L.T("Xaml.WritingAFileDoesNotModifyTheDisc"));
        safe.VerticalAlignment = VerticalAlignment.Center;
        safe.Margin = new Thickness(10, 0, 0, 0);
        actions.Children.Add(safe);
        output.Children.Add(actions);
        var imageCard = PageChrome.Section(L.T("Xaml.OutputFile"), PackIconLucideKind.Folder, output, bottom: 0);
        page.Children.Add(imageCard);

        Content = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    internal Grid Header { get; }

    private StackPanel CdOutput(ExportViewModel vm, DiscParametersState state)
    {
        var panel = new StackPanel();
        _bind.On(vm, () => PageChrome.Show(panel, vm.IsCd), nameof(ExportViewModel.IsCd));
        panel.Children.Add(ColorArtworkControls.Mode(_bind, state, OpticalDiscFamily.CompactDisc, vm,
            () => vm.ShowCdRgbkMode, () => vm.CanEditCdRgbkMode, () => vm.ShowCdRgbkHint,
            () => vm.CdRgbkHint,
            nameof(ExportViewModel.ShowCdRgbkMode),
            nameof(ExportViewModel.CanEditCdRgbkMode),
            nameof(ExportViewModel.ShowCdRgbkHint),
            nameof(ExportViewModel.CdRgbkHint),
            nameof(ExportViewModel.IsCdRgbk)));
        panel.Children.Add(PageChrome.PathField(_bind, state, nameof(DiscParametersState.CdOutputPath),
            () => state.CdOutputPath, v => state.CdOutputPath = v, () => vm.CdOutputLabel, () => vm.CdOutputHint,
            L.T("Xaml.Select"), () => Browse(vm),
            nameof(DiscParametersState.CdOutputLabel), nameof(DiscParametersState.CdOutputHint), nameof(DiscParametersState.CdUseRgbk)));

        var volume = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        volume.Children.Add(PageChrome.FieldLabel(L.T("Xaml.VolumeLabel")));
        volume.Children.Add(_bind.TwoWay(new TextBox { MaxLength = 16 }, state, nameof(DiscParametersState.CdVolumeLabel), () => state.CdVolumeLabel, v => state.CdVolumeLabel = v));
        volume.Children.Add(SmallHint(L.T("Xaml.VolumeLabelHint")));
        _bind.On(vm, () => PageChrome.Show(volume, vm.ShowCdVolumeLabel), nameof(vm.ShowCdVolumeLabel));
        panel.Children.Add(volume);

        var audio = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        audio.Children.Add(PageChrome.FieldLabel(L.T("Xaml.CDDAEncoding"), 2));
        audio.Children.Add(PageChrome.InterleaveToggle(_bind, state, nameof(DiscParametersState.CdInterleave),
            () => state.CdInterleave, v => state.CdInterleave = v,
            hint: L.T("Xaml.ApplyCDDADelayInterleavingWhenGeneratingAudioTracks"),
            automationName: L.T("Xaml.EnableCDDADelayInterleaving")));
        CheckBox cue = PageChrome.Check(_bind, L.T("Xaml.AlsoExportACUEFile"), state, nameof(DiscParametersState.CdWriteCue), () => state.CdWriteCue, v => state.CdWriteCue = v);
        cue.Margin = new Thickness(0, 12, 0, 0);
        _bind.On(vm, () => PageChrome.Show(cue, vm.ShowCdCue), nameof(vm.ShowCdCue));
        _bind.On(vm, () => PageChrome.Show(audio, vm.ShowCdAudioEncoding), nameof(vm.ShowCdAudioEncoding));
        panel.Children.Add(audio);
        panel.Children.Add(cue);
        return panel;
    }

    private StackPanel DvdOutput(ExportViewModel vm, DiscParametersState state)
    {
        var panel = new StackPanel();
        _bind.On(vm, () => PageChrome.Show(panel, vm.IsDvd), nameof(ExportViewModel.IsDvd));
        panel.Children.Add(ColorArtworkControls.Mode(_bind, state, OpticalDiscFamily.Dvd, vm,
            () => vm.IsDvd, () => vm.CanEditDvdRgbkMode, () => vm.ShowDvdRgbkHint,
            () => vm.DvdRgbkHint,
            nameof(ExportViewModel.IsDvd),
            nameof(ExportViewModel.CanEditDvdRgbkMode),
            nameof(ExportViewModel.ShowDvdRgbkHint),
            nameof(ExportViewModel.DvdRgbkHint),
            nameof(ExportViewModel.IsDvdRgbk)));
        panel.Children.Add(PageChrome.PathField(_bind, state, nameof(DiscParametersState.DvdOutputPath),
            () => state.DvdOutputPath, v => state.DvdOutputPath = v, () => vm.DvdOutputLabel, null,
            L.T("Xaml.Select"), () => Browse(vm), nameof(state.DvdUseRgbk), nameof(state.DvdDataDirectory)));
        var standard = new StackPanel();
        _bind.On(vm, () => PageChrome.Show(standard, !vm.IsDvdRgbk), nameof(vm.IsDvdRgbk));
        TextBlock label = PageChrome.FieldLabel(L.T("Xaml.VolumeLabel"));
        label.Margin = new Thickness(0, 14, 0, 6);
        standard.Children.Add(label);
        standard.Children.Add(_bind.TwoWay(new TextBox { MaxLength = 16 }, state, nameof(DiscParametersState.DvdVolumeLabel), () => state.DvdVolumeLabel, v => state.DvdVolumeLabel = v));
        standard.Children.Add(SmallHint(L.T("Xaml.VolumeLabelHint")));
        StackPanel compatibility = PageChrome.DvdReadCompatibility(_bind, state,
            () => state.DvdReadCompatibility, v => state.DvdReadCompatibility = v,
            () => state.DvdReadCompatibilityMode, v => state.DvdReadCompatibilityMode = v, () => true,
            nameof(DiscParametersState.DvdReadCompatibility), nameof(DiscParametersState.DvdReadCompatibilityMode));
        compatibility.Margin = new Thickness(0, 14, 0, 0);
        standard.Children.Add(compatibility);
        panel.Children.Add(standard);
        return panel;
    }

    private StackPanel BluRayOutput(ExportViewModel vm, DiscParametersState state)
    {
        var panel = new StackPanel();
        _bind.On(vm, () => PageChrome.Show(panel, vm.IsBluRay), nameof(ExportViewModel.IsBluRay));
        panel.Children.Add(ColorArtworkControls.Mode(_bind, state, OpticalDiscFamily.BluRay, vm,
            () => vm.IsBluRay, () => vm.CanEditBluRayDiffraction, () => vm.IsBluRayDiffraction,
            () => L.T("ColorArtwork.BdViewingHint"),
            nameof(ExportViewModel.IsBluRay),
            nameof(ExportViewModel.CanEditBluRayDiffraction),
            nameof(ExportViewModel.IsBluRayDiffraction)));
        panel.Children.Add(PageChrome.PathField(_bind, state, nameof(DiscParametersState.BdOutputPath),
            () => state.BdOutputPath, v => state.BdOutputPath = v, () => L.T("Xaml.OutputISO"), null,
            L.T("Xaml.Select"), () => Browse(vm)));
        TextBlock label = PageChrome.FieldLabel(L.T("Xaml.VolumeLabel"));
        label.Margin = new Thickness(0, 14, 0, 6);
        panel.Children.Add(label);
        panel.Children.Add(_bind.TwoWay(new TextBox { MaxLength = 32 }, state, nameof(DiscParametersState.BdVolumeLabel), () => state.BdVolumeLabel, v => state.BdVolumeLabel = v));
        return panel;
    }

    private static void Browse(ExportViewModel vm)
    {
        if (vm.BrowseOutputCommand.CanExecute(null)) vm.BrowseOutputCommand.Execute(null);
    }

    private static TextBlock SmallHint(string text)
    {
        TextBlock hint = PageChrome.Hint(text);
        hint.Margin = new Thickness(0, 4, 0, 0);
        return hint;
    }
}
