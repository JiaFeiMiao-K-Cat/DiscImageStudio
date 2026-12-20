using System;
using DiscImageStudio.WinUI.Motion;
using DiscImageStudio.WinUI.Pages.Common;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI.Pages.Shell;

/// <summary>WinUI port of the WPF SideNavItem: a 40 px row with a Lucide icon and label, a
/// 3 px accent bar on the active entry, and the active/hover colours eased over Motion.Fast
/// (the WPF ColorAnimation). The text and background colours cross-fade between the idle,
/// hover and active looks; a pointer resting on the item never falls back to idle.</summary>
internal sealed class SideNavItem : UserControl
{
    private readonly Border _hover = new() { IsHitTestVisible = false, Opacity = 0 };
    private readonly Border _active = new() { IsHitTestVisible = false, Opacity = 0 };
    private readonly Border _bar = new() { Width = 3, Height = 24, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly UIElement _idleContent;
    private readonly UIElement _brightContent;
    private readonly FrameClock _hoverClock;
    private readonly FrameClock _activeClock;
    private readonly FrameClock _textClock;
    private bool _isActive;
    private bool _pointerOver;
    private bool _focused;

    internal SideNavItem(PackIconLucideKind icon, string label)
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Label = label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, label);
        _hover.Background = Ui.Brush("SubtleFillColorSecondaryBrush");
        _active.Background = Ui.Brush("SubtleFillColorTertiaryBrush");
        _bar.Background = Ui.Brush("AccentFillColorDefaultBrush");
        _idleContent = Row(icon, label, Ui.Brush("TextFillColorSecondaryBrush"));
        _brightContent = Row(icon, label, Ui.Brush("TextFillColorPrimaryBrush"));
        _brightContent.Opacity = 0;
        _hoverClock = new FrameClock(0, v => _hover.Opacity = v);
        _activeClock = new FrameClock(0, v => _active.Opacity = v);
        _textClock = new FrameClock(0, v => _brightContent.Opacity = v);
        var root = new Grid { Height = 40, Background = PageChrome.Transparent };
        root.Children.Add(_hover);
        root.Children.Add(_active);
        root.Children.Add(_bar);
        root.Children.Add(_idleContent);
        root.Children.Add(_brightContent);
        Content = root;
        PointerEntered += (_, _) => { _pointerOver = true; UpdateVisual(); };
        PointerExited += (_, _) => { _pointerOver = false; UpdateVisual(); };
        PointerCanceled += (_, _) => { _pointerOver = false; UpdateVisual(); };
        Tapped += (_, _) => { if (IsEnabled) Activated?.Invoke(); };
        // Keyboard parity: the item is a tab stop, Enter/Space activate it, and a focused
        // item wears the hover look so the focus position stays visible.
        KeyDown += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)) return;
            e.Handled = true;
            if (IsEnabled) Activated?.Invoke();
        };
        GotFocus += (_, _) => { _focused = FocusState != FocusState.Pointer; UpdateVisual(animate: false); };
        LostFocus += (_, _) => { _focused = false; UpdateVisual(animate: false); };
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.4;
    }

    internal event Action? Activated;

    internal string Label { get; }

    internal bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            _bar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateVisual();
        }
    }

    private static StackPanel Row(PackIconLucideKind icon, string label, Brush brush)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        FrameworkElement glyph = Ui.Icon(icon, 18, brush);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(glyph);
        row.Children.Add(new TextBlock { Text = label, FontSize = 14, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = brush });
        return row;
    }

    private void UpdateVisual(bool animate = true)
    {
        bool hovering = _pointerOver || _focused;
        Set(_activeClock, _isActive ? 1 : 0, animate);
        Set(_hoverClock, !_isActive && hovering ? 1 : 0, animate);
        Set(_textClock, _isActive || hovering ? 1 : 0, animate);
    }

    private static void Set(FrameClock clock, double target, bool animate)
    {
        if (animate && StudioTiming.Enabled) clock.Run(target, StudioTiming.Fast, StudioTiming.EaseOut);
        else clock.Snap(target);
    }
}
