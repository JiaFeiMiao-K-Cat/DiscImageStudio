using System;
using System.Collections.Generic;
using DiscImageStudio.WinUI.Motion;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace DiscImageStudio.WinUI.Pages.Common;

/// <summary>WinUI port of the WPF SegmentedControl: equal cells in a rounded well, with an
/// accent thumb that slides to the chosen cell over Motion.Base (ease out) and label colours
/// that fade between idle, hover and selected over Motion.Fast. The control is one tab stop;
/// Left/Right (and Up/Down) pick the neighbouring option, as the WPF radio group did. Clicking
/// the chosen cell keeps it chosen.</summary>
internal sealed class SegmentedControl : UserControl
{
    private readonly Func<int> _get;
    private readonly Action<int> _set;
    private readonly Grid _cells = new() { Margin = new Thickness(3) };
    private readonly Border _thumb = new() { CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TranslateTransform _shift = new();
    private readonly FrameClock _slide;
    private readonly List<TextBlock> _labels = [];
    private readonly List<FrameClock> _colorClocks = [];
    private readonly List<(Color From, Color To)> _colorSpans = [];
    private readonly string[] _texts;
    private int _hover = -1;
    private int _shown = -1;

    internal SegmentedControl(string[] labels, Func<int> get, Action<int> set)
    {
        _texts = labels;
        _get = get;
        _set = set;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Height = 32;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        var root = new Grid();
        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("ControlFillColorSecondaryBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
        });
        _thumb.Background = Ui.Brush("AccentFillColorDefaultBrush");
        _thumb.BorderBrush = Ui.Brush("AccentFillColorDefaultBrush");
        _thumb.RenderTransform = _shift;
        _cells.Children.Add(_thumb);
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            _cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = labels[i],
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Idle),
            };
            var cell = new PageChrome.HandContent
            {
                Content = label,
                Background = PageChrome.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                IsTabStop = false,
            };
            Grid.SetColumn(cell, i);
            cell.Tapped += (_, _) => { Choose(index); Focus(FocusState.Pointer); };
            cell.PointerEntered += (_, _) => { _hover = index; Paint(animate: true); };
            cell.PointerExited += (_, _) => { if (_hover == index) _hover = -1; Paint(animate: true); };
            _cells.Children.Add(cell);
            _labels.Add(label);
            _colorSpans.Add((Idle, Idle));
            _colorClocks.Add(new FrameClock(1, value =>
            {
                (Color from, Color to) = _colorSpans[index];
                ((SolidColorBrush)label.Foreground).Color = Lerp(from, to, value);
            }));
        }
        root.Children.Add(_cells);
        Content = root;
        _slide = new FrameClock(0, value => _shift.X = value * CellWidth);
        _cells.SizeChanged += (_, _) =>
        {
            _thumb.Width = CellWidth;
            _slide.Snap(Math.Max(0, _get()));
        };
        KeyDown += OnKeyDown;
        Refresh();
    }

    private double CellWidth => _texts.Length == 0 ? 0 : _cells.ActualWidth / _texts.Length;

    private static Color Idle => Ui.Color("TextFillColorSecondaryBrush");

    /// <summary>Repaints from the bound value; call when the source property changes.</summary>
    internal void Refresh() => Paint(animate: IsLoaded);

    private void Choose(int index)
    {
        if (index < 0 || index >= _texts.Length) return;
        _set(index);
        Paint(animate: true);
    }

    private void OnKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        int step = e.Key switch
        {
            VirtualKey.Left or VirtualKey.Up => -1,
            VirtualKey.Right or VirtualKey.Down => 1,
            _ => 0,
        };
        if (step == 0) return;
        e.Handled = true;
        Choose(Math.Clamp(_get() + step, 0, _texts.Length - 1));
    }

    private void Paint(bool animate)
    {
        int selected = _get();
        bool move = animate && StudioTiming.Enabled && _shown >= 0;
        if (selected != _shown || !move)
        {
            if (move) _slide.Run(Math.Max(0, selected), StudioTiming.Base, StudioTiming.EaseOut);
            else _slide.Snap(Math.Max(0, selected));
            _shown = selected;
        }
        _thumb.Visibility = selected >= 0 ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, selected >= 0 && selected < _texts.Length ? _texts[selected] : string.Empty);
        for (int i = 0; i < _labels.Count; i++)
        {
            Color target = i == selected ? Ui.Color("TextOnAccentFillColorPrimaryBrush")
                : i == _hover ? Ui.Color("TextFillColorPrimaryBrush")
                : Idle;
            Color current = ((SolidColorBrush)_labels[i].Foreground).Color;
            if (current == target) continue;
            _colorSpans[i] = (current, target);
            if (animate && StudioTiming.Enabled)
            {
                _colorClocks[i].Snap(0);
                _colorClocks[i].Run(1, StudioTiming.Fast, StudioTiming.EaseOut);
            }
            else
            {
                _colorClocks[i].Snap(1);
            }
        }
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t),
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}
