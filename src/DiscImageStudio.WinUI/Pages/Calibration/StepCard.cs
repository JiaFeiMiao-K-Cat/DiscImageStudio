using System;
using DiscImageStudio.Controls;
using DiscImageStudio.Localization;
using DiscImageStudio.WinUI.Pages.Common;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI.Pages.Calibration;

/// <summary>The WPF StepCard: a numbered step with a state chip beside the title and a
/// collapsible body. The owning view model expands the active step and collapses the others;
/// the user can still toggle any step. The body scrolls when the card is height-constrained
/// (the calibration accordion stretches the expanded card).</summary>
internal sealed class StepCard : UserControl
{
    private readonly Border _dot = new() { Width = 20, Height = 20, CornerRadius = new CornerRadius(10) };
    private readonly TextBlock _number = new()
    {
        FontSize = 11,
        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly FrameworkElement _check;
    private readonly TextBlock _title;
    private readonly TextBlock _chip = new() { FontSize = 11 };
    private readonly FrameworkElement _chevron;
    private readonly ScrollViewer _body;
    private StepCardState _state;
    private bool _expanded;

    internal StepCard(int number, UIElement body)
    {
        _number.Text = number.ToString(System.Globalization.CultureInfo.CurrentCulture);
        _check = Ui.Icon(PackIconLucideKind.Check, 12, Ui.Brush("SystemFillColorSuccessBrush"));
        _check.HorizontalAlignment = HorizontalAlignment.Center;
        _check.VerticalAlignment = VerticalAlignment.Center;
        var dotHost = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        dotHost.Children.Add(_dot);
        dotHost.Children.Add(_number);
        dotHost.Children.Add(_check);

        _title = PageChrome.CardTitle(string.Empty);
        _title.FontSize = 14;
        _title.Margin = new Thickness(10, 0, 0, 0);
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(_title, 1);

        var chip = new Border
        {
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Ui.Brush("ControlFillColorTertiaryBrush"),
            Child = _chip,
        };
        Grid.SetColumn(chip, 2);

        _chevron = Ui.Icon(PackIconLucideKind.ChevronDown, 16, Ui.Brush("TextFillColorSecondaryBrush"));
        _chevron.Margin = new Thickness(10, 0, 0, 0);
        _chevron.VerticalAlignment = VerticalAlignment.Center;
        _chevron.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
        Grid.SetColumn(_chevron, 3);

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(dotHost);
        headerGrid.Children.Add(_title);
        headerGrid.Children.Add(chip);
        headerGrid.Children.Add(_chevron);

        Header = new Button
        {
            Content = headerGrid,
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            Background = PageChrome.Transparent,
        };
        Header.Resources["ButtonBackground"] = PageChrome.Transparent;
        Header.Resources["ButtonBorderBrush"] = PageChrome.Transparent;
        Header.Resources["ButtonBorderBrushPointerOver"] = PageChrome.Transparent;
        Header.Resources["ButtonBorderBrushPressed"] = PageChrome.Transparent;
        Header.Click += (_, _) =>
        {
            IsExpanded = !IsExpanded;
            ExpandedChanged?.Invoke(IsExpanded);
        };

        _body = new ScrollViewer
        {
            Content = new Border { Margin = new Thickness(14, 0, 14, 14), Child = body },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(Header);
        Grid.SetRow(_body, 1);
        layout.Children.Add(_body);
        Content = PageChrome.Card(layout, 0);
        IsTabStop = false;
        Paint();
    }

    internal Button Header { get; }

    /// <summary>Raised when the user toggles the header (the view model mirrors it).</summary>
    internal event Action<bool>? ExpandedChanged;

    internal string Title
    {
        get => _title.Text;
        set
        {
            _title.Text = value;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Header, value);
        }
    }

    internal StepCardState State
    {
        get => _state;
        set { _state = value; Paint(); }
    }

    internal bool IsExpanded
    {
        get => _expanded;
        set
        {
            _expanded = value;
            PageChrome.Show(_body, value);
            _chevron.RenderTransform = value ? new RotateTransform { Angle = 180 } : null;
            if (_chevron is Microsoft.UI.Xaml.Shapes.Path path)
                path.Fill = Ui.Brush(value ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        }
    }

    private void Paint()
    {
        bool done = _state == StepCardState.Done, active = _state == StepCardState.Active;
        _dot.Background = Ui.Brush(done ? "SystemFillColorSuccessBackgroundBrush" : active ? "AccentFillColorDefaultBrush" : "ControlFillColorSecondaryBrush");
        _number.Foreground = Ui.Brush(active ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        PageChrome.Show(_number, !done);
        PageChrome.Show(_check, done);
        _chip.Text = L.T(done ? "Xaml.Complete" : active ? "Xaml.InProgress" : "Xaml.NotStarted");
        _chip.Foreground = Ui.Brush(done ? "SystemFillColorSuccessBrush" : active ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
    }
}
