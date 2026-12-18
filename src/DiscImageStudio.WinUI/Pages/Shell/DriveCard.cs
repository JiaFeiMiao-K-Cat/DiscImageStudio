using System;
using System.Collections.Generic;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Motion;
using DiscImageStudio.WinUI.Pages.Common;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace DiscImageStudio.WinUI.Pages.Shell;

/// <summary>WinUI port of the WPF OpticalDiscVisual: silver body, label-area rings, a diagonal
/// sheen and a genuinely transparent centre hole, drawn as vector shapes. The overlays that the
/// WPF control clipped to the disc are filled into the disc's ring geometry instead, which maps
/// their brushes onto the same full-disc bounds.</summary>
internal sealed class OpticalDiscVisual : Grid
{
    internal OpticalDiscVisual(double size)
    {
        Width = size;
        Height = size;
        IsHitTestVisible = false;
        double radius = size / 2 - 0.5;
        var center = new Point(size / 2, size / 2);
        Children.Add(Ring(center, radius, radius * 0.115, Radial(new Point(0.5, 0.48), new Point(0.42, 0.36), 0.62,
            (0xF4F5F7, 0xFF, 0), (0xE8EAEE, 0xFF, 0.18), (0xD8DBE0, 0xFF, 0.42), (0xC6CAD0, 0xFF, 0.66),
            (0xB8BCC3, 0xFF, 0.82), (0xD0D3D9, 0xFF, 0.91), (0x9CA1A9, 0xFF, 0.965), (0x7E838B, 0xFF, 1)),
            Solid(0x66, 0x000000), 1));
        Children.Add(Ring(center, radius, radius * 0.115, Linear(new Point(0.1, 0.05), new Point(0.95, 1), (0x000000, 0, 0.45), (0x101216, 0x18, 1))));
        Children.Add(Ring(center, radius, radius * 0.115, Radial(new Point(0.5, 0.5), new Point(0.5, 0.5), 0.5,
            (0xFFFFFF, 0, 0.93), (0xFFFFFF, 0x1E, 0.972), (0xFFFFFF, 0x34, 0.988), (0xFFFFFF, 0x12, 1))));
        Children.Add(Ring(center, radius, radius * 0.115, Linear(new Point(0, 0), new Point(1, 1),
            (0xFFFFFF, 0, 0), (0xFFFFFF, 0, 0.30), (0xFFFFFF, 0x24, 0.41), (0xEAF7FF, 0x5C, 0.47), (0xFFFFFF, 0x7A, 0.53),
            (0xFFE2F4, 0x4D, 0.60), (0xFFFFFF, 0x22, 0.68), (0xFFFFFF, 0, 0.80), (0xFFFFFF, 0, 1))));
        Children.Add(Ring(center, radius, radius * 0.115, Linear(new Point(0, 0), new Point(1, 1),
            (0xFFFFFF, 0, 0.30), (0xFFFFFF, 0x18, 0.345), (0xFFFFFF, 0x4A, 0.372), (0xFFFFFF, 0x18, 0.398), (0xFFFFFF, 0, 0.44))));
        Children.Add(Ring(center, radius, radius * 0.115, Linear(new Point(1, 0), new Point(0, 1),
            (0xFFFFFF, 0, 0), (0xFFFFFF, 0, 0.56), (0xFFFFFF, 0x14, 0.72), (0xFFFFFF, 0, 0.88), (0xFFFFFF, 0, 1))));
        // Diffraction band between the clamping area and the label edge; its stops are given
        // relative to the 0.60 r band, i.e. the WPF full-disc fractions divided by 0.60.
        Children.Add(Ring(center, radius * 0.60, radius * 0.26, Radial(new Point(0.5, 0.5), new Point(0.5, 0.5), 0.5,
            (0x00FFFF, 0, 0.26 / 0.6), (0x00FFFF, 0x06, 0.29 / 0.6), (0xFF00FF, 0x07, 0.33 / 0.6), (0xFFFF00, 0x06, 0.37 / 0.6),
            (0x00FF88, 0x05, 0.41 / 0.6), (0x0080FF, 0x06, 0.45 / 0.6), (0xFF0080, 0x07, 0.49 / 0.6), (0xFFFF00, 0x06, 0.53 / 0.6),
            (0x00FFFF, 0x04, 0.57 / 0.6), (0x00FFFF, 0, 1))));
        Children.Add(Circle(center, radius * 0.90, Solid(0x0C, 0x000000), 0.8));
        Children.Add(Circle(center, radius * 0.82, Solid(0x16, 0x000000), 0.8));
        Children.Add(Circle(center, radius * 0.56, Solid(0x16, 0x000000), 0.8));
        Children.Add(Circle(center, radius - 0.8, Solid(0x45, 0xFFFFFF), 1.1));
        Children.Add(Ring(center, radius * 0.26, radius * 0.115, Radial(new Point(0.5, 0.5), new Point(0.42, 0.4), 0.5,
            (0xFFFFFF, 0x1F, 0), (0xFFFFFF, 0x55, 0.45), (0x000000, 0x10, 0.78), (0x000000, 0, 1))));
        Children.Add(Circle(center, radius * 0.20, Solid(0x0C, 0x000000), 0.8));
        Children.Add(Circle(center, radius * 0.26, Solid(0x66, 0x000000), 1));
        Children.Add(Circle(center, radius * 0.115, Solid(0x66, 0x000000), 1));
    }

    private static Path Ring(Point center, double outer, double inner, Brush fill, Brush? stroke = null, double thickness = 0)
    {
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new EllipseGeometry { Center = center, RadiusX = outer, RadiusY = outer });
        group.Children.Add(new EllipseGeometry { Center = center, RadiusX = inner, RadiusY = inner });
        return new Path { Data = group, Fill = fill, Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false };
    }

    private static Path Circle(Point center, double radius, Brush stroke, double thickness)
        => new() { Data = new EllipseGeometry { Center = center, RadiusX = radius, RadiusY = radius }, Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false };

    private static Color C(int rgb, int alpha) => Color.FromArgb((byte)alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static SolidColorBrush Solid(int alpha, int rgb) => new(C(rgb, alpha));

    private static RadialGradientBrush Radial(Point center, Point origin, double radius, params (int Rgb, int Alpha, double Offset)[] stops)
    {
        var brush = new RadialGradientBrush { Center = center, GradientOrigin = origin, RadiusX = radius, RadiusY = radius };
        foreach (var stop in stops) brush.GradientStops.Add(new GradientStop { Color = C(stop.Rgb, stop.Alpha), Offset = stop.Offset });
        return brush;
    }

    private static LinearGradientBrush Linear(Point start, Point end, params (int Rgb, int Alpha, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var stop in stops) brush.GradientStops.Add(new GradientStop { Color = C(stop.Rgb, stop.Alpha), Offset = stop.Offset });
        return brush;
    }
}

/// <summary>WinUI port of the WPF CopyableText: text that copies itself on click or with
/// Enter/Space once focused; hover and keyboard focus underline it, and a "已复制" chip fades
/// in above the value and closes itself. The click is swallowed so copying a value on the
/// drive card does not also toggle the details.</summary>
internal sealed class CopyableText : UserControl
{
    private readonly TextBlock _text = new();
    private readonly Popup _popup = new() { IsHitTestVisible = false };
    private readonly Border _chip = new() { Padding = new Thickness(7, 2, 7, 2), CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1) };
    private readonly FrameClock _fade;
    private int _generation;
    private bool _pointerOver;

    internal CopyableText(double fontSize, bool mono = false)
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Background = PageChrome.Transparent;
        _text.FontSize = fontSize;
        if (mono) _text.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        ToolTipService.SetToolTip(this, L.T("DriveInfo.ClickToCopy"));
        _chip.Background = Ui.Brush("SystemFillColorSuccessBackgroundBrush");
        _chip.BorderBrush = Ui.Brush("SystemFillColorSuccessBrush");
        _chip.Child = new TextBlock { Text = L.T("DriveInfo.Copied"), FontSize = 10.5, Foreground = Ui.Brush("SystemFillColorSuccessBrush") };
        _popup.Child = _chip;
        _fade = new FrameClock(0, v => _chip.Opacity = v);
        var root = new Grid();
        root.Children.Add(_text);
        root.Children.Add(_popup);
        Content = root;
        PointerEntered += (_, _) => { _pointerOver = true; UpdateUnderline(); };
        PointerExited += (_, _) => { _pointerOver = false; UpdateUnderline(); };
        GotFocus += (_, _) => UpdateUnderline();
        LostFocus += (_, _) => UpdateUnderline();
        PointerPressed += (_, e) => e.Handled = true;
        PointerReleased += (_, e) =>
        {
            e.Handled = true;
            Copy();
        };
        Tapped += (_, e) => e.Handled = true;
        KeyDown += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)) return;
            e.Handled = true;
            Copy();
        };
        Unloaded += (_, _) => { _generation++; _fade.Snap(0); _popup.IsOpen = false; };
    }

    internal TextBlock TextBlock => _text;

    internal string Text
    {
        get => _text.Text;
        set => _text.Text = value;
    }

    private void UpdateUnderline()
        => _text.TextDecorations = _pointerOver || FocusState is FocusState.Keyboard or FocusState.Programmatic
            ? Windows.UI.Text.TextDecorations.Underline
            : Windows.UI.Text.TextDecorations.None;

    private void Copy()
    {
        string value = Text;
        if (string.IsNullOrWhiteSpace(value)) return;
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(value);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception)
        {
            // Another process owns the clipboard; there is nothing useful to show.
            return;
        }
        int generation = ++_generation;
        _chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _popup.HorizontalOffset = _text.TextAlignment == TextAlignment.Right ? Math.Max(0, ActualWidth - _chip.DesiredSize.Width) : 0;
        _popup.VerticalOffset = -_chip.DesiredSize.Height - 5;
        _popup.IsOpen = true;
        // Shown at once, held for 750 ms, then eased out over 200 ms.
        _fade.Snap(1);
        var hold = DispatcherQueue.CreateTimer();
        hold.Interval = TimeSpan.FromMilliseconds(750);
        hold.IsRepeating = false;
        hold.Tick += (_, _) =>
        {
            if (generation != _generation) return;
            _fade.Run(0, TimeSpan.FromMilliseconds(200), StudioTiming.EaseOut, () =>
            {
                if (generation == _generation) _popup.IsOpen = false;
            });
        };
        hold.Start();
    }
}

/// <summary>WinUI port of the WPF DriveInfoCard: the sidebar's recorder module. The disc rises
/// out of the card on insertion (opacity over Motion.Base, rise over Motion.Slow) and sinks
/// back on removal (Motion.Exit); the card is drawn after it, so only the upper half shows.
/// Clicking the card toggles the drive and disc details.</summary>
internal sealed class DriveInfoCard : UserControl
{
    private const double RiseDistance = 38;
    private readonly OpticalDriveViewModel _drive;
    private readonly Binder _bind = new();
    private readonly Grid _discHost = new() { Width = 128, Height = 128, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, IsHitTestVisible = false };
    private readonly TranslateTransform _discRise = new() { Y = RiseDistance };
    private readonly FrameClock _riseClock;
    private readonly FrameClock _fadeClock;
    private readonly Button _card = new() { Margin = new Thickness(0, 64, 0, 0), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new Thickness(0), Background = PageChrome.Transparent };
    private bool _loaded;

    internal DriveInfoCard(OpticalDriveViewModel drive)
    {
        _drive = drive;
        _riseClock = new FrameClock(RiseDistance, v => _discRise.Y = v);
        _fadeClock = new FrameClock(0, v => _discHost.Opacity = v);
        _discHost.RenderTransform = _discRise;
        // The WPF drop shadow under the disc: a soft dark ellipse 3 px below it.
        _discHost.Children.Add(new Ellipse
        {
            Width = 136, Height = 136, Margin = new Thickness(-4, 2, -4, -10), IsHitTestVisible = false,
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x57, 0, 0, 0), Offset = 0.82 },
                    new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 1 },
                },
            },
        });
        _discHost.Children.Add(new OpticalDiscVisual(128));

        var stack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement hdd = Ui.Icon(PackIconLucideKind.HardDrive, 13, Ui.Brush("TextFillColorSecondaryBrush"));
        hdd.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(hdd);
        var name = new TextBlock { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Margin = new Thickness(6, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        _bind.On(drive, () => { name.Text = drive.DriveName; ToolTipService.SetToolTip(name, drive.DriveName); }, nameof(OpticalDriveViewModel.DriveName));
        Grid.SetColumn(name, 1);
        head.Children.Add(name);
        FrameworkElement chevron = Ui.Icon(PackIconLucideKind.ChevronRight, 12, Ui.Brush("TextFillColorTertiaryBrush"));
        chevron.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(chevron, 2);
        head.Children.Add(chevron);
        stack.Children.Add(head);

        var meta = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("TextFillColorTertiaryBrush") };
        _bind.On(drive, () => { meta.Text = drive.DriveMeta; PageChrome.Show(meta, drive.HasDriveMeta); }, nameof(OpticalDriveViewModel.DriveMeta), nameof(OpticalDriveViewModel.HasDriveMeta));
        stack.Children.Add(meta);
        var summary = new TextBlock { FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
        _bind.On(drive, () => summary.Text = drive.MediaSummary, nameof(OpticalDriveViewModel.MediaSummary));
        stack.Children.Add(summary);

        // The media ID stays on the card itself because it is the key used by preset lookup.
        var idRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        idRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        idRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        idRow.Children.Add(new TextBlock { Text = L.T("DriveInfo.MediaId"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Foreground = Ui.Brush("TextFillColorTertiaryBrush") });
        var mediaId = new CopyableText(11, mono: true);
        mediaId.TextBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        mediaId.TextBlock.Foreground = Ui.Brush("TextFillColorSecondaryBrush");
        mediaId.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(mediaId, 1);
        idRow.Children.Add(mediaId);
        _bind.On(drive, () => { mediaId.Text = drive.MediaIdText; PageChrome.Show(idRow, drive.HasMediaId); }, nameof(OpticalDriveViewModel.MediaIdText), nameof(OpticalDriveViewModel.HasMediaId));
        stack.Children.Add(idRow);

        var sectors = new Grid { ColumnSpacing = 10 };
        sectors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sectors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        CopyableText total = SectorCell(sectors, 0, L.T("DriveInfo.Sectors"));
        CopyableText usable = SectorCell(sectors, 1, L.T("DriveInfo.UsableSectors"));
        _bind.On(drive, () => total.Text = drive.TotalSectorsText, nameof(OpticalDriveViewModel.TotalSectorsText));
        _bind.On(drive, () => usable.Text = drive.UsableSectorsText, nameof(OpticalDriveViewModel.UsableSectorsText));
        var sectorBox = new Border { Child = sectors, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(2), Background = Ui.Brush("ControlFillColorSecondaryBrush") };
        stack.Children.Add(sectorBox);

        var face = new Border
        {
            Child = stack,
            Padding = new Thickness(12, 10, 12, 11),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
        };
        // The card face is opaque so the lower half of the risen disc stays hidden behind it.
        var faceBase = new Grid();
        faceBase.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Ui.Brush("SolidBackgroundFillColorBaseBrush") });
        var tint = new Border { CornerRadius = new CornerRadius(4), Background = Ui.Brush("CardBackgroundFillColorDefaultBrush") };
        faceBase.Children.Add(tint);
        faceBase.Children.Add(face);
        _card.Content = faceBase;
        _card.PointerEntered += (_, _) => tint.Background = Ui.Brush("CardBackgroundFillColorSecondaryBrush");
        _card.PointerExited += (_, _) => tint.Background = Ui.Brush("CardBackgroundFillColorDefaultBrush");
        ToolTipService.SetToolTip(_card, L.T("DriveInfo.DetailsHint"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_card, L.T("DriveInfo.DetailsTitle"));
        _card.Click += (_, _) => { if (drive.ToggleDetailsCommand.CanExecute(null)) drive.ToggleDetailsCommand.Execute(null); };

        var root = new Grid();
        root.Children.Add(_discHost);
        root.Children.Add(_card);
        Content = root;

        _bind.On(drive, () =>
        {
            PageChrome.Show(sectorBox, drive.HasMedia);
            ApplyDiscState(drive.HasMedia, _loaded);
        }, nameof(OpticalDriveViewModel.HasMedia));
        Loaded += (_, _) =>
        {
            _loaded = true;
            ApplyDiscState(drive.HasMedia, animated: false);
        };
        Unloaded += (_, _) => _loaded = false;
    }

    /// <summary>The clickable card; the details surface opens out of it and folds back in.</summary>
    internal FrameworkElement Anchor => _card;

    internal bool DiscShown => _discHost.Visibility == Visibility.Visible && _fadeClock.Value > 0;

    private static CopyableText SectorCell(Grid grid, int column, string label)
    {
        var cell = new StackPanel();
        cell.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Ui.Brush("TextFillColorTertiaryBrush") });
        var value = new CopyableText(12, mono: true);
        value.TextBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        cell.Children.Add(value);
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
        return value;
    }

    /// <summary>Inserts rise from behind the card; removal sinks back the same distance. The
    /// initial state is applied without motion so a project opened with a loaded disc does not
    /// start mid-animation.</summary>
    private void ApplyDiscState(bool present, bool animated)
    {
        if (!animated || !StudioTiming.Enabled)
        {
            _discHost.Visibility = present ? Visibility.Visible : Visibility.Collapsed;
            _fadeClock.Snap(present ? 1 : 0);
            _riseClock.Snap(present ? 0 : RiseDistance);
            return;
        }
        _discHost.Visibility = Visibility.Visible;
        _riseClock.Run(present ? 0 : RiseDistance, present ? StudioTiming.Slow : StudioTiming.Exit, present ? StudioTiming.EaseOut : StudioTiming.EaseIn);
        _fadeClock.Run(present ? 1 : 0, present ? StudioTiming.Base : StudioTiming.Exit, present ? StudioTiming.EaseOut : StudioTiming.EaseIn, () =>
        {
            if (!_drive.HasMedia) _discHost.Visibility = Visibility.Collapsed;
        });
    }
}

/// <summary>WinUI port of the WPF DriveDetailsPanel ("光驱与盘片"), hosted by a connected
/// surface that grows out of the sidebar drive card and folds back into it.</summary>
internal sealed class DriveDetailsPanel : UserControl
{
    private readonly Binder _bind = new();
    private readonly List<DriveOption> _options = [];
    private bool _syncing;

    internal DriveDetailsPanel(OpticalDriveViewModel drive)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = L.T("DriveInfo.DetailsTitle"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Medium });

        var picker = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        picker.Children.Add(new TextBlock { Text = L.T("DriveInfo.Drive"), FontSize = 11, Margin = new Thickness(0, 0, 0, 4), Foreground = Ui.Brush("TextFillColorTertiaryBrush") });
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        picker.Children.Add(combo);
        stack.Children.Add(picker);
        _bind.On(drive, () => PageChrome.Show(picker, drive.IsMultipleDrives), nameof(OpticalDriveViewModel.IsMultipleDrives));
        _bind.On(drive, () =>
        {
            _syncing = true;
            _options.Clear();
            combo.Items.Clear();
            foreach (DriveOption option in drive.Drives)
            {
                _options.Add(option);
                combo.Items.Add(new ComboBoxItem { Content = option.DisplayName });
            }
            combo.SelectedIndex = drive.SelectedDrive is { } selected ? _options.IndexOf(selected) : -1;
            _syncing = false;
        }, nameof(OpticalDriveViewModel.Drives), nameof(OpticalDriveViewModel.SelectedDrive));
        combo.SelectionChanged += (_, _) =>
        {
            if (_syncing || combo.SelectedIndex < 0 || combo.SelectedIndex >= _options.Count) return;
            drive.SelectedDrive = _options[combo.SelectedIndex];
        };

        var rows = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        stack.Children.Add(rows);
        _bind.On(drive, () =>
        {
            rows.Children.Clear();
            foreach (DriveDetailRow row in drive.Details)
            {
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(new TextBlock { Text = row.Label, FontSize = 11, MinWidth = 74, Margin = new Thickness(0, 1, 8, 0), Foreground = Ui.Brush("TextFillColorTertiaryBrush") });
                var value = new CopyableText(12) { HorizontalAlignment = HorizontalAlignment.Right, Text = row.Value };
                value.TextBlock.TextAlignment = TextAlignment.Right;
                value.TextBlock.TextWrapping = TextWrapping.Wrap;
                Grid.SetColumn(value, 1);
                grid.Children.Add(value);
                rows.Children.Add(grid);
            }
        }, nameof(OpticalDriveViewModel.Details));
        stack.Children.Add(new TextBlock { Text = L.T("DriveInfo.CapacityHint"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = Ui.Brush("TextFillColorTertiaryBrush") });

        Content = new Border
        {
            Child = stack,
            Width = 300,
            Padding = new Thickness(16, 14, 16, 14),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Ui.Brush("SurfaceStrokeColorDefaultBrush"),
        };
    }
}
