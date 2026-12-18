using System;
using System.ComponentModel;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Motion;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>
/// The WPF app's RecentProjectCard: a sleeve with the project name, family and folder, and
/// the project's disc half pulled out to the right. Hover slides the sleeve left 6 px and the
/// disc right 10 px (280 ms out, 220 ms back) and spins the disc at 24°/s; an overflowing
/// path scrolls through its tail. While the project opens, the sleeve shows a looping wait.
/// </summary>
internal sealed class RecentProjectCard : Grid
{
    private const double CardShiftPixels = -6;
    private const double DiscShiftPixels = 10;
    private const double SpinDegreesPerSecond = 24;

    private readonly RecentProjectTile _tile;
    private readonly HomeViewModel _home;
    private readonly TranslateTransform _cardShift = new();
    private readonly TranslateTransform _discShift = new();
    private readonly RotateTransform _discRotate = new();
    private readonly TranslateTransform _pathShift = new();
    private readonly FrameClock _cardClock, _discClock, _pathClock;
    private readonly Border _pathViewport = new();
    private readonly TextBlock _path;
    // The wait: the save trail looping around the sleeve, only once the open takes 120 ms.
    private readonly Shell.ProjectSaveTrail _loading = new(Ui.Brush("TextFillColorTertiaryBrush")) { CornerRadiusValue = 6, Visibility = Visibility.Collapsed };
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _loadingDelay;
    private DateTime? _lastSpin;
    private bool _hovered;
    private int _hoverGeneration;

    internal RecentProjectCard(RecentProjectTile tile, HomeViewModel home)
    {
        _tile = tile;
        _home = home;
        Height = 96;
        Margin = new Thickness(4);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _cardClock = new FrameClock(0, v => _cardShift.X = v);
        _discClock = new FrameClock(0, v => _discShift.X = v);
        _pathClock = new FrameClock(0, v => _pathShift.X = v);

        // The disc, behind the sleeve: a -36 px margin puts its centre on the sleeve's right edge.
        var disc = new Grid { Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-36, 0, 0, 0), RenderTransform = _discShift };
        var spin = new Grid { RenderTransform = _discRotate, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
        spin.Children.Add(new Ellipse { Fill = Ui.Brush("ControlFillColorSecondaryBrush") });
        var face = new Ellipse { Stroke = Ui.Brush("CardStrokeColorDefaultBrush"), StrokeThickness = 1 };
        spin.Children.Add(face);
        disc.Children.Add(spin);
        disc.Children.Add(new Ellipse
        {
            IsHitTestVisible = false,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops = { new GradientStop { Color = Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), Offset = 0 }, new GradientStop { Color = Windows.UI.Color.FromArgb(0, 0xFF, 0xFF, 0xFF), Offset = 0.55 } },
            },
        });
        disc.Children.Add(new Ellipse { Width = 10, Height = 10, IsHitTestVisible = false, Fill = Ui.Brush("SolidBackgroundFillColorBaseBrush"), Stroke = Ui.Brush("CardStrokeColorDefaultBrush"), StrokeThickness = 1 });
        SetColumn(disc, 1);
        Children.Add(disc);
        _ = LoadThumbnailAsync(face);

        // The sleeve, on top: it hides the disc's left half.
        var sleeveHost = new Grid { RenderTransform = _cardShift };
        var sleeve = new Border
        {
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(16, 0, 46, 0),
        };
        // The sleeve is drawn over the disc, so it needs an opaque fill under the card tint.
        var sleeveBase = new Border { Background = Ui.Brush("SolidBackgroundFillColorBaseBrush"), CornerRadius = new CornerRadius(4) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = tile.Title, FontWeight = Microsoft.UI.Text.FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
        var meta = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var badge = new Border { Padding = new Thickness(5, 1, 5, 1), CornerRadius = new CornerRadius(2), Background = Ui.Brush("ControlFillColorTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        badge.Child = new TextBlock { Text = tile.FamilyLabel, FontSize = 11 };
        meta.Children.Add(badge);
        FrameworkElement folder = Ui.Icon(PackIconLucideKind.Folder, 12, Ui.Brush("TextFillColorTertiaryBrush"));
        folder.Margin = new Thickness(10, 0, 0, 0);
        folder.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(folder, 1);
        meta.Children.Add(folder);
        // The path lives in a horizontal StackPanel, which measures it unbounded, so the whole
        // line exists under the viewport's clip and its tail can be scrolled into view.
        _path = new TextBlock { Text = tile.LocationText, FontSize = 12, TextWrapping = TextWrapping.NoWrap, Foreground = Ui.Brush("TextFillColorSecondaryBrush"), RenderTransform = _pathShift, VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(_path);
        _pathViewport.Margin = new Thickness(5, 0, 0, 0);
        _pathViewport.Child = line;
        _pathViewport.SizeChanged += (_, e) => _pathViewport.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        // A 14 px fade where the clipped path leaves the viewport, instead of an ellipsis.
        var fadeColor = ((SolidColorBrush)Ui.Brush("SolidBackgroundFillColorBaseBrush")).Color;
        var pathFade = new Border
        {
            Width = 14,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, fadeColor.R, fadeColor.G, fadeColor.B), Offset = 0 },
                    new GradientStop { Color = fadeColor, Offset = 1 },
                },
            },
        };
        var viewportHost = new Grid();
        _pathViewport.Child = null;
        viewportHost.Children.Add(line);
        viewportHost.Children.Add(pathFade);
        _pathViewport.Child = viewportHost;
        _path.SizeChanged += (_, _) => pathFade.Visibility = _path.ActualWidth > _pathViewport.ActualWidth + 1 ? Visibility.Visible : Visibility.Collapsed;
        _pathViewport.SizeChanged += (_, _) => pathFade.Visibility = _path.ActualWidth > _pathViewport.ActualWidth + 1 ? Visibility.Visible : Visibility.Collapsed;
        SetColumn(_pathViewport, 2);
        meta.Children.Add(_pathViewport);
        text.Children.Add(meta);
        sleeve.Child = text;
        sleeveHost.Children.Add(sleeveBase);
        sleeveHost.Children.Add(sleeve);
        sleeveHost.Children.Add(_loading);
        Children.Add(sleeveHost);

        ToolTipService.SetToolTip(this, tile.ToolTipText);
        var menu = new MenuFlyout();
        var remove = new MenuFlyoutItem { Text = L.T("Xaml.RemoveFromList") };
        remove.Click += (_, _) => _home.RemoveRecentCommand.Execute(_tile);
        menu.Items.Add(remove);
        ContextFlyout = menu;

        IsTabStop = true;
        UseSystemFocusVisuals = true;
        PointerEntered += (_, _) => Hover(true);
        PointerExited += (_, _) => Hover(false);
        PointerCanceled += (_, _) => Hover(false);
        Tapped += (_, _) => Open();
        KeyDown += (_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space) { Open(); e.Handled = true; }
        };
        Loaded += (_, _) =>
        {
            tile.PropertyChanged += OnTileChanged;
            _home.OpenRecentCommand.CanExecuteChanged += OnCanOpenChanged;
            ShowLoading();
            UpdateEnabledLook();
        };
        Unloaded += (_, _) =>
        {
            tile.PropertyChanged -= OnTileChanged;
            _home.OpenRecentCommand.CanExecuteChanged -= OnCanOpenChanged;
            _loadingDelay?.Stop();
            Hover(false);
        };
    }

    private void Open()
    {
        if (_home.OpenRecentCommand.CanExecute(_tile)) _ = _home.OpenRecentCommand.ExecuteAsync(_tile);
    }

    private async System.Threading.Tasks.Task LoadThumbnailAsync(Ellipse face)
    {
        if (await Ui.DecodePngAsync(_tile.Entry.ThumbnailPngBase64) is { } image)
            face.Fill = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
    }

    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecentProjectTile.IsLoading)) ShowLoading();
    }

    private void OnCanOpenChanged(object? sender, EventArgs e) => UpdateEnabledLook();

    private bool CanOpen => _home.OpenRecentCommand.CanExecute(_tile);

    /// <summary>WPF template: a card that cannot open drops to 40 % opacity, except the loading
    /// tile, whose wait stroke must stay readable.</summary>
    private void UpdateEnabledLook()
    {
        Opacity = CanOpen || _tile.IsLoading ? 1 : 0.4;
        if (!CanOpen && _hovered) Hover(false);
    }

    /// <summary>A fast open must not flash a half-drawn arc, so the wait only shows after 120 ms;
    /// ending it lets the lap in progress finish and fade.</summary>
    private void ShowLoading()
    {
        UpdateEnabledLook();
        if (_tile.IsLoading)
        {
            _loading.Visibility = Visibility.Visible;
            _loadingDelay ??= CreateLoadingDelay();
            _loadingDelay.Stop();
            _loadingDelay.Start();
        }
        else
        {
            _loadingDelay?.Stop();
            _loading.StopLoop();
        }
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateLoadingDelay()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(120);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => { if (_tile.IsLoading) _loading.Play(loop: true); };
        return timer;
    }

    private void Hover(bool on)
    {
        // A card that cannot open does not answer the pointer (WPF OnMouseEnter).
        if (on && !CanOpen) return;
        if (_hovered == on) return;
        _hovered = on;
        _hoverGeneration++;
        if (on)
        {
            _cardClock.Run(CardShiftPixels, StudioTiming.Slow, StudioTiming.EaseOut);
            _discClock.Run(DiscShiftPixels, StudioTiming.Slow, StudioTiming.EaseOut);
            _lastSpin = null;
            if (StudioTiming.Enabled) CompositionTarget.Rendering += OnSpinFrame;
            StartMarquee();
            return;
        }
        StopSpin();
        _pathClock.Snap(0);
        _cardClock.Run(0, StudioTiming.Base, StudioTiming.EaseOut);
        _discClock.Run(0, StudioTiming.Base, StudioTiming.EaseOut);
    }

    private void StopSpin()
    {
        CompositionTarget.Rendering -= OnSpinFrame;
        _lastSpin = null;
    }

    private void OnSpinFrame(object? sender, object e)
    {
        DateTime now = DateTime.UtcNow;
        if (_lastSpin is { } previous)
        {
            double seconds = (now - previous).TotalSeconds;
            if (seconds is > 0 and <= 0.5) _discRotate.Angle = (_discRotate.Angle + SpinDegreesPerSecond * seconds) % 360;
        }
        _lastSpin = now;
    }

    /// <summary>Scrolls an overflowing path to its end and back while hovered, as the WPF
    /// Marquee: 30 px/s legs clamped to 1.8–12 s, eased in and out, with a 1 s dwell at each end.</summary>
    private void StartMarquee()
    {
        double overflow = _path.ActualWidth - _pathViewport.ActualWidth;
        if (!StudioTiming.Enabled || !double.IsFinite(overflow) || overflow <= 1) return;
        TimeSpan leg = TimeSpan.FromSeconds(Math.Clamp(overflow / 30, 1.8, 12));
        int generation = _hoverGeneration;
        bool Current() => _hovered && generation == _hoverGeneration;
        void Forth() { if (Current()) _pathClock.Run(-overflow, leg, StudioTiming.EaseInOut, () => Dwell(Back)); }
        void Back() { if (Current()) _pathClock.Run(0, leg, StudioTiming.EaseInOut, () => Dwell(Forth)); }
        Forth();
    }

    private void Dwell(Action next)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => next();
        timer.Start();
    }
}
