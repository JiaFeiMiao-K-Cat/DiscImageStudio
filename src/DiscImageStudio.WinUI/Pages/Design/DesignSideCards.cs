using System;
using System.ComponentModel;
using DiscImageStudio.WinUI.Pages.Common;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace DiscImageStudio.WinUI.Pages.Design;

/// <summary>Design-page controls shared with the tone panel.</summary>
internal static class DesignSideCards
{
    internal static TextBlock PanelTitle(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14 };

    internal static TextBlock Hint(string text) => Ui.Label(text, "CaptionTextBlockStyle", Ui.Brush("TextFillColorSecondaryBrush"));

    internal static TextBlock FieldLabel(string text) => new() { Text = text, FontSize = 12, Margin = new Thickness(0, 0, 0, 4), Foreground = Ui.Brush("TextFillColorSecondaryBrush") };

    /// <summary>The WPF SegmentedControl: two exclusive options, the second one bound.</summary>
    internal static FrameworkElement Segmented(Binder bind, string first, string second, INotifyPropertyChanged source, string property, Func<bool> get, Action<bool> set)
        => Common.PageChrome.Segmented(bind, first, second, source, get, set, property);

    internal static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    internal static TonePanel Tone(DesignViewModel design, Binder bind) => new(design.Tone, bind);
}

/// <summary>Port of the WPF TonePanel: the composed picture's tone preview as a medallion and
/// the tone controls. In the rail it is one column with the disc tracking the card width;
/// once the page stacks the rail (module 520 px or wider) the preview sits left of the controls.</summary>
internal sealed class TonePanel : UserControl
{
    private const double WideBreakpoint = 520;
    private const double CompactDiscSize = 128;
    private const double WideDiscSize = 200;
    private const double PreviewCardChrome = 22;

    private readonly Grid _layout = new();
    private readonly Grid _previewHost = new() { Width = CompactDiscSize, Height = CompactDiscSize, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _previewCard;
    private readonly StackPanel _controls = new() { Margin = new Thickness(0, 14, 0, 0) };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };

    internal TonePanel(ToneViewModel tone, Binder bind)
    {
        DiscParametersState state = tone.State;
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });

        TextBlock title = DesignSideCards.PanelTitle(L.T("Xaml.Tone"));
        title.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetColumnSpan(title, 3);
        _layout.Children.Add(title);

        var empty = new Ellipse { Fill = Ui.Brush("SolidBackgroundFillColorBaseBrush") };
        TextBlock none = DesignSideCards.Hint(L.T("Xaml.NoPreview"));
        none.HorizontalAlignment = HorizontalAlignment.Center;
        none.VerticalAlignment = VerticalAlignment.Center;
        _previewHost.Children.Add(_preview);
        _previewHost.Children.Add(empty);
        _previewHost.Children.Add(none);
        _previewHost.Children.Add(new Ellipse { Stroke = Ui.Brush("DividerStrokeColorDefaultBrush"), StrokeThickness = 1, Margin = new Thickness(0.6), IsHitTestVisible = false });
        bind.On(tone, () =>
        {
            _preview.Source = tone.HasTonePreview ? WpfImageBridge.ToWinUI(tone.TonePreviewImage) : null;
            DesignSideCards.Show(_preview, tone.HasTonePreview);
            DesignSideCards.Show(empty, !tone.HasTonePreview);
            DesignSideCards.Show(none, !tone.HasTonePreview);
        }, nameof(ToneViewModel.TonePreviewImage), nameof(ToneViewModel.HasTonePreview));
        _previewCard = new Border
        {
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("SubtleFillColorSecondaryBrush"),
            BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"),
            Child = _previewHost,
        };
        Grid.SetRow(_previewCard, 1);
        _layout.Children.Add(_previewCard);

        var dither = SliderRow(bind, state, L.T("Xaml.Dithering"), 0, 1, 0.01,
            nameof(DiscParametersState.ToneDitherStrength), nameof(DiscParametersState.ToneDitherText),
            () => state.ToneDitherStrength, v => state.ToneDitherStrength = v, () => state.ToneDitherText, 0);
        _controls.Children.Add(dither);
        _controls.Children.Add(SliderRow(bind, state, L.T("Xaml.Brightness"), -64, 64, 1,
            nameof(DiscParametersState.ToneBrightness), nameof(DiscParametersState.ToneBrightnessText),
            () => state.ToneBrightness, v => state.ToneBrightness = v, () => state.ToneBrightnessText, 12));
        var levels = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        TextBlock levelsLabel = DesignSideCards.FieldLabel(L.T("Xaml.GrayLevels"));
        levels.Children.Add(levelsLabel);
        levels.Children.Add(DesignSideCards.Segmented(bind, L.T("Xaml.2Levels"), L.T("Xaml.4Levels"), state,
            nameof(DiscParametersState.IsFourLevelSelected), () => state.IsFourLevelSelected, v => state.IsFourLevelSelected = v));
        TextBlock levelsHint = DesignSideCards.Hint(L.T("Xaml.FourLevelsUseFourTonesToRevealFinerDetails"));
        levelsHint.Margin = new Thickness(0, 4, 0, 0);
        levels.Children.Add(levelsHint);
        bind.On(tone, () => DesignSideCards.Show(levels, tone.IsCd), nameof(tone.IsCd));
        _controls.Children.Add(levels);

        var srgb = new CheckBox { Content = L.T("Xaml.SRGBLinearizationGamma"), Margin = new Thickness(0, 12, 0, 0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(srgb, L.T("Xaml.SRGBLinearization"));
        bind.On(state, () => srgb.IsChecked = state.ToneSrgbLinearization, nameof(DiscParametersState.ToneSrgbLinearization));
        srgb.Click += (_, _) => state.ToneSrgbLinearization = srgb.IsChecked == true;
        _controls.Children.Add(srgb);
        TextBlock srgbHint = DesignSideCards.Hint(L.T("Xaml.MayImproveTheVisibilityOfTheDiscArtwork"));
        srgbHint.Margin = new Thickness(0, 4, 0, 0);
        _controls.Children.Add(srgbHint);

        var invert = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var invertBox = new CheckBox { Content = L.T("Xaml.Invert3T6TMapping") };
        bind.On(state, () => invertBox.IsChecked = state.BdInvertMapping, nameof(DiscParametersState.BdInvertMapping));
        invertBox.Click += (_, _) => state.BdInvertMapping = invertBox.IsChecked == true;
        invert.Children.Add(invertBox);
        TextBlock invertHint = DesignSideCards.Hint(L.T("Xaml.SwapDarkAndLightRegionsActualDiscContrastDepends"));
        invertHint.Margin = new Thickness(0, 4, 0, 0);
        invert.Children.Add(invertHint);
        bind.On(tone, () => DesignSideCards.Show(invert, tone.IsBluRay), nameof(ToneViewModel.IsBluRay));
        _controls.Children.Add(invert);

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var reset = new Button { Content = L.T("Xaml.ResetDefaults") };
        reset.Click += (_, _) => { if (tone.ResetToneCommand.CanExecute(null)) tone.ResetToneCommand.Execute(null); };
        var refresh = new Button { Content = L.T("Xaml.RefreshPreview") };
        refresh.Click += (_, _) => { if (tone.RefreshTonePreviewCommand.CanExecute(null)) tone.RefreshTonePreviewCommand.Execute(null); };
        void Commands()
        {
            reset.IsEnabled = tone.ResetToneCommand.CanExecute(null);
            refresh.IsEnabled = tone.RefreshTonePreviewCommand.CanExecute(null);
        }
        tone.ResetToneCommand.CanExecuteChanged += (_, _) => Commands();
        tone.RefreshTonePreviewCommand.CanExecuteChanged += (_, _) => Commands();
        Commands();
        reset.Margin = new Thickness(0, 0, 8, 6);
        actions.Children.Add(reset);
        actions.Children.Add(refresh);
        _controls.Children.Add(actions);
        Grid.SetRow(_controls, 2);
        _layout.Children.Add(_controls);

        Content = _layout;
        SizeChanged += (_, _) => UpdateResponsiveLayout();
    }

    private static StackPanel SliderRow(Binder bind, DiscParametersState state, string label, double min, double max, double step,
        string valueName, string textName, Func<double> get, Action<double> set, Func<string> text, double top)
    {
        var panel = new StackPanel { Margin = new Thickness(0, top, 0, 0) };
        var head = new Grid();
        TextBlock name = DesignSideCards.FieldLabel(label);
        name.Margin = new Thickness(0);
        head.Children.Add(name);
        var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, FontSize = 13 };
        head.Children.Add(value);
        panel.Children.Add(head);
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, IsThumbToolTipEnabled = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, label);
        bool pushing = false;
        bind.On(state, () => { pushing = true; slider.Value = get(); pushing = false; }, valueName);
        bind.On(state, () => value.Text = text(), textName);
        slider.ValueChanged += (_, e) => { if (!pushing && Math.Abs(e.NewValue - get()) > 1e-9) set(e.NewValue); };
        panel.Children.Add(slider);
        return panel;
    }

    private void UpdateResponsiveLayout()
    {
        if (ActualWidth <= 0) return;
        if (ActualWidth >= WideBreakpoint)
        {
            _layout.ColumnDefinitions[0].Width = new GridLength(240);
            _layout.ColumnDefinitions[1].Width = new GridLength(20);
            _layout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(_controls, 1);
            Grid.SetColumn(_controls, 2);
            _controls.Margin = new Thickness(0);
            _previewHost.Width = _previewHost.Height = WideDiscSize;
            return;
        }
        _layout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        _layout.ColumnDefinitions[1].Width = new GridLength(0);
        _layout.ColumnDefinitions[2].Width = new GridLength(0);
        Grid.SetRow(_controls, 2);
        Grid.SetColumn(_controls, 0);
        _controls.Margin = new Thickness(0, 14, 0, 0);
        double disc = Math.Floor(ActualWidth - PreviewCardChrome);
        _previewHost.Width = _previewHost.Height = Math.Max(CompactDiscSize, disc);
    }
}
