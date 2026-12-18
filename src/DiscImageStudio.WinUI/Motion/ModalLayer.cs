using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI.Motion;

/// <summary>
/// A dimmed backdrop and a centred card for secondary dialogs. The card enters over
/// 280 ms and leaves over 160 ms. Closing completes only after the exit finishes.
/// </summary>
internal sealed class ModalLayer : Grid
{
    private const double Travel = 6;
    private readonly Border _backdrop = new() { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)) };
    private readonly FrameClock _backdropClock;
    private Border? _card;
    private TaskCompletionSource? _closed;
    private bool _exiting;

    internal ModalLayer()
    {
        _backdropClock = new FrameClock(0, value => _backdrop.Opacity = value);
        Visibility = Visibility.Collapsed;
        // Tab stays inside the card: the WPF dialog was its own modal window.
        TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
        Children.Add(_backdrop);
        KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && _card is not null && EscapePressed?.Invoke() != false)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    internal bool IsOpen => _card is not null;

    /// <summary>Asked on Escape; false keeps the card open (it handled the key itself).</summary>
    internal Func<bool>? EscapePressed { get; set; }

    /// <summary>Shows <paramref name="content"/> in a card of the given size (clamped to the
    /// window) and completes once the card has fully left.</summary>
    internal Task ShowAsync(UIElement content, double width, double height)
    {
        if (_card is not null) return Task.CompletedTask;
        _exiting = false;
        _closed = new TaskCompletionSource();
        _card = new Border
        {
            Child = content,
            MaxWidth = width,
            MaxHeight = height,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Ui.Brush("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Ui.Brush("SurfaceStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
        };
        // Fill the clamped size: the WPF windows have a fixed size, not a content size.
        SizeChanged += FitCard;
        _card.Width = Math.Min(width, Math.Max(0, ActualWidth - 48));
        _card.Height = Math.Min(height, Math.Max(0, ActualHeight - 48));
        Children.Add(_card);
        Visibility = Visibility.Visible;
        _backdropClock.Snap(StudioTiming.Enabled ? 0 : 1);
        _backdropClock.Run(1, StudioTiming.Base, StudioTiming.EaseOut);
        StudioMotion.Enter(_card, Travel);
        _card.Loaded += (_, _) => (content as Control)?.Focus(FocusState.Programmatic);
        return _closed.Task;
    }

    private void FitCard(object sender, SizeChangedEventArgs e)
    {
        if (_card is null) return;
        _card.Width = Math.Min(_card.MaxWidth, Math.Max(0, e.NewSize.Width - 48));
        _card.Height = Math.Min(_card.MaxHeight, Math.Max(0, e.NewSize.Height - 48));
    }

    internal void Close()
    {
        if (_card is not { } card || _exiting) return;
        _exiting = true;
        card.IsHitTestVisible = false;
        // The card stops accepting keys as soon as the exit starts.
        card.IsTabStop = false;
        if (card.Child is Control control) control.IsEnabled = false;
        StudioMotion.StopEntry(card);
        var shift = card.RenderTransform as TranslateTransform ?? new TranslateTransform();
        card.RenderTransform = shift;
        new FrameClock(shift.Y, v => shift.Y = v).Run(Travel, StudioTiming.Exit, StudioTiming.EaseIn);
        _backdropClock.Run(0, StudioTiming.Exit, StudioTiming.EaseIn);
        new FrameClock(card.Opacity, v => card.Opacity = v).Run(0, StudioTiming.Exit, StudioTiming.EaseIn, () =>
        {
            Children.Remove(card);
            SizeChanged -= FitCard;
            _card = null;
            EscapePressed = null;
            Visibility = Visibility.Collapsed;
            _closed?.TrySetResult();
        });
    }
}
