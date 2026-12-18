using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DiscImageStudio.Localization;
using DiscImageStudio.WinUI.Motion;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI.Services;

/// <summary>WinUI port of the WPF ConfirmModal: a 480 px card over a dimmed backdrop, never a
/// system message box. The destructive confirmation has a red button and the three-way
/// save prompt offers Cancel, Don't save and Save. Buttons run Cancel → Neutral → Confirm
/// left to right; Cancel takes focus on open, so Enter on an unexamined dialog refuses, and Tab
/// cycles over the card's own buttons only. The card rises 6 px while fading in with the
/// backdrop (Motion.Enter, Base), and sinks 4 px while fading out (Exit, eased in) before the
/// answer is delivered. It is the topmost layer, so it also opens over the in-window cards.</summary>
internal sealed class StudioDialogs
{
    private readonly Grid _layer = new() { Visibility = Visibility.Collapsed };
    private readonly Border _backdrop = new() { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)) };
    private readonly Border _card = new()
    {
        Width = 480,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Padding = new Thickness(18),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
    };
    private readonly ContentControl _icon = new() { Width = 24, Height = 24, IsTabStop = false };
    private readonly TextBlock _title = new() { FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _cancel = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _neutral = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
    private readonly Button _confirm = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly FrameClock _backdropClock;
    private readonly FrameClock _cardClock;
    private readonly FrameClock _sinkClock;
    private readonly TranslateTransform _sink = new();
    private TaskCompletionSource<bool?>? _pending;
    private bool _closing;
    private int _version;

    internal StudioDialogs()
    {
        _card.Background = Ui.Brush("SolidBackgroundFillColorBaseBrush");
        _card.BorderBrush = Ui.Brush("SurfaceStrokeColorDefaultBrush");
        _message.Foreground = Ui.Brush("TextFillColorSecondaryBrush");
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(_icon);
        head.Children.Add(_title);
        var buttons = new Grid { Margin = new Thickness(0, 24, 0, 0), ColumnSpacing = 10 };
        for (int i = 0; i < 3; i++) buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.Children.Add(_cancel);
        Grid.SetColumn(_neutral, 1);
        buttons.Children.Add(_neutral);
        Grid.SetColumn(_confirm, 2);
        buttons.Children.Add(_confirm);
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(_message);
        stack.Children.Add(buttons);
        _card.Child = stack;
        var cardHost = new Grid { RenderTransform = _sink };
        cardHost.Children.Add(_card);
        _layer.Children.Add(_backdrop);
        _layer.Children.Add(cardHost);
        _backdropClock = new FrameClock(0, v => _backdrop.Opacity = v);
        _cardClock = new FrameClock(1, v => cardHost.Opacity = v);
        _sinkClock = new FrameClock(0, v => _sink.Y = v);
        _cancel.Click += (_, _) => Complete(null);
        _neutral.Click += (_, _) => Complete(false);
        _confirm.Click += (_, _) => Complete(true);
        _layer.KeyDown += OnKeyDown;
        // Tab stays on the card's buttons (WPF MoveModalFocus).
        _layer.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
    }

    /// <summary>The overlay; the window adds it above every other layer.</summary>
    internal UIElement Layer => _layer;

    /// <summary>True while a confirmation awaits an answer; window shortcuts stay away.</summary>
    internal bool IsOpen => _pending is not null;

    /// <summary>The destructive confirm (WPF ShowAsync). True confirms, false refuses.</summary>
    internal async Task<bool> ConfirmAsync(string title, string message, string confirmLabel)
        => await Show(title, message, confirmLabel, null, PackIconLucideKind.TriangleAlert, danger: true) == true;

    /// <summary>True saves, false discards, null cancels (the shell's three-way contract).</summary>
    internal Task<bool?> ThreeWayAsync(string title, string message, string confirmLabel, string neutralLabel)
        => Show(title, message, confirmLabel, neutralLabel, PackIconLucideKind.Save, danger: false);

    private Task<bool?> Show(string title, string message, string confirmLabel, string? neutralLabel, PackIconLucideKind icon, bool danger)
    {
        // One confirmation at a time: a second request is refused, as WPF ("already pending").
        if (_pending is not null) throw new InvalidOperationException("A confirmation is already pending.");
        _title.Text = title;
        _message.Text = message;
        _icon.Content = Ui.Icon(icon, 24, Ui.Brush(danger ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"));
        _cancel.Content = L.T("Xaml.Cancel");
        _confirm.Content = confirmLabel;
        _neutral.Content = neutralLabel ?? string.Empty;
        _neutral.Visibility = neutralLabel is null ? Visibility.Collapsed : Visibility.Visible;
        StyleConfirm(danger);
        _pending = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _version++;
        _closing = false;
        _card.IsHitTestVisible = true;
        _layer.Visibility = Visibility.Visible;
        _sinkClock.Snap(0);
        _cardClock.Snap(1);
        _backdropClock.Snap(StudioTiming.Enabled ? 0 : 1);
        _backdropClock.Run(1, StudioTiming.Base, StudioTiming.EaseOut);
        StudioMotion.Enter(_card, 6);
        _layer.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_pending is not null && !_closing) _cancel.Focus(FocusState.Programmatic);
        });
        return _pending.Task;
    }

    /// <summary>WPF DangerButton (red) for the destructive confirm, PrimaryButton (accent) otherwise.</summary>
    private void StyleConfirm(bool danger)
    {
        _confirm.Style = Ui.ButtonStyle("AccentButtonStyle");
        _confirm.Resources.Clear();
        if (!danger) return;
        Brush red = Ui.Brush("SystemFillColorCriticalBrush");
        Brush white = new SolidColorBrush(Microsoft.UI.Colors.White);
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            _confirm.Resources["AccentButtonBackground" + state] = red;
            _confirm.Resources["AccentButtonForeground" + state] = white;
            _confirm.Resources["AccentButtonBorderBrush" + state] = red;
        }
    }

    private void OnKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (_pending is null) return;
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            // Refusal for a confirm, cancel for the save prompt.
            Complete(_neutral.Visibility == Visibility.Visible ? null : false);
        }
    }

    private void Complete(bool? answer)
    {
        if (_closing || _pending is null) return;
        if (!StudioTiming.Enabled)
        {
            Finish(answer);
            return;
        }
        _closing = true;
        int version = ++_version;
        _card.IsHitTestVisible = false;
        _sinkClock.Run(4, StudioTiming.Exit, StudioTiming.EaseIn);
        _backdropClock.Run(0, StudioTiming.Exit, StudioTiming.EaseIn);
        _cardClock.Run(0, StudioTiming.Exit, StudioTiming.EaseIn, () =>
        {
            if (version == _version) Finish(answer);
        });
    }

    private void Finish(bool? answer)
    {
        _version++;
        _closing = false;
        StudioMotion.StopEntry(_card);
        _layer.Visibility = Visibility.Collapsed;
        TaskCompletionSource<bool?>? pending = _pending;
        _pending = null;
        pending?.TrySetResult(answer);
    }

    /// <summary>Resolves an outstanding confirmation as refusal (the window is closing).</summary>
    internal void CancelPending() => Finish(null);

    /// <summary>An invisible WPF window owned by the WinUI window, so the shared Win32 file dialogs
    /// (which take a WPF owner) open in front of the main window.</summary>
    internal static System.Windows.Window CreateFileDialogOwner(IntPtr mainWindow)
    {
        var owner = new System.Windows.Window
        {
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
            Width = 0,
            Height = 0,
        };
        var helper = new System.Windows.Interop.WindowInteropHelper(owner) { Owner = mainWindow };
        helper.EnsureHandle();
        return owner;
    }
}
