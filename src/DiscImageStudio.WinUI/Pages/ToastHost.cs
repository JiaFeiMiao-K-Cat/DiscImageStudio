using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Motion;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>The WPF ToastHost: the shell's visible toasts, top-right under the title bar, as
/// 320 px InfoBars. Each card slides in from the right (X 24 → 0 with a fade, 250 ms, ease
/// out) and leaves the same way (200 ms, ease in) when its item closes; the shell drops it from
/// the stack just after. Hover or focus pauses a toast's lifetime; the close button ends it.
/// The overflow chip sits above the stack, since the hidden toasts are the older ones.</summary>
internal sealed class ToastHost : StackPanel
{
    private readonly ShellViewModel _shell;
    private readonly Dictionary<ToastItem, InfoBar> _bars = new();
    private readonly TextBlock _overflowText = new() { FontSize = 11.5 };
    private readonly Border _overflow = new() { HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };

    internal ToastHost(ShellViewModel shell)
    {
        _shell = shell;
        Spacing = 8;
        Width = 320;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        // WPF: row 1 (below the 32 px title bar) with a 40 px top margin.
        Margin = new Thickness(0, 72, 16, 0);
        _overflowText.Foreground = Ui.Brush("TextFillColorSecondaryBrush");
        _overflow.Background = Ui.Brush("CardBackgroundFillColorDefaultBrush");
        _overflow.BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush");
        _overflow.Child = _overflowText;
        shell.Toasts.CollectionChanged += OnToastsChanged;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ShellViewModel.ToastOverflowLabel)) ShowOverflow();
        };
        Rebuild();
    }

    internal int Count => _bars.Count;

    private void OnToastsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        var keep = new HashSet<ToastItem>(_shell.Toasts);
        foreach (ToastItem gone in new List<ToastItem>(_bars.Keys))
        {
            if (keep.Contains(gone)) continue;
            Children.Remove(_bars[gone]);
            _bars.Remove(gone);
        }
        int index = 0;
        foreach (ToastItem toast in _shell.Toasts)
        {
            if (!_bars.TryGetValue(toast, out InfoBar? bar))
            {
                bar = Create(toast);
                _bars[toast] = bar;
                Children.Insert(index + (Children.Contains(_overflow) ? 1 : 0), bar);
                Slide(bar, entering: true);
            }
            index++;
        }
        ShowOverflow();
    }

    private void ShowOverflow()
    {
        Children.Remove(_overflow);
        _overflowText.Text = _shell.ToastOverflowLabel ?? string.Empty;
        if (_overflowText.Text.Length > 0) Children.Insert(0, _overflow);
    }

    /// <summary>The WPF toast motion: in from the right with a fade, out to the right.</summary>
    private static void Slide(FrameworkElement card, bool entering)
    {
        var shift = card.RenderTransform as Microsoft.UI.Xaml.Media.TranslateTransform ?? new Microsoft.UI.Xaml.Media.TranslateTransform();
        card.RenderTransform = shift;
        if (!StudioTiming.Enabled)
        {
            shift.X = 0;
            card.Opacity = entering ? 1 : 0;
            return;
        }
        double from = entering ? 1 : 0;
        var clock = new FrameClock(from, v =>
        {
            shift.X = 24 * v;
            card.Opacity = 1 - v;
        });
        clock.Run(entering ? 0 : 1, TimeSpan.FromMilliseconds(entering ? 250 : 200), entering ? StudioTiming.EaseOut : StudioTiming.EaseIn);
    }

    private static InfoBar Create(ToastItem toast)
    {
        var bar = new InfoBar
        {
            Title = toast.Title,
            Message = toast.Message,
            IsOpen = true,
            IsClosable = true,
            Severity = toast.Kind switch
            {
                ToastKind.Success => InfoBarSeverity.Success,
                ToastKind.Warning => InfoBarSeverity.Warning,
                ToastKind.Error => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational,
            },
            Background = Ui.Brush("SolidBackgroundFillColorTertiaryBrush"),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(bar, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, toast.Title);
        if (toast.ActionLabel is { } label)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => { toast.Action?.Invoke(); toast.Close(); };
            bar.ActionButton = button;
        }
        // The close button does not collapse the bar on the spot: it ends the item, whose
        // Closed plays the slide-out before the shell removes the card.
        bar.Closing += (_, args) =>
        {
            args.Cancel = true;
            toast.Close();
        };
        toast.Closed += (_, _) => { bar.IsHitTestVisible = false; Slide(bar, entering: false); };
        bar.PointerEntered += (_, _) => toast.PauseLifetime();
        bar.PointerExited += (_, _) => toast.ResumeLifetime();
        bar.GotFocus += (_, _) => toast.PauseLifetime();
        bar.LostFocus += (_, _) => toast.ResumeLifetime();
        return bar;
    }
}
